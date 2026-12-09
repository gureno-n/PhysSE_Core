using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 8 種の原子音響プリミティブから構成される <see cref="AtomicRecipe"/> を
    /// ミリ秒オーダー・ゼロ GC ループで決定論的に波形合成する汎用インタプリタ。
    /// </summary>
    public static class AtomicRecipeSynthesizer
    {
        private const float TwoPi = (float)(2.0 * Math.PI);
        private const float DenormalGuard = DspPrimitives.DenormalGuard;
        public const int MaxLayers = 64;
        private const int MaxActiveGrains = 16;
        public const float RailSlideMinDurationSec = 0.012f;
        public const float RailSlideMaxDurationSec = 0.450f;
        public const float RatchetMaxRateHz = 125.0f;
        public const int RatchetMaxEvents = 360;

        // 12 モード物理周波数比テーブル（調和 / 板・木 / 緻密金属・鋼刃・鉄棒クラスタ）
        private static readonly float[] HarmonicRatios = { 1.0f, 2.0f, 3.0f, 4.0f, 5.0f, 6.0f, 7.0f, 8.0f, 9.0f, 10.0f, 11.0f, 12.0f };
        private static readonly float[] PlateRatios = { 1.0f, 1.58f, 2.18f, 2.76f, 3.41f, 4.12f, 4.78f, 5.52f, 6.22f, 7.04f, 7.85f, 8.92f };
        private static readonly float[] MetallicRatios = { 1.000f, 1.078f, 1.158f, 1.482f, 1.835f, 2.290f, 2.756f, 3.314f, 4.180f, 5.404f, 6.890f, 8.933f };
        // 実録剣抜刀(0129)の固定鋼刃クラスタ比（4.8kHz 付近の密なダブレット群＋2.2kHz 副クラスタ）
        private static readonly float[] BladeClusterRatios = { 0.455f, 0.484f, 0.798f, 0.907f, 1.000f, 1.079f, 1.158f, 1.234f, 1.385f, 1.620f };

        private struct GrainVoice
        {
            public bool Active;
            public int Age;
            public int Length;
            public float Phase;
            public float PhaseInc;
            public float Amp;
            public float DecayRate;
            public float NoiseMix;
            public float PanL;
            public float PanR;
            public SvfFilter Filter;
        }

        public static float EstimateDurationSec(AtomicRecipe recipe)
        {
            if (recipe == null) return 0.5f;
            float tempo = MathEx.Clamp(MathEx.Sanitize(recipe.TempoScale, 1.0f), 0.25f, 4.0f);

            if (recipe.DurationSec > 0.02f)
                return MathEx.Clamp(MathEx.Sanitize(recipe.DurationSec, 1.0f), 0.05f, 30.0f);

            float maxEnd = 0.20f;
            if (recipe.Layers != null)
            {
                int count = Math.Min(recipe.Layers.Count, MaxLayers);
                for (int i = 0; i < count; i++)
                {
                    var layer = recipe.Layers[i];
                    if (layer == null) continue;
                    float t0 = Math.Max(0f, MathEx.Sanitize(layer.TimeSec, 0f)) / tempo;
                    float dur = Math.Max(0.008f, MathEx.Sanitize(layer.DurationSec, 0.25f)) / tempo;
                    if (layer.Kind == AtomicPrimitiveKind.RailSlide)
                        dur = MathEx.Clamp(dur, RailSlideMinDurationSec, RailSlideMaxDurationSec);
                    float tail = layer.Kind == AtomicPrimitiveKind.ModalBody
                        ? MathEx.Clamp(MathEx.Sanitize(layer.DecayMs, 80f) * 0.0045f, 0.03f, 2.5f)
                        : (layer.Kind == AtomicPrimitiveKind.MaterialImpact
                            ? 0.65f
                            : (layer.Kind == AtomicPrimitiveKind.MaterialFriction
                                ? 0.35f
                                : (layer.Kind == AtomicPrimitiveKind.CoilSpring
                                    ? MathEx.Clamp(MathEx.Sanitize(layer.DecayMs, 350f) * 0.0045f, 0.08f, 2.5f)
                                    : (layer.Kind == AtomicPrimitiveKind.RatchetTrain
                                        ? 0.22f
                                        : (layer.Kind == AtomicPrimitiveKind.MechLatch
                                            ? MathEx.Clamp(MathEx.Sanitize(layer.DecayMs, 28f) * 0.006f, 0.05f, 0.45f)
                                            : (layer.Kind == AtomicPrimitiveKind.ShockPulse
                                                ? MathEx.Clamp(MathEx.Sanitize(layer.DecayMs, 80f) * 0.003f, 0.02f, 1.0f)
                                                : 0.06f))))));
                    float end = t0 + dur + tail;
                    if (end > maxEnd) maxEnd = end;
                }
            }

            if (recipe.Cavity != null && recipe.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
            {
                maxEnd += CavityResonator.EstimateTailSec(recipe.Cavity, 0f);
            }

            return MathEx.Clamp(maxEnd + 0.05f, 0.15f, 30.0f);
        }

        /// <summary>
        /// インターリーブ配列（1ch または 2ch）へ全原子レイヤーを加算合成し、DC 除去と任意空洞共鳴を適用する。
        /// </summary>
        public static void Synthesize(float[] interleavedBuffer, int channels, int sampleRate, AtomicRecipe recipe)
        {
            if (interleavedBuffer == null || interleavedBuffer.Length == 0 || recipe == null) return;
            int ch = channels <= 1 ? 1 : 2;
            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            int totalFrames = interleavedBuffer.Length / ch;
            if (totalFrames <= 0) return;

            float tempo = MathEx.Clamp(MathEx.Sanitize(recipe.TempoScale, 1.0f), 0.25f, 4.0f);
            float pitchScale = MathEx.Clamp(MathEx.Sanitize(recipe.PitchScale, 1.0f), 0.25f, 4.0f);
            int baseSeed = recipe.Seed;

            List<AtomicLayer> layers = recipe.Layers;
            if (layers != null && layers.Count > 0)
            {
                int count = Math.Min(layers.Count, MaxLayers);
                for (int i = 0; i < count; i++)
                {
                    var layer = layers[i];
                    if (layer == null) continue;

                    float gain = MathEx.Clamp(MathEx.Sanitize(layer.Gain, 0.8f), 0f, 3.0f);
                    if (gain <= 1e-4f) continue;

                    double tSec = Math.Max(0.0, MathEx.Sanitize(layer.TimeSec, 0f)) / tempo;
                    double totalSec = (double)totalFrames / sr;
                    if (tSec >= totalSec) continue;
                    long startFrame64 = (long)(tSec * sr);
                    if (startFrame64 < 0 || startFrame64 >= totalFrames) continue;
                    int startFrame = (int)startFrame64;

                    double durSec = Math.Max(0.005, MathEx.Sanitize(layer.DurationSec, 0.25f)) / tempo;
                    if (layer.Kind == AtomicPrimitiveKind.RailSlide)
                        durSec = Math.Max(RailSlideMinDurationSec, Math.Min(RailSlideMaxDurationSec, durSec));
                    long durFrames64 = Math.Max(8L, Math.Min((long)totalFrames, (long)Math.Ceiling(durSec * sr)));
                    int durFrames = (int)durFrames64;

                    float pan = MathEx.Clamp(MathEx.Sanitize(layer.Pan, 0f), -1f, 1f);
                    float panAngle = (pan + 1.0f) * 0.25f * (float)Math.PI; // 0..pi/2
                    float panL = ch == 2 ? (float)Math.Cos(panAngle) : 1.0f;
                    float panR = ch == 2 ? (float)Math.Sin(panAngle) : 1.0f;

                    var rng = new FastDeterministicRng(baseSeed ^ unchecked(i * 16777619 + 0x51F15E));

                    switch (layer.Kind)
                    {
                        case AtomicPrimitiveKind.HardClick:
                            RenderHardClick(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.ModalBody:
                            RenderModalBody(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.FrictionSlide:
                            RenderFrictionSlide(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.VortexTone:
                            RenderVortexTone(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.ShockPulse:
                            RenderShockPulse(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.BubbleChirp:
                            RenderBubbleChirp(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.GrainBurst:
                            RenderGrainBurst(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, tempo, ref rng);
                            break;
                        case AtomicPrimitiveKind.TonalOsc:
                            RenderTonalOsc(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.MaterialImpact:
                            RenderMaterialImpact(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, baseSeed ^ unchecked(i * 9187 + 13));
                            break;
                        case AtomicPrimitiveKind.MaterialFriction:
                            RenderMaterialFriction(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, baseSeed ^ unchecked(i * 9187 + 29));
                            break;
                        case AtomicPrimitiveKind.MechLatch:
                            RenderMechLatch(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.RailSlide:
                            RenderRailSlide(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                            break;
                        case AtomicPrimitiveKind.RatchetTrain:
                            RenderRatchetTrain(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, tempo, baseSeed ^ unchecked(i * 9187 + 43));
                            break;
                        case AtomicPrimitiveKind.CoilSpring:
                            RenderCoilSpring(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, baseSeed ^ unchecked(i * 9187 + 59), ref rng);
                            break;
                    }
                }
            }

            // 1D 空洞共鳴（指定時のみ）
            if (recipe.Cavity != null && recipe.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
            {
                if (ch == 1)
                {
                    CavityResonator.ApplyInPlace(interleavedBuffer, sr, recipe.Cavity, 0f);
                }
                else
                {
                    var resL = new CavityResonator(recipe.Cavity, sr, 0f);
                    var resR = new CavityResonator(recipe.Cavity, sr, 0f);
                    for (int f = 0; f < totalFrames; f++)
                    {
                        int idx = f * 2;
                        interleavedBuffer[idx] = resL.ProcessSample(interleavedBuffer[idx]);
                        interleavedBuffer[idx + 1] = resR.ProcessSample(interleavedBuffer[idx + 1]);
                    }
                }
            }

            // チャンネル毎の 20Hz DC ブロッカー
            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(20f, sr);
            float dcL = 0f, dcR = 0f;
            if (ch == 1)
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    float s = interleavedBuffer[f];
                    dcL += dcAlpha * (s - dcL);
                    if (Math.Abs(dcL) < DenormalGuard) dcL = 0f;
                    float o = s - dcL;
                    interleavedBuffer[f] = MathEx.IsFinite(o) ? o : 0f;
                }
            }
            else
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    int idx = f * 2;
                    float sL = interleavedBuffer[idx];
                    float sR = interleavedBuffer[idx + 1];
                    dcL += dcAlpha * (sL - dcL);
                    dcR += dcAlpha * (sR - dcR);
                    if (Math.Abs(dcL) < DenormalGuard) dcL = 0f;
                    if (Math.Abs(dcR) < DenormalGuard) dcR = 0f;
                    float oL = sL - dcL;
                    float oR = sR - dcR;
                    interleavedBuffer[idx] = MathEx.IsFinite(oL) ? oL : 0f;
                    interleavedBuffer[idx + 1] = MathEx.IsFinite(oR) ? oR : 0f;
                }
            }
        }

        // =====================================================================
        // 1. HardClick: 超短トランジェント（スイッチ・ラッチ・火花・歯噛み）
        // =====================================================================
        private static void RenderHardClick(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float f0 = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 4500f) * pitchScale, sr);
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 2.2f), 0.35f, 35.0f);
            float q = MathEx.Clamp(MathEx.Sanitize(p.Q, 1.8f), 0.4f, 18.0f);
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.5f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.15f));

            int maxLen = Math.Min(totalFrames - startFrame, Math.Max(durFrames, (int)(decayMs * 0.006f * sr) + 16));
            float decayRate = 1.0f / Math.Max(1.0f, decayMs * 0.001f * sr);

            var bp = new SvfFilter();
            bp.SetCoefficients(f0, q, sr);
            var hp = new SvfFilter();
            hp.SetCoefficients(Math.Min(f0 * 0.45f, sr * 0.4f), 0.707f, sr);

            float phase1 = 0f, phase2 = 0f;
            float inc1 = TwoPi * f0 / sr;
            float inc2 = TwoPi * Math.Min(f0 * 1.73f, sr * 0.44f) / sr;
            float toneMix = (1.0f - rough) * 0.55f;

            for (int i = 0; i < maxLen; i++)
            {
                float env = (float)Math.Exp(-i * decayRate);
                if (i < 4) env *= (i + 1) * 0.25f;

                float impulse = i == 0 ? 1.8f : (i == 1 ? -1.1f : 0f);
                float noise = rng.NextGaussian();
                float bpOut = bp.ProcessBandPass(noise + impulse);
                float crisp = hp.ProcessHighPass(noise * 0.5f);

                float ring = ((float)Math.Sin(phase1) + 0.5f * (float)Math.Sin(phase2)) * (float)Math.Exp(-i * decayRate * 0.7f);
                phase1 += inc1;
                phase2 += inc2;

                float s = (bpOut * 0.85f + crisp * rough * 0.45f + ring * toneMix) * env;
                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 4.0f);

                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 2. ModalBody: 6 モード減衰共鳴体（金属・木・ガラス・結晶・鐘）
        // =====================================================================
        private static void RenderModalBody(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 440f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 180f), 6.0f, 4000f);
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 2.0f), 0.3f, 200f);
            float inharm = MathEx.Clamp01(MathEx.Sanitize(p.Inharmonicity, 0.35f));
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.25f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.0f));
            float modRate = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 0f), 0f, 80f);
            float modDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0f));

            int tailFrames = (int)(decayMs * 0.0045f * sr);
            int len = Math.Min(totalFrames - startFrame, Math.Max(durFrames, tailFrames));
            int attackFrames = Math.Max(2, (int)(attackMs * 0.001f * sr));
            float invLen = 1.0f / Math.Max(1, len - 1);

            const int modeCount = 12;
            Span<float> ratios = stackalloc float[modeCount];
            Span<float> phases = stackalloc float[modeCount];
            Span<float> modeAmps = stackalloc float[modeCount];
            Span<float> modeDecays = stackalloc float[modeCount];

            float ampSum = 0f;
            for (int m = 0; m < modeCount; m++)
            {
                float r = inharm < 0.5f
                    ? MathEx.Lerp(HarmonicRatios[m], PlateRatios[m], inharm * 2.0f)
                    : MathEx.Lerp(PlateRatios[m], MetallicRatios[m], (inharm - 0.5f) * 2.0f);
                // 微小な個体差デチューン
                ratios[m] = r * (1.0f + (rng.NextFloat() - 0.5f) * 0.012f * (m > 0 ? 1f : 0f));
                phases[m] = rng.NextFloat() * TwoPi * (m > 0 ? 0.15f : 0f);
                modeAmps[m] = (float)(1.0 / Math.Pow(m + 1, inharm > 0.7f ? 0.52 : 0.78));
                ampSum += modeAmps[m];
                float tauSec = Math.Max(0.004f, (decayMs * 0.001f) / (1.0f + m * (inharm > 0.7f ? 0.16f : 0.36f)));
                modeDecays[m] = 1.0f / (tauSec * sr);
            }
            float normAmp = 1.0f / Math.Max(0.1f, ampSum);

            // 打撃トランジェント用フィルタ
            var strikeFilter = new SvfFilter();
            strikeFilter.SetCoefficients(Math.Min(fStart * 2.8f, sr * 0.42f), 1.4f, sr);
            int strikeLen = Math.Max(8, Math.Min(attackFrames * 3, (int)(0.015f * sr)));

            float modPhase = 0f;
            float modInc = TwoPi * modRate / sr;
            bool hasGlide = Math.Abs(fEnd - fStart) > 0.5f;
            float logRatio = hasGlide ? (float)Math.Log(fEnd / fStart) : 0f;
            float nyquistGuard = sr * 0.44f;

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                float fCur = hasGlide ? fStart * (float)Math.Exp(logRatio * u) : fStart;
                float att = i < attackFrames ? 0.5f * (1.0f - (float)Math.Cos(Math.PI * i / attackFrames)) : 1.0f;

                float sum = 0f;
                for (int m = 0; m < modeCount; m++)
                {
                    float fm = fCur * ratios[m];
                    if (fm >= nyquistGuard) continue;
                    phases[m] += TwoPi * fm / sr;
                    if (phases[m] > TwoPi) phases[m] -= TwoPi;
                    float envM = (float)Math.Exp(-i * modeDecays[m]);
                    sum += (float)Math.Sin(phases[m]) * modeAmps[m] * envM;
                }
                sum *= normAmp * att;

                // 打撃接触ノイズ
                if (i < strikeLen && rough > 0.01f)
                {
                    float sEnv = (float)Math.Sin(Math.PI * i / strikeLen);
                    float strikeNoise = strikeFilter.ProcessBandPass(rng.NextGaussian());
                    sum += strikeNoise * sEnv * rough * 0.45f;
                }

                if (modRate > 0.05f && modDepth > 0.005f)
                {
                    float am = 1.0f - modDepth * 0.5f * (1.0f - (float)Math.Sin(modPhase));
                    sum *= am;
                    modPhase += modInc;
                }

                if (drive > 0.01f) sum = SoftSaturate(sum, 1.0f + drive * 3.5f);

                // 末尾クリック防止フェード
                int rem = len - 1 - i;
                if (rem < 64) sum *= rem / 64.0f;

                AddSample(buf, ch, startFrame + i, sum * gain, panL, panR);
            }
        }

        // =====================================================================
        // 3. FrictionSlide: 実録固体物理に基づく3モード摩擦合成
        //   - Regime A (inharmonicity >= 0.65): 固定10モード高Q鋼刃クラスタ励振（剣の抜刀・刃物擦れ）
        //   - Regime B (q >= 4.0): Helmholtz 自励スティックスリップ（鉄門・錆蝶番・木戸のギィ軋み）
        //   - Regime C (その他): 広帯域スイープ摩擦（布・紙・ジッパー）
        // =====================================================================
        private static void RenderFrictionSlide(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 900f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float q = MathEx.Clamp(MathEx.Sanitize(p.Q, 4.5f), 0.5f, 32.0f);
            float inharm = MathEx.Clamp01(MathEx.Sanitize(p.Inharmonicity, 0.25f));
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.45f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.1f));
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 18f), 1f, 500f);
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 40f), 4f, 1500f);
            float modRate = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 3.5f), 0f, 180f);
            float modDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, rough * 0.55f));

            if (inharm >= 0.65f)
            {
                RenderFixedBladeScrape(buf, ch, totalFrames, sr, startFrame, durFrames, fStart, fEnd, q, rough, drive, attackMs, decayMs, gain, panL, panR, ref rng);
                return;
            }

            // Regime B: 滑らかな広帯域摩擦（布・紙・皮などの柔らかい擦れ。非物理なサイレン発振を防ぐため Q を 2.6 以下に物理制限）
            q = MathEx.Clamp(q, 0.5f, 2.6f);
            int len = Math.Min(totalFrames - startFrame, durFrames);
            int attFrames = Math.Max(4, Math.Min(len / 2, (int)(attackMs * 0.001f * sr)));
            int relFrames = Math.Max(8, Math.Min(len / 2, (int)(decayMs * 0.001f * sr)));
            float invLen = 1.0f / Math.Max(1, len - 1);
            float logRatio = (float)Math.Log(fEnd / fStart);

            var pink = new PinkNoiseFilter();
            var svf1 = new SvfFilter();
            var svf2 = new SvfFilter();
            var gritLpf = new SvfFilter();
            gritLpf.SetCoefficients(MathEx.Clamp(16f + rough * 90f, 10f, 150f), 0.707f, sr);

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                float fCur = fStart * (float)Math.Exp(logRatio * u);
                if ((i & 31) == 0)
                {
                    svf1.SetCoefficients(fCur, q, sr);
                    svf2.SetCoefficients(ClampFreq(fCur * 1.63f, sr), Math.Max(0.8f, q * 0.72f), sr);
                }

                float w = rng.NextGaussian();
                float exc = pink.Process(w) * 1.5f + w * (0.25f + rough * 0.45f);
                float grit = 0.65f + 0.50f * Math.Abs(gritLpf.ProcessLowPass(rng.NextGaussian()));
                float res = svf1.ProcessBandPass(exc) * 0.75f + svf2.ProcessBandPass(exc) * 0.45f;
                float env = ComputeTrapezoidEnv(i, len, attFrames, relFrames);
                float s = res * grit * env * 0.65f;
                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 3.2f);
                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // Regime A: 固定10モード高Q鋼刃クラスタ励振（剣の抜刀・刃物の石擦れ）
        // 実録(0129)の解析結果に基づき、周波数をスイープさせず固定鋼モード群の結合重みだけを滑らかに遷移させる
        private static void RenderFixedBladeScrape(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            float fAnchor, float fTip, float q, float rough, float drive, float attackMs, float decayMs,
            float gain, float panL, float panR, ref FastDeterministicRng rng)
        {
            const int modeCount = 10;
            int tailFrames = Math.Min((int)(decayMs * 0.0025f * sr), (int)(0.45f * sr));
            int len = Math.Min(totalFrames - startFrame, durFrames + tailFrames);
            int activeLen = Math.Min(len, durFrames);
            int attFrames = Math.Max(4, Math.Min(activeLen / 2, (int)(attackMs * 0.001f * sr)));
            int relFrames = Math.Max(8, Math.Min(activeLen / 2, (int)(Math.Min(decayMs, 120f) * 0.001f * sr)));
            float invActive = 1.0f / Math.Max(1, activeLen - 1);

            Span<SvfFilter> modes = stackalloc SvfFilter[modeCount];
            Span<float> modePos = stackalloc float[modeCount];
            Span<float> modeGain = stackalloc float[modeCount];

            // 基準周波数 fAnchor を中心とした固定10モード（SVF 安全上限 Q=36 の範囲内でモード間減衰差を維持）
            float baseQ = MathEx.Clamp(q * 1.15f + 10.0f, 10f, 26f);
            float tipScale = MathEx.Clamp(fTip / Math.Max(100f, fAnchor), 0.7f, 1.6f);
            for (int m = 0; m < modeCount; m++)
            {
                float ratio = BladeClusterRatios[m];
                if (m >= 7) ratio *= MathEx.Lerp(1.0f, tipScale, 0.55f);
                float fm = ClampFreq(fAnchor * ratio * (1.0f + (rng.NextFloat() - 0.5f) * 0.014f), sr);
                float qm = MathEx.Clamp(baseQ * (0.68f + 0.65f * rng.NextFloat()), 8f, 36f);
                modes[m] = new SvfFilter();
                modes[m].SetCoefficients(fm, qm, sr);
                // 刃の根元(0.0)→切っ先(1.0)への空間的結合位置
                modePos[m] = (float)m / (modeCount - 1);
                modeGain[m] = m >= 3 && m <= 7 ? 1.15f : 0.72f;
            }

            var hpScrape = new SvfFilter();
            hpScrape.SetCoefficients(MathEx.Clamp(fAnchor * 0.38f, 600f, 3200f), 0.707f, sr);
            var bpScrape = new SvfFilter();
            bpScrape.SetCoefficients(ClampFreq(fAnchor * 1.08f, sr), 1.35f, sr);
            var microEnvLpf = new SvfFilter();
            microEnvLpf.SetCoefficients(32f, 0.707f, sr);

            // 48 kHz 基準の毎秒密度から各 SR のサンプル当たり発生確率へ換算
            float burstRatePerSec = (0.015f + rough * 0.035f) * 48000.0f;
            float burstProb = 1.0f - (float)Math.Exp(-burstRatePerSec / sr);

            for (int i = 0; i < len; i++)
            {
                bool exciting = i < activeLen;
                float u = exciting ? i * invActive : 1.0f;
                float excEnv = exciting ? ComputeTrapezoidEnv(i, activeLen, attFrames, relFrames) : 0f;

                // 刃が鞘や石の微細凹凸を擦る広帯域ノイズ＋微小引っかかりインパルス
                float exc = 0f;
                float dryScrape = 0f;
                if (excEnv > 1e-4f)
                {
                    float w = rng.NextGaussian();
                    float microBurst = rng.NextFloat() < burstProb ? (rng.NextGaussian() * 2.4f) : 0f;
                    float pressure = 0.65f + 0.55f * Math.Abs(microEnvLpf.ProcessLowPass(rng.NextGaussian()));
                    float raw = (w + microBurst) * pressure * excEnv;
                    exc = hpScrape.ProcessHighPass(raw);
                    dryScrape = bpScrape.ProcessBandPass(raw) * (0.18f + rough * 0.30f);
                }

                // 固定鋼モード群を励振し、接触位置 u に応じて低次→高次へ自然にエネルギー遷移
                float modalSum = 0f;
                for (int m = 0; m < modeCount; m++)
                {
                    float dist = Math.Abs(u - modePos[m]);
                    float spatialWeight = 0.28f + 0.72f * (float)Math.Exp(-dist * dist * 4.5f);
                    float y = modes[m].ProcessBandPass(exc * spatialWeight);
                    modalSum += y * modeGain[m];
                }

                float s = (modalSum * 0.24f + dryScrape) * 0.78f;
                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 2.8f);

                int rem = len - 1 - i;
                if (rem < 64) s *= rem / 64.0f;

                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 4. VortexTone: 気流・スイング・蒸気・カルマン渦ホイッスル
        // =====================================================================
        private static void RenderVortexTone(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 500f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float q = MathEx.Clamp(MathEx.Sanitize(p.Q, 2.2f), 0.45f, 24.0f);
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.45f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0f));
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 45f), 2f, 1500f);
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 90f), 8f, 2500f);
            float modRate = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 3.5f), 0f, 60f);
            float modDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.25f));

            int len = Math.Min(totalFrames - startFrame, durFrames);
            int attFrames = Math.Max(8, Math.Min(len / 2, (int)(attackMs * 0.001f * sr)));
            int relFrames = Math.Max(8, Math.Min(len / 2, (int)(decayMs * 0.001f * sr)));
            float invLen = 1.0f / Math.Max(1, len - 1);
            float logRatio = (float)Math.Log(fEnd / fStart);

            var pink = new PinkNoiseFilter();
            var bodySvf = new SvfFilter();
            var whistleSvf = new SvfFilter();
            var gustLpf = new SvfFilter();
            gustLpf.SetCoefficients(MathEx.Clamp(1.5f + rough * 6.0f, 0.8f, 15f), 0.707f, sr);

            float modPhase = 0f;
            float modInc = TwoPi * modRate / sr;

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                float gust = 1.0f + 0.35f * rough * gustLpf.ProcessLowPass(rng.NextGaussian());
                float mod = modRate > 0.05f ? (1.0f + modDepth * 0.4f * (float)Math.Sin(modPhase)) : 1.0f;
                modPhase += modInc;

                float fCur = ClampFreq(fStart * (float)Math.Exp(logRatio * u) * MathEx.Clamp(mod, 0.5f, 1.8f), sr);

                if ((i & 31) == 0)
                {
                    bodySvf.SetCoefficients(fCur * 0.85f, Math.Max(0.6f, q * 0.45f), sr);
                    whistleSvf.SetCoefficients(Math.Min(fCur * 1.35f, sr * 0.43f), Math.Min(24f, q * 1.8f), sr);
                }

                float w = rng.NextGaussian();
                float pNoise = pink.Process(w) * 1.7f + w * rough * 0.35f;

                float airBody = bodySvf.ProcessBandPass(pNoise);
                float vortex = whistleSvf.ProcessBandPass(pNoise) * (0.35f + 0.55f * MathEx.Clamp01(q / 10.0f));

                float env = ComputeTrapezoidEnv(i, len, attFrames, relFrames);
                float s = (airBody * 0.8f + vortex * 0.55f) * MathEx.Clamp(gust, 0.25f, 1.9f) * env;
                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 3.0f);

                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 5. ShockPulse: Friedlander 衝撃波＋低域ピッチドロップ（爆発・打撃）
        // =====================================================================
        private static void RenderShockPulse(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 160f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, 38f) * pitchScale, sr) : ClampFreq(fStart * 0.32f, sr);
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 110f), 8f, 2000f);
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 1.2f), 0.2f, 50f);
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.35f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.35f));

            int tailFrames = (int)(decayMs * 0.0045f * sr);
            int len = Math.Min(totalFrames - startFrame, Math.Max(durFrames, tailFrames));
            int attFrames = Math.Max(2, (int)(attackMs * 0.001f * sr));
            float tauSec = Math.Max(0.005f, decayMs * 0.001f);
            float posPhaseSec = Math.Max(0.004f, tauSec * 0.28f);

            var blastFilter = new SvfFilter();
            blastFilter.SetCoefficients(Math.Min(fStart * 4.5f + 400f, sr * 0.42f), 0.9f, sr);

            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / sr;
                float att = i < attFrames ? 0.5f * (1.0f - (float)Math.Cos(Math.PI * i / attFrames)) : 1.0f;

                // Friedlander 型非対称圧力波: (1 - t/td) * exp(-b * t/td)
                float uF = t / posPhaseSec;
                float friedlander = (1.0f - 0.65f * uF) * (float)Math.Exp(-1.35f * uF);

                // 低域ピッチドロップ衝撃ボディ
                float fCur = fEnd + (fStart - fEnd) * (float)Math.Exp(-t / Math.Max(0.006f, tauSec * 0.35f));
                phase += TwoPi * fCur / sr;
                float bodyEnv = (float)Math.Exp(-t / tauSec);
                float thump = (float)Math.Sin(phase) * bodyEnv;

                // 衝撃乱流テール
                float blastNoise = blastFilter.ProcessLowPass(rng.NextGaussian()) * (float)Math.Exp(-t / (tauSec * 0.85f)) * rough;

                float s = (friedlander * 0.42f + thump * 0.78f + blastNoise * 0.55f) * att;
                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 4.5f);

                int rem = len - 1 - i;
                if (rem < 64) s *= rem / 64.0f;

                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 6. BubbleChirp: Minnaert 型高速ピッチスイープ（気泡・レーザー・ブリップ）
        // =====================================================================
        private static void RenderBubbleChirp(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 550f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart * 2.2f) * pitchScale, sr) : ClampFreq(fStart * 2.2f, sr);
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 45f), 4f, 1500f);
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 1.5f), 0.3f, 80f);
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.1f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0f));
            float modRate = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 0f), 0f, 600f);
            float modDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0f));

            int len = Math.Min(totalFrames - startFrame, Math.Max(durFrames, (int)(decayMs * 0.004f * sr)));
            int attFrames = Math.Max(2, (int)(attackMs * 0.001f * sr));
            float tau = Math.Max(0.004f, decayMs * 0.001f);
            float invLen = 1.0f / Math.Max(1, len - 1);
            float logRatio = (float)Math.Log(fEnd / fStart);

            float phase = 0f;
            float modPhase = 0f;
            float modInc = TwoPi * modRate / sr;

            for (int i = 0; i < len; i++)
            {
                float t = (float)i / sr;
                float u = i * invLen;
                float att = i < attFrames ? 0.5f * (1.0f - (float)Math.Cos(Math.PI * i / attFrames)) : 1.0f;
                float env = (float)Math.Exp(-t / tau) * att;

                float fCur = fStart * (float)Math.Exp(logRatio * u);
                float fm = (modRate > 0.1f && modDepth > 0.005f)
                    ? (float)Math.Sin(modPhase) * modDepth * 2.2f
                    : 0f;
                modPhase += modInc;

                phase += TwoPi * fCur / sr;
                float s = (float)Math.Sin(phase + fm) * env;
                if (rough > 0.01f)
                    s += rng.NextGaussian() * rough * 0.18f * (float)Math.Exp(-t / (tau * 0.45f));

                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 3.0f);

                int rem = len - 1 - i;
                if (rem < 32) s *= rem / 32.0f;

                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 7. GrainBurst: 確率〜準周期の微小粒子列（炭酸泡・ジッパー・焚き火・電弧）
        // =====================================================================
        private static void RenderGrainBurst(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, float tempo, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 3200f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float rateStart = MathEx.Clamp(MathEx.Sanitize(p.RateStartHz, 65f) * tempo, 2f, 800f);
            float rateEnd = p.RateEndHz > 0.5f ? MathEx.Clamp(MathEx.Sanitize(p.RateEndHz, rateStart) * tempo, 2f, 800f) : rateStart;
            float regularity = MathEx.Clamp01(MathEx.Sanitize(p.Regularity, 0.25f));
            float grainMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 8.0f), 1.0f, 60.0f);
            float q = MathEx.Clamp(MathEx.Sanitize(p.Q, 3.0f), 0.5f, 20.0f);
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.45f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0f));
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 10f), 1f, 400f);

            int len = Math.Min(totalFrames - startFrame, durFrames);
            int attFrames = Math.Max(4, Math.Min(len / 2, (int)(attackMs * 0.001f * sr)));
            int relFrames = Math.Max(8, Math.Min(len / 2, (int)(Math.Max(20f, grainMs * 2f) * 0.001f * sr)));
            float invLen = 1.0f / Math.Max(1, len - 1);
            float logFreqRatio = (float)Math.Log(fEnd / fStart);

            // 固定長 16 ボイス配列（GC ゼロ・初期状態明示）
            Span<GrainVoice> voices = stackalloc GrainVoice[MaxActiveGrains];
            voices.Clear();
            int nextTrigger = 0;

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                float macroEnv = ComputeTrapezoidEnv(i, len, attFrames, relFrames);

                if (i >= nextTrigger)
                {
                    // 空きスロット（または最も古いスロット）を確保
                    int slot = 0;
                    int oldestAge = -1;
                    for (int v = 0; v < MaxActiveGrains; v++)
                    {
                        if (!voices[v].Active) { slot = v; break; }
                        if (voices[v].Age > oldestAge) { oldestAge = voices[v].Age; slot = v; }
                    }

                    float fMacro = fStart * (float)Math.Exp(logFreqRatio * u);
                    float jitter = (float)Math.Pow(2.0, (rng.NextFloat() - 0.5f) * (0.25f + rough * 1.4f));
                    float fGrain = ClampFreq(fMacro * jitter, sr);
                    int gLen = Math.Max(12, (int)(grainMs * (0.65f + 0.7f * rng.NextFloat()) * 0.001f * sr));

                    ref GrainVoice gv = ref voices[slot];
                    gv.Active = true;
                    gv.Age = 0;
                    gv.Length = gLen;
                    gv.Phase = 0f;
                    gv.PhaseInc = TwoPi * fGrain / sr;
                    gv.Amp = (0.45f + 0.75f * rng.NextFloat()) * macroEnv;
                    gv.DecayRate = 4.2f / gLen;
                    gv.NoiseMix = MathEx.Clamp01(0.35f + rough * 0.55f);
                    gv.Filter = new SvfFilter();
                    gv.Filter.SetCoefficients(fGrain, q, sr);

                    // ステレオ時は粒毎に微小パン散開
                    if (ch == 2)
                    {
                        float spread = (rng.NextFloat() - 0.5f) * 0.35f * (1.0f - regularity * 0.6f);
                        float pL = MathEx.Clamp(panL + spread, 0f, 1.2f);
                        float pR = MathEx.Clamp(panR - spread, 0f, 1.2f);
                        gv.PanL = pL;
                        gv.PanR = pR;
                    }
                    else
                    {
                        gv.PanL = 1f;
                        gv.PanR = 1f;
                    }

                    float curRate = MathEx.Lerp(rateStart, rateEnd, u);
                    float meanInterval = sr / Math.Max(1f, curRate);
                    float poisson = (float)(-Math.Log(Math.Max(1e-5f, rng.NextFloat()))) * meanInterval;
                    float interval = MathEx.Lerp(poisson, meanInterval * (0.94f + 0.12f * rng.NextFloat()), regularity);
                    nextTrigger = i + Math.Max(4, (int)interval);
                }

                float sumL = 0f, sumR = 0f;
                for (int v = 0; v < MaxActiveGrains; v++)
                {
                    ref GrainVoice gv = ref voices[v];
                    if (!gv.Active) continue;

                    float env = (float)Math.Exp(-gv.Age * gv.DecayRate);
                    if (gv.Age < 3) env *= (gv.Age + 1) * 0.333f;

                    float n = gv.Filter.ProcessBandPass(rng.NextGaussian());
                    float tone = (float)Math.Sin(gv.Phase);
                    gv.Phase += gv.PhaseInc;

                    float gs = (n * gv.NoiseMix + tone * (1.0f - gv.NoiseMix)) * env * gv.Amp;
                    sumL += gs * gv.PanL;
                    sumR += gs * gv.PanR;

                    gv.Age++;
                    if (gv.Age >= gv.Length) gv.Active = false;
                }

                if (drive > 0.01f)
                {
                    sumL = SoftSaturate(sumL, 1.0f + drive * 3.0f);
                    sumR = SoftSaturate(sumR, 1.0f + drive * 3.0f);
                }

                int fIdx = startFrame + i;
                if (ch == 1)
                {
                    buf[fIdx] += sumL * gain;
                }
                else
                {
                    int idx = fIdx * 2;
                    buf[idx] += sumL * gain;
                    buf[idx + 1] += sumR * gain;
                }
            }
        }

        // =====================================================================
        // 8. TonalOsc: 倍音・FM・SVF 搭載の汎用トーン発振器（SF・魔法・エネルギー）
        // =====================================================================
        private static void RenderTonalOsc(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 220f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float q = MathEx.Clamp(MathEx.Sanitize(p.Q, 1.8f), 0.5f, 20.0f);
            float inharm = MathEx.Clamp01(MathEx.Sanitize(p.Inharmonicity, 0.25f));
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.1f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.35f));
            float attackMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 25f), 1f, 2000f);
            float decayMs = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 80f), 5f, 3000f);
            float modRate = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 0f), 0f, 120f);
            float modDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.25f));

            int len = Math.Min(totalFrames - startFrame, durFrames);
            int attFrames = Math.Max(4, Math.Min(len / 2, (int)(attackMs * 0.001f * sr)));
            int relFrames = Math.Max(8, Math.Min(len / 2, (int)(decayMs * 0.001f * sr)));
            float invLen = 1.0f / Math.Max(1, len - 1);
            float logRatio = (float)Math.Log(fEnd / fStart);

            var lpf = new SvfFilter();
            float cPhase = 0f;
            float fmPhase = 0f;
            float lfoPhase = 0f;
            float lfoInc = TwoPi * modRate / sr;
            float fmRatio = 1.0f + inharm * 3.5f;

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                float lfo = modRate > 0.05f ? (float)Math.Sin(lfoPhase) : 0f;
                lfoPhase += lfoInc;

                float fCur = ClampFreq(fStart * (float)Math.Exp(logRatio * u) * (1.0f + lfo * modDepth * 0.06f), sr);

                if ((i & 31) == 0)
                {
                    float cutoff = ClampFreq(fCur * (2.2f + drive * 5.0f + u * 1.5f), sr);
                    lpf.SetCoefficients(cutoff, q, sr);
                }

                cPhase += TwoPi * fCur / sr;
                if (cPhase > TwoPi) cPhase -= TwoPi;
                fmPhase += TwoPi * fCur * fmRatio / sr;
                if (fmPhase > TwoPi) fmPhase -= TwoPi;

                float fmIndex = modDepth * (1.2f + inharm * 2.8f);
                float carrier = (float)Math.Sin(cPhase + fmIndex * (float)Math.Sin(fmPhase));
                // Drive で倍音（2次・3次）を滑らかにブレンド
                float harmonic = carrier + drive * (0.45f * (float)Math.Sin(cPhase * 2.0f) + 0.22f * (float)Math.Sin(cPhase * 3.0f));
                if (rough > 0.01f) harmonic += rng.NextGaussian() * rough * 0.22f;

                float filtered = lpf.ProcessLowPass(harmonic);
                if (drive > 0.05f) filtered = SoftSaturate(filtered, 1.0f + drive * 2.4f);

                float env = ComputeTrapezoidEnv(i, len, attFrames, relFrames);
                AddSample(buf, ch, startFrame + i, filtered * env * gain * 0.72f, panL, panR);
            }
        }


        // =====================================================================
        // 9. MaterialImpact: 既存 MaterialLibrary + ModalSynthesizer 直接呼び出し
        // =====================================================================
        private static void RenderMaterialImpact(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, int layerSeed)
        {
            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);

            // PitchScale を物理サイズ逆比へ反映（高ピッチ指定ほど小サイズ）
            float sizeMul = 1.0f / MathEx.Clamp(pitchScale, 0.25f, 4.0f);
            float sizeAM = MathEx.Clamp(MathEx.Sanitize(p.SizeAMm, 220f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(MathEx.Sanitize(p.SizeBMm, 1000f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float speed = MathEx.Clamp(MathEx.Sanitize(p.SpeedMs, 3.2f), 0.1f, 80.0f);
            float hard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float res = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defA.DefaultResonance;
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, defA.DefaultRoughness));

            var bodyA = new BodyParams
            {
                Material = p.MaterialA,
                Shape = p.ShapeA,
                Size = sizeAM,
                Hardness = hard,
                Resonance = res,
                Roughness = rough,
                Unevenness = defA.DefaultUnevenness
            };
            var bodyB = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB,
                Size = sizeBM,
                Hardness = p.Hardness >= 0f ? hard : defB.DefaultHardness,
                Resonance = p.Resonance >= 0f ? res : defB.DefaultResonance,
                Roughness = rough,
                Unevenness = defB.DefaultUnevenness,
                IsStatic = true
            };

            int maxLen = Math.Min(totalFrames - startFrame, Math.Max(durFrames, (int)(1.35f * sr)));
            if (maxLen <= 16) return;

            float[] local = new float[maxLen];
            var ev = new ImpactEvent(0f, Vec3.Zero, Vec3.UnitY, speed, 0f, 1.0f);
            ModalSynthesizer.SynthesizeImpactPair(local, sr, ev, bodyA, bodyB, layerSeed, 0f);

            // 他プリミティブと揃えた実効レベルへ自動スケーリング
            float peak = 0f;
            for (int i = 0; i < maxLen; i++)
            {
                float a = Math.Abs(local[i]);
                if (a > peak) peak = a;
            }
            float norm = peak > 1e-5f ? (0.85f / peak) : 1.0f;

            for (int i = 0; i < maxLen; i++)
            {
                float s = local[i] * norm;
                int rem = maxLen - 1 - i;
                if (rem < 64) s *= rem / 64.0f;
                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 10. MaterialFriction: 既存 MaterialLibrary + FrictionSynthesizer 直接呼び出し
        // =====================================================================
        private static void RenderMaterialFriction(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, int layerSeed)
        {
            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);

            float sizeMul = 1.0f / MathEx.Clamp(pitchScale, 0.25f, 4.0f);
            float sizeAM = MathEx.Clamp(MathEx.Sanitize(p.SizeAMm, 200f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(MathEx.Sanitize(p.SizeBMm, 1200f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float slideSpeed = MathEx.Clamp(MathEx.Sanitize(p.SpeedMs, 0.45f), 0.05f, 20.0f);
            float hard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float res = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defA.DefaultResonance;
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.85f));
            float uneven = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth > 0.01f ? p.ModDepth : 0.75f, 0.75f));
            float forceScale = MathEx.Clamp(0.75f + MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.25f)) * 1.5f, 0.2f, 3.0f);

            var bodyA = new BodyParams
            {
                Material = p.MaterialA,
                Shape = p.ShapeA,
                Size = sizeAM,
                Hardness = hard,
                Resonance = res,
                Roughness = rough,
                Unevenness = uneven
            };
            var bodyB = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB,
                Size = sizeBM,
                Hardness = p.Hardness >= 0f ? hard : defB.DefaultHardness,
                Resonance = p.Resonance >= 0f ? res : defB.DefaultResonance,
                Roughness = rough,
                Unevenness = uneven,
                IsStatic = true
            };

            float durSec = (float)durFrames / sr;
            int tailFrames = (int)(0.35f * sr);
            int maxLen = Math.Min(totalFrames - startFrame, durFrames + tailFrames);
            if (maxLen <= 16) return;

            float[] local = new float[maxLen];
            var ev = new FrictionEvent(0f, durSec, Vec3.Zero, new Vec3(slideSpeed * durSec, 0f, 0f), slideSpeed, forceScale);
            FrictionSynthesizer.SynthesizeFriction(local, sr, ev, bodyA, bodyB, layerSeed, 0f);

            float peak = 0f;
            for (int i = 0; i < maxLen; i++)
            {
                float a = Math.Abs(local[i]);
                if (a > peak) peak = a;
            }
            float norm = peak > 1e-5f ? (0.78f / peak) : 1.0f;

            int attFrames = Math.Max(4, Math.Min(maxLen / 3, (int)(MathEx.Clamp(MathEx.Sanitize(p.AttackMs, 20f), 1f, 400f) * 0.001f * sr)));
            int relFrames = Math.Max(16, Math.Min(maxLen / 3, (int)(MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 80f), 8f, 600f) * 0.001f * sr)));

            for (int i = 0; i < maxLen; i++)
            {
                float env = ComputeTrapezoidEnv(i, maxLen, attFrames, relFrames);
                AddSample(buf, ch, startFrame + i, local[i] * norm * env * gain, panL, panR);
            }
        }


        // =====================================================================
        // 11. MechLatch: 汎用物理ラッチ・接点衝突（音速 c=sqrt(E/rho) × 実寸サイズ × 材質物性）
        // =====================================================================
        private static readonly float[] SteelFdnDelayMs = { 0.135f, 0.197f, 0.289f, 0.409f, 0.547f, 0.713f };
        private static readonly float[] EnclosureFdnRatios = { 1.000f, 1.373f, 1.891f, 2.573f };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ComputeMaterialSoundSpeed(MaterialDefinition def)
        {
            float ePa = Math.Max(0.05f, def.YoungsModulusGpa) * 1.0e9f;
            float rho = Math.Max(100f, def.DensityKgM3);
            return (float)Math.Sqrt(ePa / rho);
        }

        private static bool IsMetallicMaterial(MaterialId id)
        {
            return id == MaterialId.Steel || id == MaterialId.Aluminum || id == MaterialId.BrassBell
                || id == MaterialId.Gold || id == MaterialId.Silver || id == MaterialId.Copper;
        }

        private static void RenderMechLatch(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);
            float sizeAM = MathEx.Clamp(MathEx.Sanitize(p.SizeAMm, 25f) * 0.001f, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(MathEx.Sanitize(p.SizeBMm, 120f) * 0.001f, 0.005f, 3.0f);

            bool matAMetal = IsMetallicMaterial(p.MaterialA);
            bool matBMetal = IsMetallicMaterial(p.MaterialB);
            float inharm = MathEx.Clamp01(MathEx.Sanitize(p.Inharmonicity, matAMetal ? 0.72f : 0.20f));
            // 材質の金属特性を基準とし、非金属では金属光沢へ飛び越えない連続スケールにする
            float metalMix = matAMetal
                ? MathEx.Clamp(0.45f + inharm * 0.55f, 0.45f, 1.0f)
                : MathEx.Clamp(inharm * 0.40f, 0.0f, 0.42f);

            float effHard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float effRes = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defB.DefaultResonance;
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.0f));

            // 縦波音速 c = sqrt(E / rho) と代表寸法 L から局所衝撃・応力波帯域を物理算出
            float cA = ComputeMaterialSoundSpeed(defA);
            float physClickHz = ClampFreq(MathEx.Clamp((cA / (float)Math.Pow(sizeAM, 0.72f)) * 0.068f * (0.70f + 0.48f * effHard) * pitchScale, 900f, 13500f), sr);
            bool hasExplicitFreqStart = Math.Abs(p.FreqStartHz - 440f) > 1.0f && p.FreqStartHz > 80f;
            float clickHz = hasExplicitFreqStart
                ? ClampFreq(p.FreqStartHz * pitchScale, sr)
                : physClickHz;

            float cB = ComputeMaterialSoundSpeed(defB);
            float physBodyHz = ClampFreq(MathEx.Clamp((cB / Math.Max(0.015f, sizeBM)) * 0.042f * pitchScale, 140f, 3200f), sr);
            float bodyHz = p.FreqEndHz > 25f
                ? ClampFreq(p.FreqEndHz * pitchScale, sr)
                : physBodyHz;

            // AttackMs は純粋に接触クリックの減衰時間 [ms]
            float clickDecMs = MathEx.Clamp(MathEx.Sanitize(p.AttackMs, MathEx.Lerp(1.8f, 0.55f, effHard)), 0.22f, 4.5f);
            float bounceDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.0f));
            float bounceGapSec = p.ModRateHz > 5f
                ? MathEx.Clamp(1.0f / p.ModRateHz, 0.0020f, 0.045f)
                : 0.0052f;

            // 主クリック（着座・接触トランジェント）
            AddMechHardClick(buf, ch, totalFrames, sr, startFrame, clickHz, clickDecMs,
                MathEx.Clamp(clickHz * 0.55f, 800f, 6200f), metalMix, drive, gain, panL, panR, ref rng);

            // 物理微小バウンス（ModDepth 指定時のみ、着座後の 2〜3 段目反発クリック）
            if (bounceDepth > 0.04f)
            {
                int b1Start = startFrame + (int)(bounceGapSec * sr);
                if (b1Start < totalFrames)
                {
                    AddMechHardClick(buf, ch, totalFrames, sr, b1Start,
                        ClampFreq(clickHz * rng.Range(1.03f, 1.12f), sr), clickDecMs * 0.78f,
                        MathEx.Clamp(clickHz * 0.58f, 900f, 6400f), metalMix * 0.94f, drive * 0.7f,
                        0.64f * bounceDepth * gain, panL, panR, ref rng);
                }
                if (bounceDepth > 0.52f)
                {
                    int b2Start = startFrame + (int)(bounceGapSec * 2.8f * sr);
                    if (b2Start < totalFrames)
                    {
                        AddMechHardClick(buf, ch, totalFrames, sr, b2Start,
                            ClampFreq(clickHz * rng.Range(0.96f, 1.06f), sr), clickDecMs * 0.62f,
                            MathEx.Clamp(clickHz * 0.52f, 850f, 5600f), metalMix * 0.85f, drive * 0.5f,
                            0.28f * bounceDepth * gain, panL, panR, ref rng);
                    }
                }
            }

            // 受け側ボディ／筐体共鳴（材質B・実寸 sizeBM・形状・Resonance に基づく連続スケーリング）
            float shapeEncFactor = p.ShapeB == ShapeKind.Box ? 1.0f
                : (p.ShapeB == ShapeKind.Cylinder ? 0.85f
                : (p.ShapeB == ShapeKind.Plate ? 0.75f : 0.45f));
            float sizeWeight = MathEx.Clamp01((sizeBM - 0.035f) / 0.30f);
            float encMix = effRes * shapeEncFactor * (0.20f + 0.80f * sizeWeight);
            if (encMix > 0.05f)
            {
                float matDampTau = 1.0f / Math.Max(4.0f, defB.BaseDamping);
                float userDecaySec = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, matDampTau * 1000f) * 0.001f, 0.006f, 0.45f);
                float bodyDecSec = MathEx.Clamp(userDecaySec * (0.45f + 0.95f * effRes) * (0.55f + 0.65f * sizeWeight), 0.008f, 0.42f);
                float bMetalMix = matBMetal ? MathEx.Clamp(0.55f + effRes * 0.45f, 0.55f, 1.0f) : 0.15f;
                AddEnclosureBodyFdn(buf, ch, totalFrames, sr, startFrame, bodyHz, bodyDecSec, bMetalMix,
                    encMix * gain, panL, panR, ref rng);
            }
        }

        // 4ライン筐体・ボディ共鳴FDN（サイズ・材質・減衰に連続追従）
        private static void AddEnclosureBodyFdn(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float bodyHz, float bodyDecSec, float metalMix,
            float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-4f) return;
            float tau = MathEx.Clamp(bodyDecSec, 0.008f, 0.42f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(64, (int)(tau * 6.0f * sr)));
            float invSr = 1.0f / sr;

            float baseHz = MathEx.Clamp(bodyHz, 160f, 3200f);
            int d0 = MathEx.Clamp((int)(sr / (baseHz * EnclosureFdnRatios[0])), 6, 512);
            int d1 = MathEx.Clamp((int)(sr / (baseHz * EnclosureFdnRatios[1])), 5, 512);
            int d2 = MathEx.Clamp((int)(sr / (baseHz * EnclosureFdnRatios[2])), 4, 512);
            int d3 = MathEx.Clamp((int)(sr / (baseHz * EnclosureFdnRatios[3])), 4, 512);

            float[] l0 = new float[d0];
            float[] l1 = new float[d1];
            float[] l2 = new float[d2];
            float[] l3 = new float[d3];
            int p0 = 0, p1 = 0, p2 = 0, p3 = 0;

            float gCap = MathEx.Lerp(0.88f, 0.968f, metalMix);
            float g0 = MathEx.Clamp((float)Math.Exp(-d0 * invSr / tau) * 0.95f, 0.15f, gCap);
            float g1 = MathEx.Clamp((float)Math.Exp(-d1 * invSr / tau) * 0.95f, 0.15f, gCap);
            float g2 = MathEx.Clamp((float)Math.Exp(-d2 * invSr / tau) * 0.95f, 0.15f, gCap);
            float g3 = MathEx.Clamp((float)Math.Exp(-d3 * invSr / tau) * 0.95f, 0.15f, gCap);

            float dampCutoff = MathEx.Lerp(2600f, 5200f, metalMix);
            float dampAlpha = DspPrimitives.ComputeOnePoleAlpha(dampCutoff, sr);
            float s0 = 0f, s1 = 0f, s2 = 0f, s3 = 0f;

            var outHp = new SvfFilter();
            var outLp = new SvfFilter();
            var bodyBp = new SvfFilter();
            float hpCut = MathEx.Clamp(baseHz * 0.55f, 120f, 1200f);
            outHp.SetCoefficients(hpCut, 0.72f, sr);
            outLp.SetCoefficients(MathEx.Clamp(MathEx.Lerp(3400f, 6200f, metalMix), 1600f, sr * 0.38f), 0.72f, sr);
            bodyBp.SetCoefficients(MathEx.Clamp(baseHz * 1.25f, 260f, 3600f), 0.90f, sr);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float exc = 0f;
                if (t < 0.0010f)
                {
                    float u = t / 0.0010f;
                    exc = (1.0f - 2.0f * u) * (1.0f - u) * 1.4f + (1.0f - u) * rng.NextGaussian() * 0.95f;
                }

                float y0 = l0[p0], y1 = l1[p1], y2 = l2[p2], y3 = l3[p3];
                float m0 = 0.5f * (y0 + y1 + y2 + y3);
                float m1 = 0.5f * (y0 - y1 + y2 - y3);
                float m2 = 0.5f * (y0 + y1 - y2 - y3);
                float m3 = 0.5f * (y0 - y1 - y2 + y3);

                s0 += dampAlpha * (m0 * g0 - s0);
                s1 += dampAlpha * (m1 * g1 - s1);
                s2 += dampAlpha * (m2 * g2 - s2);
                s3 += dampAlpha * (m3 * g3 - s3);

                l0[p0] = exc * 0.72f + s0;
                l1[p1] = exc * -0.64f + s1;
                l2[p2] = exc * 0.54f + s2;
                l3[p3] = exc * -0.46f + s3;

                if (++p0 >= d0) p0 = 0;
                if (++p1 >= d1) p1 = 0;
                if (++p2 >= d2) p2 = 0;
                if (++p3 >= d3) p3 = 0;

                float raw = (y0 - y1 + y2 - y3) * 0.42f + exc * 0.25f;
                float hp = outHp.ProcessHighPass(raw);
                float filtered = outLp.ProcessLowPass(hp * 0.55f + bodyBp.ProcessBandPass(hp) * 0.95f);
                float tailEnv = (float)Math.Exp(-t / (tau * 1.05f));
                float outS = filtered * tailEnv * amp;
                if (MathEx.IsFinite(outS)) AddSample(buf, ch, startFrame + i, outS, panL, panR);
            }
        }

        // =====================================================================
        // 実物理 6ライン マイクロ導波管FDN 接触クリック合成（金属・硬質樹脂・非金属共通）
        // =====================================================================
        private static void AddMechHardClick(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float centerHz, float decayMs, float metalBodyHz, float metalMix,
            float drive, float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames) return;
            float invSr = 1.0f / sr;
            float decSec = MathEx.Clamp(decayMs * 0.001f, 0.00025f, 0.0045f);
            bool isSteel = metalMix >= 0.45f;
            float fdnTau = isSteel
                ? MathEx.Clamp(0.0015f + metalMix * 0.0040f + decSec * 0.36f, 0.0015f, 0.0065f)
                : MathEx.Clamp(0.0018f + metalMix * 0.0032f + decSec * 0.42f, 0.0018f, 0.0058f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(48, (int)(fdnTau * 8.0f * sr)));

            float sizeScale = MathEx.Clamp(4400f / Math.Max(900f, centerHz), 0.32f, 2.20f);
            int d0 = MathEx.Clamp((int)(SteelFdnDelayMs[0] * sizeScale * 0.001f * sr * rng.Range(0.95f, 1.05f)), 2, 192);
            int d1 = MathEx.Clamp((int)(SteelFdnDelayMs[1] * sizeScale * 0.001f * sr * rng.Range(0.95f, 1.05f)), 3, 192);
            int d2 = MathEx.Clamp((int)(SteelFdnDelayMs[2] * sizeScale * 0.001f * sr * rng.Range(0.95f, 1.05f)), 4, 192);
            int d3 = MathEx.Clamp((int)(SteelFdnDelayMs[3] * sizeScale * 0.001f * sr * rng.Range(0.95f, 1.05f)), 6, 192);
            int d4 = MathEx.Clamp((int)(SteelFdnDelayMs[4] * sizeScale * 0.001f * sr * rng.Range(0.95f, 1.05f)), 8, 192);
            int d5 = MathEx.Clamp((int)(SteelFdnDelayMs[5] * sizeScale * 0.001f * sr * rng.Range(0.95f, 1.05f)), 11, 192);

            Span<float> l0 = stackalloc float[d0];
            Span<float> l1 = stackalloc float[d1];
            Span<float> l2 = stackalloc float[d2];
            Span<float> l3 = stackalloc float[d3];
            Span<float> l4 = stackalloc float[d4];
            Span<float> l5 = stackalloc float[d5];
            l0.Clear(); l1.Clear(); l2.Clear(); l3.Clear(); l4.Clear(); l5.Clear();
            int p0 = 0, p1 = 0, p2 = 0, p3 = 0, p4 = 0, p5 = 0;

            float loopGainMul = isSteel
                ? MathEx.Lerp(0.72f, 0.93f, (metalMix - 0.45f) / 0.55f)
                : MathEx.Lerp(0.42f, 0.68f, metalMix / 0.45f);
            float g0 = MathEx.Clamp((float)Math.Exp(-d0 * invSr / fdnTau) * loopGainMul, 0.05f, 0.970f);
            float g1 = MathEx.Clamp((float)Math.Exp(-d1 * invSr / fdnTau) * loopGainMul, 0.05f, 0.970f);
            float g2 = MathEx.Clamp((float)Math.Exp(-d2 * invSr / fdnTau) * loopGainMul, 0.05f, 0.970f);
            float g3 = MathEx.Clamp((float)Math.Exp(-d3 * invSr / fdnTau) * loopGainMul, 0.05f, 0.970f);
            float g4 = MathEx.Clamp((float)Math.Exp(-d4 * invSr / fdnTau) * loopGainMul, 0.05f, 0.970f);
            float g5 = MathEx.Clamp((float)Math.Exp(-d5 * invSr / fdnTau) * loopGainMul, 0.05f, 0.970f);

            float dampHz = isSteel
                ? MathEx.Clamp(MathEx.Lerp(7800f, 13200f, (metalMix - 0.45f) / 0.55f), 6800f, 14000f)
                : MathEx.Clamp(MathEx.Lerp(3800f, 6200f, metalMix / 0.45f), 3200f, sr * 0.35f);
            float dampAlpha = DspPrimitives.ComputeOnePoleAlpha(dampHz, sr);
            float f0 = 0f, f1 = 0f, f2 = 0f, f3 = 0f, f4 = 0f, f5 = 0f;

            var excHp = new SvfFilter();
            var massBp = new SvfFilter();
            var sheenBp = new SvfFilter();
            var outLp = new SvfFilter();

            if (isSteel)
            {
                excHp.SetCoefficients(MathEx.Clamp(centerHz * 0.28f, 800f, 2400f), 0.72f, sr);
                massBp.SetCoefficients(MathEx.Clamp(centerHz * 0.66f, 1400f, 4200f), 1.15f, sr);
                sheenBp.SetCoefficients(MathEx.Clamp(centerHz * 1.45f, 4800f, 11400f), 1.35f, sr);
                outLp.SetCoefficients(MathEx.Clamp(MathEx.Lerp(11500f, 16800f, (metalMix - 0.45f) / 0.55f), 10000f, sr * 0.45f), 0.72f, sr);
            }
            else
            {
                excHp.SetCoefficients(MathEx.Clamp(centerHz * 0.32f, 700f, 1800f), 0.72f, sr);
                massBp.SetCoefficients(MathEx.Clamp(centerHz * 0.82f, 1600f, 3800f), 1.45f, sr);
                outLp.SetCoefficients(MathEx.Clamp(centerHz * 1.95f, 3600f, 6800f), 0.76f, sr);
            }

            float ch1 = rng.Range(0.00018f, 0.00038f);
            float ch2 = rng.Range(0.00052f, 0.00098f);
            float excWidth = MathEx.Clamp(0.00015f + decSec * 0.14f, 0.00014f, 0.00055f);
            float massWidth = MathEx.Clamp(0.00042f + decSec * 0.16f, 0.00038f, 0.0011f);
            float dryDirect = isSteel ? MathEx.Lerp(0.46f, 0.34f, (metalMix - 0.45f) / 0.55f) : 0.72f;
            float fdnWet = isSteel ? MathEx.Lerp(0.76f, 1.04f, (metalMix - 0.45f) / 0.55f) : MathEx.Lerp(0.36f, 0.58f, metalMix / 0.45f);
            float sheenWeight = isSteel ? MathEx.Lerp(0.36f, 0.66f, (metalMix - 0.45f) / 0.55f) : 0.0f;

            // 材質共通の近接マイク初期反射（2タップのみ。空間残響はレシピの reverbMix/reverbRt60Sec に委ねる）
            int er1 = (int)(0.0020f * sr);
            int er2 = (int)(0.0054f * sr);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float imp = 0f;
                if (t < excWidth)
                {
                    float u = t / excWidth;
                    float tri = (1.0f - 2.0f * u) * (1.0f - u);
                    imp += tri * 1.45f + (1.0f - u) * rng.NextGaussian() * 0.85f;
                }
                if (t < massWidth)
                {
                    float um = t / massWidth;
                    imp += (float)Math.Sin(Math.PI * um) * (isSteel ? 0.55f : 0.76f);
                }
                if (metalMix > 0.25f)
                {
                    float dt1 = t - ch1;
                    if (dt1 >= 0f && dt1 < 0.00016f)
                    {
                        float u1 = dt1 / 0.00016f;
                        imp += 0.60f * metalMix * ((1.0f - 2.0f * u1) * (1.0f - u1) + rng.NextGaussian() * 0.36f);
                    }
                    float dt2 = t - ch2;
                    if (dt2 >= 0f && dt2 < 0.00014f)
                    {
                        float u2 = dt2 / 0.00014f;
                        imp += 0.36f * metalMix * ((1.0f - 2.0f * u2) * (1.0f - u2) + rng.NextGaussian() * 0.30f);
                    }
                }

                float exc = excHp.ProcessHighPass(imp);

                float y0 = l0[p0], y1 = l1[p1], y2 = l2[p2], y3 = l3[p3], y4 = l4[p4], y5 = l5[p5];
                float avg = (y0 + y1 + y2 + y3 + y4 + y5) * (2.0f / 6.0f);
                float h0 = (y0 - avg) * g0;
                float h1 = (y1 - avg) * g1;
                float h2 = (y2 - avg) * g2;
                float h3 = (y3 - avg) * g3;
                float h4 = (y4 - avg) * g4;
                float h5 = (y5 - avg) * g5;

                f0 += dampAlpha * (h0 - f0);
                f1 += dampAlpha * (h1 - f1);
                f2 += dampAlpha * (h2 - f2);
                f3 += dampAlpha * (h3 - f3);
                f4 += dampAlpha * (h4 - f4);
                f5 += dampAlpha * (h5 - f5);

                l0[p0] = exc * 0.85f + f0;
                l1[p1] = exc * -0.78f + f1;
                l2[p2] = exc * 0.72f + f2;
                l3[p3] = exc * -0.66f + f3;
                l4[p4] = exc * 0.58f + f4;
                l5[p5] = exc * -0.52f + f5;

                if (++p0 >= d0) p0 = 0;
                if (++p1 >= d1) p1 = 0;
                if (++p2 >= d2) p2 = 0;
                if (++p3 >= d3) p3 = 0;
                if (++p4 >= d4) p4 = 0;
                if (++p5 >= d5) p5 = 0;

                float fdnOut = (y0 - y1 + y2 - y3 + y4 - y5) * 0.32f;
                float s;
                if (isSteel)
                {
                    float core = massBp.ProcessBandPass(exc) * 1.35f + exc * 0.22f;
                    float sheen = sheenBp.ProcessBandPass(exc + fdnOut * 0.62f) * sheenWeight;
                    s = outLp.ProcessLowPass(core * (dryDirect * 1.35f) + fdnOut * fdnWet + sheen * 0.52f);
                }
                else
                {
                    float core = massBp.ProcessBandPass(exc) * 1.15f + exc * 0.18f;
                    s = outLp.ProcessLowPass(core * dryDirect + fdnOut * fdnWet);
                }

                if (t < 0.0014f && drive > 0.02f)
                    s = SoftSaturate(s, 1.0f + drive * 1.6f);

                float masterEnv = (float)Math.Exp(-t / (fdnTau * 1.38f));
                s *= masterEnv * amp;
                if (MathEx.IsFinite(s))
                {
                    int fIdx = startFrame + i;
                    AddSample(buf, ch, fIdx, s, panL, panR);
                    if (fIdx + er1 < totalFrames)
                        AddSample(buf, ch, fIdx + er1, s * 0.12f, panR, panL);
                    if (fIdx + er2 < totalFrames)
                        AddSample(buf, ch, fIdx + er2, s * -0.06f, panL, panR);
                }
            }
        }

        // =====================================================================
        // 12. RailSlide: 汎用剛体レール摺動スティックスリップ（音速・実寸サイズ・粗さ連動）
        // =====================================================================
        private static void RenderRailSlide(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            int minStroke = Math.Max(16, (int)(RailSlideMinDurationSec * sr));
            int maxStroke = Math.Max(minStroke, (int)(RailSlideMaxDurationSec * sr));
            int clampedDur = MathEx.Clamp(durFrames, minStroke, maxStroke);
            int len = Math.Min(totalFrames - startFrame, clampedDur);
            if (len <= 8) return;

            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);
            float sizeAM = MathEx.Clamp(MathEx.Sanitize(p.SizeAMm, 60f) * 0.001f, 0.004f, 3.0f);
            float sizeBM = MathEx.Clamp(MathEx.Sanitize(p.SizeBMm, 150f) * 0.001f, 0.008f, 3.0f);

            bool matAMetal = IsMetallicMaterial(p.MaterialA);
            float inharm = MathEx.Clamp01(MathEx.Sanitize(p.Inharmonicity, matAMetal ? 0.78f : 0.25f));
            float metalSheen = matAMetal
                ? MathEx.Clamp(0.45f + inharm * 0.55f, 0.45f, 1.0f)
                : MathEx.Clamp(inharm * 0.40f, 0.0f, 0.42f);

            float cA = ComputeMaterialSoundSpeed(defA);
            float physLowHz = ClampFreq(MathEx.Clamp((cA / (float)Math.Pow(sizeAM, 0.72f)) * 0.055f * pitchScale, 500f, 9000f), sr);
            bool hasExplicitFreqStart = Math.Abs(p.FreqStartHz - 440f) > 1.0f && p.FreqStartHz > 80f;
            float lowHz = hasExplicitFreqStart
                ? ClampFreq(p.FreqStartHz * pitchScale, sr)
                : physLowHz;
            float highHz = p.FreqEndHz > lowHz + 200f
                ? ClampFreq(p.FreqEndHz * pitchScale, sr)
                : ClampFreq(Math.Max(lowHz * 3.2f, lowHz + 2400f), sr);

            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, defA.DefaultRoughness));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.0f));
            float detentMix = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.0f));

            // 受け側レール／フレームの連続摺動帯域ノイズ（材質Bの音速・サイズ連動）
            float cB = ComputeMaterialSoundSpeed(defB);
            float frameBodyHz = ClampFreq(MathEx.Clamp((cB / Math.Max(0.015f, sizeBM)) * 0.050f * pitchScale, 600f, 4800f), sr);
            var frameBp = new SvfFilter();
            var surfaceBp = new SvfFilter();
            frameBp.SetCoefficients(frameBodyHz, 1.45f, sr);
            surfaceBp.SetCoefficients(ClampFreq((lowHz + highHz) * 0.55f, sr), 1.35f, sr);
            float frameGain = (0.10f + 0.12f * rough) * gain;
            float surfGain = (0.12f + 0.14f * rough) * gain;
            for (int i = 0; i < len; i++)
            {
                float u = (float)i / len;
                float env = MathEx.Clamp01(u * 7.0f) * (0.35f + 0.65f * (float)Math.Sin(Math.PI * u)) * MathEx.Clamp01((1.0f - u) * 7.0f);
                float n = rng.NextGaussian();
                float s = (frameBp.ProcessBandPass(n) * frameGain + surfaceBp.ProcessBandPass(n) * surfGain) * env;
                if (MathEx.IsFinite(s)) AddSample(buf, ch, startFrame + i, s, panL, panR);
            }

            // 離散スティックスリップ微小衝撃列
            float durSec = (float)len / sr;
            float hitRate = MathEx.Lerp(85f, 250f, rough);
            float tCur = 0.001f;
            float centerBase = MathEx.Clamp((lowHz + highHz) * 0.48f, 900f, sr * 0.36f);
            int hitCount = 0;
            int maxHits = 72;

            while (tCur < durSec - 0.002f && hitCount < maxHits)
            {
                float u = MathEx.Clamp01(tCur / Math.Max(0.001f, durSec));
                float contour = 0.38f + 0.62f * (float)Math.Sin(Math.PI * u);
                float hitAmp = rng.Range(0.30f, 0.85f) * contour * (0.50f + 0.30f * drive) * gain;
                float hitHz = ClampFreq(centerBase * rng.Range(0.84f, 1.26f), sr);
                int hFrame = startFrame + (int)(tCur * sr);
                if (hFrame < totalFrames)
                {
                    AddMechHardClick(buf, ch, totalFrames, sr, hFrame,
                        hitHz, rng.Range(0.28f, 0.62f),
                        ClampFreq(hitHz * 0.60f, sr), metalSheen, drive,
                        hitAmp, panL, panR, ref rng);
                }

                float dt = (1.0f / hitRate) * rng.Range(0.45f, 1.55f);
                tCur += Math.Max(0.0020f, dt);
                hitCount++;
            }

            if (detentMix > 0.08f && len > sr * 0.02f)
            {
                int detentFrame = startFrame + (int)(len * 0.48f);
                AddMechHardClick(buf, ch, totalFrames, sr, detentFrame,
                    ClampFreq(Math.Max(lowHz * 1.4f, centerBase), sr), 0.65f,
                    ClampFreq(lowHz, sr), metalSheen, drive,
                    0.72f * detentMix * gain, panL, panR, ref rng);
            }
        }

        // =====================================================================
        // 13. RatchetTrain: 実物理 Modal 歯車クリック連打（金庫ダイヤル・ゼンマイ・クロスボウ）
        // =====================================================================
        private static void RenderRatchetTrain(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, float tempo, int layerSeed)
        {
            float durSec = (float)durFrames / sr;
            int tailFrames = (int)(0.20f * sr);
            int maxLen = Math.Min(totalFrames - startFrame, durFrames + tailFrames);
            if (maxLen <= 16) return;

            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);

            float sizeMul = 1.0f / MathEx.Clamp(pitchScale, 0.25f, 4.0f);
            float pawlSize = MathEx.Clamp(MathEx.Sanitize(p.SizeAMm, 24f) * 0.001f * sizeMul, 0.006f, 0.12f);
            float housingSize = MathEx.Clamp(MathEx.Sanitize(p.SizeBMm, 95f) * 0.001f * sizeMul, 0.025f, 0.50f);

            float hard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : Math.Max(0.80f, defA.DefaultHardness);
            float res = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : 0.14f;
            float rough = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.35f));

            var pawlBody = new BodyParams
            {
                Material = p.MaterialA,
                Shape = p.ShapeA == ShapeKind.WaterPool ? ShapeKind.Box : p.ShapeA,
                Size = pawlSize,
                Hardness = hard,
                Resonance = res,
                Roughness = rough,
                Unevenness = defA.DefaultUnevenness
            };
            var housingBody = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB == ShapeKind.WaterPool ? ShapeKind.Cylinder : p.ShapeB,
                Size = housingSize,
                Hardness = Math.Max(0.75f, defB.DefaultHardness),
                Resonance = MathEx.Clamp(res * 1.15f, 0.05f, 0.45f),
                Roughness = rough,
                Unevenness = defB.DefaultUnevenness,
                IsStatic = true
            };

            float rateStart = MathEx.Clamp(MathEx.Sanitize(p.RateStartHz, 18f) * tempo, 2.0f, RatchetMaxRateHz);
            float rateEnd = p.RateEndHz > 0.1f
                ? MathEx.Clamp(p.RateEndHz * tempo, 2.0f, RatchetMaxRateHz)
                : rateStart;
            float regularity = MathEx.Clamp01(MathEx.Sanitize(p.Regularity, 0.85f));
            float strokeHz = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 0f), 0f, 20f);
            float strokeDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0f));
            float clickSpeed = MathEx.Clamp(MathEx.Sanitize(p.SpeedMs, 2.4f), 0.3f, 20.0f);

            // 強い共鳴抑制でキンキン鳴らさず乾いた歯車噛み合いクリックにする
            float effSup = MathEx.Clamp(1.0f - res * 1.1f, 0.55f, 0.90f);

            float[] local = new float[maxLen];
            var rng = new FastDeterministicRng(layerSeed ^ 0x4E35F21B);

            float tCur = 0.004f;
            int clickIdx = 0;
            int maxClicks = Math.Min(RatchetMaxEvents, Math.Max(6, (int)(Math.Max(rateStart, rateEnd) * durSec * 1.6f) + 12));
            float jitterSpan = MathEx.Lerp(0.38f, 0.03f, regularity);

            while (tCur < durSec - 0.004f && clickIdx < maxClicks)
            {
                float u = durSec > 1e-5f ? MathEx.Clamp01(tCur / durSec) : 0f;
                float strokeEnv = strokeHz > 0.05f && strokeDepth > 0.01f
                    ? MathEx.Clamp(1.0f - strokeDepth * 0.55f * (0.5f - 0.5f * (float)Math.Cos(TwoPi * strokeHz * tCur)), 0.30f, 1.15f)
                    : 1.0f;

                float instRate = MathEx.Lerp(rateStart, rateEnd, u) * strokeEnv;
                float safeRate = Math.Max(2.0f, instRate);

                float ampJit = rng.Range(0.78f, 1.14f) * (0.80f + 0.25f * u) * strokeEnv;
                var ev = new ImpactEvent(tCur, Vec3.Zero, Vec3.UnitY, clickSpeed * ampJit, 0.35f, 0.72f * ampJit);
                ModalSynthesizer.SynthesizeImpactPair(local, sr, ev, pawlBody, housingBody, layerSeed + clickIdx * 97, effSup);

                float dt = (1.0f / safeRate) * rng.Range(1.0f - jitterSpan, 1.0f + jitterSpan);
                tCur += Math.Max(0.008f, dt);
                clickIdx++;
            }

            float peak = 0f;
            for (int i = 0; i < maxLen; i++)
            {
                float a = Math.Abs(local[i]);
                if (a > peak) peak = a;
            }
            float norm = peak > 1e-5f ? (0.82f / peak) : 1.0f;

            for (int i = 0; i < maxLen; i++)
            {
                float s = local[i] * norm;
                int rem = maxLen - 1 - i;
                if (rem < 64) s *= rem / 64.0f;
                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 14. CoilSpring: 金属コイルバネの分散チャープ共鳴＋鋼鉄弾きアタック
        // =====================================================================
        private static readonly float[] SpringModeRatios = { 1.00f, 1.54f, 2.31f, 3.18f, 4.42f, 5.87f, 7.65f, 9.80f };
        private static readonly float[] SpringModeWeights = { 1.00f, 0.72f, 0.58f, 0.44f, 0.34f, 0.24f, 0.16f, 0.11f };

        private static void RenderCoilSpring(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, int layerSeed, ref FastDeterministicRng rng)
        {
            float baseHz = ClampFreq(MathEx.Sanitize(p.FreqStartHz, 190f) * pitchScale, sr);
            float baseDecay = MathEx.Clamp(MathEx.Sanitize(p.DecayMs, 380f) * 0.001f, 0.035f, 2.5f);
            float tension = MathEx.Clamp01(MathEx.Sanitize(p.Roughness, 0.55f));
            float drive = MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.35f));
            float wobbleDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0f));

            int maxLen = Math.Min(totalFrames - startFrame, Math.Max(durFrames, (int)(baseDecay * 5.0f * sr)));
            if (maxLen <= 16) return;

            float invSr = 1.0f / sr;
            int modeCount = SpringModeRatios.Length;
            float[] phases = new float[modeCount];
            float[] freqs = new float[modeCount];
            float[] decays = new float[modeCount];
            float[] delays = new float[modeCount];

            float pitchBendDepth = MathEx.Lerp(0.30f, 0.10f, tension) * (0.7f + 0.6f * drive);
            float wobbleHz = p.ModRateHz > 0.5f
                ? MathEx.Clamp(p.ModRateHz, 2.0f, 35.0f)
                : MathEx.Clamp(baseHz * 0.075f, 5.5f, 19.0f);

            for (int m = 0; m < modeCount; m++)
            {
                freqs[m] = MathEx.Clamp(baseHz * SpringModeRatios[m] * rng.Range(0.985f, 1.015f), 40f, sr * 0.42f);
                decays[m] = baseDecay / (float)Math.Pow(SpringModeRatios[m], 0.65);
                delays[m] = (modeCount - 1 - m) * 0.0011f; // 高次倍音が先行するバネ分散特性
                phases[m] = rng.Range(0f, 0.6f);
            }

            // 冒頭に硬質な鋼鉄弾きアタックを重ねて立ち上がりの実在感を補強
            if (drive > 0.12f)
            {
                AddMechHardClick(buf, ch, totalFrames, sr, startFrame,
                    ClampFreq(baseHz * 14f, sr), 1.1f, ClampFreq(baseHz * 5.5f, sr), 0.30f, drive,
                    0.55f * drive * gain, panL, panR, ref rng);
            }

            for (int i = 0; i < maxLen; i++)
            {
                float t = i * invSr;
                float bend = 1.0f + pitchBendDepth * (float)Math.Exp(-t / 0.055f)
                           + (0.065f * wobbleDepth) * (float)Math.Sin(TwoPi * wobbleHz * t) * (float)Math.Exp(-t / (baseDecay * 0.9f));

                float sum = 0f;
                for (int m = 0; m < modeCount; m++)
                {
                    float tm = t - delays[m];
                    if (tm < 0f) continue;
                    float env = (tm < 0.0012f ? tm / 0.0012f : 1.0f) * (float)Math.Exp(-tm / decays[m]);
                    if (env < 1e-5f) continue;

                    float instFreq = freqs[m] * bend;
                    float nyqSoft = sr * 0.44f;
                    float nyqHard = sr * 0.48f;
                    if (instFreq >= nyqHard) continue;
                    float nyqAtten = instFreq <= nyqSoft ? 1.0f : MathEx.Clamp01((nyqHard - instFreq) / Math.Max(1f, nyqHard - nyqSoft));

                    phases[m] += TwoPi * instFreq * invSr;
                    if (phases[m] > TwoPi) phases[m] -= TwoPi;
                    sum += (float)Math.Sin(phases[m]) * env * nyqAtten * SpringModeWeights[m];
                }

                float s = sum * 0.32f;
                if (drive > 0.15f) s = SoftSaturate(s, 1.0f + drive * 1.4f);
                int rem = maxLen - 1 - i;
                if (rem < 64) s *= rem / 64.0f;
                if (MathEx.IsFinite(s)) AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // Helpers
        // =====================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ClampFreq(float hz, int sr)
        {
            return MathEx.Clamp(hz, 22f, sr * 0.44f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SoftSaturate(float x, float drive)
        {
            float v = x * drive;
            return (float)Math.Tanh(v) / (float)Math.Tanh(Math.Max(1.0f, drive * 0.75f));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ComputeTrapezoidEnv(int i, int len, int attFrames, int relFrames)
        {
            float env = 1.0f;
            if (i < attFrames)
                env *= 0.5f * (1.0f - (float)Math.Cos(Math.PI * i / attFrames));
            int rem = len - 1 - i;
            if (rem < relFrames)
                env *= 0.5f * (1.0f - (float)Math.Cos(Math.PI * Math.Max(0, rem) / relFrames));
            return env;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void AddSample(float[] buf, int ch, int frame, float sample, float panL, float panR)
        {
            if (ch == 1)
            {
                buf[frame] += sample;
            }
            else
            {
                int idx = frame * 2;
                buf[idx] += sample * panL;
                buf[idx + 1] += sample * panR;
            }
        }
    }
}
