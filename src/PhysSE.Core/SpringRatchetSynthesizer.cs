using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 弾性バネ・ラチェット機構 (SpringRatchet) の物理ベース決定論的合成器。
    /// - ラチェット歯車 (RatchetMix): サイン波ビープを廃止し、実物理 ModalSynthesizer (鋼鉄爪×真鍮/鋼鉄歯車筐体) の
    ///   高減衰クリック列で重厚な機械式「カリカリ・ジジジ」を合成する。
    /// - 金属コイルバネ (SpringMix): 高次倍音が先行する分散チャープ＋非調和金属共鳴（「ビヨーン・ボィン」）＋
    ///   広帯域金属弾きアタックで自然なバネ感を合成する。
    /// - 摺動摩擦 (FrictionMix): 実物理 FrictionSynthesizer による軸・ゼンマイ擦れ。
    /// </summary>
    public static class SpringRatchetSynthesizer
    {
        private const float DenormalGuard = 1e-24f;

        private static readonly float[] CoilModeRatios = { 1.00f, 1.54f, 2.31f, 3.18f, 4.42f, 5.87f, 7.65f, 9.80f };
        private static readonly float[] CoilModeWeights = { 1.00f, 0.72f, 0.58f, 0.44f, 0.34f, 0.24f, 0.16f, 0.11f };

        public static void Synthesize(
            float[] monoBuffer,
            int sampleRate,
            SpringRatchetParams parameters,
            int seed,
            float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            SpringRatchetParams p = parameters ?? new SpringRatchetParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            float coilMm = MathEx.Clamp(MathEx.Sanitize(p.CoilSizeMm, 28f), 4f, 250f);
            float tension = MathEx.Clamp01(MathEx.Sanitize(p.Tension, 0.55f));
            float rateStart = MathEx.Clamp(MathEx.Sanitize(p.TeethRateStartHz, 18f), 0f, 180f);
            float rateEnd = MathEx.Clamp(MathEx.Sanitize(p.TeethRateEndHz, 10f), 0f, 180f);

            float ratchetMix = MathEx.Clamp01(MathEx.Sanitize(p.RatchetMix, 1.0f));
            float springMix = MathEx.Clamp01(MathEx.Sanitize(p.SpringMix, 0.5f));
            float frictionMix = MathEx.Clamp01(MathEx.Sanitize(p.FrictionMix, 0.35f));

            if (ratchetMix <= 1e-4f && springMix <= 1e-4f && frictionMix <= 1e-4f) return;

            int n = monoBuffer.Length;
            float invSr = 1.0f / sr;
            float durationSec = n * invSr;

            float baseCoilHz = MathEx.Clamp((4800f / coilMm) * (0.72f + 0.65f * tension), 65f, 1400f);

            // 1. 実物理 ModalSynthesizer による機械式ラチェット歯車クリック列（ネジ巻き・ダイヤル）
            if (ratchetMix > 1e-4f && (rateStart > 0.1f || rateEnd > 0.1f))
            {
                var ratchetRng = new DeterministicRng(unchecked(seed ^ 0x2F9C41E7));
                float tCur = 0.015f;
                int clickIdx = 0;
                int maxClicks = Math.Min(400, Math.Max(8, (int)(Math.Max(rateStart, rateEnd) * durationSec * 1.6f) + 16));

                // 歯車の爪(鋼鉄) × ゼンマイ筐体(鋼鉄/真鍮)の実寸モデル
                float pawlSize = MathEx.Clamp(coilMm * 0.00075f, 0.012f, 0.055f);
                float housingSize = MathEx.Clamp(coilMm * 0.0032f, 0.045f, 0.22f);

                var pawlBody = new BodyParams
                {
                    Material = MaterialId.Steel,
                    Shape = ShapeKind.Box,
                    Size = pawlSize,
                    Hardness = 0.90f,
                    Resonance = 0.12f,
                    Roughness = 0.35f
                };
                var housingBody = new BodyParams
                {
                    Material = MaterialId.Steel,
                    Shape = ShapeKind.Cylinder,
                    Size = housingSize,
                    Hardness = 0.85f,
                    Resonance = 0.16f,
                    Roughness = 0.40f,
                    IsStatic = true
                };

                // 強い共鳴抑制でキンキン鳴らさず、歯が噛み合う乾いた重厚クリックにする
                float effSup = MathEx.Clamp01(Math.Max(resSup, 0.82f));

                while (tCur < durationSec - 0.025f && clickIdx < maxClicks)
                {
                    float u = durationSec > 1e-5f ? MathEx.Clamp01(tCur / durationSec) : 0f;
                    // 指で回す 2 ストローク感（前半で巻いて少し緩み、後半でもう一度巻く）
                    float strokeEnv = 0.65f + 0.35f * (float)Math.Sin(Math.PI * 2.0 * u * 1.15f);
                    float instRate = MathEx.Lerp(rateStart, rateEnd, u) * MathEx.Clamp(strokeEnv, 0.45f, 1.15f);
                    float safeRate = Math.Max(2.0f, instRate);

                    float clickAmp = ratchetRng.Range(0.75f, 1.15f) * (0.72f + 0.38f * u) * ratchetMix;
                    var ev = new ImpactEvent(tCur, Vec3.Zero, Vec3.UnitY, 2.2f * clickAmp, 0.45f, 0.65f * clickAmp);
                    ModalSynthesizer.SynthesizeImpactPair(monoBuffer, sr, ev, pawlBody, housingBody, seed + clickIdx * 97, effSup);

                    float dt = (1.0f / safeRate) * ratchetRng.Range(0.93f, 1.07f);
                    tCur += Math.Max(0.012f, dt);
                    clickIdx++;
                }
            }

            // 2. 金属コイルバネの分散チャープ共鳴（「ビヨーン・ボィン」）
            if (springMix > 1e-4f)
            {
                var springRng = new DeterministicRng(unchecked(seed ^ 0x6B4D29A5));
                bool isStandaloneSpring = ratchetMix < 0.05f || (rateStart <= 0.1f && rateEnd <= 0.1f);
                int springStart = isStandaloneSpring ? Math.Min(n / 16, (int)(0.012f * sr)) : Math.Min(n / 4, (int)(0.02f * sr));
                int springLen = n - springStart;
                if (springLen > 16)
                {
                    // 単体バネの冒頭に本物の鋼鉄弾き衝撃を重ねて重厚感と立ち上がりの実在感を出す
                    if (isStandaloneSpring)
                    {
                        var springHitA = new BodyParams { Material = MaterialId.Steel, Shape = ShapeKind.Cylinder, Size = MathEx.Clamp(coilMm * 0.0018f, 0.02f, 0.16f), Hardness = 0.85f, Resonance = 0.25f };
                        var springHitB = new BodyParams { Material = MaterialId.Steel, Shape = ShapeKind.Plate, Size = 0.18f, Hardness = 0.80f, Resonance = 0.20f, IsStatic = true };
                        var hitEv = new ImpactEvent(springStart * invSr, Vec3.Zero, Vec3.UnitY, 3.0f * springMix, 0.2f, 0.75f * springMix);
                        ModalSynthesizer.SynthesizeImpactPair(monoBuffer, sr, hitEv, springHitA, springHitB, seed + 551, MathEx.Clamp01(Math.Max(resSup, 0.68f)));
                    }

                    SynthesizeDispersiveSpring(
                        monoBuffer, sr, springStart, springLen,
                        baseCoilHz, tension, isStandaloneSpring ? 1.0f : 0.28f,
                        springMix, resSup, springRng);
                }
            }

            // 3. ゼンマイ軸の金属摺動摩擦（実物理 FrictionSynthesizer）
            if (frictionMix > 1e-4f && (rateStart > 0.1f || rateEnd > 0.1f))
            {
                var shaftA = new BodyParams { Material = MaterialId.Steel, Shape = ShapeKind.Cylinder, Size = 0.04f, Hardness = 0.82f, Resonance = 0.12f, Roughness = 0.55f };
                var shaftB = new BodyParams { Material = MaterialId.Steel, Shape = ShapeKind.Box, Size = 0.10f, Hardness = 0.82f, Resonance = 0.12f, Roughness = 0.55f, IsStatic = true };
                var fev = new FrictionEvent(0.015f, Math.Max(0.05f, durationSec - 0.04f), Vec3.Zero, Vec3.Zero, 0.95f, 0.42f * frictionMix);
                FrictionSynthesizer.SynthesizeFriction(monoBuffer, sr, fev, shaftA, shaftB, seed + 881, MathEx.Clamp01(Math.Max(resSup, 0.75f)));
            }

            // DC 除去
            float dcAlpha = ComputeOnePoleAlpha(22f, sr);
            float dcState = 0f;
            for (int i = 0; i < n; i++)
            {
                float s = monoBuffer[i];
                dcState += dcAlpha * (s - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                monoBuffer[i] = MathEx.IsFinite(s - dcState) ? (s - dcState) : 0f;
            }
        }

        private static void SynthesizeDispersiveSpring(
            float[] buffer,
            int sr,
            int startIdx,
            int len,
            float baseHz,
            float tension,
            float scale,
            float springMix,
            float resSup,
            DeterministicRng rng)
        {
            float invSr = 1.0f / sr;
            int modeCount = CoilModeRatios.Length;
            float[] phases = new float[modeCount];
            float[] freqs = new float[modeCount];
            float[] decays = new float[modeCount];
            float[] modeDelays = new float[modeCount];

            float baseDecay = MathEx.Lerp(0.82f, 0.30f, tension) * MathEx.Lerp(1.0f, 0.40f, resSup);
            float pitchBendDepth = MathEx.Lerp(0.28f, 0.09f, tension);
            float wobbleHz = MathEx.Clamp(baseHz * 0.075f, 5.5f, 19.0f);

            for (int m = 0; m < modeCount; m++)
            {
                freqs[m] = MathEx.Clamp(baseHz * CoilModeRatios[m] * rng.Range(0.985f, 1.015f), 40f, sr * 0.42f);
                decays[m] = baseDecay / (float)Math.Pow(CoilModeRatios[m], 0.65);
                modeDelays[m] = (modeCount - 1 - m) * 0.0012f;
                phases[m] = rng.Range(0f, 0.6f);
            }

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float bend = 1.0f + pitchBendDepth * (float)Math.Exp(-t / 0.055f)
                           + 0.045f * (float)Math.Sin(2.0 * Math.PI * wobbleHz * t) * (float)Math.Exp(-t / (baseDecay * 0.9f));

                float sum = 0f;
                for (int m = 0; m < modeCount; m++)
                {
                    float tm = t - modeDelays[m];
                    if (tm < 0f) continue;
                    float env = (tm < 0.0012f ? tm / 0.0012f : 1.0f) * (float)Math.Exp(-tm / decays[m]);
                    if (env < 1e-5f) continue;

                    phases[m] += 2.0f * (float)Math.PI * freqs[m] * bend * invSr;
                    if (phases[m] > 6.2831853f) phases[m] -= 6.2831853f;
                    sum += (float)Math.Sin(phases[m]) * env * CoilModeWeights[m];
                }

                float s = sum * 0.30f * scale * springMix;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ComputeOnePoleAlpha(float cutoffHz, int sampleRate)
        {
            double alpha = 1.0 - Math.Exp(-2.0 * Math.PI * cutoffHz / Math.Max(1, sampleRate));
            return MathEx.Clamp((float)alpha, 1e-5f, 0.9999f);
        }
    }
}
