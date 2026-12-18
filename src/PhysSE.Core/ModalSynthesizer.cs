using System;

namespace PhysSE.Core
{
    /// <summary>
    /// ヘルツ接触理論＋異素材結合減衰＋複素回転漸化式によるモーダル合成エンジン。
    /// </summary>
    public static class ModalSynthesizer
    {
        /// <summary>
        /// 外部支持による余韻減衰時間 T60 [ms] を物理減衰率 σ [1/s] へ変換する。
        /// &lt;0 または ∞ / NaN は自由支持（σ=0）。0 は完全制振（最小2ms相当で余韻ゼロ）。
        /// </summary>
        public static float ComputeSupportSigma(float supportDecayMs)
        {
            if (float.IsNaN(supportDecayMs) || float.IsPositiveInfinity(supportDecayMs) || supportDecayMs < 0f)
                return 0f;
            float t60Sec = Math.Max(0.002f, supportDecayMs * 0.001f);
            return 6.907755f / t60Sec;
        }

        public static void SynthesizeBodyModes(
            float[] buffer,
            int sampleRate,
            int startSample,
            BodyParams body,
            MaterialDefinition def,
            float normalSpeed,
            float contactTimeSec,
            float excitationScale,
            float sizeScaleFactor,
            int seed,
            float extraDampingMult = 1.0f,
            float extraDampingAdd = 0.0f,
            float lowModeAtten = 1.0f)
        {
            if (startSample >= buffer.Length || def.IsLiquid) return;

            var rng = new FastDeterministicRng(seed);
            float sizeClamped = MathEx.Clamp(body.GetEquivalentSize() * sizeScaleFactor, 0.001f, 3.0f);
            float aspect = body.GetAspectStretchRatio();
            float aspectPitchShift = aspect > 1.01f
                ? MathEx.Clamp((float)Math.Pow(1.0f / aspect, 0.16), 0.72f, 1.0f)
                : 1.0f;
            // 物体が大きいほど基準周波数が下がり、1cm〜1mm 級ではナイキスト超過を抑えつつ高音域へ連続拡張する
            float freqScale;
            if (sizeClamped >= 0.01f)
            {
                float freqExponent = sizeClamped < 0.05f ? 0.70f : 0.82f;
                freqScale = (float)Math.Pow(0.25f / sizeClamped, freqExponent);
            }
            else
            {
                float scaleAt1Cm = (float)Math.Pow(0.25f / 0.01f, 0.70f);
                freqScale = scaleAt1Cm * (float)Math.Pow(0.01f / sizeClamped, 0.32f);
            }
            freqScale *= MathEx.Lerp(0.78f, 1.15f, body.Hardness) * aspectPitchShift;

            // 指数的余韻マッピング（0.0 で即座に減衰、0.5 で基準値 1.0、1.0 で長余韻 0.22倍）
            float r = MathEx.Clamp01(body.Resonance);
            float resonanceScale = r <= 0.5f
                ? (float)Math.Pow(12.0, 1.0 - 2.0 * r)
                : (float)Math.Pow(0.22, (r - 0.5) * 2.0);
            // 余韻 0 付近では真鍮でも確実に短音で止まる減衰フロアを加算
            float deadFloor = r < 0.18f ? MathEx.Lerp(54.0f, 0.0f, r / 0.18f) : 0.0f;

            float maxFreq = sampleRate * 0.44f;
            float invSampleRate = 1.0f / sampleRate;
            int remaining = buffer.Length - startSample;

            // ヘルツ接触時間に基づくカットオフ（C1 連続なヘルツパルスに応じ高次へ滑らかに減衰）
            float speedBrightness = MathEx.Clamp((float)Math.Pow(normalSpeed / 2.0f, 0.56), 0.38f, 2.8f);
            float hertzCoeff = MathEx.Lerp(0.62f, 1.38f, body.Hardness);
            float cutoffHz = MathEx.Clamp((hertzCoeff / Math.Max(0.00004f, contactTimeSec)) * speedBrightness, 640f, 14500f);

            // 有限物体内の弾性波伝播遅延スケールと有限接触立ち上がり時定数
            double ePaBody = Math.Max(0.05, def.YoungsModulusGpa) * 1e9;
            double rhoBody = Math.Max(50.0, def.DensityKgM3);
            float cLong = MathEx.Clamp((float)Math.Sqrt(ePaBody / rhoBody), 200f, 6500f);
            float transitSpanSec = MathEx.Clamp(0.42f * sizeClamped / cLong, 0.00004f, 0.00055f);
            float modalRiseTau = MathEx.Clamp(Math.Max(contactTimeSec * 0.48f, 0.00010f), 0.00010f, 0.00068f);
            double modalRiseDecay = Math.Exp(-invSampleRate / modalRiseTau);
            int modalRiseLen = Math.Max(2, (int)(modalRiseTau * 5.2f * sampleRate));
            float matLossNorm = MathEx.Clamp01((def.BaseDamping / 45.0f) * 0.7f + def.ViscoelasticLoss * 0.8f);

            // 小型薄板真鍮ベル（<14cm: タイプライター鈴・目覚ましベル等）は教会の大鐘と異なり
            // 0.5x低次ハミングを持たず、薄殻ドーム固有の非整数次倍音と速い支持部減衰を持つ
            float smallBellFactor = (def.Id == MaterialId.BrassBell && sizeClamped < 0.14f)
                ? MathEx.Clamp01((0.14f - sizeClamped) / 0.105f)
                : 0.0f;

            var modes = def.Modes;
            for (int m = 0; m < modes.Count; m++)
            {
                var mode = modes[m];
                float effRatio = mode.FreqRatio;
                if (smallBellFactor > 0.01f && m >= 1)
                {
                    // 整数次(1:2:2.4)のサイレン/オルガン和音を崩し、実物小型ベルの薄殻ドーム非整数比へ連続移行
                    float domeShift = 1.0f + smallBellFactor * (0.045f * (m % 3 == 1 ? 1.0f : (m % 3 == 2 ? -0.65f : 0.92f)) + 0.018f * m);
                    effRatio *= domeShift;
                }
                float freq = def.BaseFrequencyHz * effRatio * freqScale * rng.Range(0.992f, 1.008f);
                if (freq < 22f || freq > maxFreq) continue;

                // ヘルツ接触時間に基づくカットオフ（C1 連続ヘルツパルスに準じ高次へ滑らかに減衰しつつ金属高域を維持）
                float fRatio = freq / cutoffHz;
                float hertzGain = 1.0f / (float)Math.Pow(1.0f + fRatio * fRatio, 1.12);
                // 水滴や極小軽量衝突体など局所衝撃時に、本体全体の低次共振が過度に鳴らないよう制御
                float modeSpatialFactor = lowModeAtten >= 0.999f
                    ? 1.0f
                    : MathEx.Lerp(lowModeAtten, 1.0f, MathEx.Clamp01((mode.FreqRatio - 0.8f) / 2.2f));
                if (smallBellFactor > 0.01f && mode.FreqRatio < 0.85f)
                {
                    // 小型ベルでは大鐘特有の0.5x低次ハミングを抑制
                    modeSpatialFactor *= MathEx.Lerp(1.0f, 0.03f, smallBellFactor);
                }
                // ヘルムホルツ数 ka = π * f * L / c_air に基づく小型剛体の空気放射効率
                float ka = (float)Math.PI * freq * sizeClamped / 343.0f;
                float radEff = MathEx.Clamp(ka / (float)Math.Sqrt(0.18f + ka * ka), 0.05f, 1.0f);
                float amp = mode.Gain * hertzGain * excitationScale * modeSpatialFactor * radEff;
                if (amp < 1e-4f) continue;

                float baseModeDamp = def.BaseDamping * mode.DecayScale * resonanceScale * MathEx.Lerp(1.25f, 0.78f, body.Hardness);
                if (smallBellFactor > 0.01f)
                {
                    // 小型真鍮ドームの放射＋取付部損失（1.3秒サイレン化を防ぎ、澄んだ0.12〜0.32秒の鈴鳴りにする）
                    baseModeDamp = baseModeDamp * MathEx.Lerp(1.0f, 3.6f, smallBellFactor) + smallBellFactor * (9.5f + m * 1.4f);
                }
                // 高周波域（>7.5kHz）の熱弾性・粘性内部摩擦ロールオフ（広帯域シャリつきを物理抑制）
                float hfExcess = Math.Max(0f, (freq - 7500f) / 7000f);
                float hfInternalDamp = hfExcess * hfExcess * MathEx.Lerp(32f, 135f, matLossNorm);
                float damping = baseModeDamp * Math.Max(0.2f, extraDampingMult)
                              + Math.Max(0.0f, extraDampingAdd) * MathEx.Lerp(0.75f, 1.35f, MathEx.Clamp01(mode.DecayScale / 2.0f))
                              + hfInternalDamp
                              + deadFloor;
                damping = MathEx.Clamp(damping, 0.45f, 320f);

                // 分散弾性波伝播遅延（低次曲げ波の遅れ＋有限形状経路分散により sample 0 位相過剰整列を自然に解消）
                float dispDelaySec = MathEx.Clamp(
                    transitSpanSec * (0.12f + 0.88f * rng.NextFloat()) + contactTimeSec * 0.22f / (float)Math.Sqrt(1.0 + m * 0.35),
                    0f, 0.00072f);
                int modeStart = startSample + (int)(dispDelaySec * sampleRate);
                if (modeStart >= buffer.Length) continue;
                int modeRemaining = buffer.Length - modeStart;

                // 減衰後の有効長を打ち切ってCPU負荷を最小化（-80dB 相当: exp(-9.2)）
                int modeSamples = Math.Min(modeRemaining, (int)(9.2f / damping * sampleRate) + 1);
                if (modeSamples <= 1) continue;

                double omega = 2.0 * Math.PI * freq * invSampleRate;
                double decayPerSample = Math.Exp(-damping * invSampleRate);
                double cosW = Math.Cos(omega) * decayPerSample;
                double sinW = Math.Sin(omega) * decayPerSample;

                // 接触点・放射点の空間モード形状符号 (±1) と微小位相分散
                double modeSign = rng.NextFloat() < 0.5f ? 1.0 : -1.0;
                double phase = rng.Range(-0.12f, 0.12f);
                double c = Math.Cos(phase) * amp * modeSign;
                double s = Math.Sin(phase) * amp * modeSign;

                Span<float> dst = buffer.AsSpan(modeStart, modeSamples);
                int rLim = Math.Min(dst.Length, modalRiseLen);
                double riseRem = 1.0;
                for (int i = 0; i < rLim; i++)
                {
                    riseRem *= modalRiseDecay;
                    dst[i] += (float)(s * (1.0 - riseRem));
                    double cNext = c * cosW - s * sinW;
                    double sNext = s * cosW + c * sinW;
                    c = cNext;
                    s = sNext;
                }
                for (int i = rLim; i < dst.Length; i++)
                {
                    dst[i] += (float)s;
                    double cNext = c * cosW - s * sinW;
                    double sNext = s * cosW + c * sinW;
                    c = cNext;
                    s = sNext;
                }
            }
        }

