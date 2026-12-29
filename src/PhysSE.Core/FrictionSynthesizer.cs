using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// Avanzini-Serafin-Rocchesso (2005) の Elasto-Plastic (弾塑性) 摩擦モデルと
    /// 空間表面粗さ地形 h(x) ・ 物体A/B モーダル共振器バンクの単一閉ループ結合 ODE 摩擦シンセサイザ。
    /// 疑似サイン波レイヤー重ねを廃止し、Stribeck負性減衰による自励スティックスリップを物理計算のみで再現する。
    /// </summary>
    public static class FrictionSynthesizer
    {
        private struct CoupledMode
        {
            public double Q;        // モーダル変位 q_k [m]
            public double U;        // モーダル速度 dq_k/dt [m/s]
            public double Phi;      // 接触点モード形状重み
            public double RadWeight;// 音響放射重み

            // ZOH 状態遷移行列の事前計算係数（StepZoh 内は除算ゼロ）
            private double _invK;   // (Phi * InvMass) / Omega2
            private double _a11;    // ExpG * (CosD + (Gamma / OmegaD) * SinD)
            private double _a12;    // ExpG * (SinD / OmegaD)
            private double _a21;    // -ExpG * (Omega2 / OmegaD) * SinD
            private double _a22;    // ExpG * (CosD - (Gamma / OmegaD) * SinD)

            public void Init(float freqHz, float gamma, float modalMass, float phi, float radWeight, double dt)
            {
                double w = 2.0 * Math.PI * freqHz;
                double g = Math.Min(gamma, w * 0.45);
                double w2 = w * w;
                double wd = Math.Sqrt(Math.Max(1.0, w2 - g * g));
                double invWd = 1.0 / wd;
                double expG = Math.Exp(-g * dt);
                double cosD = Math.Cos(wd * dt);
                double sinD = Math.Sin(wd * dt);
                double gOverWd = g * invWd;
                double invMass = 1.0 / Math.Max(0.005, modalMass);

                Q = 0.0;
                U = 0.0;
                Phi = phi;
                RadWeight = radWeight;
                _invK = (phi * invMass) / w2;
                _a11 = expG * (cosD + gOverWd * sinD);
                _a12 = expG * (sinD * invWd);
                _a21 = -expG * (w2 * invWd) * sinD;
                _a22 = expG * (cosD - gOverWd * sinD);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void StepZoh(double forceN)
            {
                double qEq = forceN * _invK;
                double dq = Q - qEq;

                double qNext = qEq + _a11 * dq + _a12 * U;
                double uNext = _a21 * dq + _a22 * U;

                Q = qNext;
                U = uNext;
            }
        }

        private const int TerrainLen = 4096;
        private const int TerrainMask = TerrainLen - 1;
        private const double TerrainPhysicalLenM = 0.40; // 40cm 周回粗さプロファイル

        public static void SynthesizeFriction(
            float[] buffer,
            int sampleRate,
            FrictionEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            int seed)
        {
            SynthesizeFriction(buffer, sampleRate, ev, bodyA, bodyB, seed, 0.0f);
        }

        public static void SynthesizeFriction(
            float[] buffer,
            int sampleRate,
            FrictionEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            int seed,
            float resonanceSuppression)
        {
            SynthesizeFriction(buffer, sampleRate, ev, bodyA, bodyB, seed, resonanceSuppression, 0.0f);
        }

        public static void SynthesizeFriction(
            float[] buffer,
            int sampleRate,
            FrictionEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            int seed,
            float resonanceSuppression,
            float contactDamping)
        {
            int startSample = MathEx.Clamp((int)(ev.StartTimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));
            int totalSamples = Math.Min(buffer.Length - startSample, Math.Max(64, (int)(ev.DurationSec * sampleRate)));
            if (totalSamples <= 16) return;

            var defA = MaterialLibrary.Get(bodyA.Material);
            var defB = MaterialLibrary.Get(bodyB.Material);
            var rng = new FastDeterministicRng(seed);
            float sup = MathEx.Clamp01(resonanceSuppression);
            float cd = MathEx.Clamp01(contactDamping);

            bool hasLiquid = defA.IsLiquid || defB.IsLiquid;
            float avgRoughness = MathEx.Clamp01((bodyA.Roughness + bodyB.Roughness) * 0.5f);
            float avgHardness = MathEx.Clamp01((bodyA.Hardness + bodyB.Hardness) * 0.5f);
            float avgRes = MathEx.Clamp01((bodyA.Resonance + bodyB.Resonance) * 0.5f);
            float unevenA = hasLiquid ? 0f : MathEx.Clamp01(bodyA.Unevenness);
            float unevenBOnly = hasLiquid ? 0f : MathEx.Clamp01(bodyB.Unevenness);
            // 移動体 A と滑走面 B の巨視的凹凸を結合（BodyA=0 の既存シーンは unevenBOnly と完全一致）
            float unevenB = MathEx.Clamp01(unevenBOnly + unevenA * 0.85f * (1.0f - unevenBOnly * 0.5f));
            float pairVisco = Math.Max(defA.ViscoelasticLoss, defB.ViscoelasticLoss);
            float pairPorosity = Math.Max(defA.Porosity, defB.Porosity);
            float pairGran = Math.Max(defA.Granularity, defB.Granularity);
            float rubberGrip = hasLiquid ? 0f : Math.Max(defA.ElastomerScore, defB.ElastomerScore);
            bool hasSoftPorous = !hasLiquid && (pairVisco > 0.05f || pairPorosity > 0.05f || pairGran > 0.05f);
            bool hasLeaf = defA.Id == MaterialId.FoliageLeaf || defB.Id == MaterialId.FoliageLeaf;
            double granLp1 = 0.0, granLp2 = 0.0, granHp = 0.0;
            float fcGran = hasLeaf ? 2600f : (pairGran > 0.55f ? 1550f : 920f);
            double aGranLp = 1.0 - Math.Exp(-2.0 * Math.PI * fcGran / sampleRate);
            double aGranHp = Math.Exp(-2.0 * Math.PI * (hasLeaf ? 420.0 : 180.0) / sampleRate);
            float softTextureGain = hasSoftPorous
                ? (0.045f + 0.14f * pairGran + 0.085f * pairPorosity + 0.055f * pairVisco * (1.0f - pairPorosity * 0.5f) + 0.11f * rubberGrip)
                : 0f;
            double gripLp1 = 0.0, gripLp2 = 0.0, gripHp = 0.0, gripPulseSmooth = 0.0;
            double aGripLp = 1.0 - Math.Exp(-2.0 * Math.PI * MathEx.Lerp(950f, 620f, avgHardness) / sampleRate);
            double aGripHp = Math.Exp(-2.0 * Math.PI * 240.0 / sampleRate);
            double aGripEnv = 1.0 - Math.Exp(-2.0 * Math.PI * 95.0 / sampleRate);

            // 2倍オーバーサンプリングで高周波モードと弾塑性ブラシODEを精密積分
            const int oversample = 2;
            double dt = 1.0 / (sampleRate * (double)oversample);

            // 1. 空間表面粗さ地形 h(x) と勾配 dh/dx(x) を構築（ArrayPool 貸出で 64KB アロケーション削減）
            var pool = ArrayPool<float>.Shared;
            float[] heightMap = pool.Rent(TerrainLen);
            float[] slopeMap = pool.Rent(TerrainLen);
            float[] macroDepthMap = null;
            float[] macroBumpMap = null;
            try
            {
                BuildRoughnessTerrain(ref rng, avgRoughness, heightMap, slopeMap);
                if (unevenB > 0.01f)
                {
                    macroDepthMap = pool.Rent(TerrainLen);
                    macroBumpMap = pool.Rent(TerrainLen);
                    BuildMacroUnevennessMap(ref rng, unevenB, macroDepthMap, macroBumpMap);
                }
                double invDx = TerrainLen / TerrainPhysicalLenM;

                // 2. 物体A・物体Bの実物理モードから単一モーダル共振器バンクを構築（stackalloc でヒープ確保ゼロ）
                Span<CoupledMode> modes = stackalloc CoupledMode[14];
                int modeCount = 0;
                AppendBodyModes(modes, ref modeCount, defA, bodyA, defB, sampleRate, dt, 7, ref rng, sup, cd);
                AppendBodyModes(modes, ref modeCount, defB, bodyB, defA, sampleRate, dt, 7, ref rng, sup, cd);
                if (modeCount == 0) return;

                // 3. Elasto-Plastic / Stribeck 摩擦パラメータ（材質ペア物理から連続導出：二値ステップ断崖なし）
                float baseSpeed = Math.Max(0.05f, ev.SlideSpeed);
                float endSpeed = MathEx.IsFinite(ev.EndSlideSpeed) && ev.EndSlideSpeed > 0.01f
                    ? Math.Max(0.05f, ev.EndSlideSpeed)
                    : baseSpeed;
                float refSpeed = Math.Max(0.20f, 0.5f * (baseSpeed + endSpeed));
                double nominalFn = MathEx.Clamp(3.5f + 7.5f * ev.NormalForceScale, 2.0f, 22.0f);

                // 滑らかさ・硬さ・高弾性率（ヤング率）の連続シグモイド（roughness=0.30 の二値断崖を解消）
                float smoothW = SmoothStep01((0.40f - avgRoughness) / 0.24f);
                float hardW = SmoothStep01((avgHardness - 0.52f) / 0.24f);
                float stiffA = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05f, defA.YoungsModulusGpa)) - 1.0f) / 1.25f);
                float stiffB = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05f, defB.YoungsModulusGpa)) - 1.0f) / 1.25f);
                float smoothAdhesiveW = hasLiquid ? 0f : (smoothW * hardW);
                float hardSmoothRigidityW = smoothAdhesiveW * Math.Min(stiffA, stiffB);

                double muD = hasLiquid ? 0.03 : MathEx.Lerp(0.18f, 0.42f, avgRoughness * 0.7f + (1f - avgHardness) * 0.3f) + 0.34 * rubberGrip;
                double deltaMuBase = MathEx.Lerp(0.04f, 0.11f, 1f - avgRoughness);
                double deltaMuAdh = MathEx.Lerp((float)deltaMuBase, 0.18f, smoothAdhesiveW);
                double deltaMuHard = MathEx.Lerp(0.24f, 0.44f, (1f - avgRoughness) * avgHardness);
                double deltaMu = hasLiquid
                    ? 0.005
                    : (MathEx.Lerp((float)deltaMuAdh, (float)deltaMuHard, hardSmoothRigidityW) * MathEx.Lerp(1.0f, 0.12f, cd) + 0.26 * rubberGrip);
                double muS = muD + deltaMu;

                // 有理型 Stribeck 遷移速度 vs（滑らか高剛性〜粗面まで連続遷移）
                double vsRough = MathEx.Lerp(0.80f, 1.60f, avgRoughness);
                double vsHard = MathEx.Lerp(0.45f, 0.95f, avgRoughness) * MathEx.Clamp(refSpeed / 1.8f, 0.6f, 2.5f);
                double vs = MathEx.Lerp((float)vsRough, (float)vsHard, hardSmoothRigidityW) * MathEx.Lerp(1.0f, 0.55f, rubberGrip);
                double invVs = 1.0 / Math.Max(0.05, vs);

                double sigma0 = MathEx.Lerp(22000f, 85000f, avgHardness) * MathEx.Lerp(1.0f, 0.62f, rubberGrip); // ブラシ剛性 [N/m]
                double invSigma0 = 1.0 / sigma0;
                double sigma1 = MathEx.Lerp(1.2f, 3.8f, avgHardness) * MathEx.Lerp(1.0f, 2.15f, rubberGrip);      // ブラシ微細粘性
                double sigma2 = hasLiquid ? 0.25 : (0.08 + 0.18 * rubberGrip);                                    // 滑り粘性抵抗
                double zBreakawayRatio = 0.72;
                double invDt = 1.0 / dt;
                double invNominalFn = 1.0 / Math.Max(1.0, nominalFn);

                // 粗さ励振係数（ザラついた素材ほど空間凹凸 h(x) による荷重・法線振動が支配的）
                double asperityHeightGain = hasLiquid ? 0.04 : MathEx.Lerp(0.05f, 0.58f, avgRoughness);
                double asperitySlopeGain = hasLiquid ? 0.015 : MathEx.Lerp(0.012f, 0.14f, avgRoughness);

                // 放射音圧から波形振幅への物理的スケーリング
                float speedEnvGain = MathEx.Clamp((float)Math.Pow(Math.Min(refSpeed, 30f) / 2.6f, 0.78), 0.12f, 2.8f);
                bool hasSpeedRamp = Math.Abs(endSpeed - baseSpeed) > 0.02f;
                double outScale = (hasLiquid ? 12.0 : 28.0) * (0.65 + 0.55 * avgHardness) * (0.75 + 0.45 * avgRes);

                double z = 0.0;
                double slideX = rng.NextFloat() * TerrainPhysicalLenM;
                double dcState = 0.0;
                const double dcAlpha = 0.996;
                int fadeSamples = Math.Min(totalSamples / 4, (int)(0.03f * sampleRate));
                double invOversample = 1.0 / oversample;
                // 巨視的凹凸（unevenB > 0.12）と速度変化に連動する非周期スティック・スリップ引掛かり状態（平滑面は完全不変）
                double stickCatchStrength = SmoothStep01((unevenB - 0.12f) / 0.28f);
                double stickStrain = 0.0;
                double catchEnv = 1.0;
                double slipBurstPulse = 0.0;
                double prevVTarget = baseSpeed;
                double catchLpDecay = Math.Exp(-2.0 * Math.PI * 32.0 * dt);
                double slipPulseDecay = Math.Exp(-2.0 * Math.PI * 190.0 * dt);

                for (int i = 0; i < totalSamples; i++)
                {
                    float progress = (float)i / totalSamples;
                    // 自然な加速・定常滑走・減速停止プロファイル（SpeedEndMs 指定時は連続速度掃引）
                    float vTarget = hasSpeedRamp ? MathEx.Lerp(baseSpeed, endSpeed, progress) : baseSpeed;
                    double velChangeNorm = stickCatchStrength > 0.001
                        ? Math.Min(1.5, Math.Abs(vTarget - prevVTarget) * sampleRate * 0.15)
                        : 0.0;
                    prevVTarget = vTarget;
                    float speedContour = hasSpeedRamp
                        ? (progress < 0.05f ? MathEx.Lerp(0.25f, 1.0f, progress / 0.05f) : (progress > 0.92f ? MathEx.Lerp(1.0f, 0.25f, (progress - 0.92f) / 0.08f) : 1.0f))
                        : (progress < 0.08f
                            ? MathEx.Lerp(0.18f, 1.0f, progress / 0.08f)
                            : (progress > 0.78f ? MathEx.Lerp(1.0f, 0.08f, (progress - 0.78f) / 0.22f) : 1.0f));

                    float fade = 1.0f;
                    if (i < fadeSamples) fade = (float)i / Math.Max(1, fadeSamples);
                    else if (i > totalSamples - fadeSamples) fade = (float)(totalSamples - 1 - i) / Math.Max(1, fadeSamples);

                    double vSlide = Math.Max(0.04, vTarget * speedContour);
                    float instVelScale = hasSpeedRamp ? MathEx.Clamp((float)Math.Pow(vTarget / Math.Max(0.15f, refSpeed), 0.72), 0.30f, 2.20f) : 1.0f;
                    double invVSlideClamped = 1.0 / Math.Max(0.25, vSlide);
                    double sampleSum = 0.0;
                    double slipRateSum = 0.0;

                    for (int sub = 0; sub < oversample; sub++)
                    {
                        slideX += vSlide * dt;
                        double idxExact = slideX * invDx;
                        long baseIdx = (long)Math.Floor(idxExact);
                        int idx0 = (int)(baseIdx & TerrainMask);
                        int idx1 = (int)((baseIdx + 1L) & TerrainMask);
                        float frac = (float)(idxExact - baseIdx);

                        double hVal = heightMap[idx0] + (heightMap[idx1] - heightMap[idx0]) * frac;
                        double slopeVal = slopeMap[idx0] + (slopeMap[idx1] - slopeMap[idx0]) * frac;

                        // 接触点における共振器表面速度の総和
                        double vSurface = 0.0;
                        for (int m = 0; m < modeCount; m++)
                            vSurface += modes[m].Phi * modes[m].U;

                        double vRel = vSlide - vSurface;

                        // 空間凹凸が垂直荷重を変調（瞬間的に噛み合い・浮きを生む）
                        double slopeVel = Math.Max(-3.0, Math.Min(3.0, slopeVal * Math.Min(vSlide, 8.0) * 0.45));
                        double macroLoadFactor = 1.0;
                        double fMacroImpact = 0.0;
                        if (macroBumpMap != null)
                        {
                            double macroDepth = macroDepthMap[idx0] + (macroDepthMap[idx1] - macroDepthMap[idx0]) * frac;
                            double macroBump = macroBumpMap[idx0] + (macroBumpMap[idx1] - macroBumpMap[idx0]) * frac;
                            macroLoadFactor = Math.Max(0.20, 1.0 - unevenB * 0.65 * macroDepth + unevenB * 0.85 * Math.Max(0.0, macroBump));
                            // へこみの縁に乗り上げる瞬間の物理的ゴリゴリ衝撃力（同一共振器へ注入）
                            fMacroImpact = nominalFn * unevenB * 2.8 * macroBump * Math.Min(3.5, 0.5 + 0.65 * vSlide);

                            if (stickCatchStrength > 0.001)
                            {
                                // 非周期引掛かり蓄積→瞬間解放（一定包絡ノイズ帯を防ぎ、凹凸×速度変化に連動した息遣いを作る）
                                double bumpPos = Math.Max(0.0, macroBump);
                                stickStrain += (bumpPos * 2.4 + Math.Max(0.0, slopeVel) * 0.35 + velChangeNorm * 0.45) * vSlide * dt * 18.0;
                                double releaseThresh = 0.55 + 0.45 * Math.Max(0.0, hVal);
                                if (stickStrain >= releaseThresh)
                                {
                                    double releaseEnergy = Math.Min(2.4, stickStrain * (0.85 + 0.55 * stickCatchStrength));
                                    slipBurstPulse += releaseEnergy * stickCatchStrength;
                                    stickStrain *= 0.14;
                                }
                                else
                                {
                                    stickStrain *= catchLpDecay;
                                }
                                slipBurstPulse *= slipPulseDecay;
                                double targetCatch = 1.0 - 0.32 * stickCatchStrength * Math.Min(1.0, stickStrain) + 0.55 * slipBurstPulse;
                                catchEnv = catchEnv * catchLpDecay + targetCatch * (1.0 - catchLpDecay);
                                macroLoadFactor = Math.Max(0.18, macroLoadFactor * Math.Max(0.45, Math.Min(2.1, catchEnv)));
                                fMacroImpact += nominalFn * slipBurstPulse * 1.45 * Math.Min(2.8, 0.6 + 0.55 * vSlide);
                            }
                        }
                        double fnInst = nominalFn * macroLoadFactor * Math.Max(0.12, Math.Min(2.6, 1.0 + asperityHeightGain * hVal + asperitySlopeGain * slopeVel));

                        // 有理型 Stribeck 定常曲線 g(vRel)（FastPow125 で Math.Pow を回避）
                        double vRatioAbs = Math.Abs(vRel * invVs);
                        double stribeckTerm = 1.0 / (1.0 + MathEx.FastPow125(vRatioAbs));
                        double gVal = fnInst * (muD + (muS - muD) * stribeckTerm);
                        double zSs = Math.Max(1e-7, gVal * invSigma0);

                        // Elasto-Plastic 遷移関数 alpha(z, vRel)
                        double alpha = 0.0;
                        if (vRel * z > 0.0)
                        {
                            double zAbs = Math.Abs(z);
                            double zBa = zBreakawayRatio * zSs;
                            if (zAbs >= zSs)
                            {
                                alpha = 1.0;
                            }
                            else if (zAbs > zBa)
                            {
                                double u = (zAbs - zBa) / Math.Max(1e-8, zSs - zBa);
                                alpha = 0.5 * (1.0 - Math.Cos(Math.PI * u));
                            }
                        }

                        // 指数積分によるブラシ変位 z 更新（450m/sでも数値爆発しない）
                        double lambda = (alpha * Math.Abs(vRel)) / zSs;
                        double zDot;
                        if (lambda * dt > 1e-6)
                        {
                            double zInf = vRel / lambda;
                            double eLam = Math.Exp(-lambda * dt);
                            double zNext = zInf + (z - zInf) * eLam;
                            zNext = Math.Max(-zSs, Math.Min(zSs, zNext));
                            zDot = (zNext - z) * invDt;
                            z = zNext;
                        }
                        else
                        {
                            zDot = vRel - lambda * z;
                            z = Math.Max(-zSs, Math.Min(zSs, z + zDot * dt));
                        }

                        double fTangential = sigma0 * z + sigma1 * zDot + sigma2 * vRel;
                        double fAsperityNormal = nominalFn * asperitySlopeGain * slopeVel * 0.65;
                        double fCombined = fTangential + fAsperityNormal + fMacroImpact;
                        slipRateSum += Math.Min(3.0, (alpha * Math.Abs(zDot) + 0.15 * Math.Abs(fTangential * invNominalFn)) * invVSlideClamped);

                        // 共振器バンク更新 ＆ 音響放射総和
                        double radiatedVel = 0.0;
                        for (int m = 0; m < modeCount; m++)
                        {
                            modes[m].StepZoh(fCombined);
                            radiatedVel += modes[m].RadWeight * modes[m].U;
                        }

                        sampleSum += radiatedVel;
                    }

                    double avgRad = (sampleSum * invOversample) * outScale;
                    double highPassed = avgRad - dcState;
                    dcState = dcState * dcAlpha + avgRad * (1.0 - dcAlpha);

                    float outVal = (float)(highPassed * speedEnvGain * instVelScale * fade);
                    if (hasSoftPorous)
                    {
                        // 土砂のザリッ／草葉のサワッ／布のシュッとした多孔質粒擦れテクスチャ（純摩擦のみ・既存15材不変）
                        double rawN = rng.NextGaussian();
                        float crunch = (pairGran > 0.35f && rng.NextFloat() < Math.Min(0.45f, (float)(vSlide * 0.045f * pairGran)))
                            ? rng.Range(1.4f, 3.2f)
                            : 1.0f;
                        double gSample = rawN * crunch;
                        granLp1 += aGranLp * (gSample - granLp1);
                        granLp2 += aGranLp * (granLp1 - granLp2);
                        double gBp = granLp2 - granHp;
                        granHp = aGranHp * granHp + (1.0 - aGranHp) * granLp2;
                        float velMix = MathEx.Clamp((float)Math.Pow(Math.Max(0.15, vSlide) / 1.8, 0.72), 0.12f, 1.9f);
                        float viscoSuppress = Math.Max(pairVisco * (1.0f - 0.45f * rubberGrip), pairPorosity);
                        outVal = outVal * MathEx.Lerp(1.0f, 0.35f, viscoSuppress)
                               + (float)(gBp * softTextureGain * velMix * fade * (0.45f + 0.65f * avgRoughness));

                        if (rubberGrip > 0.05f)
                        {
                            // ゴム粘弾性スティックスリップと連動した低〜中域グリップ擦れ（240〜950Hz）
                            double slipDrive = slipRateSum * invOversample;
                            gripPulseSmooth += aGripEnv * (slipDrive - gripPulseSmooth);
                            double gScrubIn = rawN * (0.55 + 0.75 * Math.Min(1.8, gripPulseSmooth));
                            gripLp1 += aGripLp * (gScrubIn - gripLp1);
                            gripLp2 += aGripLp * (gripLp1 - gripLp2);
                            double gripBp = gripLp2 - gripHp;
                            gripHp = aGripHp * gripHp + (1.0 - aGripHp) * gripLp2;
                            float gripGain = (0.09f + 0.10f * pairVisco) * rubberGrip * velMix * fade * (0.55f + 0.45f * avgRoughness);
                            outVal += (float)(gripBp * gripGain);
                        }
                    }
                    if (float.IsNaN(outVal) || float.IsInfinity(outVal)) outVal = 0f;
                    // 非線形な極端大振幅時のみ滑らかに飽和（ハードクリップを防止）
                    if (Math.Abs(outVal) > 1.2f)
                    {
                        float sign = outVal >= 0f ? 1f : -1f;
                        outVal = sign * (1.2f + 1.0f * (float)Math.Tanh(Math.Abs(outVal) - 1.2f));
                    }
                    buffer[startSample + i] += outVal;
                }
            }
            finally
            {
                pool.Return(heightMap);
                pool.Return(slopeMap);
                if (macroDepthMap != null) pool.Return(macroDepthMap);
                if (macroBumpMap != null) pool.Return(macroBumpMap);
            }
        }

        /// <summary>
        /// 床着地後の連続転がり（コロコロ・ゴロゴロ）・滑走収束音を物体＋床の結合モーダルバンクで物理合成する。
        /// Rath & Rocchesso (2005) に基づき、周長変調・微小粒度衝撃・粗さ地形が速度低下に伴い自然に疎になり停止する。
        /// </summary>
        public static void SynthesizeRolling(
            float[] buffer,
            int sampleRate,
            RollingEvent ev,
            BodyParams rollingBody,
            BodyParams floorBody,
            int seed)
        {
            SynthesizeRolling(buffer, sampleRate, ev, rollingBody, floorBody, seed, 0.0f);
        }

        public static void SynthesizeRolling(
            float[] buffer,
            int sampleRate,
            RollingEvent ev,
            BodyParams rollingBody,
            BodyParams floorBody,
            int seed,
            float resonanceSuppression,
            float endSpeedMs = -1f)
        {
            if (buffer == null || ev.DurationSec <= 0.02f || Math.Max(ev.InitialSpeed, endSpeedMs >= 0f ? endSpeedMs : 0f) <= 0.002f) return;
            var defRoll = MaterialLibrary.Get(rollingBody.Material);
            var defFloor = MaterialLibrary.Get(floorBody.Material);
            if (defRoll.IsLiquid || defFloor.IsLiquid) return;

            int startSample = MathEx.Clamp((int)(ev.StartTimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));
            int totalSamples = Math.Min(buffer.Length - startSample, Math.Max(32, (int)(ev.DurationSec * sampleRate)));
            if (totalSamples <= 16) return;

            var rng = new FastDeterministicRng(seed);
            float sup = MathEx.Clamp01(resonanceSuppression);
            double dtSample = 1.0 / sampleRate;
            float avgRough = MathEx.Clamp01((rollingBody.Roughness + floorBody.Roughness) * 0.5f);
            float avgHard = MathEx.Clamp01((rollingBody.Hardness + floorBody.Hardness) * 0.5f);
            float rollUneven = MathEx.Clamp01(rollingBody.Unevenness);
            float floorUneven = MathEx.Clamp01(floorBody.Unevenness);
            // 転がる物体 A 自身の凹凸・歪みも床 B の凹凸と結合（BodyA=0 の既存シーンは floorUneven と完全一致）
            float uneven = MathEx.Clamp01(floorUneven + rollUneven * 0.90f * (1.0f - floorUneven * 0.45f));

            var pool = ArrayPool<float>.Shared;
            float[] heightMap = pool.Rent(TerrainLen);
            float[] slopeMap = pool.Rent(TerrainLen);
            float[] macroDepthMap = null;
            float[] macroBumpMap = null;
            try
            {
                BuildRoughnessTerrain(ref rng, avgRough, heightMap, slopeMap);
                if (uneven > 0.01f)
                {
                    macroDepthMap = pool.Rent(TerrainLen);
                    macroBumpMap = pool.Rent(TerrainLen);
                    BuildMacroUnevennessMap(ref rng, uneven, macroDepthMap, macroBumpMap);
                }

                Span<CoupledMode> modes = stackalloc CoupledMode[12];
                int modeCount = 0;
                float rollEqSize = rollingBody.GetEquivalentSize();
                AppendBodyModes(modes, ref modeCount, defRoll, rollingBody, defFloor, sampleRate, dtSample, 6, ref rng, sup, contactDamping: 0.24f, denseLowModes: rollEqSize >= 0.05f);
                AppendBodyModes(modes, ref modeCount, defFloor, floorBody, defRoll, sampleRate, dtSample, 6, ref rng, sup, contactDamping: 0.24f, denseLowModes: true);
                if (modeCount == 0) return;

                double invDx = TerrainLen / TerrainPhysicalLenM;
                double rollX = rng.NextFloat() * TerrainPhysicalLenM;
                double radius = ev.BodyRadius > 0.0005f
                ? ev.BodyRadius
                : Math.Max(0.0005f, rollingBody.GetAxisSizeY() * 0.5f);
                double theta = rng.NextFloat() * Math.PI * 2.0;

                float rollShape = ev.IsRollableShape ? 1.0f : 0.38f;
                float sizeWeight = MathEx.Clamp((float)Math.Pow(Math.Max(0.001f, rollEqSize) / 0.22f, 0.35), 0.22f, 1.8f);
                double mass = Math.Max(1e-5, defRoll.DensityKgM3 * Math.Pow(Math.Max(0.001f, rollEqSize), 3) * 0.52);
                double forceScale = MathEx.Clamp((float)Math.Sqrt(mass) * 3.8f, 0.6f, 18.0f) * MathEx.Lerp(0.55f, 1.35f, avgHard);
                // 球・円柱は接地面の曲率架橋（Rath & Rocchesso 2005）により高域の鋭い擦れが遮断され、低い転がり振動として静かに減衰する
                double roughExcite = 0.08 + 0.92 * Math.Pow(avgRough, 1.45);
                double patchCompliance = MathEx.Lerp(0.0014f, 0.00020f, avgHard);
                double patchLen = Math.Max(0.0011, Math.Sqrt(radius * patchCompliance));
                float fcPatchMax = MathEx.Lerp(440f, 1250f, avgHard);
                double outScale = 6.2 * sizeWeight * rollShape * (0.45 + 0.65 * avgRough + 0.45 * uneven);

                double nextTickDist = rng.Range(0.011f, 0.036f) * Math.Max(0.55, 1.45 - 0.55 * avgRough);
                double grainTarget = 0.0;
                double grainSmooth = 0.0;
                double grainAtk = 1.0 - Math.Exp(-dtSample / 0.00050);
                double grainDecay = Math.Exp(-dtSample / 0.0016);
                double lpForce1 = 0.0;
                double lpForce2 = 0.0;
                double lpRad = 0.0;
                double dcState = 0.0;
                const double dcAlpha = 0.995;

                int atkSamples = Math.Min(totalSamples / 8, (int)(0.018f * sampleRate));
                int relSamples = Math.Min(totalSamples / 3, (int)(0.075f * sampleRate));

                for (int i = 0; i < totalSamples; i++)
                {
                    float progress = (float)i / totalSamples;
                    // クーロン転がり減速プロファイル v(t) = v0 * (1 - u)
                    double vNow = endSpeedMs >= 0f ? Math.Max(0.0, ev.InitialSpeed + (endSpeedMs - ev.InitialSpeed) * progress) : (ev.InitialSpeed * Math.Max(0.0, 1.0 - progress));
                    rollX += vNow * dtSample;
                    theta += (vNow / radius) * dtSample;

                    double idxExact = rollX * invDx;
                    long baseIdx = (long)Math.Floor(idxExact);
                    int idx0 = (int)(baseIdx & TerrainMask);
                    int idx1 = (int)((baseIdx + 1L) & TerrainMask);
                    float frac = (float)(idxExact - baseIdx);

                    double slopeVal = slopeMap[idx0] + (slopeMap[idx1] - slopeMap[idx0]) * frac;
                    double hVal = heightMap[idx0] + (heightMap[idx1] - heightMap[idx0]) * frac;
                    double macroBump = macroBumpMap != null ? (macroBumpMap[idx0] + (macroBumpMap[idx1] - macroBumpMap[idx0]) * frac) : 0.0;

                    // 球・円柱の偏心による周期接触力変調＋丸みのある微小凹凸通過パルス（停止直前に コロ…コッ… と疎になり減衰）
                    double eccentricity = ev.IsRollableShape ? (0.35 + 0.35 * Math.Abs(Math.Sin(theta))) : 0.25;
                    nextTickDist -= vNow * dtSample;
                    if (nextTickDist <= 0.0 && vNow > 0.004)
                    {
                        double step = rng.Range(0.012f, 0.038f) * Math.Max(0.55, 1.45 - 0.55 * avgRough);
                        nextTickDist += ev.IsRollableShape ? step : step * 1.8;
                        double speedPow = endSpeedMs >= 0f
                            ? Math.Pow(Math.Min(vNow, 8.0) / 1.5, 0.90)
                            : MathEx.FastPow125(Math.Min(vNow, 8.0) / 1.5);
                        grainTarget += rng.Range(0.32f, 0.95f) * speedPow * (0.18 + 0.65 * avgRough + 0.70 * uneven);
                    }
                    grainTarget *= grainDecay;
                    grainSmooth += grainAtk * (grainTarget - grainSmooth);

                    double speedRatio = Math.Min(vNow, 12.0) / 2.2;
                    double fcPatch = endSpeedMs >= 0f
                        ? MathEx.Clamp((float)((Math.Max(0.12, vNow) / patchLen) * (0.95 + 1.45 * avgRough)), 95.0f, fcPatchMax)
                        : MathEx.Clamp((float)((vNow / patchLen) * (0.95 + 1.45 * avgRough)), 75.0f, fcPatchMax);
                    // Inverse のみ接触パッチ内の微細アスペリティを補い、既存経路の乱数列・演算を維持する。
                    double microBwNorm = endSpeedMs >= 0f ? Math.Sqrt(sampleRate / (2.0 * Math.PI * Math.Max(30.0, fcPatch))) : 0.0;
                    double microAsperity = endSpeedMs >= 0f ? (rng.NextFloat() * 2.0 - 1.0) * 0.18 * roughExcite * microBwNorm : 0.0;
                    double continuousBump = (endSpeedMs >= 0f
                                            ? hVal * 0.42 * roughExcite + slopeVal * 0.10 * roughExcite + Math.Max(0.0, macroBump) * uneven * 0.95 + microAsperity
                                            : hVal * 0.42 * roughExcite + slopeVal * 0.10 * roughExcite + Math.Max(0.0, macroBump) * uneven * 0.95)
                                          * Math.Pow(Math.Max(0.0, speedRatio), endSpeedMs >= 0f ? 0.90 : 1.35) * eccentricity;

                    // 球体接触パッチによる2次ローパスフィルタ（高域のザラザラ摩擦スクレープ成分を物理的に遮断）
                    double alphaLp = 1.0 - Math.Exp(-2.0 * Math.PI * fcPatch * dtSample);
                    double fRaw = (continuousBump * 0.72 + grainSmooth * 1.45) * forceScale;
                    lpForce1 += alphaLp * (fRaw - lpForce1);
                    lpForce2 += alphaLp * (lpForce1 - lpForce2);

                    double radiatedVel = 0.0;
                    for (int m = 0; m < modeCount; m++)
                    {
                        modes[m].StepZoh(lpForce2);
                        radiatedVel += modes[m].RadWeight * modes[m].U;
                    }

                    // 速度型出力(+6dB/oct)を転がり音圧帯域（低・中低域ゴロゴロ感）へ穏やかに整形
                    double fcRad = MathEx.Clamp((float)(280.0 + 480.0 * avgHard + 360.0 * avgRough + 220.0 * speedRatio), 240.0f, 1450.0f);
                    double alphaRad = 1.0 - Math.Exp(-2.0 * Math.PI * fcRad * dtSample);
                    double rawRad = radiatedVel * outScale;
                    lpRad += alphaRad * (rawRad - lpRad);

                    double hp = lpRad - dcState;
                    dcState = dcState * dcAlpha + lpRad * (1.0 - dcAlpha);

                    float env = 1.0f;
                    if (i < atkSamples) env = (float)i / Math.Max(1, atkSamples);
                    else if (i > totalSamples - relSamples) env = (float)(totalSamples - 1 - i) / Math.Max(1, relSamples);

                    double vRef = Math.Max(0.02, Math.Max(ev.InitialSpeed, endSpeedMs));
                    double velProfile = endSpeedMs >= 0f
                        ? Math.Pow(Math.Max(0.0, vNow / vRef), 0.45)
                        : Math.Pow(Math.Max(0.0, 1.0 - progress), 0.85);
                    float val = (float)(hp * env * velProfile);
                    if (float.IsNaN(val) || float.IsInfinity(val)) val = 0f;
                    buffer[startSample + i] += MathEx.Clamp(val, -0.35f, 0.35f);
                }
            }
            finally
            {
                pool.Return(heightMap);
                pool.Return(slopeMap);
                if (macroDepthMap != null) pool.Return(macroDepthMap);
                if (macroBumpMap != null) pool.Return(macroBumpMap);
            }
        }

        private static void BuildRoughnessTerrain(ref FastDeterministicRng rng, float roughness, float[] heightMap, float[] slopeMap)
        {
            // 多重スケール 1/f 表面粗さ地形（巨視的うねり + 微視的ザラつき）
            double p0 = 0.0, p1 = 0.0, p2 = 0.0;
            for (int i = 0; i < TerrainLen; i++)
            {
                double g = rng.NextGaussian();
                p0 = 0.992 * p0 + g * 0.12;
                p1 = 0.945 * p1 + g * 0.25;
                p2 = 0.750 * p2 + g * 0.45;
                heightMap[i] = (float)(p0 * 0.55 + p1 * 0.35 + p2 * (0.15 + 0.35 * roughness));
            }

            // 周回シームレスに近付けつつ DC を除去し RMS=1 へ正規化
            double mean = 0.0;
            for (int i = 0; i < TerrainLen; i++) mean += heightMap[i];
            mean /= TerrainLen;

            double sumSq = 0.0;
            for (int i = 0; i < TerrainLen; i++)
            {
                float h = (float)(heightMap[i] - mean);
                // 境界フェードで周期境界ジャンプを防ぐ
                if (i < 64) h *= i / 64f;
                else if (i > TerrainLen - 64) h *= (TerrainLen - 1 - i) / 64f;
                heightMap[i] = h;
                sumSq += h * h;
            }
            float invRms = sumSq > 1e-8 ? 1f / (float)Math.Sqrt(sumSq / TerrainLen) : 1f;
            for (int i = 0; i < TerrainLen; i++)
                heightMap[i] *= invRms;

            // 無次元微細勾配として算出し RMS=1.0 へ正規化（矩形波クリップを完全防止）
            double slopeSq = 0.0;
            for (int i = 0; i < TerrainLen; i++)
            {
                float dh = heightMap[(i + 1) & TerrainMask] - heightMap[(i - 1) & TerrainMask];
                slopeMap[i] = dh;
                slopeSq += dh * dh;
            }
            float invSlopeRms = slopeSq > 1e-12 ? 1f / (float)Math.Sqrt(slopeSq / TerrainLen) : 1f;
            for (int i = 0; i < TerrainLen; i++)
                slopeMap[i] = MathEx.Clamp(slopeMap[i] * invSlopeRms, -3.5f, 3.5f);
        }

        private static void BuildMacroUnevennessMap(ref FastDeterministicRng rng, float uneven, float[] depthMap, float[] bumpMap)
        {
            Array.Clear(depthMap, 0, TerrainLen);
            Array.Clear(bumpMap, 0, TerrainLen);

            // 物体B表面の 8〜40mm スケールの非対称なへこみ・溝・段差（ゴリゴリ衝撃源）
            int craterCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(8f, 34f, uneven)), 6, 38);
            for (int c = 0; c < craterCount; c++)
            {
                int center = rng.RangeInt(0, TerrainLen);
                int halfWidth = rng.RangeInt(26, 95); // ~5mm 〜 18mm
                float depthAmp = rng.Range(0.45f, 1.0f);

                for (int offset = -halfWidth; offset <= halfWidth; offset++)
                {
                    int idx = (center + offset + TerrainLen) & TerrainMask;
                    float u = (float)offset / halfWidth; // -1..+1
                    float crater = 0.5f * (1.0f + (float)Math.Cos(Math.PI * u));
                    depthMap[idx] = Math.Max(depthMap[idx], crater * depthAmp);

                    // へこみの後半縁（u in +0.35..+0.95）で乗り上げ衝突パルスが発生
                    if (u > 0.25f && u < 0.96f)
                    {
                        float rim = (float)Math.Sin(Math.PI * ((u - 0.25f) / 0.71f));
                        bumpMap[idx] += rim * depthAmp;
                    }
                    else if (u < -0.55f)
                    {
                        // へこみ進入時のわずかな落ち込みステップ
                        bumpMap[idx] -= 0.25f * depthAmp * (float)Math.Sin(Math.PI * ((u + 1.0f) / 0.45f));
                    }
                }
            }

            for (int i = 0; i < TerrainLen; i++)
            {
                bumpMap[i] = MathEx.Clamp(bumpMap[i], -1.2f, 1.6f);
            }
        }

        private static void AppendBodyModes(
            Span<CoupledMode> modes,
            ref int modeCount,
            MaterialDefinition def,
            BodyParams body,
            MaterialDefinition otherDef,
            int sampleRate,
            double dt,
            int maxForBody,
            ref FastDeterministicRng rng,
            float resonanceSuppression = 0.0f,
            float contactDamping = 0.0f,
            bool denseLowModes = false)
        {
            if (def.IsLiquid) return;

            float sizeClamped = MathEx.Clamp(body.GetEquivalentSize(), 0.001f, 3.0f);
            float freqScale = sizeClamped >= 0.04f
                ? (float)Math.Pow(0.25f / sizeClamped, 0.80)
                : (float)Math.Pow(0.25f / 0.04f, 0.80) * (float)Math.Pow(0.04f / sizeClamped, 0.28);
            freqScale *= MathEx.Lerp(0.80f, 1.15f, body.Hardness);
            float resScale = MathEx.Lerp(2.4f, 0.38f, body.Resonance);
            float pairDamp = otherDef.IsLiquid ? 4.0f : (def.Category == MaterialCategory.Metal && otherDef.Category == MaterialCategory.Wood ? 2.2f : 1.0f);
            float softDamp = 1.0f + 2.4f * Math.Max(def.ViscoelasticLoss, otherDef.ViscoelasticLoss * 0.85f) + 1.4f * Math.Max(def.Porosity, otherDef.Porosity * 0.8f);
            float sup = MathEx.Clamp01(resonanceSuppression);
            float cd = MathEx.Clamp01(contactDamping);
            float supDampMult = MathEx.Lerp(1.0f, 2.8f, sup);
            float selfElastomer = def.ElastomerScore;
            float viscoPhiFloor = MathEx.Lerp(0.45f, 0.72f, selfElastomer);
            float supPhiMult = MathEx.Lerp(1.0f, 0.72f, sup) * MathEx.Lerp(1.0f, viscoPhiFloor, Math.Max(def.ViscoelasticLoss, otherDef.ViscoelasticLoss)) * MathEx.Lerp(1.0f, 0.32f, cd);

            // 物理的な有効モーダル質量（小物体ほど動きやすく高域で自励しやすい）
            float physMass = def.DensityKgM3 * (float)Math.Pow(Math.Max(0.01f, sizeClamped), 3) * 0.008f;
            float baseModalMass = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.05f, physMass)) * 0.14f, 0.065f, 1.0f);

            float smoothW = SmoothStep01((0.35f - body.Roughness) / 0.20f);
            float stiffW = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05f, def.YoungsModulusGpa)) - 1.0f) / 1.25f);
            float hardSmoothW = smoothW * stiffW;
            int stepStride = denseLowModes ? 1 : Math.Max(1, def.Modes.Count / maxForBody);
            int added = 0;

            for (int i = 0; i < def.Modes.Count && added < maxForBody; i += stepStride)
            {
                var src = def.Modes[i];
                float freq = def.BaseFrequencyHz * src.FreqRatio * freqScale * rng.Range(0.992f, 1.008f);
                if (freq < 65f || freq > Math.Min(11500f, sampleRate * 0.36f)) continue;

                float baseGamma = def.BaseDamping * src.DecayScale * resScale * pairDamp * softDamp * supDampMult;
                // 面接触・組付け状態における界面ヒステリシス減衰（σ_contact = π f η_contact で Q≈4..9 へ制振し弓弾き自励鳴りを物理防止）
                float contactGamma = cd > 0.001f
                    ? (baseGamma * MathEx.Lerp(1.0f, 7.5f, cd) + cd * (180.0f + (float)Math.PI * freq * MathEx.Lerp(0.06f, 0.18f, cd)))
                    : baseGamma;
                float gamma = MathEx.Clamp(contactGamma, 2.0f, cd > 0.001f ? 2800f : 260f);
                // 滑らか高剛性接触では高域モードの接触結合 φ が連続的に強まる
                float highFreqW = SmoothStep01((freq - 1100f) / 700f);
                float phiSmooth = 1.15f * (0.75f + 0.5f * src.Gain);
                float phiRough = 0.72f * (0.6f + 0.6f * src.Gain);
                float phi = MathEx.Lerp(phiRough, phiSmooth, hardSmoothW * highFreqW) * supPhiMult;
                float modalMass = baseModalMass / (1.0f + 0.12f * added);
                float radWeight = src.Gain * (freq > 900f ? 1.18f : 0.85f);
                if (denseLowModes) radWeight *= 1.0f + 0.35f * added;

                var m = new CoupledMode();
                m.Init(freq, gamma, modalMass, phi, radWeight, dt);
                modes[modeCount++] = m;
                added++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SmoothStep01(float x)
        {
            float t = MathEx.Clamp01(x);
            return t * t * (3.0f - 2.0f * t);
        }
    }
}
