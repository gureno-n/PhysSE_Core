using System;
using System.Buffers;
using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>
    /// 統一流体物理音響シミュレータ。
    /// サイズ・形状・水深・相手素材（液体／固体）によって別のシンセ処理へ切り替えるのではなく、
    /// 無次元数 (We, Bo, Fr) に基づく単一の流体衝撃・キャビティ・気泡生成パイプラインで以下を一貫合成する：
    /// 1) 2D 浅水波方程式 (SWE) ＋ 没水／変形質量運動量交換 ＋ Rayleigh-Besant キャビティ膨張・ピンチオフ
    /// 2) Xue et al. (2023) 双極子鏡像正則化 (1/d - 1/d') 付き結合気泡群 ODE（N=1 の極限で Strasberg 単一上昇気泡に一致）
    /// 3) 付加質量双極子スラップ ＋ 時間可変開放キャビティ Helmholtz 共鳴
    /// 4) Langlois et al. (2016) / Van den Doel (2005) 準拠のオーディオ領域べき乗則マイクロバブル群＋表面破裂
    /// </summary>
    public static class FluidAcousticsSimulator
    {
        private const double RhoWater = 998.0;        // 水密度 [kg/m^3]
        private const double SpeedSoundWater = 1482.0; // 水中音速 [m/s]
        private const double SigmaSurface = 0.0728;    // 表面張力 [N/m]
        private const double MuWater = 0.001002;       // 粘性係数 [Pa*s]
        private const double P0Atm = 101325.0;         // 大気圧 [Pa]
        private const double GammaGas = 1.40;          // 空気のポリトロープ指数
        private const double Gravity = 9.81;

        private const int MaxCoupledBubbles = 36;
        private const int MaxSweGrid = 24;
        private const int SwashGrid = 12;

        private struct CoupledBubble
        {
            public float BirthTimeSec;
            public float LifetimeSec;
            public float RadiusM;
            public float Depth0M;
            public float PosX;
            public float PosZ;
            public float RiseSpeedMs;
            public float ExcitationPa;
            public float RiseMult;
            public float RisePower;
            public float DipFrac;
            public float SurfaceSwell;
            public float TurbulenceDamp;
            public int Seed;
        }

        private struct HydrodynamicEntryState
        {
            public float[] MomentumForceSeries;
            public float SeriesDtSec;
            public float[] SwashEnergySeries;
            public float SwashDtSec;
            public float SwashDominantHz;
            public float SloshTailEndSec;
            public float ImpactKineticEnergyJ;
            public float PinchTimeSec;
            public float PinchDepthM;
            public float MaxCavityRadiusM;
            public float BreakupFactor;
            public float ImpactorDiameterM;
            public float EntrySpeedMs;
            public float WaterDepthM;
            public float ShallowFilmStrength;
            public float EntrainmentStrength;
            public float SheetSplashDrive;
            public bool IsLiquidImpactor;
            public float ImpactorDensityKgM3;
            public float ResonanceSuppression;
            public float EffectiveBubbleSuppression;
            public List<CoupledBubble> Bubbles;
        }

        private static float ComputeShallowFilmStrength(float diameterM, float depthM, bool isLiquidImp, bool bothPool)
        {
            if (bothPool) return 0f;
            float depthRatio = depthM / Math.Max(0.001f, diameterM);
            float absShallow = MathEx.Clamp01((0.026f - depthM) / 0.023f);
            // h/D による底面干渉は「極浅〜浅い水たまり (depth <= ~75mm)」でのみ強く効かせ、
            // 10cm〜18cm 以上の深水での大水球・大石落下は通常のプール挙動を保つ
            float poolDepthWindow = MathEx.Clamp01((0.075f - depthM) / 0.045f);
            if (isLiquidImp)
            {
                float ratioShallow = MathEx.Clamp01((3.5f - depthRatio) / 2.9f) * poolDepthWindow;
                return MathEx.Clamp01(Math.Max(ratioShallow, absShallow * MathEx.Clamp01(5.5f / Math.Max(1.0f, depthRatio))));
            }
            float solidRatioShallow = MathEx.Clamp01((1.15f - depthRatio) / 0.85f) * poolDepthWindow;
            return MathEx.Clamp01(absShallow * 0.85f + solidRatioShallow * 0.45f);
        }

        private static void ComputeRegularEntrainmentAndSheetDrive(
            float diameterM,
            float speedMs,
            float depthM,
            float shallowFilmStrength,
            bool isLiquidImp,
            bool bothPool,
            int seed,
            out float entrainmentStrength,
            out float sheetSplashDrive)
        {
            if (bothPool)
            {
                entrainmentStrength = 1.0f;
                sheetSplashDrive = 0f;
                return;
            }

            if (!isLiquidImp)
            {
                entrainmentStrength = MathEx.Lerp(1.0f, 0.14f, shallowFilmStrength);
                sheetSplashDrive = MathEx.Clamp01(shallowFilmStrength * 0.85f);
                return;
            }

            // Oguz & Prosperetti (1990) / Pumphrey & Elmore (1990) Regular Entrainment 境界:
            // We_l ≈ 41.3 * Fr^0.179, We_u ≈ 48.3 * Fr^0.247 の狭窄領域内でのみ安定した単一気泡閉じ込めが成立する
            double weber = (RhoWater * speedMs * speedMs * diameterM) / SigmaSurface;
            double froude = Math.Max(0.1, (speedMs * speedMs) / (Gravity * Math.Max(0.001f, diameterM)));
            double weLower = 41.3 * Math.Pow(froude, 0.179);
            double weUpper = 48.3 * Math.Pow(froude, 0.247);

            float windowFit;
            if (weber < weLower)
            {
                double dl = Math.Log(Math.Max(1.0, weLower / Math.Max(1e-3, weber)));
                windowFit = (float)Math.Exp(-2.2 * dl * dl);
            }
            else if (weber <= weUpper)
            {
                windowFit = 1.0f;
            }
            else
            {
                double du = Math.Log(Math.Max(1.0, weber / Math.Max(1.0, weUpper)));
                windowFit = (float)Math.Exp(-0.95 * du * du - 0.55 * du);
            }

            // 小水滴 (毛管支配域 Bo≲4) と高速衝突では Regular Entrainment 領域外の単一純音気泡を絞り、
            // Bond 数に基づく連続遷移で重力キャビティ域 (Bo>>4) へ滑らかに接続する
            float capillaryDomain = MathEx.Clamp01((0.0098f - diameterM) / 0.0052f);
            float highSpeedDropShear = MathEx.Clamp01((speedMs - 3.05f) / 2.15f);
            double bond = (RhoWater * Gravity * diameterM * diameterM) / SigmaSurface;
            float gravitySizeGate = (float)(1.0 / (1.0 + Math.Pow(bond / 4.2, 2.5)));
            float regimeWeight = MathEx.Clamp01(capillaryDomain * 0.72f + highSpeedDropShear * gravitySizeGate * 0.78f);

            float baseEntrain = MathEx.Lerp(1.0f, windowFit, regimeWeight) * (1.0f - 0.92f * shallowFilmStrength);

            // 境界外の小滴・高速滴・浅水膜では決定的確率プロファイルで滴ごとの気泡有無にばらつきを持たせつつ、
            // 同一Seedで径・速度を連続変化させたときのステップ不連続（閾値段差・コインフリップ崖）は完全に排除する
            float probMask = MathEx.Clamp01(
                Math.Max(MathEx.Clamp01((0.0085f - diameterM) / 0.0030f), highSpeedDropShear * gravitySizeGate)
                + shallowFilmStrength);
            var pRng = new FastDeterministicRng(seed ^ 0x5E7A31);
            float seedProfile = MathEx.Lerp(0.30f, 0.96f, (float)Math.Pow(pRng.NextFloat(), 1.15));
            float outOfWindowGate = MathEx.Clamp01((0.88f - baseEntrain) / 0.45f);
            float smoothFactor = MathEx.Lerp(1.0f, seedProfile, probMask * outOfWindowGate);
            entrainmentStrength = MathEx.Clamp(baseEntrain * smoothFactor, 0.02f, 1.0f);

            float highWeNorm = MathEx.Clamp01((float)(weber - 140.0) / 1400.0f);
            float sheetDriveFromDrop = highWeNorm * MathEx.Clamp01(capillaryDomain * 0.75f + highSpeedDropShear * gravitySizeGate * 0.65f + shallowFilmStrength * 0.50f);
            sheetSplashDrive = MathEx.Clamp01(Math.Max(shallowFilmStrength, sheetDriveFromDrop));
        }

        /// <summary>
        /// 衝撃速度・物体質量・水深・余韻から、流体表面波・スロッシュ音響が鎮まるまでの推定余韻時間 (s) を返す。
        /// </summary>
        public static float EstimateUnifiedSloshTailSec(
            BodyParams bodyA,
            BodyParams bodyB,
            float normalSpeed,
            float splashAmount,
            float waterDepthM)
        {
            if (bodyA == null || bodyB == null) return 0.4f;
            var defA = MaterialLibrary.Get(bodyA.Material);
            var defB = MaterialLibrary.Get(bodyB.Material);
            if (!defA.IsLiquid && !defB.IsLiquid) return 0f;

            bool aPool = WaterSynthesizer.IsPoolRole(bodyA, bodyB);
            bool bPool = WaterSynthesizer.IsPoolRole(bodyB, bodyA);
            if (!aPool && !bPool)
            {
                float s = Math.Max(0.001f, defA.IsLiquid ? bodyA.GetEquivalentSize() : bodyB.GetEquivalentSize());
                float sp = Math.Max(0.35f, normalSpeed);
                return MathEx.Clamp(0.18f + sp * 0.045f + s * 0.8f, 0.25f, 1.8f);
            }

            BodyParams imp = bPool ? bodyA : bodyB;
            BodyParams pool = bPool ? bodyB : bodyA;
            var impDef = MaterialLibrary.Get(imp.Material);
            float impEq = imp.GetEquivalentSize();
            float D = (aPool && bPool && imp.Shape == ShapeKind.WaterPool)
                ? Math.Min(bodyA.GetEquivalentSize(), bodyB.GetEquivalentSize()) * 0.70f + (float)Math.Sqrt(Math.Max(0.001f, bodyA.GetEquivalentSize()) * Math.Max(0.001f, bodyB.GetEquivalentSize())) * 0.30f
                : Math.Max(0.001f, impEq);
            float speed = Math.Max(0.35f, normalSpeed);
            double rho = impDef.IsLiquid ? RhoWater : Math.Max(400.0, impDef.DensityKgM3);
            double rawMass = rho * (4.0 / 3.0) * Math.PI * Math.Pow(D * 0.5f, 3);
            double mass = D < 0.01f ? Math.Max(1e-6, rawMass) : Math.Max(0.0005, rawMass);
            double kinE = 0.5 * mass * speed * speed;
            float depthM = MathEx.Clamp(waterDepthM, 0.001f, 3.0f);
            float shallowFilm = ComputeShallowFilmStrength(D, depthM, impDef.IsLiquid, aPool && bPool);
            float depthBlend = MathEx.Clamp01((depthM - 0.12f) / 1.35f);
            float boEff = (D / 0.038f) * (D / 0.038f);
            float breakup = impDef.IsLiquid
                ? 1.0f - (float)Math.Exp(-Math.Pow(boEff / 1.85f, 1.45f))
                : MathEx.Clamp01(0.48f + 0.52f * MathEx.Clamp01((D - 0.015f) / 0.105f));
            float baseDur = ComputeSwashDurationSec(D, speed, breakup, depthBlend, (float)kinE, pool.Resonance, splashAmount);
            return Math.Max(0.14f, baseDur * MathEx.Lerp(1.0f, 0.52f, shallowFilm));
        }

        private static float ComputeSwashDurationSec(
            float diameterM,
            float speedMs,
            float breakup,
            float depthBlend,
            float kineticEnergyJ,
            float poolResonance,
            float splashAmount)
        {
            // さざ波域の低速落水 (<=3.0m/s) は質量が大きくても長時間波立たせず、高速衝突の反動上昇時間に合わせて持続をスケールする
            float speedRecoilNorm = MathEx.Clamp01((speedMs - 2.3f) / 4.2f);
            float speedGate = 0.14f + 0.86f * (float)Math.Pow(speedRecoilNorm, 1.35);
            float eScale = MathEx.Clamp01((float)Math.Log10(1.0 + Math.Max(0.0, kineticEnergyJ) / 0.55) / 2.65f) * speedGate;
            float speedBoost = speedMs > 3.2f ? MathEx.Clamp((float)Math.Log10(1.0 + (speedMs - 3.2f) / 2.6f) * 1.48f, 0f, 2.35f) : 0f;
            float resMult = MathEx.Lerp(0.75f, 1.28f, MathEx.Clamp01(poolResonance));
            float baseDur = 0.18f + (0.95f * eScale + 0.92f * speedBoost + 0.25f * depthBlend * speedGate) * MathEx.Clamp(breakup * 0.85f + 0.15f, 0.10f, 1.0f) * resMult;
            if (kineticEnergyJ < 0.08f && speedMs < 4.5f)
                baseDur = Math.Min(baseDur, 0.30f);
            return MathEx.Clamp(baseDur * (0.72f + 0.28f * MathEx.Clamp01(splashAmount)), 0.18f, 3.6f);
        }

        /// <summary>
        /// 統一流体音響エントリポイント（水×水たまり／水塊同士／固体×水たまり・深い水を同一物理パイプラインで合成）。
        /// 1cm〜3cm の単一「ポチャン」水滴から 5cm〜30cm+ の水塊スプラッシュ・固体落水までモデル分岐なしで連続遷移する。
        /// </summary>
        public static void SimulateUnifiedFluidImpact(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams impactor,
            BodyParams targetWater,
            float splashAmount,
            float waterDepthM,
            int seed)
        {
            SimulateUnifiedFluidImpact(buffer, sampleRate, ev, impactor, targetWater, splashAmount, waterDepthM, seed, 0f, 0f);
        }

        public static void SimulateUnifiedFluidImpact(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams impactor,
            BodyParams targetWater,
            float splashAmount,
            float waterDepthM,
            int seed,
            float resonanceSuppression,
            float bubbleToneSuppression)
        {
            if (buffer == null || buffer.Length < 16) return;

            var rngHydro = new DeterministicRng(seed);
            var rngEntry = new DeterministicRng(seed ^ 0x13579B);
            var rngBubble = new DeterministicRng(seed ^ 0x2468AC);
            var rngPlume = new DeterministicRng(seed ^ 0x3579BD);
            var rngSlosh = new DeterministicRng(seed ^ 0x468ACE);
            int impactSample = MathEx.Clamp((int)(ev.TimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));

            var hydro = RunHydrodynamicEntrySolver(impactor, targetWater, ev.NormalSpeed, splashAmount, waterDepthM, seed, rngHydro, resonanceSuppression, bubbleToneSuppression);

            // 1. 流体付加質量運動量交換パルス (Added-Mass Dipole Slap) ＋ 開放キャビティ Helmholtz 共鳴
            AddEntryDipoleAndCavity(buffer, sampleRate, impactSample, hydro, splashAmount, rngEntry);

            // 2. Xue et al. (2023) 結合気泡群 ODE（N=1 の時は Strasberg 凹型単一気泡と一致、N>1 で集合低音と有機バブリングを創発）
            SolveCoupledBubbleCloud(buffer, sampleRate, impactSample, hydro, rngBubble);

            // 3. Langlois et al. (2016) オーディオ領域べき乗則マイクロバブル群（飛沫・クラウン崩壊・シャワー）
            AddPowerLawMicroBubblePlume(buffer, sampleRate, impactSample, hydro, splashAmount, rngPlume);

            // 4. 2D 浅水波反射スロッシュ連動：水面の波揺れ・チャプつき・ウェイク気泡崩壊テール
            AddSurfaceWaveAndSloshTail(buffer, sampleRate, impactSample, hydro, splashAmount, targetWater.Resonance, rngSlosh);
        }

        /// <summary>
        /// 液体（極小雨滴 1mm〜大水塊）が固体表面（鉄板・石・木等）へ衝突した際の統一物理モデル。
        /// 1mm〜1cm の小滴（水撃＋ラメラ）から大型水塊のシート分裂飛散・スウォッシュ流出まで水＋水エンジンと同一基準の連続物理で合成する。
        /// </summary>
        public static void SimulateLiquidOnSolid(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams liquidBody,
            BodyParams solidBody,
            float splashAmount,
            int seed)
        {
            SimulateLiquidOnSolid(buffer, sampleRate, ev, liquidBody, solidBody, splashAmount, seed, 0f, 0f);
        }

        public static void SimulateLiquidOnSolid(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams liquidBody,
            BodyParams solidBody,
            float splashAmount,
            int seed,
            float resonanceSuppression,
            float bubbleToneSuppression)
        {
            if (buffer == null || buffer.Length < 16) return;

            var rng = new DeterministicRng(seed);
            int impactSample = MathEx.Clamp((int)(ev.TimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));

            float D = Math.Max(0.001f, liquidBody.Size);
            float speed = Math.Max(0.35f, ev.NormalSpeed);
            float splashScale = MathEx.Clamp01(splashAmount);
            float resSup = MathEx.Clamp01(resonanceSuppression);
            float effBubbleSup = ComputeEffectiveBubbleSuppression(resSup, bubbleToneSuppression);
            float subCmNorm = D < 0.01f ? MathEx.Clamp01(D / 0.01f) : 1.0f;
            var solidDef = MaterialLibrary.Get(solidBody.Material);
            float softPorous = MathEx.Clamp01(solidDef.Porosity * 0.65f + solidDef.ViscoelasticLoss * 0.55f);

            // RunHydrodynamicEntrySolver と同一の無次元数（Bo / We）による連続相転移
            float boEff = (D / 0.038f) * (D / 0.038f);
            double weber = (RhoWater * speed * speed * D) / SigmaSurface;
            float boDrive = 1.0f - (float)Math.Exp(-Math.Pow(boEff / 1.85f, 1.45f));
            float weDrive = MathEx.Clamp01((float)(weber - 120.0) / 1400.0f) * 0.32f;
            float sizeWeGate = MathEx.Clamp01((D - 0.018f) / 0.030f);
            float massBreakup = MathEx.Clamp01(boDrive + (1.0f - boDrive) * weDrive * sizeWeGate);

            float dropRadiusM = D < 0.01f
                ? MathEx.Clamp(0.00030f + D * 0.095f, 0.00035f, 0.00125f)
                : MathEx.Clamp(0.0009f + D * 0.035f, 0.0009f, 0.055f);
            float speedGain = speed <= 18f
                ? (float)Math.Pow(speed / 3.2f, 0.88)
                : 4.3f + 1.9f * (float)Math.Log10(1.0 + (speed - 18.0) / 15.0);
            speedGain = MathEx.Clamp(speedGain, 0.12f, 5.2f);
            float sizeGainAt1Cm = (float)Math.Pow(0.01f / 0.014f, 0.34);
            float sizeGain = D < 0.01f
                ? sizeGainAt1Cm * MathEx.Clamp((float)Math.Pow(D / 0.01f, 0.55), 0.24f, 1.0f)
                : MathEx.Clamp((float)Math.Pow(D / 0.014f, 0.34), 0.55f, 2.35f);
            float hardFactor = MathEx.Lerp(0.45f, 1.25f, solidBody.Hardness) * MathEx.Lerp(1.0f, 0.58f, softPorous);
            float ampBase = speedGain * sizeGain * hardFactor;

            // 1. 圧縮性水撃（Water-Hammer）＋ 空気クッション瞬間衝撃（多孔質・柔軟面では硬質クリックを大幅に丸める）
            float shockDur = D < 0.01f
                ? MathEx.Clamp(0.00008f + D * 0.010f, 0.00008f, 0.00018f)
                : MathEx.Clamp(0.00018f + dropRadiusM * 0.045f, 0.00018f, 0.0018f);
            if (softPorous > 0.01f)
                shockDur *= MathEx.Lerp(1.0f, 1.55f, softPorous);
            int shockLen = Math.Min(buffer.Length - impactSample, Math.Max(4, (int)(shockDur * sampleRate)));
            if (shockLen > 2)
            {
                float invSr = 1.0f / sampleRate;
                float hpState = 0f;
                float shockWeight = MathEx.Lerp(1.0f, 0.44f, massBreakup) * MathEx.Lerp(1.0f, 0.30f, softPorous);
                for (int i = 0; i < shockLen; i++)
                {
                    float t = i * invSr;
                    float u = t / shockDur;
                    float impulse = (float)Math.Sin(Math.PI * u) * (float)Math.Exp(-u * 2.8);
                    float n = rng.NextGaussian();
                    float hp = n - hpState * 0.65f;
                    hpState = n;
                    double raw = (impulse * 0.72 + hp * 0.44) * 0.56 * ampBase * shockWeight;
                    buffer[impactSample + i] += (float)(Math.Tanh(raw / 0.68) * 0.68);
                }
            }

            // 2. 流体塊クラッシュ双極子スラップ（小滴は極小、大水塊は質量の重みあるドシャッとした潰れ衝撃）
            if (massBreakup > 0.04f)
            {
                float slapWeight = MathEx.Clamp01((massBreakup - 0.04f) / 0.85f) * MathEx.Lerp(0.65f, 1.05f, hardFactor * 0.8f);
                float slapDur = MathEx.Lerp(0.018f, 0.095f, massBreakup);
                int slapSamples = Math.Min(buffer.Length - impactSample, Math.Max(16, (int)(slapDur * sampleRate)));
                if (slapSamples > 12)
                {
                    double dt = 1.0 / sampleRate;
                    double logD = MathEx.Clamp01((float)(Math.Log(D / 0.01) / Math.Log(35.0)));
                    double fLow = MathEx.Lerp(195f, 76f, (float)logD);
                    double wLow = 2.0 * Math.PI * fLow;
                    double qLow = 0.82 * MathEx.Lerp(1.0f, 0.58f, resSup);
                    double dampLow = wLow / (2.0 * qLow);

                    double fMid = MathEx.Lerp(1050f, 360f, massBreakup);
                    double wMid = 2.0 * Math.PI * fMid;
                    double qMid = 1.05 * MathEx.Lerp(1.0f, 0.55f, resSup);
                    double dampMid = wMid / (2.0 * qMid);

                    double qL = 0.0, vL = 0.0, qM = 0.0, vM = 0.0, lpTurb = 0.0;
                    double alphaLp = 1.0 - Math.Exp(-2.0 * Math.PI * 580.0 / sampleRate);
                    float slapIntensity = MathEx.Clamp(speedGain * MathEx.Clamp((float)Math.Pow(D / 0.06f, 0.40), 0.42f, 2.20f) * hardFactor, 0.08f, 4.2f)
                                        * MathEx.Lerp(1.0f, 0.72f, resSup);

                    for (int i = 0; i < slapSamples; i++)
                    {
                        float t = (float)(i * dt);
                        double n = rng.NextGaussian();
                        lpTurb += alphaLp * (n - lpTurb);
                        double envLow = Math.Sin(Math.PI * Math.Min(1.0, t / Math.Max(0.004, slapDur * 0.45))) * Math.Exp(-t / Math.Max(0.004, slapDur * 0.34));
                        double envMid = Math.Exp(-t / Math.Max(0.0025, slapDur * 0.18));
                        double excLow = (envLow * 0.95 + lpTurb * envLow * 1.15);
                        double excMid = (envMid * 0.50 + n * 0.72 * envMid);

                        double aL = (excLow * wLow * wLow) - 2.0 * dampLow * vL - (wLow * wLow) * qL;
                        vL += aL * dt;
                        qL += vL * dt;

                        double aM = (excMid * wMid * wMid) - 2.0 * dampMid * vM - (wMid * wMid) * qM;
                        vM += aM * dt;
                        qM += vM * dt;

                        double s = ((vL / wLow) * 0.56 + (vM / wMid) * 0.30) * slapWeight * slapIntensity;
                        if (!double.IsNaN(s) && !double.IsInfinity(s))
                            buffer[impactSample + i] += MathEx.Clamp((float)s, -2.0f, 2.0f);
                    }
                }
            }

            // 2b. 柔軟・多孔質表面のしなり＆毛細管吸収応答（草葉のサワッ／土・布の軽やか〜重い吸収応答）
            if (softPorous > 0.05f)
            {
                bool thinLightLeaf = solidDef.DensityKgM3 < 650f && solidDef.ViscoelasticLoss > 0.4f;
                float softDur = (thinLightLeaf ? MathEx.Lerp(0.014f, 0.032f, subCmNorm) : MathEx.Lerp(0.006f, 0.022f, subCmNorm));
                int softLen = Math.Min(buffer.Length - impactSample, Math.Max(10, (int)(softDur * sampleRate)));
                if (softLen > 8)
                {
                    float pitchShift = MathEx.Lerp(1.95f, 1.0f, subCmNorm);
                    double centerHz = (thinLightLeaf ? rng.Range(780f, 2200f) : rng.Range(260f, 680f)) * pitchShift;
                    double qSoft = thinLightLeaf ? 1.15 : 0.95;
                    double w0 = 2.0 * Math.PI * Math.Min(sampleRate * 0.42, centerHz) / sampleRate;
                    double cosW = Math.Cos(w0);
                    double alpha = Math.Sin(w0) / (2.0 * qSoft);
                    double a0 = 1.0 + alpha;
                    double b0 = alpha / a0, b2 = -alpha / a0, a1 = (-2.0 * cosW) / a0, a2 = (1.0 - alpha) / a0;
                    double z1 = 0.0, z2 = 0.0;

                    float invSr = 1.0f / sampleRate;
                    float decayRate = thinLightLeaf ? (4.6f / softDur) : (5.8f / softDur);
                    float dropMassScale = MathEx.Lerp(0.55f, 1.0f, subCmNorm);
                    float softAmp = speedGain * sizeGain * dropMassScale * MathEx.Lerp(0.38f, 0.92f, softPorous) * (thinLightLeaf ? 0.58f : 0.52f);

                    for (int i = 0; i < softLen; i++)
                    {
                        float t = i * invSr;
                        float env = MathEx.Clamp01(t / 0.0009f) * (float)Math.Exp(-decayRate * t);
                        double exc = (rng.NextGaussian() * 0.85 + (i < 4 ? 0.40 : 0.0)) * env;
                        double y = b0 * exc + z1;
                        z1 = -a1 * y + z2;
                        z2 = b2 * exc - a2 * y;
                        buffer[impactSample + i] += (float)(y * softAmp);
                    }
                }
            }

            // 3. ラメラ液膜広がり（サイズと固体表面粗さ・気孔率に連続連動）
            int spreadStart = impactSample + Math.Max(2, (int)(0.00025f * sampleRate));
            float spreadDur = MathEx.Lerp(0.0025f, 0.068f, massBreakup) * MathEx.Lerp(0.55f, 1.0f, subCmNorm) * MathEx.Lerp(1.0f, 1.30f, softPorous);
            int spreadLen = Math.Min(buffer.Length - spreadStart, Math.Max(8, (int)(spreadDur * sampleRate)));
            if (spreadLen > 6)
            {
                float rough = MathEx.Clamp01(solidBody.Roughness + solidBody.Unevenness * 0.35f);
                double cFreq = MathEx.Lerp(4200f, 1550f, rough) * MathEx.Lerp(1.0f, 0.48f, massBreakup) * MathEx.Lerp(1.38f, 1.0f, subCmNorm) * MathEx.Lerp(1.0f, 0.68f, solidDef.Porosity);
                double q = MathEx.Lerp(1.6f, 0.82f, rough) * MathEx.Lerp(1.0f, 0.70f, resSup);
                double w0 = 2.0 * Math.PI * Math.Min(sampleRate * 0.42, cFreq) / sampleRate;
                double cosW = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);
                double a0 = 1.0 + alpha;
                double b0 = alpha / a0, b2 = -alpha / a0, a1 = (-2.0 * cosW) / a0, a2 = (1.0 - alpha) / a0;
                double z1 = 0.0, z2 = 0.0;

                float invSr = 1.0f / sampleRate;
                float decay = 4.6f / spreadDur;
                for (int i = 0; i < spreadLen; i++)
                {
                    float t = i * invSr;
                    float env = MathEx.Clamp01(t / 0.0003f) * (float)Math.Exp(-decay * t);
                    float exc = rng.NextGaussian() * env;
                    double y = b0 * exc + z1;
                    z1 = -a1 * y + z2;
                    z2 = b2 * exc - a2 * y;
                    buffer[spreadStart + i] += (float)(y * 0.56 * ampBase);
                }
            }

            // 4. 高ウェーバー数時のコロナ飛沫パルス（1cm小滴ではチッ粒、大水塊では乾いたクリックを抑えてシート破砕層へ委ねる）
            if (weber > 58.0 && splashScale > 0.08f)
            {
                float satNorm = MathEx.Clamp01((float)(weber - 58.0) / 280.0f);
                int satCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(2f, 12f, splashScale * satNorm * (0.35f + 0.65f * massBreakup))), 1, 12);
                float clickTame = MathEx.Lerp(1.0f, 0.36f, massBreakup);
                for (int s = 0; s < satCount; s++)
                {
                    float delay = rng.Range(0.012f, MathEx.Lerp(0.046f, 0.22f, massBreakup));
                    int sStart = impactSample + (int)(delay * sampleRate);
                    if (sStart >= buffer.Length - 24) continue;

                    float satGain = ampBase * rng.Range(0.022f, 0.058f) * clickTame * (float)Math.Exp(-delay * 7.5f);
                    AddWaterHammerImpulse(buffer, sampleRate, sStart, Math.Min(0.0042f, dropRadiusM * 0.30f), satGain, rng);
                }
            }

            // 5. 太い広帯域シート破砕・乱流スプラッシュ（「バシャッ」本体）＋ マイクロバブル濡れ質感
            if (massBreakup > 0.04f && splashScale > 0.05f)
            {
                float sheetShare = MathEx.Clamp01((massBreakup - 0.04f) / 0.86f);
                float plumeScale = 0.42f + 0.58f * splashScale;
                float sizeBoostHigh = MathEx.Clamp((float)Math.Pow(D / 0.10f, 0.22), 0.85f, 1.45f);
                float plumeMaster = MathEx.Clamp(speedGain * MathEx.Clamp((float)Math.Pow(D / 0.055f, 0.36), 0.45f, 2.05f) * plumeScale, 0.08f, 4.6f);
                float speedStretch = MathEx.Clamp(0.85f + 0.14f * (speed - 3.0f) * 0.28f, 0.85f, 1.65f);

                // 5a. 広帯域シート破砕・乱流スプラッシュ（350Hz〜3.6kHz の太い「バシャッ」＋連続減速）
                float tearDur = MathEx.Lerp(0.052f, 0.31f, sheetShare) * speedStretch * MathEx.Lerp(1.0f, 0.86f, softPorous);
                int tearStart = impactSample + Math.Max(4, (int)(0.0018f * sampleRate));
                int tearLen = Math.Min(buffer.Length - tearStart, Math.Max(24, (int)(tearDur * sampleRate)));
                if (tearLen > 20)
                {
                    double invSr = 1.0 / sampleRate;
                    float rough = MathEx.Clamp01(solidBody.Roughness + solidBody.Unevenness * 0.35f);
                    double fBodyStart = MathEx.Lerp(1450f, 640f, sheetShare) * MathEx.Lerp(1.05f, 0.82f, rough);
                    double fSprayStart = MathEx.Lerp(3500f, 1950f, sheetShare) * MathEx.Lerp(1.08f, 0.78f, rough);
                    double qBody = 0.72 * MathEx.Lerp(1.0f, 0.74f, resSup);
                    double qSpray = 0.68 * MathEx.Lerp(1.0f, 0.78f, resSup);

                    double z1b = 0.0, z2b = 0.0, z1s = 0.0, z2s = 0.0;
                    double b0b = 0, b2b = 0, a1b = 0, a2b = 0;
                    double b0s = 0, b2s = 0, a1s = 0, a2s = 0;
                    double lpMod = 0.0;
                    double modAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * 38.0 * invSr);
                    double lpPre = 0.0;
                    double preAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * 4600.0 * invSr);

                    float tearAtkSec = MathEx.Lerp(0.0025f, 0.011f, sheetShare);
                    float tearGain = 0.42f * plumeMaster * sheetShare * MathEx.Lerp(0.75f, 1.05f, hardFactor * 0.75f);

                    for (int i = 0; i < tearLen; i++)
                    {
                        float t = (float)(i * invSr);
                        float u = t / Math.Max(0.005f, tearDur);

                        if ((i & 31) == 0)
                        {
                            double sweep = 1.0 / (1.0 + 1.15 * u);
                            double fB = MathEx.Clamp((float)(fBodyStart * sweep), 180f, sampleRate * 0.40f);
                            double wB = 2.0 * Math.PI * fB * invSr;
                            double alB = Math.Sin(wB) / (2.0 * qBody);
                            double nB = 1.0 + alB;
                            b0b = alB / nB; b2b = -alB / nB;
                            a1b = (-2.0 * Math.Cos(wB)) / nB; a2b = (1.0 - alB) / nB;

                            double fS = MathEx.Clamp((float)(fSprayStart * (0.45 + 0.55 * sweep)), 450f, sampleRate * 0.42f);
                            double wS = 2.0 * Math.PI * fS * invSr;
                            double alS = Math.Sin(wS) / (2.0 * qSpray);
                            double nS = 1.0 + alS;
                            b0s = alS / nS; b2s = -alS / nS;
                            a1s = (-2.0 * Math.Cos(wS)) / nS; a2s = (1.0 - alS) / nS;
                        }

                        double g = rng.NextGaussian();
                        lpPre += preAlpha * (g - lpPre);
                        lpMod += modAlpha * (rng.NextGaussian() - lpMod);
                        double clump = MathEx.Clamp((float)(0.74 + 0.58 * lpMod), 0.28f, 1.55f);

                        double atkEnv = t < tearAtkSec ? (t / tearAtkSec) : 1.0;
                        double decEnv = Math.Exp(-3.15 * u) * (1.0 - u * u);
                        double env = atkEnv * decEnv * clump;

                        double excB = lpPre * env;
                        double yb = b0b * excB + z1b;
                        z1b = -a1b * yb + z2b;
                        z2b = b2b * excB - a2b * yb;

                        double excS = g * env * (0.65 + 0.35 * (1.0 - u));
                        double ys = b0s * excS + z1s;
                        z1s = -a1s * ys + z2s;
                        z2s = b2s * excS - a2s * ys;

                        double val = (yb * 0.88 + ys * 0.56) * tearGain;
                        if (!double.IsNaN(val) && !double.IsInfinity(val))
                            buffer[tearStart + i] += MathEx.Clamp((float)val, -1.8f, 1.8f);
                    }
                }

                // Phase A: 接触拡がり時の微細気泡膜クラック (1..52ms)
                int entryCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(18f, 420f, sheetShare * plumeScale)), 14, 440);
                float entryDur = MathEx.Lerp(0.014f, 0.056f, sheetShare);
                SynthesizePowerLawMicroBubbleWindow(
                    buffer, sampleRate, impactSample + (int)(0.0008f * sampleRate),
                    durSec: entryDur,
                    count: entryCount,
                    rMinM: 0.00024f,
                    rMaxM: MathEx.Lerp(0.00095f, 0.00190f, sheetShare),
                    gammaSkew: 1.48f,
                    turbBroaden: 2.05f,
                    gain: 0.19f * sizeBoostHigh * plumeMaster * sheetShare,
                    rng,
                    effBubbleSup);

                // Phase B: クレーター崩壊・シート千切れ飛沫バブル群 (18..280ms)
                float sheetDur = MathEx.Lerp(0.036f, 0.26f, sheetShare) * speedStretch;
                int sheetCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(26f, 760f, sheetShare * plumeScale)), 20, 800);
                int sheetStart = impactSample + (int)(MathEx.Lerp(0.008f, 0.026f, sheetShare) * sampleRate);
                if (sheetStart < buffer.Length - 24)
                {
                    SynthesizePowerLawMicroBubbleWindow(
                        buffer, sampleRate, sheetStart,
                        durSec: sheetDur,
                        count: sheetCount,
                        rMinM: 0.00022f,
                        rMaxM: MathEx.Lerp(0.00095f, 0.00185f, sheetShare),
                        gammaSkew: 1.55f,
                        turbBroaden: 2.00f,
                        gain: 0.23f * sizeBoostHigh * plumeMaster * sheetShare,
                        rng,
                        effBubbleSup);
                }
            }

            // 6. 統一 2D SWE 浅水膜流出＆表面波スウォッシュ余韻（固体上の飛び散り・流れ出しを水＋水と統一）
            if (massBreakup > 0.08f && splashScale > 0.05f)
            {
                float filmShare = MathEx.Clamp01((massBreakup - 0.08f) / 0.72f);
                float filmDepthM = MathEx.Clamp(D * 0.22f, 0.04f, 0.16f);
                var filmTarget = new BodyParams
                {
                    Material = MaterialId.Water,
                    Shape = ShapeKind.Plate,
                    Position = solidBody.Position,
                    Size = Math.Max(0.45f, solidBody.GetHorizontalCharacteristicSize()),
                    Hardness = 0.20f,
                    Resonance = MathEx.Clamp01(0.28f + solidBody.Roughness * 0.28f),
                    Roughness = solidBody.Roughness,
                    WaterDepth = filmDepthM,
                    IsStatic = true
                };
                var sheetHydro = RunHydrodynamicEntrySolver(liquidBody, filmTarget, speed, splashAmount, filmDepthM, seed ^ 0x51A7, rng, resSup, bubbleToneSuppression);
                float tailWeight = MathEx.Clamp01(filmShare * MathEx.Lerp(0.55f, 0.90f, hardFactor * 0.65f));
                AddSurfaceWaveAndSloshTail(buffer, sampleRate, impactSample, sheetHydro, splashAmount * tailWeight, filmTarget.Resonance, rng, isSolidSheetRunoff: true);
            }
        }

        /// <summary>
        /// 空中に飛び散った水飛沫1粒の床・水面着地音（物理統一：着地先が水なら極小キャピラリ気泡、固体なら水撃＋湿潤マイクロ飛沫）。
        /// </summary>
        public static void SynthesizeMiniDropReimpact(float[] buffer, int sampleRate, DebrisDropEvent drop, bool landingOnWater = true)
        {
            SynthesizeMiniDropReimpact(buffer, sampleRate, drop, landingOnWater, 0f, 0f);
        }

        public static void SynthesizeMiniDropReimpact(
            float[] buffer,
            int sampleRate,
            DebrisDropEvent drop,
            bool landingOnWater,
            float resonanceSuppression,
            float bubbleToneSuppression)
        {
            if (buffer == null || buffer.Length < 16) return;
            int startSample = MathEx.Clamp((int)(drop.FloorHitTimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));
            var rng = new DeterministicRng(drop.Seed);
            float effBubbleSup = ComputeEffectiveBubbleSuppression(resonanceSuppression, bubbleToneSuppression);

            float speed = Math.Max(0.45f, drop.HitSpeed);
            float dropRadiusM = MathEx.Clamp(drop.PieceSize * 0.5f, 0.0004f, 0.0095f);
            float speedFactor = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.90), 0.15f, 1.45f);
            float tierAmp = drop.ScaleTier == 2 ? 0.145f : (drop.ScaleTier == 1 ? 0.082f : 0.045f);
            float gainBase = tierAmp * speedFactor;

            if (!landingOnWater)
            {
                float blobNorm = MathEx.Clamp01((drop.PieceSize - 0.0032f) / 0.011f);
                AddWaterHammerImpulse(buffer, sampleRate, startSample, Math.Min(0.0024f, dropRadiusM), gainBase * MathEx.Lerp(0.72f, 0.36f, blobNorm), rng);

                // 中〜大粒の水塊着地は画一クリックではなく湿潤な「ベチャッ／ボタッ」帯域ノイズスプラットを重ねる
                if (blobNorm > 0.04f || drop.ScaleTier >= 1)
                {
                    float splatDur = MathEx.Lerp(0.0055f, 0.028f, blobNorm) * rng.Range(0.82f, 1.24f);
                    int splatLen = Math.Min(buffer.Length - startSample, Math.Max(12, (int)(splatDur * sampleRate)));
                    if (splatLen > 10)
                    {
                        double invSr = 1.0 / sampleRate;
                        double fCenter = MathEx.Lerp(1550f, 520f, blobNorm) * rng.Range(0.80f, 1.22f);
                        double qSplat = MathEx.Lerp(1.05f, 0.72f, blobNorm) * MathEx.Lerp(1.0f, 0.72f, MathEx.Clamp01(resonanceSuppression));
                        double w0 = 2.0 * Math.PI * Math.Min(sampleRate * 0.40, fCenter) * invSr;
                        double al = Math.Sin(w0) / (2.0 * qSplat);
                        double norm = 1.0 + al;
                        double b0 = al / norm, b2 = -al / norm, a1 = (-2.0 * Math.Cos(w0)) / norm, a2 = (1.0 - al) / norm;
                        double z1 = 0.0, z2 = 0.0;
                        float splatAmp = gainBase * MathEx.Lerp(0.42f, 1.15f, blobNorm);
                        float atkSec = MathEx.Lerp(0.0005f, 0.0024f, blobNorm);

                        for (int i = 0; i < splatLen; i++)
                        {
                            float t = (float)(i * invSr);
                            float u = t / splatDur;
                            float env = (t < atkSec ? t / atkSec : 1.0f) * (float)Math.Exp(-4.2f * u) * (1.0f - u * u);
                            double exc = rng.NextGaussian() * env;
                            double y = b0 * exc + z1;
                            z1 = -a1 * y + z2;
                            z2 = b2 * exc - a2 * y;
                            buffer[startSample + i] += MathEx.Clamp((float)(y * splatAmp), -0.9f, 0.9f);
                        }
                    }
                }

                if (drop.ScaleTier >= 1)
                {
                    SynthesizePowerLawMicroBubbleWindow(
                        buffer, sampleRate, startSample + Math.Min(4, buffer.Length - startSample - 1),
                        durSec: rng.Range(0.0035f, MathEx.Lerp(0.0075f, 0.018f, blobNorm)),
                        count: drop.ScaleTier == 2 ? (int)MathEx.Lerp(7f, 16f, blobNorm) : 4,
                        rMinM: 0.00024f,
                        rMaxM: drop.ScaleTier == 2 ? MathEx.Lerp(0.00105f, 0.00175f, blobNorm) : 0.00075f,
                        gammaSkew: 1.55f,
                        turbBroaden: 2.15f,
                        gain: gainBase * MathEx.Lerp(0.38f, 0.56f, blobNorm),
                        rng,
                        effBubbleSup);
                }
                return;
            }

            // 着水面への微小水滴接触スナップ（べき乗マイクロバブル数粒）
            SynthesizePowerLawMicroBubbleWindow(
                buffer, sampleRate, startSample,
                durSec: rng.Range(0.0025f, 0.0055f),
                count: drop.ScaleTier >= 1 ? 7 : 4,
                rMinM: 0.00022f,
                rMaxM: drop.ScaleTier >= 1 ? 0.00110f : 0.00075f,
                gammaSkew: 1.65f,
                turbBroaden: 2.1f,
                gain: gainBase * 0.85f,
                rng,
                effBubbleSup);

            // 中〜大粒飛沫のみの極短命キャピラリ・マイクロバブル（高周波鈴音防止のため高速減衰）
            if ((drop.ScaleTier == 2 || (drop.ScaleTier == 1 && rng.NextFloat() < 0.30f)) && effBubbleSup < 0.96f)
            {
                float fBubble = drop.ScaleTier == 2 ? rng.Range(540f, 820f) : rng.Range(660f, 920f);
                float beta = rng.Range(150f, 215f) * MathEx.Lerp(1.0f, 2.8f, effBubbleSup);
                double dur = Math.Min(0.032, 5.2 / beta);
                int len = Math.Min(buffer.Length - (startSample + 48), (int)(dur * sampleRate));
                if (len > 16 && startSample + 48 < buffer.Length)
                {
                    int bStart = startSample + (int)(0.0018f * sampleRate);
                    len = Math.Min(buffer.Length - bStart, len);
                    double invSr = 1.0 / sampleRate;
                    double phase = rng.Range(0f, 6.28318f);
                    int atk = Math.Max(8, (int)(0.0025f * sampleRate));
                    float bAmp = gainBase * (drop.ScaleTier == 2 ? 0.16f : 0.09f) * MathEx.Lerp(1.0f, 0.05f, effBubbleSup);
                    for (int i = 0; i < len; i++)
                    {
                        double t = i * invSr;
                        double u = t / dur;
                        double fInst = fBubble * (1.0 + 0.12 * u * u);
                        phase += 2.0 * Math.PI * fInst * invSr;
                        double env = Math.Exp(-beta * t) * (i < atk ? 0.5 * (1.0 - Math.Cos(Math.PI * i / atk)) : 1.0) * (1.0 - u * u);
                        buffer[bStart + i] += (float)(Math.Sin(phase) * env * bAmp);
                    }
                }
            }
        }

        private static float ComputeEffectiveBubbleSuppression(float resonanceSuppression, float bubbleToneSuppression)
        {
            float r = MathEx.Clamp01(resonanceSuppression);
            float b = MathEx.Clamp01(bubbleToneSuppression);
            return MathEx.Clamp01(b + r * 0.45f * (1.0f - b));
        }

        // =========================================================================
        // 1. 統合 2D 浅水波 (SWE) ＋ 没水/変形体ダイナミクス ＋ 気泡雲生成
        // =========================================================================
        private static HydrodynamicEntryState RunHydrodynamicEntrySolver(
            BodyParams impactor,
            BodyParams targetWater,
            float normalSpeed,
            float splashAmount,
            float waterDepthM,
            int seed,
            DeterministicRng rng,
            float resonanceSuppression = 0.0f,
            float bubbleToneSuppression = 0.0f)
        {
            var impDef = MaterialLibrary.Get(impactor.Material);
            bool isLiquidImp = impDef.IsLiquid;
            bool bothPool = isLiquidImp && impactor.Shape == ShapeKind.WaterPool && targetWater.Shape == ShapeKind.WaterPool;

            float impSizeEq = impactor.GetEquivalentSize();
            float targetSizeEq = targetWater.GetEquivalentSize();
            float D = bothPool
                ? Math.Min(impSizeEq, targetSizeEq) * 0.70f + (float)Math.Sqrt(Math.Max(0.001f, impSizeEq) * Math.Max(0.001f, targetSizeEq)) * 0.30f
                : Math.Max(0.001f, impSizeEq);
            float speed = Math.Max(0.35f, normalSpeed);
            float depthM = MathEx.Clamp(waterDepthM, 0.001f, 3.0f);
            float shallowFilm = ComputeShallowFilmStrength(D, depthM, isLiquidImp, bothPool);
            ComputeRegularEntrainmentAndSheetDrive(D, speed, depthM, shallowFilm, isLiquidImp, bothPool, seed, out float entrainmentStrength, out float sheetSplashDrive);
            float depthBlend = MathEx.Clamp01((depthM - 0.12f) / 1.35f);
            float resSup = MathEx.Clamp01(resonanceSuppression);
            float effBubbleSup = ComputeEffectiveBubbleSuppression(resSup, bubbleToneSuppression);

            // 無次元数による連続相転移（0.001m〜0.025m 浅水膜/高速小滴は飛沫シート主体、0.05m+ は重力・慣性分裂スプラッシュへ連続移行）
            float boEff = (D / 0.038f) * (D / 0.038f);
            double weber = (RhoWater * speed * speed * D) / SigmaSurface;
            float breakup;
            if (isLiquidImp)
            {
                if (bothPool)
                {
                    breakup = 1.0f;
                }
                else
                {
                    float boDrive = 1.0f - (float)Math.Exp(-Math.Pow(boEff / 1.85f, 1.45f));
                    float weExcess = MathEx.Clamp01((float)(weber - 140.0) / 1350.0f);
                    // 薄い水膜や高速度小滴でも飛沫破砕が立ち上がるよう、旧 18mm 下限ゲートをシート駆動と連続統合
                    float weGate = MathEx.Clamp01(Math.Max((D - 0.018f) / 0.030f, sheetSplashDrive * 0.85f));
                    float weDrive = weExcess * MathEx.Lerp(0.32f, 0.58f, sheetSplashDrive) * weGate;
                    breakup = MathEx.Clamp01(Math.Max(boDrive, sheetSplashDrive * 0.42f) + (1.0f - boDrive) * weDrive);
                }
            }
            else
            {
                // 剛体は自ら変形しないため小径でも空洞・剥離を誘起し、サイズ増大でフルスケールへ滑らかに連続増大
                float solidBase = 0.48f + 0.52f * MathEx.Clamp01((D - 0.015f) / 0.105f);
                float boDrive = 1.0f - (float)Math.Exp(-Math.Pow(boEff / 1.35f, 1.25f));
                breakup = MathEx.Clamp01(Math.Max(solidBase, boDrive));
            }

            // 2D SWE (24x24, dt=1.5ms, 0.54s)
            const int N = MaxSweGrid;
            float L = Math.Max(1.6f, D * 6.5f);
            float dx = L / N;
            const float dtGrid = 0.0015f;
            const int gridSteps = 360;
            int cx = N / 2;
            int cz = N / 2;

            float[,] eta = new float[N, N];
            float[,] velU = new float[N, N];
            float[,] velV = new float[N, N];

            float objRadius = Math.Max(0.0005f, D * 0.5f);
            double impDensity = isLiquidImp ? RhoWater : Math.Max(400.0, impDef.DensityKgM3);
            double rawMass = impDensity * (4.0 / 3.0) * Math.PI * objRadius * objRadius * objRadius;
            double bodyMass = D < 0.01f ? Math.Max(1e-6, rawMass) : Math.Max(0.0005, rawMass);
            // 液体塊は大きくなると衝突直後に水平シートへ変形・拡散するため実効貫入深さが連続的に緩和される
            double fluidDeformCohesion = isLiquidImp ? 1.0 / (1.0 + boEff * 0.38) : 1.0;

            double subY = 0.0;
            double subVy = speed;
            double prevSubMom = 0.0;
            float[] momForce = new float[80]; // 120 ms

            double cavityRadius = objRadius * 1.12;
            double cavityDepth = 0.0;
            bool cavityPinched = false;
            float tPinchDefault = isLiquidImp
                ? MathEx.Lerp(0.007f, 0.036f, breakup)
                : MathEx.Lerp(0.018f, 0.056f, breakup);
            float tPinch = tPinchDefault;
            double pinchDepthM = objRadius * (1.25 + 0.9 * depthBlend);

            float footprintRad = Math.Max(dx * 1.15f, objRadius * 1.35f);
            float splashScale = MathEx.Clamp01(splashAmount);
            float speedFactor = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.45), 0.65f, 1.35f);

            // 気泡雲数: 通常ポチャンは N=1..2 の単一／極小群、シート破砕・大水塊・固体落水は複数小泡・結合気泡群へ連続分散
            float rawBubbles = 1.0f + 33.0f * (float)Math.Pow(breakup, 1.48) * (0.45f + 0.55f * splashScale) * speedFactor;
            if (isLiquidImp && !bothPool && sheetSplashDrive > 0.25f && rawBubbles < 3.5f)
                rawBubbles = Math.Max(rawBubbles, 1.0f + 2.5f * sheetSplashDrive);
            int targetBubbles = MathEx.Clamp((int)Math.Round(rawBubbles), 1, MaxCoupledBubbles);

            var bubbles = new List<CoupledBubble>(targetBubbles);

            for (int step = 0; step < gridSteps; step++)
            {
                float t = step * dtGrid;

                double subFrac = MathEx.Clamp((float)(subY / Math.Max(0.002, 2.0 * objRadius)), 0f, 1f);
                double addedMass = 0.5 * RhoWater * (4.0 / 3.0) * Math.PI * objRadius * objRadius * objRadius * subFrac;
                double area = Math.PI * objRadius * objRadius;
                double dragCoeff = isLiquidImp ? MathEx.Lerp(0.48f, 1.15f, (float)(1.0 - fluidDeformCohesion)) : 0.47;
                double drag = 0.5 * RhoWater * dragCoeff * area * subVy * Math.Abs(subVy) * Math.Max(0.15, subFrac);
                double buoyancy = RhoWater * Gravity * ((4.0 / 3.0) * Math.PI * objRadius * objRadius * objRadius) * subFrac;

                double effMass = bodyMass + addedMass;
                double accel = (bodyMass * Gravity - drag - buoyancy) / effMass;
                subVy = Math.Max(0.0, subVy + accel * dtGrid);
                if (subY > depthM * 0.82) subVy *= 0.84;
                subY += subVy * dtGrid * (isLiquidImp ? (0.45 + 0.55 * fluidDeformCohesion) : 1.0);

                double curMom = addedMass * subVy;
                if (step < momForce.Length)
                    momForce[step] = (float)Math.Max(0.0, (curMom - prevSubMom) / dtGrid);
                prevSubMom = curMom;

                if (!cavityPinched)
                {
                    cavityDepth = Math.Min(depthM * 0.90, subY);
                    cavityRadius = Math.Max(0.0005, cavityRadius + (objRadius * 0.35 * subVy - Gravity * cavityDepth * 0.08) * dtGrid);
                    float minPinch = isLiquidImp
                        ? MathEx.Lerp(0.0065f, 0.032f, breakup)
                        : MathEx.Clamp(0.016f + objRadius * 0.24f, 0.016f, 0.075f);
                    if (t >= minPinch && (subVy < speed * 0.56 || t >= minPinch + 0.025f))
                    {
                        cavityPinched = true;
                        tPinch = t;
                        pinchDepthM = Math.Max(objRadius * 1.05, cavityDepth * 0.65);
                    }
                }

                if (subVy > 0.08 && subY < objRadius * 2.8)
                {
                    float inject = (float)(subVy * objRadius * 0.32f * dtGrid);
                    for (int iz = 1; iz < N - 1; iz++)
                    {
                        for (int ix = 1; ix < N - 1; ix++)
                        {
                            float rx = (ix - cx) * dx;
                            float rz = (iz - cz) * dx;
                            float r = (float)Math.Sqrt(rx * rx + rz * rz);
                            if (r > 1e-4f && r < footprintRad * 1.6f)
                            {
                                float w = (float)Math.Exp(-(r * r) / (footprintRad * footprintRad));
                                velU[ix, iz] += (rx / r) * inject * w;
                                velV[ix, iz] += (rz / r) * inject * w;
                                eta[ix, iz] -= inject * 0.18f * w;
                            }
                        }
                    }
                }

                // SWE 時間発展
                float cGrav = (float)Gravity * dtGrid / dx;
                float cDiv = depthM * dtGrid / dx;
                float damp = 1.0f - MathEx.Lerp(3.2f, 1.8f, depthBlend) * dtGrid;

                for (int iz = 1; iz < N - 1; iz++)
                {
                    for (int ix = 1; ix < N - 1; ix++)
                    {
                        velU[ix, iz] = velU[ix, iz] * damp - 0.5f * cGrav * (eta[ix + 1, iz] - eta[ix - 1, iz]);
                        velV[ix, iz] = velV[ix, iz] * damp - 0.5f * cGrav * (eta[ix, iz + 1] - eta[ix, iz - 1]);
                    }
                }
                for (int iz = 1; iz < N - 1; iz++)
                {
                    for (int ix = 1; ix < N - 1; ix++)
                    {
                        float dUx = velU[ix + 1, iz] - velU[ix - 1, iz];
                        float dVz = velV[ix, iz + 1] - velV[ix, iz - 1];
                        eta[ix, iz] = eta[ix, iz] * 0.996f - 0.5f * cDiv * (dUx + dVz);
                    }
                }
                for (int k = 0; k < N; k++)
                {
                    eta[0, k] *= 0.7f; eta[N - 1, k] *= 0.7f;
                    eta[k, 0] *= 0.7f; eta[k, N - 1] *= 0.7f;
                    velU[0, k] *= 0.5f; velU[N - 1, k] *= 0.5f;
                    velV[k, 0] *= 0.5f; velV[k, N - 1] *= 0.5f;
                }
            }

            // 気泡群生成（Bubble 0 は主キャビティピンチ気泡、Bubble 1..N-1 は乱流・クラウン収束巻き込み気泡）
            SpawnCoupledBubblePlume(
                bubbles, targetBubbles, D, speed, depthM, depthBlend, breakup,
                shallowFilm, entrainmentStrength, sheetSplashDrive,
                isLiquidImp, impDensity, tPinch, splashScale, eta, velU, velV, dx, rng, seed);

            // 2D SWE 後半ステージ：開放減衰境界付き粗格子 (12x12) により反動上昇〜自然減衰エンベロープを算出
            double kinEnergyJ = 0.5 * bodyMass * speed * speed;
            float sloshDurationSec = ComputeSwashDurationSec(D, speed, breakup, depthBlend, (float)kinEnergyJ, targetWater.Resonance, splashScale);
            const float dtSwash = 0.006f;
            int swashSteps = MathEx.Clamp((int)Math.Ceiling(sloshDurationSec / dtSwash), 40, 720);
            float[] swashEnergy = new float[swashSteps];

            float[,] etaC = new float[SwashGrid, SwashGrid];
            float[,] uC = new float[SwashGrid, SwashGrid];
            float[,] vC = new float[SwashGrid, SwashGrid];
            for (int iz = 0; iz < SwashGrid; iz++)
            {
                int sz = iz * 2;
                for (int ix = 0; ix < SwashGrid; ix++)
                {
                    int sx = ix * 2;
                    etaC[ix, iz] = 0.25f * (eta[sx, sz] + eta[sx + 1, sz] + eta[sx, sz + 1] + eta[sx + 1, sz + 1]);
                    uC[ix, iz] = 0.25f * (velU[sx, sz] + velU[sx + 1, sz] + velU[sx, sz + 1] + velU[sx + 1, sz + 1]);
                    vC[ix, iz] = 0.25f * (velV[sx, sz] + velV[sx + 1, sz] + velV[sx, sz + 1] + velV[sx + 1, sz + 1]);
                }
            }

            float poolLen = Math.Max(L, Math.Max(0.65f, targetWater.GetHorizontalCharacteristicSize() * 1.15f));
            float dxC = poolLen / SwashGrid;
            float cGravC = Math.Min(0.45f, (float)Gravity * dtSwash / dxC);
            float cDivC = Math.Min(0.45f, Math.Max(0.08f, depthM) * dtSwash / dxC);
            float dampRate = MathEx.Lerp(3.4f, 1.9f, MathEx.Clamp01(targetWater.Resonance * 0.65f + depthBlend * 0.35f));
            float wallDecay = 1.0f - dampRate * dtSwash;
            float etaDecay = 1.0f - (dampRate * 0.55f) * dtSwash;
            float peakSwash = 1e-8f;

            for (int stp = 0; stp < swashSteps; stp++)
            {
                for (int iz = 1; iz < SwashGrid - 1; iz++)
                {
                    for (int ix = 1; ix < SwashGrid - 1; ix++)
                    {
                        uC[ix, iz] = uC[ix, iz] * wallDecay - 0.5f * cGravC * (etaC[ix + 1, iz] - etaC[ix - 1, iz]);
                        vC[ix, iz] = vC[ix, iz] * wallDecay - 0.5f * cGravC * (etaC[ix, iz + 1] - etaC[ix, iz - 1]);
                    }
                }
                // 外向き放射吸収を伴う穏やかな境界条件（閉鎖水槽の後半再増大を防止）
                for (int k = 0; k < SwashGrid; k++)
                {
                    uC[0, k] = -uC[1, k] * 0.22f; uC[SwashGrid - 1, k] = -uC[SwashGrid - 2, k] * 0.22f;
                    vC[k, 0] = -vC[k, 1] * 0.22f; vC[k, SwashGrid - 1] = -vC[k, SwashGrid - 2] * 0.22f;
                }
                double eSum = 0.0;
                for (int iz = 1; iz < SwashGrid - 1; iz++)
                {
                    for (int ix = 1; ix < SwashGrid - 1; ix++)
                    {
                        float dUx = uC[ix + 1, iz] - uC[ix - 1, iz];
                        float dVz = vC[ix, iz + 1] - vC[ix, iz - 1];
                        etaC[ix, iz] = etaC[ix, iz] * etaDecay - 0.5f * cDivC * (dUx + dVz);
                        float ke = uC[ix, iz] * uC[ix, iz] + vC[ix, iz] * vC[ix, iz];
                        float pe = etaC[ix, iz] * etaC[ix, iz];
                        eSum += ke * 1.4 + pe * 0.8;
                    }
                }
                float eNorm = (float)Math.Sqrt(eSum / (SwashGrid * SwashGrid));
                if (eNorm > peakSwash) peakSwash = eNorm;
                swashEnergy[stp] = eNorm;
            }

            // 反動による水柱・盛り上がり上昇ピークから、単調に自然減衰して無音さざ波へ収束させる
            float tRiseSec = MathEx.Clamp(0.032f + speed * 0.008f, 0.035f, Math.Min(0.13f, sloshDurationSec * 0.28f));
            float uRise = MathEx.Clamp(tRiseSec / Math.Max(0.06f, sloshDurationSec), 0.05f, 0.28f);
            float prevDecay = 1.0f;
            for (int stp = 0; stp < swashSteps; stp++)
            {
                float sweNorm = MathEx.Clamp01(swashEnergy[stp] / peakSwash);
                float u = swashSteps > 1 ? (float)stp / (swashSteps - 1) : 1.0f;

                float riseCurve = u < uRise
                    ? 0.36f + 0.64f * 0.5f * (1.0f - (float)Math.Cos(Math.PI * (u / uRise)))
                    : 1.0f;
                float uRem = u <= uRise ? 0f : (u - uRise) / Math.Max(0.20f, 1.0f - uRise);
                float expTail = (float)Math.Exp(-3.6 * Math.Pow(uRem, 1.08));
                float shapedDecay = u <= uRise
                    ? riseCurve * (0.85f + 0.15f * sweNorm)
                    : expTail * (0.85f + 0.15f * sweNorm);

                if (u > uRise)
                {
                    if (shapedDecay > prevDecay) shapedDecay = prevDecay;
                    prevDecay = shapedDecay;
                }

                // 砕波・反動乱流閾値を下回る微小な余波（さざ波）の音響放射を滑らかにゼロへ絞る
                float tailTaper = u > 0.78f
                    ? 0.5f * (1.0f + (float)Math.Cos(Math.PI * MathEx.Clamp01((u - 0.78f) / 0.22f)))
                    : 1.0f;
                float radExcess = Math.Max(0f, shapedDecay * tailTaper);
                swashEnergy[stp] = (float)Math.Pow(radExcess, 1.25);
            }

            float domSloshHz = MathEx.Clamp((float)(0.5 / Math.Max(0.45, poolLen) * Math.Sqrt(Gravity * Math.Max(0.08, depthM))), 0.65f, 3.8f);

            return new HydrodynamicEntryState
            {
                MomentumForceSeries = momForce,
                SeriesDtSec = dtGrid,
                SwashEnergySeries = swashEnergy,
                SwashDtSec = dtSwash,
                SwashDominantHz = domSloshHz,
                SloshTailEndSec = sloshDurationSec,
                ImpactKineticEnergyJ = (float)kinEnergyJ,
                PinchTimeSec = tPinch,
                PinchDepthM = (float)pinchDepthM,
                MaxCavityRadiusM = (float)cavityRadius,
                BreakupFactor = breakup,
                ImpactorDiameterM = D,
                EntrySpeedMs = speed,
                WaterDepthM = depthM,
                ShallowFilmStrength = shallowFilm,
                EntrainmentStrength = entrainmentStrength,
                SheetSplashDrive = sheetSplashDrive,
                IsLiquidImpactor = isLiquidImp,
                ImpactorDensityKgM3 = (float)impDensity,
                ResonanceSuppression = resSup,
                EffectiveBubbleSuppression = effBubbleSup,
                Bubbles = bubbles
            };
        }

        private static void SpawnCoupledBubblePlume(
            List<CoupledBubble> bubbles,
            int targetCount,
            float D,
            float speed,
            float depthM,
            float depthBlend,
            float breakup,
            float shallowFilmStrength,
            float entrainmentStrength,
            float sheetSplashDrive,
            bool isLiquidImp,
            double impDensity,
            float tPinch,
            float splashScale,
            float[,] eta,
            float[,] velU,
            float[,] velV,
            float dx,
            DeterministicRng rng,
            int seed)
        {
            // 1) 主ピンチオフ気泡（Bubble 0）
            // 小水滴 (1..3cm) では VSQ 実測（1cm=850Hz, 3cm=565Hz）へ滑らかに一致し、1〜10mm では Oguz-Prosperetti 窓外・浅水膜で抑制
            float logSize = MathEx.Clamp01((float)(Math.Log(Math.Max(0.01, D) / 0.01) / Math.Log(24.0)));
            float subCmRatio = D < 0.01f ? MathEx.Clamp01((0.01f - D) / 0.009f) : 0.0f;
            float subCmGain = D < 0.01f ? MathEx.Clamp((float)Math.Pow(D / 0.01f, 0.72), 0.16f, 1.0f) : 1.0f;
            float entrain = MathEx.Clamp(entrainmentStrength, 0.02f, 1.0f);

            double fMainBase = isLiquidImp
                ? MathEx.Lerp(rng.Range(790f, 920f), rng.Range(195f, 255f), (float)Math.Pow(logSize, 0.80))
                : MathEx.Lerp(rng.Range(420f, 540f), rng.Range(165f, 240f), (float)Math.Pow(logSize, 0.72));
            if (D < 0.01f)
                fMainBase *= MathEx.Lerp(1.0f, isLiquidImp ? 2.35f : 1.85f, subCmRatio);
            fMainBase *= MathEx.Lerp(1.04f, 0.78f, depthBlend);
            fMainBase = MathEx.Clamp((float)fMainBase, 145f, MathEx.Lerp(1080f, 2800f, subCmRatio));

            double rMain = MinnaertRadiusFromFreq(fMainBase, depthM * 0.25);
            // 単一ポチャン (breakup小) の持続・凹型加速は VSQ 準拠、大水塊 (breakup大)・非閉じ込め域では速やかに減衰
            float capRegime = 1.0f - breakup;
            float smallNorm = MathEx.Clamp01((D - 0.01f) / 0.055f);
            float riseDurMain = MathEx.Lerp(rng.Range(0.056f, 0.068f), rng.Range(0.152f, 0.172f), (float)Math.Pow(smallNorm, 0.42))
                              * MathEx.Lerp(0.98f, 1.12f, depthBlend);
            if (D < 0.01f)
                riseDurMain *= MathEx.Lerp(1.0f, 0.34f, subCmRatio);
            if (breakup > 0.45f)
                riseDurMain = MathEx.Lerp(riseDurMain, MathEx.Clamp(0.17f + 0.13f * depthBlend, 0.15f, 0.30f), (breakup - 0.45f) / 0.55f);
            riseDurMain = Math.Max(0.014f, riseDurMain * MathEx.Lerp(0.32f, 1.0f, entrain));

            float pochanBell = (float)Math.Exp(-Math.Pow((smallNorm - 0.38f) / 0.36f, 2.0));
            float riseMultMain = isLiquidImp
                ? (MathEx.Lerp(0.28f, 0.46f, logSize) + pochanBell * rng.Range(1.22f, 1.62f) * subCmGain) * MathEx.Lerp(1.0f, 0.16f, breakup)
                  + breakup * rng.Range(0.06f, 0.16f)
                : rng.Range(0.06f, 0.14f);
            riseMultMain *= MathEx.Lerp(1.04f, 0.76f, depthBlend) * MathEx.Lerp(0.18f, 1.0f, entrain);

            // 毛管ピンチオフ駆動圧 + 流体動圧：Regular Entrainment 境界外・浅水膜では主気泡励起を大きく絞る
            float speedScalePa = (float)(0.5 * RhoWater * speed * speed);
            float capDrivePa = (float)(4.0 * SigmaSurface / Math.Max(0.002, rMain)) * 38.0f;
            float baseHydroPa = Math.Max(capDrivePa, speedScalePa * 0.68f);
            float densityBoost = isLiquidImp ? 1.0f : MathEx.Clamp((float)Math.Pow(impDensity / 2200.0, 0.22), 0.75f, 1.25f);
            float sizeEnergyBoost = MathEx.Clamp((float)Math.Pow(D / 0.03f, 0.34), 0.94f, 2.55f) * subCmGain;
            float primaryShare = 1.0f / (float)Math.Sqrt(1.0 + 0.58 * (targetCount - 1));
            // エネルギー保存型の群分配: w0^2 + (N-1)*w_s^2 = 1 によりバブル数変化時も音量が不連続に落ちない
            float swarmUnitShare = targetCount > 1
                ? (float)Math.Sqrt(Math.Max(0.0, 1.0 - primaryShare * primaryShare) / (targetCount - 1))
                : 0f;
            float primaryEntrainGain = isLiquidImp
                ? MathEx.Lerp(0.06f, 1.0f, entrain)
                : MathEx.Lerp(0.18f, 1.0f, entrain);
            float minDrivePa = 1450f * subCmGain * MathEx.Lerp(0.04f, 1.0f, entrain);
            float mainDrivePa = MathEx.Clamp(baseHydroPa * sizeEnergyBoost * primaryEntrainGain, minDrivePa, 17500f) * densityBoost * primaryShare * (isLiquidImp ? 1.0f : 0.85f);
            float mainDepth0 = MathEx.Clamp((float)(rMain * (2.6 + 4.5 * depthBlend + 3.0 * breakup)), (float)rMain * 1.4f, Math.Max((float)rMain * 1.5f, depthM * 0.72f));

            bubbles.Add(new CoupledBubble
            {
                BirthTimeSec = tPinch,
                LifetimeSec = riseDurMain,
                RadiusM = (float)rMain,
                Depth0M = mainDepth0,
                PosX = 0f,
                PosZ = 0f,
                RiseSpeedMs = ComputeMendelsonRiseSpeed((float)rMain),
                ExcitationPa = mainDrivePa,
                RiseMult = riseMultMain,
                RisePower = rng.Range(2.35f, 2.65f),
                DipFrac = (isLiquidImp ? rng.Range(0.042f, 0.062f) * MathEx.Lerp(1.0f, 0.25f, breakup) * subCmGain : 0.015f) * entrain,
                SurfaceSwell = (isLiquidImp ? pochanBell * capRegime * MathEx.Lerp(0.070f, 0.028f, depthBlend) * subCmGain : 0f) * entrain,
                TurbulenceDamp = (0.78f + 0.55f * breakup) * (D < 0.01f ? MathEx.Lerp(1.0f, 1.8f, subCmRatio) : 1.0f) * MathEx.Lerp(2.5f, 1.0f, entrain),
                Seed = seed ^ 0x101
            });

            // 2) 巻き込み結合気泡群（Bubble 1..targetCount-1）
            // 半径は Hinze スケール〜デーン・ストークス分布に従う連続べき乗則（鈴音化しやすい極小高域粒はマイクロバブル側が担当）
            float rMin = MathEx.Lerp(0.0025f, 0.0029f, breakup);
            float rMax = MathEx.Clamp(MathEx.Lerp(0.0044f, 0.0098f, MathEx.Clamp01(logSize * 0.85f + depthBlend * 0.35f)), 0.0044f, 0.0110f);
            float plumeRad = Math.Max(0.018f, D * 0.85f);
            float maxBirthDelay = MathEx.Lerp(0.040f, 0.145f, MathEx.Clamp01(breakup * 0.75f + logSize * 0.35f));

            for (int i = 1; i < targetCount; i++)
            {
                float u = rng.NextFloat();
                float rB = rMin * (float)Math.Pow(rMax / rMin, Math.Pow(u, 1.45f));

                float ang = rng.Range(0f, (float)(Math.PI * 2.0));
                float radDist = plumeRad * (0.20f + 0.80f * (float)Math.Sqrt(rng.NextFloat()));
                float bx = (float)Math.Cos(ang) * radDist;
                float bz = (float)Math.Sin(ang) * radDist;
                float bDepth = MathEx.Clamp(
                    rB * rng.Range(1.8f, 5.5f) + D * rng.Range(0.12f, 0.55f) * (0.3f + 0.7f * depthBlend),
                    rB * 1.6f,
                    Math.Max(rB * 2.2f, depthM * 0.82f));

                // 既存の近接気泡と物理的重なりを回避（M 行列の良条件化）
                for (int k = 0; k < bubbles.Count; k++)
                {
                    var ex = bubbles[k];
                    float minSep = 1.25f * (rB + ex.RadiusM);
                    float ddx = bx - ex.PosX;
                    float ddy = bDepth - ex.Depth0M;
                    float ddz = bz - ex.PosZ;
                    float dist = (float)Math.Sqrt(ddx * ddx + ddy * ddy + ddz * ddz);
                    if (dist < minSep)
                    {
                        float push = (minSep - dist) + 0.001f;
                        if (dist > 1e-5f)
                        {
                            bx += (ddx / dist) * push;
                            bz += (ddz / dist) * push;
                            bDepth = Math.Max(rB * 1.6f, bDepth + Math.Abs(ddy / dist) * push * 0.5f);
                        }
                        else
                        {
                            bx += minSep * 0.8f;
                            bDepth += minSep * 0.6f;
                        }
                    }
                }

                float riseSpd = ComputeMendelsonRiseSpeed(rB);
                float tRelBirth = maxBirthDelay * (float)Math.Pow(rng.NextFloat(), 1.35f);
                float birth = Math.Max(0.003f, tPinch * 0.55f + tRelBirth);
                float life = MathEx.Clamp(bDepth / Math.Max(0.08f, riseSpd), 0.032f, MathEx.Lerp(0.10f, 0.22f, depthBlend));

                float timeAtten = (float)Math.Exp(-tRelBirth / Math.Max(0.035f, maxBirthDelay * 0.62f));
                float swarmSmallAtten = D < 0.018f
                    ? MathEx.Lerp(0.28f, 1.0f, MathEx.Clamp01((D - 0.005f) / 0.013f)) * MathEx.Lerp(0.42f, 1.0f, entrain)
                    : MathEx.Lerp(0.35f, 1.0f, 1.0f - shallowFilmStrength * 0.65f);
                float drivePa = MathEx.Clamp(baseHydroPa * sizeEnergyBoost * 1.32f, 950f * subCmGain * MathEx.Lerp(0.20f, 1.0f, entrain), 16000f)
                              * densityBoost
                              * (0.42f + 0.58f * splashScale)
                              * swarmUnitShare
                              * swarmSmallAtten
                              * timeAtten
                              * rng.Range(0.65f, 1.35f);

                // 高音寄り小気泡 (r < 4.0mm) や浅水破砕時は乱流せん断で速やかに減衰させ後半の鈴音残存を防止
                float smallBubbleTurb = 1.0f + 1.15f * MathEx.Clamp01((0.0040f - rB) / 0.0014f);
                float shallowTurbMult = 1.0f + 1.25f * Math.Max(shallowFilmStrength, sheetSplashDrive * 0.65f);

                bubbles.Add(new CoupledBubble
                {
                    BirthTimeSec = birth,
                    LifetimeSec = life,
                    RadiusM = rB,
                    Depth0M = bDepth,
                    PosX = bx,
                    PosZ = bz,
                    RiseSpeedMs = riseSpd,
                    ExcitationPa = drivePa,
                    RiseMult = rng.Range(0.04f, 0.14f) * MathEx.Lerp(1.1f, 0.75f, depthBlend),
                    RisePower = 1.85f,
                    DipFrac = 0.015f,
                    SurfaceSwell = 0f,
                    TurbulenceDamp = (1.20f + 0.50f * breakup) * smallBubbleTurb * shallowTurbMult,
                    Seed = seed ^ (i * 2654435761u).GetHashCode()
                });
            }
        }

        // =========================================================================
        // 2. Xue et al. (2023) 双極子鏡像正則化付き結合気泡群 ODE ソルバ
        // =========================================================================
        private static void SolveCoupledBubbleCloud(
            float[] buffer,
            int sampleRate,
            int impactSample,
            in HydrodynamicEntryState hydro,
            DeterministicRng rng)
        {
            var bubbles = hydro.Bubbles;
            int n = bubbles.Count;
            if (n == 0) return;

            double effBubbleSup = hydro.EffectiveBubbleSuppression;
            if (effBubbleSup >= 0.995) return;
            double bubbleExcScale = 1.0 - 0.94 * effBubbleSup;
            double bubbleDampMult = 1.0 + 2.4 * effBubbleSup;
            double swellScale = 1.0 - effBubbleSup;

            float maxEndSec = 0f;
            for (int i = 0; i < n; i++)
            {
                float endT = bubbles[i].BirthTimeSec + bubbles[i].LifetimeSec;
                if (endT > maxEndSec) maxEndSec = endT;
            }

            int totalSamples = Math.Min(buffer.Length - impactSample, (int)((maxEndSec + 0.015f) * sampleRate));
            if (totalSamples <= 16) return;

            Span<double> v = stackalloc double[n];
            Span<double> vDot = stackalloc double[n];
            Span<double> excDur = stackalloc double[n];
            Span<double> kDiag = stackalloc double[n];
            Span<double> mDiag = stackalloc double[n];
            Span<double> betaArr = stackalloc double[n];
            Span<double> twoMBetaArr = stackalloc double[n];
            Span<double> alphaArr = stackalloc double[n];
            Span<double> invAlphaPow72 = stackalloc double[n];
            Span<double> depthArr = stackalloc double[n];
            Span<double> pxArr = stackalloc double[n];
            Span<double> pzArr = stackalloc double[n];
            Span<double> rArr = stackalloc double[n];

            for (int i = 0; i < n; i++)
            {
                double r = Math.Max(0.00035, bubbles[i].RadiusM);
                rArr[i] = r;
                pxArr[i] = bubbles[i].PosX;
                pzArr[i] = bubbles[i].PosZ;
                double pEq0 = P0Atm + RhoWater * Gravity * bubbles[i].Depth0M + (2.0 * SigmaSurface) / r;
                double f0 = (1.0 / (2.0 * Math.PI * r)) * Math.Sqrt((3.0 * GammaGas * pEq0) / RhoWater);
                // 滑らかな半波ピンチオフ励振パルス（約 0.35 周期でクリックを防ぎつつ気泡固有モードを励振）
                excDur[i] = Math.Max(0.00028, Math.Min(0.0022, 0.36 / Math.Max(80.0, f0)));
            }

            Span<int> activeIdx = stackalloc int[n];
            Span<double> rhs = stackalloc double[n];
            Span<double> vDDot = stackalloc double[n];

            var pool = ArrayPool<double>.Shared;
            int matLen = n * n;
            double[] M = pool.Rent(matLen);
            double[] MInv = pool.Rent(matLen);
            double[] L = pool.Rent(matLen);
            try
            {
                // 音圧スケール: V_ddot [m^3/s^2] を実用オーディオ出力へ写像（1cm〜24cm の自然音量レンジに整合）
                const double farFieldScale = 1.95;
                const int blockSamples = 96; // ~2 ms ブロック毎に結合行列を更新（Xue et al. 2023 の時間的コヒーレンス活用）
                double dtSample = 1.0 / sampleRate;

                for (int blkStart = 0; blkStart < totalSamples; blkStart += blockSamples)
                {
                    int blkEnd = Math.Min(totalSamples, blkStart + blockSamples);
                    double tStart = blkStart * dtSample;
                    double tEnd = blkEnd * dtSample;
                    double tMid = 0.5 * (tStart + tEnd);

                    int mCount = 0;
                    double maxFreqInBlock = 200.0;
                    for (int i = 0; i < n; i++)
                    {
                        var b = bubbles[i];
                        if (b.BirthTimeSec < tEnd && (b.BirthTimeSec + b.LifetimeSec) > tStart)
                        {
                            activeIdx[mCount++] = i;
                            double r = rArr[i];
                            double tRel = Math.Max(0.0, Math.Min(b.LifetimeSec, tMid - b.BirthTimeSec));
                            double uLife = tRel / Math.Max(0.008, b.LifetimeSec);
                            double dNow = Math.Max(r * 1.12, b.Depth0M - b.RiseSpeedMs * tRel);
                            depthArr[i] = dNow;

                            // Strasberg 上昇＋ピンチ初期ディップを仮想質量因子 α(t) として統合
                            double dipCenter = 0.008;
                            double dipWidth = 0.0085;
                            double dip = b.DipFrac * Math.Exp(-Math.Pow((tRel - dipCenter) / dipWidth, 2.0));
                            double rise = b.RiseMult * Math.Pow(uLife, b.RisePower);
                            double strasImg = 1.0 / Math.Sqrt(Math.Max(0.55, 1.0 - r / (2.0 * dNow)));
                            double alpha = Math.Max(0.85, Math.Min(2.85, (1.0 - dip) * (1.0 + rise) * strasImg));
                            alphaArr[i] = alpha;
                            invAlphaPow72[i] = 1.0 / Math.Pow(alpha, 0.72);

                            double pEq = P0Atm + RhoWater * Gravity * dNow + (2.0 * SigmaSurface) / r;
                            double kVal = (3.0 * GammaGas * pEq) / (4.0 * Math.PI * r * r * r);
                            double mInf = RhoWater / (4.0 * Math.PI * r);
                            double mSelf = mInf / (alpha * alpha);
                            kDiag[i] = kVal;
                            mDiag[i] = mSelf;

                            double fInst = Math.Sqrt(kVal / mSelf) / (2.0 * Math.PI);
                            if (fInst > maxFreqInBlock) maxFreqInBlock = fInst;

                            // 熱・粘性・放射減衰は平衡 Minnaert 周波数 fInf で評価（自由表面接近による見かけ周波数上昇で beta∝f^2 過減衰になるのを防ぐ）
                            double fInf = Math.Sqrt(kVal / mInf) / (2.0 * Math.PI);
                            double deltaRad = (2.0 * Math.PI * fInf * r) / SpeedSoundWater;
                            double surfRadFactor = Math.Min(1.0, (dNow / (dNow + r * 2.0)) * 1.35);
                            double deltaVis = (4.0 * MuWater) / (RhoWater * 2.0 * Math.PI * fInf * r * r);
                            double deltaTh = 4.41e-4 * Math.Sqrt(Math.Max(50.0, fInf));
                            double betaPhys = Math.PI * fInf * (deltaRad * surfRadFactor + deltaVis + deltaTh);
                            double beta = Math.Max(26.0, Math.Min(480.0, betaPhys * b.TurbulenceDamp * bubbleDampMult));
                            if (uLife > 0.90) beta += 110.0 * ((uLife - 0.90) / 0.10);
                            betaArr[i] = beta;
                            twoMBetaArr[i] = 2.0 * mSelf * beta;
                        }
                    }

                    if (mCount == 0) continue;

                    // 対称結合仮想質量行列 M を構築（Xue et al. 2023: 1/d - 1/d' 双極子鏡像正則化）
                    for (int a = 0; a < mCount; a++)
                    {
                        int ia = activeIdx[a];
                        M[a * mCount + a] = mDiag[ia];

                        for (int c = a + 1; c < mCount; c++)
                        {
                            int ic = activeIdx[c];
                            double ddx = pxArr[ia] - pxArr[ic];
                            double ddz = pzArr[ia] - pzArr[ic];
                            double ddy = (-depthArr[ia]) - (-depthArr[ic]);
                            double ddyImg = (-depthArr[ia]) - (depthArr[ic]);
                            double reg = (rArr[ia] + rArr[ic]) * 1.05;
                            double dReal = Math.Sqrt(ddx * ddx + ddy * ddy + ddz * ddz + reg * reg);
                            double dImg = Math.Sqrt(ddx * ddx + ddyImg * ddyImg + ddz * ddz + reg * reg);
                            double mPair = (RhoWater / (4.0 * Math.PI)) * Math.Max(0.0, (1.0 / dReal) - (1.0 / dImg));

                            // 正定値保証のための対角優勢上限制御
                            double pairCap = 0.42 * Math.Sqrt(mDiag[ia] * mDiag[ic]);
                            if (mPair > pairCap) mPair = pairCap;
                            M[a * mCount + c] = mPair;
                            M[c * mCount + a] = mPair;
                        }

                        // 過密時に下三角側も含め対角優位性を確保
                        double totalRowOff = 0.0;
                        for (int c = 0; c < mCount; c++)
                            if (c != a) totalRowOff += M[a * mCount + c];
                        if (totalRowOff > 0.82 * mDiag[ia])
                        {
                            double scale = (0.82 * mDiag[ia]) / totalRowOff;
                            for (int c = 0; c < mCount; c++)
                            {
                                if (c != a)
                                {
                                    M[a * mCount + c] *= scale;
                                    M[c * mCount + a] *= scale;
                                }
                            }
                        }
                    }

                    // M の Cholesky 分解・逆行列計算（mCount <= 36）
                    if (!InvertSymmetricPositiveDefinite(M, L, MInv, mCount))
                    {
                        // フォールバック：対角近似
                        for (int a = 0; a < mCount; a++)
                        {
                            for (int c = 0; c < mCount; c++)
                                MInv[a * mCount + c] = (a == c) ? 1.0 / Math.Max(1.0, M[a * mCount + a]) : 0.0;
                        }
                    }

                    // 仮想質量結合による実効固有振動数上昇（対角優位下限 0.18*mDiag => <= 1/sqrt(0.18) ≒ 2.357x）を踏まえ
                    // シンプレクティック・オイラー法が常に安全側安定領域 (ω_max_coupled * dtSub <= 0.70 << 2.0) に収まるよう適応分割
                    double couplingScale = mCount > 1 ? 2.40 : 1.0;
                    double maxOmegaCoupled = 2.0 * Math.PI * maxFreqInBlock * couplingScale;
                    int neededSubsteps = (int)Math.Ceiling((maxOmegaCoupled * dtSample) / 0.70);
                    int substeps = Math.Max(1, Math.Min(16, neededSubsteps));
                    double dtSub = dtSample / substeps;

                    for (int s = blkStart; s < blkEnd; s++)
                    {
                        double sampleOut = 0.0;
                        for (int sub = 0; sub < substeps; sub++)
                        {
                            double tNow = s * dtSample + (sub + 0.5) * dtSub;

                            for (int a = 0; a < mCount; a++)
                            {
                                int ia = activeIdx[a];
                                var b = bubbles[ia];
                                double tRel = tNow - b.BirthTimeSec;
                                double fExc = 0.0;
                                if (tRel >= 0.0 && tRel < excDur[ia])
                                {
                                    fExc = b.ExcitationPa * bubbleExcScale * Math.Sin(Math.PI * (tRel / excDur[ia]));
                                }
                                rhs[a] = fExc - twoMBetaArr[ia] * vDot[ia] - kDiag[ia] * v[ia];
                            }

                            for (int a = 0; a < mCount; a++)
                            {
                                double acc = 0.0;
                                int rowOffset = a * mCount;
                                for (int c = 0; c < mCount; c++)
                                    acc += MInv[rowOffset + c] * rhs[c];
                                vDDot[a] = MathEx.IsFinite(acc) ? acc : 0.0;
                            }

                            for (int a = 0; a < mCount; a++)
                            {
                                int ia = activeIdx[a];
                                double nextVDot = vDot[ia] + vDDot[a] * dtSub;
                                double nextV = v[ia] + nextVDot * dtSub;
                                if (!MathEx.IsFinite(nextVDot) || !MathEx.IsFinite(nextV) || Math.Abs(nextV) > 0.05 || Math.Abs(nextVDot) > 1000.0)
                                {
                                    vDot[ia] = 0.0;
                                    v[ia] = 0.0;
                                    vDDot[a] = 0.0;
                                }
                                else
                                {
                                    vDot[ia] = nextVDot;
                                    v[ia] = nextV;
                                }
                            }
                        }

                        // 最後のサブステップの加速度 vDDot を自由表面双極子重み付きで音圧へ加算
                        double tSample = s * dtSample;
                        for (int a = 0; a < mCount; a++)
                        {
                            int ia = activeIdx[a];
                            var b = bubbles[ia];
                            double tRel = tSample - b.BirthTimeSec;
                            if (tRel < 0.0 || tRel > b.LifetimeSec) continue;

                            double uLife = tRel / Math.Max(0.008, b.LifetimeSec);
                            double endFade = uLife > 0.88 ? 0.5 * (1.0 + Math.Cos(Math.PI * (uLife - 0.88) / 0.12)) : 1.0;
                            double swell = b.SurfaceSwell > 1e-4
                                ? 1.0 + (b.SurfaceSwell * swellScale) * 5.2 * Math.Exp(-Math.Pow((uLife - 0.82) / 0.11, 2.0))
                                : 1.0;
                            // 表面接近時の双極子キャンセルを織り込みつつ、単一水滴の上昇スウェル特性を保持
                            double radWeight = endFade * swell * invAlphaPow72[ia];
                            sampleOut += vDDot[a] * radWeight * farFieldScale;
                        }

                        float outVal = (float)sampleOut;
                        if (!float.IsNaN(outVal) && !float.IsInfinity(outVal))
                            buffer[impactSample + s] += MathEx.Clamp(outVal, -2.5f, 2.5f);
                    }
                }
            }
            finally
            {
                pool.Return(M);
                pool.Return(MInv);
                pool.Return(L);
            }
        }

        private static bool InvertSymmetricPositiveDefinite(double[] A, double[] L, double[] AInv, int n)
        {
            if (n == 1)
            {
                if (A[0] <= 1e-12) return false;
                AInv[0] = 1.0 / A[0];
                return true;
            }

            Array.Clear(L, 0, n * n);
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    double sum = A[i * n + j];
                    for (int k = 0; k < j; k++)
                        sum -= L[i * n + k] * L[j * n + k];

                    if (i == j)
                    {
                        if (sum <= 1e-12) return false;
                        L[i * n + j] = Math.Sqrt(sum);
                    }
                    else
                    {
                        L[i * n + j] = sum / L[j * n + j];
                    }
                }
            }

            // L^{-1} を前進代入で求め、A^{-1} = L^{-T} L^{-1} を計算
            for (int col = 0; col < n; col++)
            {
                for (int i = 0; i < n; i++)
                {
                    double sum = (i == col) ? 1.0 : 0.0;
                    for (int k = col; k < i; k++)
                        sum -= L[i * n + k] * AInv[k * n + col];
                    AInv[i * n + col] = sum / L[i * n + i];
                }
            }

            for (int i = 0; i < n; i++)
            {
                for (int j = i; j < n; j++)
                {
                    double sum = 0.0;
                    for (int k = j; k < n; k++)
                        sum += AInv[k * n + i] * AInv[k * n + j];
                    L[i * n + j] = sum;
                    L[j * n + i] = sum;
                }
            }
            Array.Copy(L, AInv, n * n);
            return true;
        }

        // =========================================================================
        // 3. 付加質量双極子スラップ ＋ 時間可変開放キャビティ Helmholtz 共鳴
        // =========================================================================
        private static void AddEntryDipoleAndCavity(
            float[] buffer,
            int sampleRate,
            int impactSample,
            in HydrodynamicEntryState hydro,
            float splashAmount,
            DeterministicRng rng)
        {
            float D = hydro.ImpactorDiameterM;
            float breakup = hydro.BreakupFactor;
            float speed = hydro.EntrySpeedMs;
            float depthBlend = MathEx.Clamp01((hydro.WaterDepthM - 0.12f) / 1.35f);

            float speedFactor = speed <= 18f
                ? (float)Math.Pow(speed / 3.2f, 0.90)
                : 4.4f + 2.0f * (float)Math.Log10(1.0 + (speed - 18.0) / 15.0);
            float sizeFactor = D < 0.01f
                ? (float)Math.Pow(0.01f / 0.06f, 0.42) * MathEx.Clamp((float)Math.Pow(D / 0.01f, 0.52), 0.25f, 1.0f)
                : MathEx.Clamp((float)Math.Pow(D / 0.06f, 0.42), 0.35f, 2.25f);
            float densityWeight = hydro.IsLiquidImpactor
                ? 0.85f
                : MathEx.Clamp((float)Math.Pow(hydro.ImpactorDensityKgM3 / 2200.0, 0.25), 0.72f, 1.28f);
            float intensity = MathEx.Clamp(speedFactor * sizeFactor * densityWeight, 0.02f, 5.5f);

            // A) 運動量変化に基づく非純音・過減衰流体衝撃双極子パルス（旧サイン波サッドとLFOチャーンを撤廃）
            float[] series = hydro.MomentumForceSeries;
            int seriesLen = series.Length;
            float maxF = 1e-6f;
            for (int k = 0; k < seriesLen; k++)
                if (series[k] > maxF) maxF = series[k];

            // 小水滴でも薄い水膜や高速衝突では湿潤なシート接触圧が立ち、大水塊・固体ではしっかりした低中域押しのけ圧
            float dropletGate = 1.0f - MathEx.Clamp01((D - 0.015f) / 0.030f);
            float shallowRain = hydro.ShallowFilmStrength * dropletGate;
            float slapWeight = hydro.IsLiquidImpactor
                ? MathEx.Clamp01(MathEx.Lerp(0.08f, 0.88f, breakup) + 0.42f * hydro.SheetSplashDrive * (1.0f - breakup) + 0.16f * shallowRain)
                : MathEx.Clamp01(MathEx.Lerp(0.42f, 0.94f, breakup) + 0.18f * hydro.ShallowFilmStrength);

            float slapDur = MathEx.Lerp(0.014f, 0.075f, Math.Max(breakup, hydro.SheetSplashDrive * 0.45f))
                          * MathEx.Lerp(0.92f, 1.18f, depthBlend)
                          * MathEx.Lerp(1.0f, 1.14f, shallowRain);
            int slapSamples = Math.Min(buffer.Length - impactSample, Math.Max(16, (int)(slapDur * sampleRate)));
            if (slapSamples > 12 && slapWeight > 0.01f)
            {
                double dt = 1.0 / sampleRate;
                float subCmDipoleLift = D < 0.01f ? MathEx.Lerp(1.0f, 2.25f, MathEx.Clamp01((0.01f - D) / 0.009f)) : 1.0f;
                float shallowFreqMult = D < 0.01f
                    ? MathEx.Lerp(1.0f, 0.84f, hydro.ShallowFilmStrength)
                    : MathEx.Lerp(1.0f, 1.18f, hydro.ShallowFilmStrength);
                double fLow = MathEx.Lerp(210f, 86f, MathEx.Clamp01((float)(Math.Log(Math.Max(0.01, D) / 0.01) / Math.Log(25.0))))
                            * MathEx.Lerp(1.05f, 0.82f, depthBlend)
                            * subCmDipoleLift
                            * shallowFreqMult;
                double wLow = 2.0 * Math.PI * fLow;
                double dampLow = wLow / (2.0 * 0.82); // 過減衰に近い Q=0.82 でサイン波余韻を一切残さない

                float subCmMidBoost = MathEx.Clamp01((0.01f - D) / 0.009f);
                double fMid = MathEx.Lerp(1150f, 440f, breakup) * MathEx.Lerp(1.04f, 0.85f, depthBlend) * MathEx.Lerp(1.0f, 1.25f, subCmMidBoost * 0.5f * hydro.SheetSplashDrive);
                double wMid = 2.0 * Math.PI * fMid;
                double dampMid = wMid / (2.0 * 1.15);

                // 浅水膜時は底面との結合による過減衰ウェットボディ (285〜430Hz, Q=0.80) で薄いアルミホイル感を防ぐ
                double fSub = MathEx.Clamp((float)(fLow * 0.90), 285f, 430f);
                double wSub = 2.0 * Math.PI * fSub;
                double dampSub = wSub / (2.0 * 0.80);
                float wetSubWeight = 0.25f * shallowRain;
                float lowGainMix = MathEx.Lerp(0.62f, 0.74f, shallowRain);
                float midGainMix = MathEx.Lerp(0.30f, 0.24f, shallowRain);

                double qL = 0.0, vL = 0.0;
                double qM = 0.0, vM = 0.0;
                double qS = 0.0, vS = 0.0;
                double lpTurb = 0.0;
                double alphaLp = 1.0 - Math.Exp(-2.0 * Math.PI * 620.0 / sampleRate);

                for (int i = 0; i < slapSamples; i++)
                {
                    float t = (float)(i * dt);
                    float idxFloat = t / hydro.SeriesDtSec;
                    int k0 = Math.Min(seriesLen - 1, (int)idxFloat);
                    int k1 = Math.Min(seriesLen - 1, k0 + 1);
                    float force = (series[k0] + (series[k1] - series[k0]) * (idxFloat - k0)) / maxF;

                    double n = rng.NextGaussian();
                    lpTurb += alphaLp * (n - lpTurb);
                    double env = Math.Exp(-t / Math.Max(0.004, slapDur * 0.36));
                    double excLow = (force * 1.25 + lpTurb * 0.95) * env;
                    double excMid = (force * 0.65 + n * 0.70) * Math.Exp(-t / Math.Max(0.0025, slapDur * 0.20));

                    double aL = (excLow * wLow * wLow) - 2.0 * dampLow * vL - (wLow * wLow) * qL;
                    vL += aL * dt;
                    qL += vL * dt;

                    double aM = (excMid * wMid * wMid) - 2.0 * dampMid * vM - (wMid * wMid) * qM;
                    vM += aM * dt;
                    qM += vM * dt;

                    double subTerm = 0.0;
                    if (wetSubWeight > 0.005f)
                    {
                        double excSub = (force * 1.15 + lpTurb * 1.05) * Math.Exp(-t / Math.Max(0.005, slapDur * 0.42));
                        double aS = (excSub * wSub * wSub) - 2.0 * dampSub * vS - (wSub * wSub) * qS;
                        vS += aS * dt;
                        qS += vS * dt;
                        subTerm = (vS / wSub) * wetSubWeight;
                    }

                    double outSample = ((vL / wLow) * lowGainMix + (vM / wMid) * midGainMix + subTerm) * slapWeight * intensity;
                    if (!double.IsNaN(outSample) && !double.IsInfinity(outSample))
                        buffer[impactSample + i] += MathEx.Clamp((float)outSample, -2.5f, 2.5f);
                }
            }

            // B) 開放キャビティ Helmholtz 共鳴 (t=2ms .. tPinch)：大水塊や落水石の膨張空洞音（小水滴・極浅水膜では自然に減衰）
            float resSup = hydro.ResonanceSuppression;
            float cavWeight = (hydro.IsLiquidImpactor
                ? MathEx.Clamp01((breakup - 0.18f) / 0.65f)
                : MathEx.Clamp01(0.45f + 0.55f * breakup))
                * MathEx.Lerp(1.0f, 0.35f, resSup)
                * (1.0f - 0.85f * hydro.ShallowFilmStrength);
            int cavStart = impactSample + (int)(0.002f * sampleRate);
            float cavDur = MathEx.Clamp(hydro.PinchTimeSec * 1.30f, 0.020f, 0.125f);
            int cavLen = Math.Min(buffer.Length - cavStart, (int)(cavDur * sampleRate));
            if (cavLen > 16 && cavWeight > 0.02f)
            {
                double dt = 1.0 / sampleRate;
                double cavRad = Math.Max(0.015, hydro.MaxCavityRadiusM);
                double fStart = MathEx.Clamp((float)(22.0 / Math.Max(0.04, cavRad)), 95f, 340f);
                double qCav = MathEx.Lerp(2.35f, 0.95f, resSup);
                double q = 0.0, v = 0.0;
                double lp1 = 0.0, lp2 = 0.0;
                double aLp = 1.0 - Math.Exp(-2.0 * Math.PI * 440.0 / sampleRate);

                for (int i = 0; i < cavLen; i++)
                {
                    float t = (float)(i * dt);
                    float u = t / cavDur;
                    // キャビティが開くにつれて共鳴がやや低下しピンチ直前に閉塞上昇
                    double fNow = fStart * (1.0 - 0.18 * Math.Sin(Math.PI * Math.Min(0.88, u)));
                    double w = 2.0 * Math.PI * fNow;
                    double damp = w / (2.0 * qCav);

                    lp1 += aLp * (rng.NextGaussian() - lp1);
                    lp2 += aLp * (lp1 - lp2);
                    double turbEnv = Math.Sin(Math.PI * Math.Min(1.0, u * 1.35)) * Math.Exp(-u * 2.5);
                    double exc = (lp2 * 2.4 + Math.Sin(Math.PI * Math.Min(1.0, u * 2.6)) * 0.28) * turbEnv;

                    double acc = (exc * w * w) - 2.0 * damp * v - (w * w) * q;
                    v += acc * dt;
                    q += v * dt;

                    float outVal = (float)((v / w) * 0.22 * cavWeight * intensity);
                    if (!float.IsNaN(outVal) && !float.IsInfinity(outVal))
                        buffer[cavStart + i] += MathEx.Clamp(outVal, -2.5f, 2.5f);
                }
            }
        }

        // =========================================================================
        // 4. Langlois et al. (2016) / Van den Doel (2005) べき乗則マイクロバブル群
        // =========================================================================
        private static void AddPowerLawMicroBubblePlume(
            float[] buffer,
            int sampleRate,
            int impactSample,
            in HydrodynamicEntryState hydro,
            float splashAmount,
            DeterministicRng rng)
        {
            float D = hydro.ImpactorDiameterM;
            float breakup = hydro.BreakupFactor;
            float speed = hydro.EntrySpeedMs;
            float depthBlend = MathEx.Clamp01((hydro.WaterDepthM - 0.12f) / 1.35f);

            float speedFactor = speed <= 18f
                ? (float)Math.Pow(speed / 3.2f, 0.88)
                : 4.3f + 1.9f * (float)Math.Log10(1.0 + (speed - 18.0) / 15.0);
            float sizeFactor = D < 0.01f
                ? (float)Math.Pow(0.01f / 0.055f, 0.36) * MathEx.Clamp((float)Math.Pow(D / 0.01f, 0.52), 0.25f, 1.0f)
                : MathEx.Clamp((float)Math.Pow(D / 0.055f, 0.36), 0.42f, 2.05f);
            float splashFactor = 0.35f + 0.65f * MathEx.Clamp01(splashAmount);
            float masterGain = MathEx.Clamp(speedFactor * sizeFactor * splashFactor, 0.02f, 4.8f);

            // Phase A: 入水接水・薄い飛沫シート・クラウンリム衝突の広帯域マイクロバブル (t = 0 .. entryDur)
            // 浅水膜・高速小水滴では単一純音気泡の代わりに広帯域の薄い飛沫シート＋微細破砕音を主役にする
            // 浅水膜小滴時は高域偏重を抑えて中域〜温かみのある濡れ破砕帯域へ寄せる
            float sheetMix = hydro.SheetSplashDrive * (1.0f - MathEx.Clamp01((D - 0.025f) / 0.045f));
            float dropletGate = 1.0f - MathEx.Clamp01((D - 0.015f) / 0.030f);
            float shallowRain = hydro.ShallowFilmStrength * dropletGate;
            float sizeBoostHigh = MathEx.Clamp((float)Math.Pow(D / 0.10f, 0.20), 0.85f, 1.40f);
            float entryDrive = Math.Max(breakup, sheetMix * 0.82f);
            float entryDur = MathEx.Lerp(0.008f, 0.046f, entryDrive);
            int entryCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(16f, 460f, Math.Max(breakup * splashFactor, sheetMix * 0.52f * splashFactor))), 12, 480);
            float entryGain = MathEx.Lerp(0.18f, 0.44f, breakup) * (1.0f + 0.72f * sheetMix * (1.0f - breakup)) * sizeBoostHigh * masterGain * MathEx.Lerp(1.0f, 0.84f, shallowRain);
            float rMinA = MathEx.Lerp(MathEx.Lerp(0.00038f, 0.00033f, sheetMix), 0.00032f, breakup);
            float rMaxA = MathEx.Lerp(MathEx.Lerp(0.00135f, 0.00205f, sheetMix), 0.00230f, breakup);
            float gammaA = MathEx.Lerp(1.24f, 1.32f, sheetMix);
            float turbA = MathEx.Lerp(MathEx.Lerp(2.15f, 2.75f, sheetMix), 1.75f, breakup);
            // Phase A/B/C を独立サブ RNG に分離し、要素数の丸め変化が後段フェーズの位相・時刻をシャッフルしないようにする
            int plumeSeedA = unchecked((int)(rng.NextUInt64() ^ 0x11A1B2C3UL));
            int plumeSeedB = unchecked((int)(rng.NextUInt64() ^ 0x22B2C3D4UL));
            int plumeSeedC = unchecked((int)(rng.NextUInt64() ^ 0x33C3D4E5UL));
            var rngA = new DeterministicRng(plumeSeedA);
            var rngB = new DeterministicRng(plumeSeedB);
            var rngC = new DeterministicRng(plumeSeedC);

            SynthesizePowerLawMicroBubbleWindow(
                buffer, sampleRate, impactSample,
                durSec: entryDur,
                count: entryCount,
                rMinM: MathEx.Lerp(rMinA, 0.00043f, shallowRain),
                rMaxM: MathEx.Lerp(rMaxA, 0.00240f, shallowRain),
                gammaSkew: MathEx.Lerp(gammaA, 1.06f, shallowRain),
                turbBroaden: MathEx.Lerp(turbA, 2.08f, shallowRain),
                gain: entryGain,
                rngA,
                hydro.EffectiveBubbleSuppression);

            if (breakup < 0.08f && sheetMix < 0.10f && splashAmount < 0.08f) return;

            // Phase B: クレーター崩壊・浅水クラウン液膜砕波マイクロバブル (t = tPinch .. tPinch + collapseDur)
            float collapseGate = MathEx.Clamp01(Math.Max((breakup - 0.06f) / 0.58f, sheetMix * 0.65f));
            if (collapseGate > 0.02f)
            {
                int colStart = impactSample + (int)(Math.Max(0.003f, hydro.PinchTimeSec * 0.72f) * sampleRate);
                float colDur = MathEx.Lerp(0.024f, 0.135f, Math.Max(breakup, sheetMix * 0.45f)) * MathEx.Lerp(0.92f, 1.15f, depthBlend) * MathEx.Lerp(1.0f, 0.64f, shallowRain);
                int colCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(24f, 940f, collapseGate * splashFactor) * MathEx.Lerp(1.0f, 0.62f, shallowRain)), 16, 1000);
                float colGain = MathEx.Lerp(0.08f, 0.50f, collapseGate) * MathEx.Lerp(1.0f, 0.78f, sheetMix * (1.0f - breakup)) * sizeBoostHigh * masterGain * MathEx.Lerp(1.0f, 0.82f, shallowRain);
                float rMinB = MathEx.Lerp(MathEx.Lerp(0.00040f, 0.00034f, sheetMix), 0.00033f, breakup);
                float rMaxB = MathEx.Lerp(MathEx.Lerp(0.00155f, 0.00210f, sheetMix), 0.00235f, breakup);
                float gammaB = MathEx.Lerp(1.22f, 1.32f, sheetMix);
                float turbB = MathEx.Lerp(1.75f, 2.65f, sheetMix * (1.0f - breakup));

                SynthesizePowerLawMicroBubbleWindow(
                    buffer, sampleRate, colStart,
                    durSec: colDur,
                    count: colCount,
                    rMinM: MathEx.Lerp(rMinB, 0.00045f, shallowRain),
                    rMaxM: MathEx.Lerp(rMaxB, 0.00245f, shallowRain),
                    gammaSkew: MathEx.Lerp(gammaB, 1.06f, shallowRain),
                    turbBroaden: MathEx.Lerp(turbB, 2.05f, shallowRain),
                    gain: colGain,
                    rngB,
                    hydro.EffectiveBubbleSuppression);
            }

            // Phase C: 水柱・水しぶき崩落シャワー（中〜大水塊・固体落水・高速衝突時にクラスター分布で自然に長続きする）
            // 浅水膜上の小雨滴では水柱崩壊シャワーが立たないため連続抑制し、高域金属シャワ感を防ぐ
            float speedShowerBoost = speed > 3.5f ? MathEx.Clamp((float)Math.Log10(1.0 + (speed - 3.5f) / 4.0f) * 0.55f, 0f, 0.85f) : 0f;
            float showerGate = MathEx.Clamp01((breakup - 0.30f) / 0.55f + speedShowerBoost * 0.35f)
                             * MathEx.Clamp01(splashAmount * 1.15f)
                             * (1.0f - 0.90f * shallowRain);
            if (showerGate > 0.04f && breakup > 0.16f)
            {
                int shStart = impactSample + (int)((hydro.PinchTimeSec + MathEx.Lerp(0.015f, 0.055f, showerGate)) * sampleRate);
                float shDur = MathEx.Lerp(0.070f, 0.32f, showerGate) * MathEx.Lerp(0.90f, 1.25f, depthBlend) * (1.0f + speedShowerBoost * 1.35f);
                int shCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(40f, 1100f, MathEx.Clamp01(showerGate * splashFactor * (0.85f + 0.5f * speedShowerBoost)))), 30, 1200);
                float shGain = MathEx.Lerp(0.06f, 0.30f, showerGate) * sizeBoostHigh * masterGain;

                SynthesizeClusteredMicroShower(
                    buffer, sampleRate, shStart,
                    durSec: shDur,
                    count: shCount,
                    rMinM: 0.00034f,
                    rMaxM: 0.00225f,
                    gain: shGain,
                    rngC);
            }
        }

        // =========================================================================
        // 5. 2D 浅水波反射スロッシュ連動：水面の波揺れ・チャプつき・ウェイク気泡崩壊テール
        //    ※ 高Q純音を一切使わず、広帯域低Q乱流フィルタと高減衰マイクロ泡ポップで構成
        // =========================================================================
        private static void AddSurfaceWaveAndSloshTail(
            float[] buffer,
            int sampleRate,
            int impactSample,
            in HydrodynamicEntryState hydro,
            float splashAmount,
            float poolResonance,
            DeterministicRng rng,
            bool isSolidSheetRunoff = false)
        {
            float[] swash = hydro.SwashEnergySeries;
            if (swash == null || swash.Length < 4 || hydro.SloshTailEndSec <= 0.16f) return;

            float speed = hydro.EntrySpeedMs;
            float kinE = Math.Max(0.0f, hydro.ImpactKineticEnergyJ);
            // さざ波域の低速落下は極力無音に抑え、高速衝突の反動で上に浮き上がる水のうねり・落水音のみ立ち上げる
            float uLow = MathEx.Clamp01((speed - 1.85f) / 3.25f);
            float uHigh = Math.Max(0f, (speed - 3.1f) / 4.4f);
            float speedDrive = Math.Min(1.75f, 0.13f * (float)Math.Pow(uLow, 2.3) + 0.56f * (float)Math.Pow(uHigh, 0.88));
            float eFactor = MathEx.Clamp((float)Math.Pow(kinE / 2.2f, 0.26), 0.10f, 1.48f);
            float sizeScale = MathEx.Clamp((float)Math.Pow(Math.Max(0.001f, hydro.ImpactorDiameterM) / 0.08f, 0.18), 0.42f, 1.32f);
            float resMult = MathEx.Lerp(0.72f, 1.24f, MathEx.Clamp01(poolResonance)) * MathEx.Lerp(1.0f, 0.55f, hydro.ResonanceSuppression);
            float shallowAtten = isSolidSheetRunoff
                ? MathEx.Lerp(1.0f, 0.72f, hydro.ShallowFilmStrength)
                : MathEx.Lerp(1.0f, 0.25f, hydro.ShallowFilmStrength);
            float runoffBoost = isSolidSheetRunoff ? 1.85f : 1.0f;
            float masterSwash = 0.088f * runoffBoost * speedDrive * eFactor * sizeScale * resMult * MathEx.Clamp(hydro.BreakupFactor * 0.85f + 0.15f, 0.08f, 1.0f) * shallowAtten;
            if (masterSwash < 0.0012f) return;

            int sloshStartOffset = (int)(Math.Max(0.035f, hydro.PinchTimeSec * 1.05f) * sampleRate);
            int writeStart = impactSample + sloshStartOffset;
            if (writeStart >= buffer.Length - 32) return;

            int len = Math.Min(buffer.Length - writeStart, (int)(hydro.SloshTailEndSec * sampleRate));
            if (len <= 32) return;

            double invSr = 1.0 / sampleRate;
            // 超低Q 2重広帯域レゾネータ（自然な水のうねり・波質感のまま後半まで滑らかに減衰）
            double q1 = 0.80, q2 = 0.72;
            double z1a = 0.0, z2a = 0.0, z1b = 0.0, z2b = 0.0;
            double b0a = 0, b2a = 0, a1a = 0, a2a = 0;
            double b0b = 0, b2b = 0, a1b = 0, a2b = 0;
            double lpTurb = 0.0;
            double lpFoam = 0.0;
            double lpAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * 2000.0 * invSr);
            double aFoam = 0.1;

            float churnHz = MathEx.Clamp(hydro.SwashDominantHz * 2.6f, 1.8f, 4.8f);
            float modTau = Math.Max(0.14f, hydro.SloshTailEndSec * 0.34f);
            float phaseA = rng.Range(-0.45f, 0.45f);
            float phaseB = rng.Range(0f, 6.28318f);
            int atk = Math.Min(len / 3, (int)(MathEx.Clamp(0.032f + speed * 0.005f, 0.032f, 0.095f) * sampleRate));
            int rel = Math.Min(len / 4, (int)(Math.Max(0.06f, hydro.SloshTailEndSec * 0.16f) * sampleRate));

            for (int i = 0; i < len; i++)
            {
                float t = (float)(i * invSr);
                float idxF = t / hydro.SwashDtSec;
                int k0 = Math.Min(swash.Length - 1, (int)idxF);
                int k1 = Math.Min(swash.Length - 1, k0 + 1);
                float sweEnv = swash[k0] + (swash[k1] - swash[k0]) * (idxF - k0);

                // 反動上昇直後の有機的な揺らぎを時間とともに速やかに落ち着かせ、後半の再増大を完全に防ぐ
                float modDamp = (float)Math.Exp(-t / modTau);
                float waveCrest = 0.80f + 0.20f * (float)Math.Cos(2.0 * Math.PI * churnHz * t + phaseA) * modDamp;
                float ripCrest = 0.82f + 0.18f * (float)Math.Sin(2.0 * Math.PI * (churnHz * 1.93f) * t + phaseB) * modDamp;

                if ((i & 63) == 0)
                {
                    double fLow = MathEx.Clamp(95f + 105f * sweEnv * waveCrest, 72f, 290f);
                    double wA = 2.0 * Math.PI * fLow * invSr;
                    double alA = Math.Sin(wA) / (2.0 * q1);
                    double normA = 1.0 + alA;
                    b0a = alA / normA; b2a = -alA / normA;
                    a1a = (-2.0 * Math.Cos(wA)) / normA; a2a = (1.0 - alA) / normA;

                    double fMid = MathEx.Clamp(240f + 440f * sweEnv * ripCrest, 175f, 960f);
                    double wB = 2.0 * Math.PI * fMid * invSr;
                    double alB = Math.Sin(wB) / (2.0 * q2);
                    double normB = 1.0 + alB;
                    b0b = alB / normB; b2b = -alB / normB;
                    a1b = (-2.0 * Math.Cos(wB)) / normB; a2b = (1.0 - alB) / normB;

                    double fFoam = MathEx.Clamp(300f + 1650f * sweEnv * MathEx.Clamp(speed / 9.0f, 0.35f, 1.30f), 260f, 2600f);
                    aFoam = 1.0 - Math.Exp(-2.0 * Math.PI * fFoam * invSr);
                }

                double g = rng.NextGaussian();
                lpTurb += lpAlpha * (g - lpTurb);
                lpFoam += aFoam * (g - lpFoam);
                double exc = (lpTurb * 0.62 + g * 0.38) * sweEnv * waveCrest;

                double ya = b0a * exc + z1a;
                z1a = -a1a * ya + z2a;
                z2a = b2a * exc - a2a * ya;

                double yb = b0b * (exc * ripCrest) + z1b;
                z1b = -a1b * yb + z2b;
                z2b = b2b * (exc * ripCrest) - a2b * yb;

                float fade = 1.0f;
                if (i < atk)
                    fade = 0.5f * (1.0f - (float)Math.Cos(Math.PI * ((float)i / Math.Max(1, atk))));
                else if (i > len - rel)
                    fade = 0.5f * (1.0f + (float)Math.Cos(Math.PI * ((float)(i - (len - rel)) / Math.Max(1, rel))));

                float foamTex = (float)(lpFoam * 0.14 * sweEnv * sweEnv * ripCrest);
                float val = (float)((ya * 1.40 + yb * 0.65 + foamTex) * masterSwash * fade);
                if (!float.IsNaN(val) && !float.IsInfinity(val))
                    buffer[writeStart + i] += MathEx.Clamp(val, -0.85f, 0.85f);
            }

            // 反動水柱の崩壊期（前半〜中盤）に浮かび上がる濡れ気泡の散逸ポップ
            float fizzGate = MathEx.Clamp01((speedDrive * eFactor - 0.18f) / 1.1f) * (0.4f + 0.6f * MathEx.Clamp01(splashAmount));
            if (fizzGate > 0.04f)
            {
                int popCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(18f, 280f, fizzGate)), 16, 300);
                float popDur = MathEx.Clamp(hydro.SloshTailEndSec * 0.55f, 0.18f, 0.72f);
                SynthesizePowerLawMicroBubbleWindow(
                    buffer, sampleRate, writeStart + (int)(0.03f * sampleRate),
                    durSec: popDur,
                    count: popCount,
                    rMinM: 0.00058f,
                    rMaxM: 0.00240f,
                    gammaSkew: 1.42f,
                    turbBroaden: 2.25f,
                    gain: Math.Min(0.16f, masterSwash * 0.68f),
                    rng,
                    hydro.EffectiveBubbleSuppression);
            }
        }

        private static void SynthesizePowerLawMicroBubbleWindow(
            float[] buffer,
            int sampleRate,
            int startSample,
            float durSec,
            int count,
            float rMinM,
            float rMaxM,
            float gammaSkew,
            float turbBroaden,
            float gain,
            DeterministicRng rng,
            float bubbleToneSuppression = 0f)
        {
            if (startSample < 0 || startSample >= buffer.Length - 8 || count <= 0 || gain < 1e-4f || durSec <= 0.0005f) return;

            double invSr = 1.0 / sampleRate;
            double maxFreq = sampleRate * 0.42;
            float bSup = MathEx.Clamp01(bubbleToneSuppression);
            float toneGainMult = MathEx.Lerp(1.0f, 0.14f, bSup);
            float dampSupMult = MathEx.Lerp(1.0f, 3.2f, bSup);
            float popSupBoost = MathEx.Lerp(0.052f, 0.18f, bSup);
            float densityPerMs = count / Math.Max(1.0f, durSec * 1000.0f);
            float norm = 1.0f / (float)Math.Sqrt(Math.Max(1.8f, densityPerMs * 0.72f));
            float ampScale = gain * norm;

            // 各バブル i ごとに独立シード RNG を導出し、count 変化やスキップで既存バブルの位相・時刻が再抽選されるのを防ぐ
            int winSeed = unchecked((int)(rng.NextUInt64() ^ 0x9E3779B97F4A7C15UL));
            for (int i = 0; i < count; i++)
            {
                var bRng = new FastDeterministicRng(winSeed ^ unchecked((int)((uint)i * 2654435761u)));
                float tNorm = (float)Math.Pow(bRng.NextFloat(), 1.25f);
                float tOff = durSec * tNorm;
                int gStart = startSample + (int)(tOff * sampleRate);
                if (gStart < 0 || gStart >= buffer.Length - 6) continue;

                // べき乗則 N(r) ∝ r^{-gamma}: 小径ほど確率密度が高く、高域の濡れた泡感を作る
                float uR = bRng.NextFloat();
                double r = rMinM * Math.Pow(rMaxM / rMinM, Math.Pow(uR, gammaSkew));
                double pEq = P0Atm + (2.0 * SigmaSurface) / r;
                double f0 = (1.0 / (2.0 * Math.PI * r)) * Math.Sqrt((3.0 * GammaGas * pEq) / RhoWater);
                if (f0 > maxFreq) f0 = maxFreq * bRng.Range(0.72f, 0.98f);

                // 物理減衰 (放射＋粘性＋熱) ＋ 自由表面乱流による寿命短縮（鈴音化防止＆BubbleToneSuppression 連動）
                double deltaRad = (2.0 * Math.PI * f0 * r) / SpeedSoundWater;
                double deltaVis = (4.0 * MuWater) / (RhoWater * 2.0 * Math.PI * f0 * r * r);
                double deltaTh = 4.41e-4 * Math.Sqrt(Math.Max(50.0, f0));
                double beta = Math.PI * f0 * (deltaRad + deltaVis + deltaTh) * turbBroaden * dampSupMult;
                beta = Math.Max(850.0, Math.Min(9200.0, beta));

                int len = Math.Min(buffer.Length - gStart, Math.Max(6, (int)((4.8 / beta) * sampleRate)));
                float envTime = MathEx.Clamp01(tOff / Math.Max(0.0012f, durSec * 0.14f)) * (float)Math.Exp(-3.0 * tNorm);
                float amp = ampScale * envTime * bRng.Range(0.45f, 1.35f) * (float)Math.Pow(r / 0.00085, 0.65);
                if (amp < 1e-4f) continue;

                // 複素回転漸化式 (Math.Sin をサンプルループ内で呼ばない高速生成)
                double omega = 2.0 * Math.PI * f0 * invSr;
                double decPerSample = Math.Exp(-beta * invSr);
                double cosW = Math.Cos(omega) * decPerSample;
                double sinW = Math.Sin(omega) * decPerSample;
                double ph = bRng.Range(0f, 6.28318f);
                double toneAmp = amp * toneGainMult;
                double c = Math.Cos(ph) * toneAmp;
                double s = Math.Sin(ph) * toneAmp;
                int atk = Math.Min(len / 3, 4);
                // 表面破裂時の過渡成分は帯域制限ローパス＋滑らかな半正弦窓を通し、無フィルタ3サンプル白ノイズによるアルミホイル様高域クリックを防止
                int popLen = Math.Min(len, Math.Max(4, (int)(MathEx.Lerp(0.00032f, 0.00075f, bSup) * sampleRate)));
                double popAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * 2500.0 * invSr);
                double popLp = 0.0;
                double popAmp = popSupBoost * amp * MathEx.Clamp((float)(4200.0 / Math.Max(2000.0, f0)), 0.35f, 1.0f);

                for (int k = 0; k < len; k++)
                {
                    double wAtk = k < atk ? (double)(k + 1) / atk : 1.0;
                    double pop = 0.0;
                    if (k < popLen)
                    {
                        popLp += popAlpha * (bRng.NextGaussian() - popLp);
                        double popEnv = Math.Sin(Math.PI * (k + 1) / (popLen + 1));
                        pop = popLp * popEnv * popAmp;
                    }
                    float sample = (float)(s * wAtk + pop);
                    if (!float.IsNaN(sample) && !float.IsInfinity(sample))
                        buffer[gStart + k] += MathEx.Clamp(sample, -2.5f, 2.5f);

                    double cNext = c * cosW - s * sinW;
                    double sNext = s * cosW + c * sinW;
                    c = cNext;
                    s = sNext;
                }
            }
        }

        private static void SynthesizeClusteredMicroShower(
            float[] buffer,
            int sampleRate,
            int startSample,
            float durSec,
            int count,
            float rMinM,
            float rMaxM,
            float gain,
            DeterministicRng rng)
        {
            if (startSample < 0 || startSample >= buffer.Length - 8 || count <= 0 || gain < 1e-4f) return;

            // 水柱崩落時の非周期クラスター（6〜10 個のランダムな水塊落下群）
            const int clusterCount = 7;
            Span<float> cCenters = stackalloc float[clusterCount];
            Span<float> cWidths = stackalloc float[clusterCount];
            for (int c = 0; c < clusterCount; c++)
            {
                cCenters[c] = durSec * rng.Range(0.05f, 0.90f);
                cWidths[c] = durSec * rng.Range(0.04f, 0.14f);
            }

            double invSr = 1.0 / sampleRate;
            double maxFreq = sampleRate * 0.42;
            float densityPerMs = count / Math.Max(1.0f, durSec * 1000.0f);
            float ampScale = gain / (float)Math.Sqrt(Math.Max(1.8f, densityPerMs * 0.75f));

            for (int i = 0; i < count; i++)
            {
                int cl = rng.RangeInt(0, clusterCount);
                float tOff = MathEx.Clamp(cCenters[cl] + rng.NextGaussian() * cWidths[cl], 0f, durSec);
                int gStart = startSample + (int)(tOff * sampleRate);
                if (gStart < 0 || gStart >= buffer.Length - 6) continue;

                float uR = rng.NextFloat();
                double r = rMinM * Math.Pow(rMaxM / rMinM, Math.Pow(uR, 1.55));
                double pEq = P0Atm + (2.0 * SigmaSurface) / r;
                double f0 = (1.0 / (2.0 * Math.PI * r)) * Math.Sqrt((3.0 * GammaGas * pEq) / RhoWater);
                if (f0 > maxFreq) f0 = maxFreq * rng.Range(0.70f, 0.96f);

                double beta = Math.Max(950.0, Math.Min(5800.0, Math.PI * f0 * 0.42));
                int len = Math.Min(buffer.Length - gStart, Math.Max(6, (int)((4.5 / beta) * sampleRate)));
                float uDur = tOff / Math.Max(0.01f, durSec);
                float env = MathEx.Clamp01(uDur / 0.12f) * (float)Math.Exp(-2.8 * uDur);
                float amp = ampScale * env * rng.Range(0.42f, 1.28f) * (float)Math.Pow(r / 0.00085, 0.65);
                if (amp < 1e-4f) continue;

                double omega = 2.0 * Math.PI * f0 * invSr;
                double dec = Math.Exp(-beta * invSr);
                double cosW = Math.Cos(omega) * dec;
                double sinW = Math.Sin(omega) * dec;
                double ph = rng.Range(0f, 6.28318f);
                double c = Math.Cos(ph) * amp;
                double s = Math.Sin(ph) * amp;
                int atk = Math.Min(len / 3, 4);

                for (int k = 0; k < len; k++)
                {
                    double wAtk = k < atk ? (double)(k + 1) / atk : 1.0;
                    float sample = (float)(s * wAtk);
                    if (!float.IsNaN(sample) && !float.IsInfinity(sample))
                        buffer[gStart + k] += MathEx.Clamp(sample, -2.5f, 2.5f);

                    double cNext = c * cosW - s * sinW;
                    double sNext = s * cosW + c * sinW;
                    c = cNext;
                    s = sNext;
                }
            }
        }

        private static void AddWaterHammerImpulse(
            float[] buffer, int sampleRate, int startSample, float dropRadiusM, float gain, DeterministicRng rng)
        {
            float durSec = MathEx.Clamp(0.00075f + dropRadiusM * 0.45f, 0.00065f, 0.0032f) * rng.Range(0.78f, 1.32f);
            int len = Math.Min(buffer.Length - startSample, Math.Max(6, (int)(durSec * sampleRate)));
            if (len <= 3) return;

            float invSr = 1.0f / sampleRate;
            float decayRate = rng.Range(750f, 1650f);
            float lpCoeff = rng.Range(0.18f, 0.42f);
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float u = t / durSec;
                float pulse = (float)Math.Sin(Math.PI * u) * (float)Math.Exp(-t * decayRate);
                lp += lpCoeff * (rng.NextGaussian() * 0.55f - lp);
                buffer[startSample + i] += (pulse * 0.72f + lp * 0.65f) * gain;
            }
        }

        private static double MinnaertRadiusFromFreq(double freqHz, double depthM)
        {
            double pEq = P0Atm + RhoWater * Gravity * Math.Max(0.0, depthM);
            return Math.Max(0.00035, (1.0 / (2.0 * Math.PI * Math.Max(40.0, freqHz))) * Math.Sqrt((3.0 * GammaGas * pEq) / RhoWater));
        }

        private static float ComputeMendelsonRiseSpeed(float radiusM)
        {
            return (float)Math.Sqrt(SigmaSurface / (RhoWater * Math.Max(0.00025f, radiusM)) + Gravity * radiusM);
        }
    }
}