        /// <summary>
        /// 2物体衝突における相手材質との接触減衰・励振結合を算出する（簡易オーバーロード）。
        /// </summary>
        public static void ComputePairCoupling(
            MaterialDefinition selfDef,
            MaterialDefinition otherDef,
            out float dampingMult,
            out float gainMult)
        {
            var selfBody = new BodyParams
            {
                Material = selfDef.Id,
                Shape = ShapeKind.Sphere,
                Size = 0.25f,
                Hardness = selfDef.DefaultHardness,
                Resonance = selfDef.DefaultResonance,
                Roughness = selfDef.DefaultRoughness
            };
            var otherBody = new BodyParams
            {
                Material = otherDef.Id,
                Shape = otherDef.IsLiquid ? ShapeKind.WaterPool : ShapeKind.Sphere,
                Size = 0.25f,
                Hardness = otherDef.DefaultHardness,
                Resonance = otherDef.DefaultResonance,
                Roughness = otherDef.DefaultRoughness
            };
            ComputePairCoupling(selfBody, selfDef, otherBody, otherDef, out dampingMult, out _, out gainMult, out _);
        }

        internal static float ComputeShapeVolumeFactor(ShapeKind s) => s switch
        {
            ShapeKind.Plate => 0.16f,
            ShapeKind.WaterPool => 0.08f,
            ShapeKind.Sphere => 0.5236f,
            ShapeKind.Cylinder => 0.7854f,
            _ => 1.0f
        };

        /// <summary>
        /// 音響インピーダンス透過率・形状質量比・相手損失に基づく2物体衝突の結合減衰と励振率を算出する。
        /// </summary>
        public static void ComputePairCoupling(
            BodyParams selfBody,
            MaterialDefinition selfDef,
            BodyParams otherBody,
            MaterialDefinition otherDef,
            out float dampingMult,
            out float dampingAdd,
            out float gainMult,
            out float lowModeAtten)
        {
            float eSelf = Math.Max(0.2f, selfDef.YoungsModulusGpa * MathEx.Lerp(0.35f, 1.5f, selfBody.Hardness));
            float eOther = Math.Max(0.2f, otherDef.YoungsModulusGpa * MathEx.Lerp(0.35f, 1.5f, otherBody.Hardness));
            float zSelf = (float)Math.Sqrt(eSelf * selfDef.DensityKgM3) / 1000.0f;
            float zOther = (float)Math.Sqrt(eOther * otherDef.DensityKgM3) / 1000.0f;
            float zSum = Math.Max(1e-4f, zSelf + zOther);
            float transmission = (4.0f * zSelf * zOther) / (zSum * zSum);

            float mSelf = Math.Max(1e-7f, selfDef.DensityKgM3 * (float)Math.Pow(Math.Max(0.001f, selfBody.GetEquivalentSize()), 3) * ComputeShapeVolumeFactor(selfBody.Shape));
            float mOther = Math.Max(1e-7f, otherDef.DensityKgM3 * (float)Math.Pow(Math.Max(0.001f, otherBody.GetEquivalentSize()), 3) * ComputeShapeVolumeFactor(otherBody.Shape));
            float mu = mOther / (mSelf + mOther);

            if (otherDef.IsLiquid)
            {
                // 受容プール（固体が水へ飛び込む）か、固体表面へ液滴・水塊が当たるかを物理配置と質量比で連続計算（0.085m 断崖なし）
                if (WaterSynthesizer.IsPoolRole(otherBody, selfBody))
                {
                    dampingMult = 12.0f;
                    dampingAdd = 28.0f;
                    gainMult = 0.03f;
                    lowModeAtten = 0.35f;
                }
                else
                {
                    float plateFactor = selfBody.Shape == ShapeKind.Plate ? 1.0f : 0.45f;
                    float massCoupling = MathEx.Clamp((float)Math.Pow(Math.Max(1e-6f, mu) / 0.002f, 0.20), 0.18f, 1.0f);
                    gainMult = MathEx.Clamp((0.20f + 0.50f * plateFactor) * massCoupling * (0.45f + 0.55f * (float)Math.Sqrt(transmission)), 0.08f, 0.65f);
                    dampingMult = selfDef.BaseDamping < 8.0f ? MathEx.Lerp(4.2f, 6.5f, massCoupling) : MathEx.Lerp(1.4f, 2.4f, massCoupling);
                    dampingAdd = (selfBody.Shape == ShapeKind.Plate ? 14.0f : 22.0f) * MathEx.Lerp(1.30f, 0.85f, massCoupling);
                    lowModeAtten = MathEx.Lerp(selfBody.Shape == ShapeKind.Plate ? 0.34f : 0.14f, 0.45f, massCoupling * 0.5f);
                }
                return;
            }

            float impedanceMismatch = 1.0f - MathEx.Clamp01(transmission);
            float partnerLoss = MathEx.Clamp01((otherDef.BaseDamping - 10.0f) / 30.0f);
            float inelasticity = MathEx.Clamp01((0.62f - otherDef.Restitution) / 0.40f);
            float softness = MathEx.Clamp01(0.45f * impedanceMismatch + 0.30f * partnerLoss + 0.25f * inelasticity);
            float tinyStrikerFactor = MathEx.Clamp01((0.004f - mu) / 0.0038f);

            if (selfDef.Category == MaterialCategory.Metal)
            {
                dampingMult = MathEx.Lerp(0.90f, 4.2f, softness * softness * 0.4f + softness * 0.6f);
                float highQWeight = MathEx.Clamp01((16.0f - selfDef.BaseDamping) / 14.0f);
                dampingAdd = (softness > 0.12f ? (float)Math.Pow((softness - 0.12f) / 0.88f, 1.35) * (9.5f * highQWeight + 2.5f) : 0.0f)
                           + 4.5f * tinyStrikerFactor;
                gainMult = MathEx.Lerp(1.0f, 0.38f, softness) * MathEx.Lerp(1.0f, 0.65f, tinyStrikerFactor);
                lowModeAtten = MathEx.Lerp(1.0f, 0.40f, tinyStrikerFactor);
                return;
            }

            if (selfDef.IsGlass)
            {
                dampingMult = MathEx.Lerp(0.95f, 3.2f, softness);
                dampingAdd = softness > 0.25f ? (softness - 0.25f) * 5.0f : 0.0f;
                gainMult = MathEx.Lerp(1.0f, 0.48f, softness);
                lowModeAtten = 1.0f;
                return;
            }

            float selfSoftLoss = Math.Max(selfDef.ViscoelasticLoss, selfDef.Porosity * 0.85f);
            float otherSoftLoss = Math.Max(otherDef.ViscoelasticLoss, otherDef.Porosity * 0.85f);
            float maxSoftLoss = Math.Max(selfSoftLoss, otherSoftLoss);

            dampingMult = MathEx.Lerp(0.95f, 1.55f, softness) * (1.0f + 1.8f * selfSoftLoss + 2.2f * otherSoftLoss);
            dampingAdd = maxSoftLoss > 0.01f ? (38.0f * selfSoftLoss + 28.0f * otherSoftLoss) : 0.0f;
            gainMult = MathEx.Lerp(1.0f, 0.72f, softness) * MathEx.Lerp(1.0f, 0.34f, maxSoftLoss);
            lowModeAtten = MathEx.Lerp(1.0f, 0.32f, maxSoftLoss);
        }

        /// <summary>
        /// 2物体衝突の合成ヘルツ接触時間・異素材結合減衰・過渡打撃ノイズを付与する。
        /// </summary>
        public static void SynthesizeImpactPair(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            int seed)
        {
            SynthesizeImpactPair(buffer, sampleRate, ev, bodyA, bodyB, seed, 0.0f);
        }

        /// <summary>
        /// 2物体衝突の合成ヘルツ接触時間・異素材結合減衰・共鳴抑制・過渡打撃ノイズを付与する。
        /// </summary>
        public static void SynthesizeImpactPair(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            int seed,
            float resonanceSuppression)
        {
            SynthesizeImpactPair(buffer, sampleRate, ev, bodyA, bodyB, seed, resonanceSuppression, 0.0f);
        }

        /// <summary>
        /// 2物体衝突の合成ヘルツ接触時間・異素材結合減衰・共鳴抑制・界面摩擦減衰・過渡打撃ノイズを付与する。
        /// </summary>
        public static void SynthesizeImpactPair(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            int seed,
            float resonanceSuppression,
            float jointDamping)
        {
            SynthesizeImpactPair(buffer, sampleRate, ev, bodyA, bodyB, seed, resonanceSuppression, jointDamping, 0f, 0f);
        }

        internal static void SynthesizeImpactPair(
            float[] buffer, int sampleRate, ImpactEvent ev, BodyParams bodyA, BodyParams bodyB,
            int seed, float resonanceSuppression, float jointDamping, float fractureDampingA, float fractureDampingB)
        {
            var defA = MaterialLibrary.Get(bodyA.Material);
            var defB = MaterialLibrary.Get(bodyB.Material);
            PlateResonanceSettings plateA = bodyA.PlateResonance;
            PlateResonanceSettings plateB = bodyB.PlateResonance;
            if (plateA != null) RectangularPlateResonator.Validate(bodyA, defA);
            if (plateB != null) RectangularPlateResonator.Validate(bodyB, defB);

            int startSample = MathEx.Clamp((int)(ev.TimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));

            float pairVisco = Math.Max(defA.ViscoelasticLoss, defB.ViscoelasticLoss);
            float softViscoA = defA.YoungsModulusGpa < 0.8f ? defA.ViscoelasticLoss : 0.0f;
            float softViscoB = defB.YoungsModulusGpa < 0.8f ? defB.ViscoelasticLoss : 0.0f;
            float softPairVisco = Math.Max(softViscoA, softViscoB);
            float pairPorosity = Math.Max(defA.Porosity, defB.Porosity);
            float pairGran = Math.Max(defA.Granularity, defB.Granularity);
            bool hasSoftPorous = softPairVisco > 0.01f || pairPorosity > 0.01f || pairGran > 0.01f;

            // 合成ヤング率 (GPa)・形状質量 m*・有効曲率半径 R* からヘルツ接触時間 τc = 2.87 * (m*^2 / (R* E*^2 vn))^(1/5) を厳密算出
            float eA = defA.YoungsModulusGpa * MathEx.Lerp(0.35f, 1.5f, bodyA.Hardness);
            float eB = defB.YoungsModulusGpa * MathEx.Lerp(0.35f, 1.5f, bodyB.Hardness);
            float minFloorE = hasSoftPorous ? 0.008f : 0.2f;
            float eEff = 1.0f / (1.0f / Math.Max(minFloorE, eA) + 1.0f / Math.Max(minFloorE, eB));

            bool hasLiquidOnSolid = (defA.IsLiquid && !defB.IsLiquid && !WaterSynthesizer.IsPoolRole(bodyA, bodyB))
                                 || (defB.IsLiquid && !defA.IsLiquid && !WaterSynthesizer.IsPoolRole(bodyB, bodyA));

            float sizeA = Math.Max(0.001f, bodyA.GetEquivalentSize());
            float sizeB = Math.Max(0.001f, bodyB.GetEquivalentSize());
            // Legacy events keep the original creative speed floor; the strict event carries measured closing speed.
            float vn = ev.UsesStrictContact ? ev.NormalSpeed : Math.Max(0.15f, ev.NormalSpeed);

            float volA = ComputeShapeVolumeFactor(bodyA.Shape);
            float volB = ComputeShapeVolumeFactor(bodyB.Shape);
            bool thinShellA = bodyA.WallThicknessM > 0f && (bodyA.Shape == ShapeKind.Box || bodyA.Shape == ShapeKind.Cylinder);
            bool thinShellB = bodyB.WallThicknessM > 0f && (bodyB.Shape == ShapeKind.Box || bodyB.Shape == ShapeKind.Cylinder);
            if (thinShellA)
            {
                float thinRatioA = bodyA.WallThicknessM / sizeA;
                float blendA = MathEx.Clamp01((0.12f - thinRatioA) / 0.08f);
                if (blendA > 0.001f)
                    volA = MathEx.Lerp(volA, Math.Min(volA, 6.0f * thinRatioA), blendA);
            }
            if (thinShellB)
            {
                float thinRatioB = bodyB.WallThicknessM / sizeB;
                float blendB = MathEx.Clamp01((0.12f - thinRatioB) / 0.08f);
                if (blendB > 0.001f)
                    volB = MathEx.Lerp(volB, Math.Min(volB, 6.0f * thinRatioB), blendB);
            }

            float massA = Math.Max(1e-7f, plateA != null
                ? defA.DensityKgM3 * bodyA.SizeX * bodyA.SizeY * bodyA.SizeZ
                : defA.DensityKgM3 * sizeA * sizeA * sizeA * volA);
            float massB = Math.Max(1e-7f, plateB != null
                ? defB.DensityKgM3 * bodyB.SizeX * bodyB.SizeY * bodyB.SizeZ
                : defB.DensityKgM3 * sizeB * sizeB * sizeB * volB);
            double mStar = (bodyB.IsStatic && !bodyA.IsStatic)
                ? massA
                : ((bodyA.IsStatic && !bodyB.IsStatic)
                    ? massB
                    : ((double)massA * massB) / Math.Max(1e-12, (double)massA + massB));
            double rStar = (0.5 * sizeA * 0.5 * sizeB) / Math.Max(0.0005, 0.5 * sizeA + 0.5 * sizeB);
            if (thinShellA || thinShellB)
                rStar = Math.Min(0.020, rStar);
            double eStarPa = Math.Max(hasSoftPorous ? 0.008 : 0.2, eEff) * 1e9 / 0.91; // ν ≈ 0.30 -> 1 - ν^2 ≈ 0.91

            float contactTime;
            if (hasLiquidOnSolid)
            {
                contactTime = MathEx.Clamp(0.00009f + (defA.IsLiquid ? bodyA.GetEquivalentSize() : bodyB.GetEquivalentSize()) * 0.0065f, 0.00004f, 0.0018f);
            }
            else
            {
                double denom = Math.Max(1e-9, rStar * eStarPa * eStarPa * vn);
                contactTime = (float)(2.87 * Math.Pow((mStar * mStar) / denom, 0.2));
                if (hasSoftPorous)
                    contactTime += MathEx.Lerp(0f, 0.0055f, softPairVisco);
            }
            contactTime = MathEx.Clamp(contactTime, 0.000018f, hasSoftPorous ? 0.018f : 0.006f);

            // 速度に応じた自然な音量スケーリング（弱打は小さく、標準3.8m/s付近で基準、弾速まで迫力を維持）
            float speedGain = vn <= 16f
                ? (float)Math.Pow(vn / 3.8f, 1.05)
                : 4.45f + 2.2f * (float)Math.Log10(1.0 + (vn - 16.0) / 14.0);
            speedGain = MathEx.Clamp(speedGain * ev.ImpulseScale, ev.UsesStrictContact ? 0f : 0.025f, 8.2f);

            float shareA = bodyA.IsStatic ? 0.35f : 0.65f;
            float shareB = bodyB.IsStatic ? 0.35f : 0.65f;
            if (hasLiquidOnSolid)
            {
                shareA = !defA.IsLiquid ? 0.78f : 0.22f;
                shareB = !defB.IsLiquid ? 0.78f : 0.22f;
            }
            else if (massA + massB > 1e-9f)
            {
                float ratio = MathEx.Clamp(massB / (massA + massB), 0.25f, 0.75f);
                shareA = MathEx.Lerp(0.4f, 0.8f, ratio);
                shareB = MathEx.Lerp(0.8f, 0.4f, ratio);
            }

            float sup = MathEx.Clamp01(resonanceSuppression);
            float jd = MathEx.Clamp01(jointDamping);
            float sigmaSupA = ComputeSupportSigma(bodyA.SupportDecayMs);
            float sigmaSupB = ComputeSupportSigma(bodyB.SupportDecayMs);
            bool isReceiverA = bodyA.IsStatic || (!bodyB.IsStatic && sizeA > sizeB * 1.35f);
            bool isReceiverB = bodyB.IsStatic || (!bodyA.IsStatic && sizeB > sizeA * 1.35f);
            float elastomerA = defA.ElastomerScore;
            float elastomerB = defB.ElastomerScore;

            if (!defA.IsLiquid)
            {
                ComputePairCoupling(bodyA, defA, bodyB, defB, out float dampA, out float dampAddA, out float gainA, out float lowAttenA);
                if (sup > 0.001f)
                {
                    dampA *= MathEx.Lerp(1.0f, isReceiverA ? 3.6f : 2.2f, sup);
                    dampAddA += sup * (isReceiverA ? 52.0f : 18.0f);
                    lowAttenA *= MathEx.Lerp(1.0f, isReceiverA ? 0.18f : 0.55f, sup);
                    gainA *= MathEx.Lerp(1.0f, isReceiverA ? 0.62f : 0.88f, sup);
                }
                if (jd > 0.001f)
                {
                    // 法線予圧による界面摩擦減衰（低域の初撃ボディは削らず、自由端的な長い高Q純音残響のみを物理的に制振）
                    dampA *= MathEx.Lerp(1.0f, 6.5f, jd);
                    dampAddA += jd * 95.0f;
                    gainA *= MathEx.Lerp(1.0f, 0.58f, jd);
                }
                if (sigmaSupA > 0f)
                {
                    // 外部支持による余韻減衰時間 T60 [ms]（初期アタック・素材感はそのまま、余韻減衰率 σ のみ物理加算）
                    dampAddA += sigmaSupA;
                }
                if (elastomerA > 0.05f)
                {
                    dampA *= MathEx.Lerp(1.0f, 1.45f, elastomerA);
                    gainA *= MathEx.Lerp(1.0f, 0.55f, elastomerA);
                }
                // Loss of the intact plate's coherence is not a loss in the other body, or in its fragments.
                dampAddA += fractureDampingA;
                if (plateA == null)
                {
                    SynthesizeBodyModes(buffer, sampleRate, startSample, bodyA, defA, vn, contactTime, speedGain * shareA * 0.72f * gainA, 1.0f, seed + 11, dampA, dampAddA, lowAttenA);
                }
                else
                {
                    Vec3 center = ev.BodyCenterA ?? (bodyA.IsStatic ? bodyA.Position : bodyA.Position + bodyA.Velocity * ev.TimeSec);
                    RectangularPlateResonator.Render(buffer, sampleRate, startSample, bodyA, plateA,
                        ev.Position - center, contactTime, speedGain * shareA * 0.72f * gainA, dampA, dampAddA);
                }
            }
            if (!defB.IsLiquid)
            {
                ComputePairCoupling(bodyB, defB, bodyA, defA, out float dampB, out float dampAddB, out float gainB, out float lowAttenB);
                if (sup > 0.001f)
                {
                    dampB *= MathEx.Lerp(1.0f, isReceiverB ? 3.6f : 2.2f, sup);
                    dampAddB += sup * (isReceiverB ? 52.0f : 18.0f);
                    lowAttenB *= MathEx.Lerp(1.0f, isReceiverB ? 0.18f : 0.55f, sup);
                    gainB *= MathEx.Lerp(1.0f, isReceiverB ? 0.62f : 0.88f, sup);
                }
                if (jd > 0.001f)
                {
                    dampB *= MathEx.Lerp(1.0f, 6.5f, jd);
                    dampAddB += jd * 95.0f;
                    gainB *= MathEx.Lerp(1.0f, 0.58f, jd);
                }
                if (sigmaSupB > 0f)
                {
                    dampAddB += sigmaSupB;
                }
                if (elastomerB > 0.05f)
                {
                    dampB *= MathEx.Lerp(1.0f, 1.45f, elastomerB);
                    gainB *= MathEx.Lerp(1.0f, 0.55f, elastomerB);
                }
                // Loss of the intact plate's coherence is not a loss in the other body, or in its fragments.
                dampAddB += fractureDampingB;
                if (plateB == null)
                {
                    SynthesizeBodyModes(buffer, sampleRate, startSample, bodyB, defB, vn, contactTime, speedGain * shareB * 0.72f * gainB, 1.0f, seed + 29, dampB, dampAddB, lowAttenB);
                }
                else
                {
                    Vec3 center = ev.BodyCenterB ?? (bodyB.IsStatic ? bodyB.Position : bodyB.Position + bodyB.Velocity * ev.TimeSec);
                    RectangularPlateResonator.Render(buffer, sampleRate, startSample, bodyB, plateB,
                        ev.Position - center, contactTime, speedGain * shareB * 0.72f * gainB, dampB, dampAddB);
                }
            }

            // 剛体同士なら接触瞬間の過渡ノイズ＋柔軟多孔質踏圧／粒状テクスチャ＋高速着弾時の衝撃波クラックを追加
            if (!defA.IsLiquid && !defB.IsLiquid)
            {
                float clickAtten = MathEx.Lerp(1.0f, 0.12f, pairVisco);
                bool hasSmallBell = (defA.Id == MaterialId.BrassBell && sizeA < 0.14f) || (defB.Id == MaterialId.BrassBell && sizeB < 0.14f);
                float bellClapperBoost = hasSmallBell ? 1.85f : 1.0f;
                float avgHard = (bodyA.Hardness + bodyB.Hardness) * 0.5f;
                float clickVel = MathEx.Clamp01((vn - 0.25f) / 8.5f);
                float clickGain = speedGain * MathEx.Lerp(0.28f, 1.55f, MathEx.Clamp01(clickVel * 0.58f + avgHard * 0.52f)) * clickAtten * bellClapperBoost;
                AddTransientClick(buffer, sampleRate, startSample, contactTime, clickGain, (bodyA.Hardness + bodyB.Hardness) * 0.5f, vn, seed + 53);

                if (hasSoftPorous)
                {
                    AddSoftPorousImpact(buffer, sampleRate, startSample, bodyA, defA, bodyB, defB, vn, speedGain, softPairVisco, pairPorosity, pairGran, seed + 137);
                }

                if (vn > 30f)
                {
                    AddSupersonicShockCrack(buffer, sampleRate, startSample, vn, speedGain, seed + 199);
                }
            }
        }

        private static void AddSupersonicShockCrack(float[] buffer, int sampleRate, int startSample, float vn, float speedGain, int seed)
        {
            float shockDur = MathEx.Clamp(0.0012f + 0.0022f * MathEx.Clamp01((vn - 30f) / 300f), 0.001f, 0.0038f);
            int len = Math.Min(buffer.Length - startSample, Math.Max(8, (int)(shockDur * sampleRate)));
            if (len <= 4) return;

            var rng = new FastDeterministicRng(seed);
            float shockGain = MathEx.Clamp((float)Math.Log10(vn / 25f) * 0.38f * speedGain, 0.08f, 0.65f);
            float hpPrev = 0f;
            float invSr = 1.0f / sampleRate;

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float env = MathEx.Clamp01(t / 0.00018f) * (float)Math.Exp(-t / (shockDur * 0.35f));
                float n = rng.NextGaussian();
                float hp = n - hpPrev * 0.72f;
                hpPrev = n;
                float impulse = i < 3 ? (1.6f - i * 0.4f) : 0f;
                buffer[startSample + i] += (impulse + hp * 0.9f) * env * shockGain;
            }
        }

        internal static void AddTransientClick(float[] buffer, int sampleRate, int startSample, float contactTimeSec, float gain, float avgHardness, float normalSpeed, int seed)
        {
            float hard = MathEx.Clamp01(avgHardness);
            float durMul = MathEx.Lerp(2.4f, 1.45f, hard);
            // 有限接触時間＋表面弾性波展開の物理下限を確保（2〜5サンプル針スパイクを防止）
            float primarySec = MathEx.Clamp(Math.Max(contactTimeSec * durMul, MathEx.Lerp(0.00072f, 0.00032f, hard)), 0.00030f, 0.0055f);
            float totalSec = MathEx.Clamp(primarySec * 2.8f + 0.00085f, 0.0014f, 0.014f);
            int len = Math.Min(buffer.Length - startSample, Math.Max(16, (int)(totalSec * sampleRate)));
            if (len <= 6) return;

            var rng = new FastDeterministicRng(seed);
            float invSr = 1.0f / sampleRate;
            float lp = 0f;
            float lpPrev = 0f;
            float velFactor = MathEx.Clamp01((normalSpeed - 0.25f) / 5.5f);
            float lpNorm = MathEx.Clamp01(hard * (0.38f + 0.62f * velFactor));
            // 高域の過剰ホワイトノイズを抑制（物理接触帯域 750..13200Hz）
            float lpCutoffHz = MathEx.Clamp(750.0f * (float)Math.Pow(13200.0 / 750.0, lpNorm), 400.0f, sampleRate * 0.40f);
            float lpAlpha = DspPrimitives.ComputeOnePoleAlpha(lpCutoffHz, sampleRate);
            float hpPole = (float)Math.Exp(-2.0 * Math.PI * 920.0 / Math.Max(8000, sampleRate));
            float noiseMix = MathEx.Lerp(0.18f, 0.62f, MathEx.Clamp01(velFactor * 0.55f + hard * 0.45f));
            float pulseMix = 1.0f - noiseMix * 0.65f;

            // 微小多点接触サブインパルス（3点、非周期分散＋独立符号）
            float sub1T = rng.Range(0.00010f, 0.00024f);
            float sub2T = rng.Range(0.00028f, 0.00052f);
            float sub3T = rng.Range(0.00056f, 0.00095f);
            float sub1A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.32f, 0.52f);
            float sub2A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.22f, 0.38f);
            float sub3A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.14f, 0.26f);
            float subW = MathEx.Clamp(primarySec * 0.72f, 0.00020f, 0.0014f);

            // 2段短遅延オールパスによる接触波分散（周波数間の位相過剰整列を自然に解消）
            int ap0Len = MathEx.Clamp((int)(0.00011f * sampleRate * rng.Range(0.85f, 1.15f)), 3, 16);
            int ap1Len = MathEx.Clamp((int)(0.00021f * sampleRate * rng.Range(0.85f, 1.15f)), 4, 24);
            Span<float> ap0 = stackalloc float[ap0Len];
            Span<float> ap1 = stackalloc float[ap1Len];
            ap0.Clear(); ap1.Clear();
            int i0 = 0, i1 = 0;
            float apG = MathEx.Lerp(0.38f, 0.56f, hard);

            float riseTau = MathEx.Clamp(primarySec * 0.45f, 0.00012f, 0.0008f);
            float tailTau = MathEx.Clamp(primarySec * 1.35f, 0.00045f, 0.0038f);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float pulse = 0f;
                // 非対称ヘルツ接触力 F(u) = u^1.5 (1-u)^2.2 の厳密解析微分（ゼロ平均・滑らか立ち上がり・非対称圧縮/解放）
                if (t < primarySec)
                {
                    float u = t / primarySec;
                    double dF = Math.Sqrt(u) * Math.Pow(1.0 - u, 1.2) * (1.5 - 3.7 * u) * 3.26;
                    pulse += (float)dF;
                }
                float dt1 = t - sub1T;
                if (dt1 > 0f && dt1 < subW)
                {
                    float u1 = dt1 / subW;
                    pulse += sub1A * (float)(Math.Sqrt(u1) * Math.Pow(1.0 - u1, 1.2) * (1.5 - 3.7 * u1) * 3.26);
                }
                float dt2 = t - sub2T;
                if (dt2 > 0f && dt2 < subW)
                {
                    float u2 = dt2 / subW;
                    pulse += sub2A * (float)(Math.Sqrt(u2) * Math.Pow(1.0 - u2, 1.2) * (1.5 - 3.7 * u2) * 3.26);
                }
                float dt3 = t - sub3T;
                if (dt3 > 0f && dt3 < subW)
                {
                    float u3 = dt3 / subW;
                    pulse += sub3A * (float)(Math.Sqrt(u3) * Math.Pow(1.0 - u3, 1.2) * (1.5 - 3.7 * u3) * 3.26);
                }

                float noise = rng.NextGaussian();
                lp += lpAlpha * (noise - lp);
                float hpNoise = lp - lpPrev * hpPole;
                lpPrev = lp;

                float env = (1.0f - (float)Math.Exp(-t / riseTau)) * (float)Math.Exp(-t / tailTau);
                float raw = (pulse * pulseMix + hpNoise * noiseMix * env) * 0.72f;

                float d0 = ap0[i0]; float y0 = -apG * raw + d0; ap0[i0] = raw + apG * y0; if (++i0 >= ap0Len) i0 = 0;
                float d1 = ap1[i1]; float y1 = -apG * y0 + d1; ap1[i1] = y0 + apG * y1; if (++i1 >= ap1Len) i1 = 0;

                float sample = y1 * gain;
                if (MathEx.IsFinite(sample))
                    buffer[startSample + i] += sample;
            }
        }

        private static void AddSoftPorousImpact(
            float[] buffer,
            int sampleRate,
            int startSample,
            BodyParams bodyA, MaterialDefinition defA,
            BodyParams bodyB, MaterialDefinition defB,
            float vn,
            float speedGain,
            float pairVisco,
            float pairPorosity,
            float pairGran,
            int seed)
        {
            int remaining = buffer.Length - startSample;
            if (remaining <= 16) return;

            var rng = new FastDeterministicRng(seed);
            float invSr = 1.0f / sampleRate;
            float sizeMin = Math.Max(0.004f, Math.Min(bodyA.GetEquivalentSize(), bodyB.GetEquivalentSize()));
            float sizeWeight = MathEx.Clamp((float)Math.Pow(sizeMin / 0.14f, 0.25), 0.35f, 1.45f);
            float elastomerA = defA.ElastomerScore;
            float elastomerB = defB.ElastomerScore;
            float elastomerFactor = Math.Max(elastomerA, elastomerB);

            // 1. 粘弾性低域サンプ（靴底の踏圧・クッション沈み込み）
            // 共振抑制 (resonanceSuppression) は箱・板鳴り抑止用であり、既に過減衰な粘弾性踏圧サンプは減衰させない
            if (pairVisco > 0.10f)
            {
                float thumpDur = MathEx.Lerp(0.016f, 0.044f, pairVisco) * MathEx.Clamp(sizeWeight, 0.75f, 1.25f);
                int len = Math.Min(remaining, Math.Max(16, (int)(thumpDur * sampleRate)));
                double fThump = MathEx.Clamp(MathEx.Lerp(175f, 68f, (float)Math.Sqrt(sizeWeight * 0.7f)) * MathEx.Lerp(0.85f, 1.18f, Math.Min(bodyA.Hardness, bodyB.Hardness)), 55f, 240f);
                double w = 2.0 * Math.PI * fThump;
                double qFactor = 1.15;
                double damp = w / (2.0 * qFactor);
                double dt = invSr;
                double qPos = 0.0, vPos = 0.0, lpAir = 0.0;
                double alphaAir = 1.0 - Math.Exp(-2.0 * Math.PI * MathEx.Lerp(950f, 340f, pairPorosity) * dt);
                float thumpGain = speedGain * sizeWeight * (0.48f + 0.58f * pairVisco + 0.45f * elastomerFactor);

                for (int i = 0; i < len; i++)
                {
                    float t = i * invSr;
                    double env = Math.Sin(Math.PI * Math.Min(1.0, t / Math.Max(0.0025, thumpDur * 0.38))) * Math.Exp(-t / Math.Max(0.004, thumpDur * 0.30));
                    double n = rng.NextGaussian();
                    lpAir += alphaAir * (n - lpAir);
                    double exc = (env * 1.10 + lpAir * env * 0.75) * w * w;
                    double acc = exc - 2.0 * damp * vPos - w * w * qPos;
                    vPos += acc * dt;
                    qPos += vPos * dt;
                    double sample = ((vPos / w) * 0.62 + lpAir * env * 0.24) * thumpGain;
                    if (!double.IsNaN(sample) && !double.IsInfinity(sample))
                        buffer[startSample + i] += MathEx.Clamp((float)sample, -0.85f, 0.85f);
                }
            }

            // 1b. 低気孔・高粘弾性（ゴム靴底・防振ゴム等）専用の弾性潰れ＋接地面ミクログリップ
            if (elastomerFactor > 0.05f)
            {
                float partnerPorosity = elastomerA >= elastomerB ? defB.Porosity : defA.Porosity;
                float firmContact = MathEx.Lerp(1.0f, 0.72f, partnerPorosity);
                float avgRough = MathEx.Clamp01((bodyA.Roughness + bodyB.Roughness) * 0.5f);
                float squishDur = MathEx.Lerp(0.018f, 0.036f, elastomerFactor) * MathEx.Clamp(sizeWeight, 0.75f, 1.25f);
                int sLen = Math.Min(remaining, Math.Max(16, (int)(squishDur * sampleRate)));
                double fBase = MathEx.Clamp(MathEx.Lerp(210f, 118f, (float)Math.Sqrt(sizeWeight * 0.75f)) * MathEx.Lerp(0.88f, 1.14f, Math.Min(bodyA.Hardness, bodyB.Hardness)), 95f, 260f);
                double dt = invSr;
                double qSq = 0.0, vSq = 0.0, lpCreep = 0.0;
                double alphaCreep = 1.0 - Math.Exp(-2.0 * Math.PI * 520.0 * dt);
                float squishGain = speedGain * sizeWeight * elastomerFactor * firmContact * MathEx.Clamp(0.75f + 0.55f * (vn / 2.5f), 0.65f, 1.75f);

                // ゴム接触パッチのラジアル膨張による非線形硬化（押し潰れ中盤で瞬間剛性上昇→粘弾性緩和）
                for (int i = 0; i < sLen; i++)
                {
                    float t = i * invSr;
                    float u = t / squishDur;
                    double fInst = fBase * (1.0 + 0.26 * Math.Sin(Math.PI * Math.Min(1.0, u * 1.45)));
                    double wSq = 2.0 * Math.PI * fInst;
                    double dampSq = wSq / (2.0 * 0.92);

                    double loadEnv = Math.Sin(Math.PI * Math.Min(1.0, u * 1.35)) * Math.Exp(-u * 2.8);
                    lpCreep += alphaCreep * (rng.NextGaussian() - lpCreep);
                    double exc = (loadEnv * 1.15 + lpCreep * loadEnv * 0.85) * wSq * wSq;
                    double acc = exc - 2.0 * dampSq * vSq - wSq * wSq * qSq;
                    vSq += acc * dt;
                    qSq += vSq * dt;

                    double sample = ((vSq / wSq) * 0.92 + lpCreep * loadEnv * 0.24) * squishGain;
                    if (!double.IsNaN(sample) && !double.IsInfinity(sample))
                        buffer[startSample + i] += MathEx.Clamp((float)sample, -0.85f, 0.85f);
                }

                // 接地面を潰れて広がる際の短いゴム・マイクログリップ擦れ（340〜1050Hz、非鈴音）
                float gripDur = MathEx.Lerp(0.012f, 0.024f, elastomerFactor);
                int gLen = Math.Min(remaining, Math.Max(12, (int)(gripDur * sampleRate)));
                double lpG1 = 0.0, lpG2 = 0.0, hpG = 0.0;
                double aGLp = 1.0 - Math.Exp(-2.0 * Math.PI * MathEx.Lerp(1050f, 640f, bodyA.Hardness) * dt);
                double aGHp = Math.Exp(-2.0 * Math.PI * 300.0 * dt);
                float gripGain = squishGain * 0.52f * (0.55f + 0.45f * avgRough);

                for (int i = 0; i < gLen; i++)
                {
                    float t = i * invSr;
                    float u = t / gripDur;
                    double env = Math.Sin(Math.PI * Math.Min(1.0, u * 1.8)) * Math.Exp(-u * 3.4);
                    double mod = 0.68 + 0.32 * Math.Sin(2.0 * Math.PI * 165.0 * t);
                    double x = rng.NextGaussian();
                    lpG1 += aGLp * (x - lpG1);
                    lpG2 += aGLp * (lpG1 - lpG2);
                    double bp = lpG2 - hpG;
                    hpG = aGHp * hpG + (1.0 - aGHp) * lpG2;
                    float sample = (float)(bp * env * mod * gripGain);
                    if (!float.IsNaN(sample) && !float.IsInfinity(sample))
                        buffer[startSample + i] += MathEx.Clamp(sample, -0.5f, 0.5f);
                }
            }

            // 2. 多孔質エア抜けパフ（布・土・芝の気孔透過ノイズ）
            if (pairPorosity > 0.22f)
            {
                float puffDur = MathEx.Lerp(0.018f, 0.056f, pairPorosity);
                int len = Math.Min(remaining, Math.Max(16, (int)(puffDur * sampleRate)));
                float fcPuff = MathEx.Clamp(MathEx.Lerp(1350f, 520f, pairVisco * 0.6f) * (defA.Id == MaterialId.FoliageLeaf || defB.Id == MaterialId.FoliageLeaf ? 1.65f : 1.0f), 320f, 3200f);
                double lp1 = 0.0, lp2 = 0.0, hp = 0.0;
                double aLp = 1.0 - Math.Exp(-2.0 * Math.PI * fcPuff * invSr);
                double aHp = Math.Exp(-2.0 * Math.PI * 85.0 * invSr);
                float puffGain = speedGain * (0.26f + 0.40f * pairPorosity) * sizeWeight;

                for (int i = 0; i < len; i++)
                {
                    float t = i * invSr;
                    float env = MathEx.Clamp01(t / 0.0028f) * (float)Math.Exp(-t / Math.Max(0.005f, puffDur * 0.35f));
                    double x = rng.NextGaussian();
                    lp1 += aLp * (x - lp1);
                    lp2 += aLp * (lp1 - lp2);
                    double y = lp2 - hp;
                    hp = aHp * hp + (1.0 - aHp) * lp2;
                    buffer[startSample + i] += (float)(y * env * puffGain);
                }
            }

            // 3. 粒状圧壊マイクロクラスタ（土砂のザクッ・落ち葉のカサッ）
            if (pairGran > 0.18f)
            {
                bool hasLeaf = defA.Id == MaterialId.FoliageLeaf || defB.Id == MaterialId.FoliageLeaf;
                float spanSec = MathEx.Lerp(0.016f, 0.052f, pairGran);
                int grainCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(10f, 34f, pairGran) * Math.Min(1.3f, 0.7f + 0.3f * sizeWeight)), 8, 36);
                float grainBaseGain = speedGain * (0.20f + 0.34f * pairGran) * MathEx.Clamp(vn / 2.2f, 0.35f, 1.6f);

                for (int g = 0; g < grainCount; g++)
                {
                    float u = (float)g / grainCount;
                    float delay = (float)Math.Pow(u, 1.35) * spanSec + rng.Range(0f, 0.003f);
                    int gStart = startSample + (int)(delay * sampleRate);
                    if (gStart >= buffer.Length - 16) continue;

                    float gCenterHz = hasLeaf ? rng.Range(850f, 4200f) : rng.Range(450f, 2600f);
                    float gQ = hasLeaf ? rng.Range(0.95f, 1.9f) : rng.Range(1.1f, 2.3f);
                    float gDur = rng.Range(0.0022f, hasLeaf ? 0.0075f : 0.0052f);
                    int gLen = Math.Min(buffer.Length - gStart, Math.Max(6, (int)(gDur * sampleRate)));

                    double w0 = 2.0 * Math.PI * Math.Min(sampleRate * 0.42f, gCenterHz) / sampleRate;
                    double cosW = Math.Cos(w0);
                    double alpha = Math.Sin(w0) / (2.0 * gQ);
                    double a0 = 1.0 + alpha;
                    double b0 = alpha / a0, b2 = -alpha / a0, a1 = (-2.0 * cosW) / a0, a2 = (1.0 - alpha) / a0;
                    double z1 = 0.0, z2 = 0.0;
                    float gAmp = grainBaseGain * rng.Range(0.45f, 1.20f) * (float)Math.Exp(-u * 1.9);

                    for (int k = 0; k < gLen; k++)
                    {
                        float env = (float)Math.Sin(Math.PI * k / Math.Max(1, gLen - 1));
                        double exc = rng.NextGaussian() * env;
                        double y = b0 * exc + z1;
                        z1 = -a1 * y + z2;
                        z2 = b2 * exc - a2 * y;
                        buffer[gStart + k] += (float)(y * gAmp);
                    }
                }
            }
        }
    }
}
