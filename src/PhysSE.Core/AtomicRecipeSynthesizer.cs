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
                        ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 180f) * 0.0045f, 0.03f, 2.5f)
                        : (layer.Kind == AtomicPrimitiveKind.MaterialImpact
                            ? 0.65f
                            : (layer.Kind == AtomicPrimitiveKind.MaterialFriction
                                ? 0.35f
                                : (layer.Kind == AtomicPrimitiveKind.CoilSpring
                                    ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 75f) * 0.006f, 0.08f, 2.5f)
                                    : (layer.Kind == AtomicPrimitiveKind.RatchetTrain
                                        ? 0.22f
                                        : (layer.Kind == AtomicPrimitiveKind.MechLatch
                                            ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 1000f / Math.Max(4.0f, MaterialLibrary.Get(layer.MaterialB).BaseDamping)) * 0.006f, 0.05f, 0.45f)
                                            : (layer.Kind == AtomicPrimitiveKind.RotorHousing
                                                ? 0.25f
                                                : (layer.Kind == AtomicPrimitiveKind.ShockPulse
                                                    ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 110f) * 0.003f, 0.02f, 1.0f)
                                                    : 0.06f)))))));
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
                        case AtomicPrimitiveKind.RotorHousing:
                            RenderRotorHousing(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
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
            float f0 = ClampFreq(ResolvePositive(p.FreqStartHz, 4500f) * pitchScale, sr);
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 2.2f), 0.35f, 35.0f);
            float q = MathEx.Clamp(ResolvePositive(p.Q, 1.8f), 0.4f, 18.0f);
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.25f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));

            float speed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 3.0f), 0.05f, 80.0f);
            float load = MathEx.Clamp01(ResolveNonNegative(p.NormalLoad, 0.5f));
            float speedMul = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.78), 0.18f, 3.20f);
            float loadMul = (float)Math.Pow(2.0f, (load - 0.5f) * 1.3f);
            float speedSharp = MathEx.Clamp((float)Math.Pow(3.0f / speed, 0.35), 0.38f, 1.65f);
            float loadSharp = MathEx.Lerp(1.18f, 0.76f, load);
            float defaultContactMs = decayMs * 0.45f;
            float contactMs = MathEx.Clamp(ResolvePositive(p.AttackMs, defaultContactMs) * speedSharp * loadSharp, 0.05f, 3.8f);

            float stiffnessNorm = MathEx.Clamp01((1.0f - rough) * 0.78f + drive * 0.22f);
            float internalLoss = MathEx.Clamp01(rough * 0.65f + (1.0f - MathEx.Clamp01(q / 10.0f)) * 0.35f);
            AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                f0, contactMs,
                stiffnessNorm, internalLoss, drive, gain * speedMul * loadMul, panL, panR, ref rng);
        }

        // =====================================================================
        // 2. ModalBody: 6 モード減衰共鳴体（金属・木・ガラス・結晶・鐘）
        // =====================================================================
        private static void RenderModalBody(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 440f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 180f), 6.0f, 4000f);
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 2.0f), 0.3f, 200f);
            float inharm = MathEx.Clamp01(ResolveNonNegative(p.Inharmonicity, 0.35f));
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.25f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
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
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 900f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float q = MathEx.Clamp(ResolvePositive(p.Q, 4.5f), 0.5f, 32.0f);
            float inharm = MathEx.Clamp01(ResolveNonNegative(p.Inharmonicity, 0.25f));
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.45f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 18f), 1f, 500f);
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 40f), 4f, 1500f);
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
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 500f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float q = MathEx.Clamp(ResolvePositive(p.Q, 2.2f), 0.45f, 24.0f);
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.45f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0f));
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 45f), 2f, 1500f);
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 90f), 8f, 2500f);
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
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 160f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, 38f) * pitchScale, sr) : ClampFreq(fStart * 0.32f, sr);
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 110f), 8f, 2000f);
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 1.2f), 0.2f, 50f);
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.35f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));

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
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 550f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart * 2.2f) * pitchScale, sr) : ClampFreq(fStart * 2.2f, sr);
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 45f), 4f, 1500f);
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 1.5f), 0.3f, 80f);
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.1f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0f));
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
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 3200f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float rateStart = MathEx.Clamp(ResolvePositive(p.RateStartHz, 65f) * tempo, 2f, 800f);
            float rateEnd = p.RateEndHz > 0.5f ? MathEx.Clamp(MathEx.Sanitize(p.RateEndHz, rateStart) * tempo, 2f, 800f) : rateStart;
            float regularity = MathEx.Clamp01(ResolveNonNegative(p.Regularity, 0.25f));
            float grainMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 8.0f), 1.0f, 60.0f);
            float q = MathEx.Clamp(ResolvePositive(p.Q, 3.0f), 0.5f, 20.0f);
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.45f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0f));
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 10f), 1f, 400f);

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
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 220f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float q = MathEx.Clamp(ResolvePositive(p.Q, 1.8f), 0.5f, 20.0f);
            float inharm = MathEx.Clamp01(ResolveNonNegative(p.Inharmonicity, 0.25f));
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, 0.1f));
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float attackMs = MathEx.Clamp(ResolvePositive(p.AttackMs, 25f), 1f, 2000f);
            float decayMs = MathEx.Clamp(ResolvePositive(p.DecayMs, 80f), 5f, 3000f);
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
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 220f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 1000f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float speed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 3.2f), 0.1f, 80.0f);
            float hard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float res = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defA.DefaultResonance;
            float roughA = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defA.DefaultRoughness;
            float roughB = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defB.DefaultRoughness;
            float unevenA = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defA.DefaultUnevenness;
            float unevenB = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defB.DefaultUnevenness;

            var bodyA = new BodyParams
            {
                Material = p.MaterialA,
                Shape = p.ShapeA,
                Size = sizeAM,
                Hardness = hard,
                Resonance = res,
                Roughness = roughA,
                Unevenness = unevenA
            };
            var bodyB = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB,
                Size = sizeBM,
                Hardness = p.Hardness >= 0f ? hard : defB.DefaultHardness,
                Resonance = p.Resonance >= 0f ? res : defB.DefaultResonance,
                Roughness = roughB,
                Unevenness = unevenB,
                IsStatic = true
            };

            bool explicitShort = p.DurationSec > 0.008f && p.DurationSec < 1.25f;
            int tailPad = explicitShort ? (int)(0.035f * sr) : 0;
            int targetLen = explicitShort
                ? Math.Max(durFrames + tailPad, (int)(0.045f * sr))
                : Math.Max(durFrames, (int)(1.35f * sr));
            int maxLen = Math.Min(totalFrames - startFrame, targetLen);
            if (maxLen <= 16) return;

            // 短いdurationSec指定時（目覚ましベル連打や短打）は余韻を物理的に抑制してサイレン化を防ぐ
            float shortSup = explicitShort && p.DurationSec < 0.25f
                ? MathEx.Clamp01((0.25f - p.DurationSec) / 0.22f) * 0.65f
                : 0.0f;

            float[] local = new float[maxLen];
            var ev = new ImpactEvent(0f, Vec3.Zero, Vec3.UnitY, speed, 0f, 1.0f);
            ModalSynthesizer.SynthesizeImpactPair(local, sr, ev, bodyA, bodyB, layerSeed, shortSup);

            // 他プリミティブと揃えた実効レベルへ自動スケーリング
            float peak = 0f;
            for (int i = 0; i < maxLen; i++)
            {
                float a = Math.Abs(local[i]);
                if (a > peak) peak = a;
            }
            // 速度と法線荷重に応じた物理エネルギー差を保持（一律正規化によるダイナミクス圧縮を防ぐ）
            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float loadMul = (float)Math.Pow(2.0f, (load - 0.5f) * 1.2f);
            float physTarget = MathEx.Clamp((float)Math.Pow(speed / 4.2f, 0.90) * 0.88f * loadMul, 0.06f, 2.20f);
            float norm = peak > 1e-5f ? Math.Min(physTarget / peak, 6.0f) : 1.0f;
            int fadeStart = explicitShort ? (int)(maxLen * 0.62f) : (maxLen - 64);
            int fadeSpan = Math.Max(64, maxLen - fadeStart);

            for (int i = 0; i < maxLen; i++)
            {
                float s = local[i] * norm;
                if (i >= fadeStart)
                {
                    float u = MathEx.Clamp01((float)(maxLen - 1 - i) / fadeSpan);
                    s *= u * u;
                }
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
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 200f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 1200f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float slideSpeed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 0.45f), 0.05f, 20.0f);
            float hard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float res = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defA.DefaultResonance;
            float roughA = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defA.DefaultRoughness;
            float roughB = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defB.DefaultRoughness;
            float unevenA = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defA.DefaultUnevenness;
            float unevenB = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defB.DefaultUnevenness;
            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float loadScale = (float)Math.Pow(2.0f, (load - 0.5f) * 1.4f);
            float forceScale = MathEx.Clamp((0.75f + MathEx.Clamp01(MathEx.Sanitize(p.Drive, 0.25f)) * 1.5f) * loadScale, 0.2f, 3.6f);

            var bodyA = new BodyParams
            {
                Material = p.MaterialA,
                Shape = p.ShapeA,
                Size = sizeAM,
                Hardness = hard,
                Resonance = res,
                Roughness = roughA,
                Unevenness = unevenA
            };
            var bodyB = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB,
                Size = sizeBM,
                Hardness = p.Hardness >= 0f ? hard : defB.DefaultHardness,
                Resonance = p.Resonance >= 0f ? res : defB.DefaultResonance,
                Roughness = roughB,
                Unevenness = unevenB,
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
            // 摺動速度・押付力に応じた物理レベルを保持（弱摺動が終端衝突と同じ音量に潰れるのを防ぐ）
            float physTarget = MathEx.Clamp((float)Math.Pow(slideSpeed / 2.2f, 0.65) * 0.42f * MathEx.Clamp(forceScale, 0.4f, 1.6f), 0.06f, 0.78f);
            float norm = peak > 1e-5f ? Math.Min(physTarget / peak, 3.2f) : 1.0f;

            int attFrames = Math.Max(4, Math.Min(maxLen / 3, (int)(MathEx.Clamp(ResolvePositive(p.AttackMs, 20f), 1f, 400f) * 0.001f * sr)));
            int relFrames = Math.Max(16, Math.Min(maxLen / 3, (int)(MathEx.Clamp(ResolvePositive(p.DecayMs, 80f), 8f, 600f) * 0.001f * sr)));

            for (int i = 0; i < maxLen; i++)
            {
                float env = ComputeTrapezoidEnv(i, maxLen, attFrames, relFrames);
                AddSample(buf, ch, startFrame + i, local[i] * norm * env * gain, panL, panR);
            }
        }


        // =====================================================================
        // 11. MechLatch: 汎用物理ラッチ・接点衝突（音速 c=sqrt(E/rho) × 実寸サイズ × 材質物性）
        // =====================================================================
        private static float ComputeMaterialStiffnessNorm(MaterialDefinition def)
        {
            // ヤング率 [GPa] の対数スケールによる連続剛性指標 (0.0=軟質ゴム .. 0.40=硬質樹脂 .. 0.90=鋼鉄)
            return MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05f, def.YoungsModulusGpa)) + 1.0f) / 3.65f);
        }

        private static float ComputeMaterialInternalLoss(MaterialDefinition def)
        {
            // 内部減衰・粘弾性損失の連続指標 (0.04=真鍮鐘 .. 0.08=鋼鉄 .. 0.78=硬質樹脂 .. 0.98=ゴム)
            return MathEx.Clamp01((def.BaseDamping / 58.0f) * 0.72f + def.ViscoelasticLoss * 0.90f);
        }

        private static float ComputeMaterialSoundSpeed(MaterialDefinition def)
        {
            // 縦波音速 c = sqrt(E / rho) [m/s]
            double ePa = Math.Max(0.05, def.YoungsModulusGpa) * 1e9;
            double rho = Math.Max(50.0, def.DensityKgM3);
            return MathEx.Clamp((float)Math.Sqrt(ePa / rho), 180f, 6500f);
        }

        // =====================================================================
        // 11. MechLatch: 汎用剛体接触＋薄肉シェル／空洞結合共鳴（バイアスゼロ・連続物理）
        // =====================================================================
        private static void RenderMechLatch(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 25f) * 0.001f, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 120f) * 0.001f, 0.005f, 3.0f);

            float stiffA = ComputeMaterialStiffnessNorm(defA);
            float lossA = ComputeMaterialInternalLoss(defA);
            float stiffB = ComputeMaterialStiffnessNorm(defB);
            float lossB = ComputeMaterialInternalLoss(defB);

            float effHard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float effRes = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defB.DefaultResonance;
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float speed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 3.0f), 0.05f, 80.0f);
            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;

            // 速度・法線荷重に応じた物理スケーリング（高速・高荷重ほど接触時間短縮・高域励起増・衝撃エネルギー増）
            float speedBright = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.24), 0.72f, 1.52f);
            float speedSharp = MathEx.Clamp((float)Math.Pow(3.0f / speed, 0.38), 0.36f, 1.70f);
            float speedEnergy = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.76), 0.18f, 2.80f);
            float loadEnergy = (float)Math.Pow(2.0f, (load - 0.5f) * 1.10f);
            float loadSharp = MathEx.Lerp(1.20f, 0.74f, load);
            float loadShellCouple = MathEx.Lerp(0.80f, 1.32f, load);
            // パラメータ1対1厳守: NormalLoad は接触時間短縮・エネルギー増のみを担い、Drive へ自動混入させない
            float effDrive = drive;

            // 縦波音速 c = sqrt(E / rho) と代表寸法 L から局所衝撃帯域を物理算出
            float cA = ComputeMaterialSoundSpeed(defA);
            float physClickHz = ClampFreq(MathEx.Clamp((cA / (float)Math.Pow(sizeAM, 0.72f)) * 0.072f * (0.72f + 0.48f * effHard) * speedBright * pitchScale, 900f, 16500f), sr);
            bool hasExplicitFreqStart = MathEx.IsFinite(p.FreqStartHz) && p.FreqStartHz > 20f;
            float clickHz = hasExplicitFreqStart
                ? ClampFreq(p.FreqStartHz * pitchScale, sr)
                : physClickHz;

            float cB = ComputeMaterialSoundSpeed(defB);
            // 薄肉シェル・筐体の支配的曲げ／空洞フォルマント基本周波数 (f ∝ cB / L^1.32)
            float shapeFreqMul = p.ShapeB == ShapeKind.Plate ? 1.18f
                : (p.ShapeB == ShapeKind.Box ? 1.00f
                : (p.ShapeB == ShapeKind.Cylinder ? 0.92f : 0.85f));
            float physShellHz = ClampFreq(MathEx.Clamp((cB / (float)Math.Pow(Math.Max(0.012f, sizeBM), 1.32f)) * 0.022f * shapeFreqMul * pitchScale, 150f, 4200f), sr);
            float shellHz = p.FreqEndHz > 25f
                ? ClampFreq(p.FreqEndHz * pitchScale, sr)
                : physShellHz;

            // AttackMs は純粋に接触時間 [ms]（未指定時は材質硬さと実寸サイズから物理自動算出）
            float defaultContactMs = MathEx.Lerp(1.10f, 0.22f, effHard) * MathEx.Clamp((float)Math.Pow(sizeAM / 0.025f, 0.45), 0.45f, 2.20f);
            float contactMs = MathEx.Clamp(ResolvePositive(p.AttackMs, defaultContactMs) * speedSharp * loadSharp, 0.05f, 3.6f);
            float bounceDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.0f));
            float bounceGapSec = p.ModRateHz > 5f
                ? MathEx.Clamp(1.0f / p.ModRateHz, 0.0018f, 0.040f)
                : 0.0042f;
            float effStiff = MathEx.Clamp01(stiffA * 0.75f + effHard * 0.25f);
            float clickGain = gain * speedEnergy * loadEnergy;

            // 主接触トランジェント（高密度広帯域接触＋2段階高速散逸）
            AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                clickHz, contactMs, effStiff, lossA, effDrive, clickGain, panL, panR, ref rng);

            // 物理微小バウンス（ModDepth 指定時のみ、着座後の反発接触）
            if (bounceDepth > 0.04f)
            {
                int b1Start = startFrame + (int)(bounceGapSec * sr);
                if (b1Start < totalFrames)
                {
                    AddContactTransient(buf, ch, totalFrames, sr, b1Start,
                        ClampFreq(clickHz * rng.Range(1.02f, 1.12f), sr), contactMs * 0.76f,
                        effStiff, lossA, effDrive * 0.65f, 0.56f * bounceDepth * clickGain, panL, panR, ref rng);
                }
                if (bounceDepth > 0.52f)
                {
                    int b2Start = startFrame + (int)(bounceGapSec * 2.6f * sr);
                    if (b2Start < totalFrames)
                    {
                        AddContactTransient(buf, ch, totalFrames, sr, b2Start,
                            ClampFreq(clickHz * rng.Range(0.95f, 1.06f), sr), contactMs * 0.60f,
                            effStiff, lossA, effDrive * 0.45f, 0.24f * bounceDepth * clickGain, panL, panR, ref rng);
                    }
                }
            }

            // 薄肉中空シェル＋内部空洞フォルマント共鳴（打撃質量 ρA*LA^3・筐体放射面積 LB^2・材質B物性で連続変化）
            float shapeShellFactor = p.ShapeB == ShapeKind.Box ? 1.00f
                : (p.ShapeB == ShapeKind.Cylinder ? 0.88f
                : (p.ShapeB == ShapeKind.Plate ? 0.82f : 0.45f));
            float massA = defA.DensityKgM3 * sizeAM * sizeAM * sizeAM;
            float heavyScale = MathEx.Clamp01(((float)Math.Log10(Math.Max(1e-4f, massA)) + 3.0f) / 3.2f);
            float enclosureScale = MathEx.Clamp01((sizeBM - 0.04f) / 0.24f);
            float massEnclosureEnergy = heavyScale * 0.55f + enclosureScale * 0.45f;
            float shellCoupling = shapeShellFactor * (0.34f + 0.66f * effRes) * (0.52f + 0.68f * MathEx.Clamp01(lossB * 0.70f + massEnclosureEnergy * 0.85f));
            if (shellCoupling > 0.05f)
            {
                float matDampTau = 1.0f / Math.Max(4.0f, defB.BaseDamping);
                float userDecaySec = MathEx.Clamp(ResolvePositive(p.DecayMs, matDampTau * 1000f) * 0.001f, 0.004f, 0.42f);
                float sizeTailBoost = MathEx.Lerp(0.85f, 1.55f, enclosureScale);
                float shellTau = MathEx.Clamp(userDecaySec * sizeTailBoost * MathEx.Lerp(0.36f, 1.15f, effRes) * MathEx.Lerp(1.25f, 0.36f, lossB), 0.0038f, 0.36f);
                // 打撃質量と筐体サイズが大きいほど接触スパイクに対するボディ放射エネルギー比が高まる
                float baseRatio = MathEx.Lerp(0.46f, 0.96f, MathEx.Clamp01(Math.Max(lossB, massEnclosureEnergy)));
                float shellGainRatio = MathEx.Clamp(baseRatio * shellCoupling * loadShellCouple * (1.0f + 0.65f * heavyScale * enclosureScale), 0.16f, 1.55f);
                AddHollowShellResonance(buf, ch, totalFrames, sr, startFrame,
                    shellHz, shellTau, sizeBM, stiffB, lossB,
                    shellGainRatio * clickGain, panL, panR, ref rng);
            }

            // 運動量伝達 (J = mA * v * F_N) による構造初撃インパルス（大質量×大型筐体の高エネルギー衝突時のみ連続的に立ち上がる）
            float momentumCoupling = heavyScale * enclosureScale;
            if (momentumCoupling > 0.12f)
            {
                float momNorm = MathEx.Clamp01((momentumCoupling - 0.12f) / 0.88f);
                float momAmp = (momNorm * momNorm) * 1.15f * loadShellCouple * clickGain;
                float momHz = ClampFreq(MathEx.Clamp(shellHz * 0.58f, 68f, 340f), sr);
                float momTau = MathEx.Lerp(0.007f, 0.028f, enclosureScale) * MathEx.Lerp(1.15f, 0.72f, lossB);
                AddStructuralMomentumImpulse(buf, ch, totalFrames, sr, startFrame,
                    momHz, momTau, stiffB, lossB, momAmp, panL, panR, ref rng);
            }
        }

        // =====================================================================
        // 薄肉中空シェル＋内部空洞フォルマント共鳴（樹脂筐体・金属カバー・木箱の汎用物理モデル）
        // =====================================================================
        private static readonly float[] ShellFormantRatios = { 1.00f, 1.46f, 2.08f, 2.86f };
        private static readonly float[] ShellFormantWeights = { 0.85f, 1.00f, 0.62f, 0.34f };

        private static void AddHollowShellResonance(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float baseHz, float tauSec, float sizeBM, float stiffnessNorm, float internalLoss,
            float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-4f) return;
            float tau = MathEx.Clamp(tauSec, 0.0035f, 0.30f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(48, (int)(tau * 6.5f * sr)));
            float invSr = 1.0f / sr;
            float nyq = sr * 0.44f;

            // 基本筐体パネルモード + 4つの薄肉シェル曲げ／内部空洞結合フォルマント（ヘルムホルツ放射効率付き）
            var bpLow = new SvfFilter();
            var bp0 = new SvfFilter();
            var bp1 = new SvfFilter();
            var bp2 = new SvfFilter();
            var bp3 = new SvfFilter();

            float fLow = MathEx.Clamp(baseHz * 0.54f * rng.Range(0.95f, 1.05f), 110f, nyq);
            float f0 = MathEx.Clamp(baseHz * ShellFormantRatios[0] * rng.Range(0.96f, 1.04f), 140f, nyq);
            float f1 = MathEx.Clamp(baseHz * ShellFormantRatios[1] * rng.Range(0.96f, 1.04f), 200f, nyq);
            float f2 = MathEx.Clamp(baseHz * ShellFormantRatios[2] * rng.Range(0.96f, 1.04f), 320f, nyq);
            float f3 = MathEx.Clamp(baseHz * ShellFormantRatios[3] * rng.Range(0.96f, 1.04f), 480f, nyq);

            // Q は内部損失が高いほど広め（乾いた樹脂フォルマント）、低損失金属ほどシャープ
            float baseQ = MathEx.Lerp(4.6f, 2.8f, internalLoss);
            bpLow.SetCoefficients(fLow, baseQ * 0.65f, sr);
            bp0.SetCoefficients(f0, baseQ * 0.90f, sr);
            bp1.SetCoefficients(f1, baseQ * 1.15f, sr);
            bp2.SetCoefficients(f2, baseQ * 1.05f, sr);
            bp3.SetCoefficients(f3, baseQ * 0.85f, sr);

            // 各フォルマントの小型放射効率（ヘルムホルツ数 ka = π * f * L / c_air）
            // 小型部品では低域基本モードが自然に減衰し、大型筐体でのみ重厚に放射される
            double kaLow = Math.PI * fLow * sizeBM / 343.0;
            float radLow = MathEx.Clamp((float)((kaLow * kaLow) / (0.32 + kaLow * kaLow)), 0.02f, 1.0f);
            float rad0 = MathEx.Clamp((float)(Math.PI * f0 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f0 * sizeBM / 343.0, 2)), 0.10f, 1.0f);
            float rad1 = MathEx.Clamp((float)(Math.PI * f1 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f1 * sizeBM / 343.0, 2)), 0.15f, 1.0f);
            float rad2 = MathEx.Clamp((float)(Math.PI * f2 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f2 * sizeBM / 343.0, 2)), 0.20f, 1.0f);
            float rad3 = MathEx.Clamp((float)(Math.PI * f3 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f3 * sizeBM / 343.0, 2)), 0.25f, 1.0f);

            float excDur = MathEx.Clamp(MathEx.Lerp(0.00075f, 0.00145f, internalLoss) * MathEx.Clamp(sizeBM / 0.12f, 0.75f, 1.85f), 0.00050f, 0.0028f);
            float fastTau = Math.Max(0.0022f, tau * 0.38f);
            float slowTau = tau;
            float fastMix = MathEx.Lerp(0.56f, 0.76f, internalLoss);
            float slowMix = 1.0f - fastMix;

            float wLow = 0.72f * radLow * MathEx.Lerp(1.0f, 0.35f, internalLoss);
            float w0 = ShellFormantWeights[0] * rad0;
            float w1 = ShellFormantWeights[1] * rad1;
            float w2 = ShellFormantWeights[2] * rad2 * MathEx.Lerp(1.0f, 0.72f, internalLoss);
            float w3 = ShellFormantWeights[3] * rad3 * MathEx.Lerp(1.0f, 0.45f, internalLoss);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float exc = 0f;
                if (t < excDur)
                {
                    float u = t / excDur;
                    // ゼロ平均バイポーラ接触励振（直流・超低域漏れなし）
                    float bip = (float)Math.Sin(TwoPi * u) * (float)Math.Sin(Math.PI * u);
                    exc = bip * 1.55f + (float)Math.Sin(Math.PI * u) * rng.NextGaussian() * 0.70f;
                }

                // 2段階減衰（低損失金属筐体はボディ残響を保ち、高損失樹脂は乾いて急速収束）
                // Unity 0 dB 正規化バンドパスで Q 依存ゲイン暴走を抑え、正規化済み接触トランジェントと整合させる
                float env = fastMix * (float)Math.Exp(-t / fastTau) + slowMix * (float)Math.Exp(-t / slowTau);
                float s = (bpLow.ProcessBandPassUnity(exc) * wLow
                         + bp0.ProcessBandPassUnity(exc) * w0
                         + bp1.ProcessBandPassUnity(exc) * w1
                         + bp2.ProcessBandPassUnity(exc) * w2
                         + bp3.ProcessBandPassUnity(exc) * w3) * env * amp * 1.10f;

                if (MathEx.IsFinite(s))
                    AddSample(buf, ch, startFrame + i, s, panL, panR);
            }
        }

        private static void AddStructuralMomentumImpulse(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float baseHz, float tauSec, float stiffnessNorm, float internalLoss,
            float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-4f) return;
            float tau = MathEx.Clamp(tauSec, 0.005f, 0.045f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(48, (int)(tau * 6.0f * sr)));
            float invSr = 1.0f / sr;
            float nyq = sr * 0.44f;

            var midBp = new SvfFilter();
            midBp.SetCoefficients(MathEx.Clamp(baseHz * 2.6f, 180f, Math.Min(1100f, nyq)), 1.15f, sr);

            float phase = 0f;
            float phase2 = 0f;
            float thumpDur = MathEx.Clamp(tau * 0.25f, 0.0012f, 0.0045f);
            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float env = (float)Math.Exp(-t / tau);
                float fInst = baseHz * (1.0f + 0.55f * (float)Math.Exp(-t / (tau * 0.35f)));
                phase += TwoPi * fInst * invSr;
                phase2 += TwoPi * (fInst * 1.58f) * invSr;

                float bodyWave = ((float)Math.Sin(phase) * 0.72f + (float)Math.Sin(phase2) * 0.28f) * env;
                float burst = t < thumpDur ? (rng.NextGaussian() * (float)Math.Sin(Math.PI * t / thumpDur)) : 0f;
                float midPunch = midBp.ProcessBandPass(burst) * MathEx.Lerp(0.65f, 1.10f, stiffnessNorm);

                float s = (bodyWave * 0.68f + midPunch * 0.85f) * amp;
                if (MathEx.IsFinite(s))
                    AddSample(buf, ch, startFrame + i, s, panL, panR);
            }
        }

        // =====================================================================
        // 統一汎用物理接触トランジェント合成（全材質・全機構プリミティブ共通）
        // - 疎な6本FDN(SteelFdnDelayMs)と isSteel 二値分岐を完全廃止
        // - (A) サブmsバイポーラヘルツ衝撃＋ミクロアスペリティ多点接触クラスター
        // - (B) 10〜20kHz まで連続拡張する広帯域硬質エッジ（stiffnessNorm 連続連動）
        // - (C) 2段階急速散逸（0-2ms→2-12ms で 12〜18dB 急落）＋高密度非調和散乱
        // =====================================================================
        private static void AddContactTransient(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float centerHz, float contactMs, float stiffnessNorm, float internalLoss,
            float drive, float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-5f) return;
            float invSr = 1.0f / sr;
            float nyq = sr * 0.45f;
            float stiff = MathEx.Clamp01(stiffnessNorm);
            float loss = MathEx.Clamp01(internalLoss);
            float cSec = MathEx.Clamp(contactMs * 0.001f, 0.00005f, 0.0038f);

            // 2段階減衰時定数：接触直後 (0-2ms) の高速散逸と、極めて短い構造残響 (2-12ms)
            float fastTau = MathEx.Clamp(cSec * 1.15f + MathEx.Lerp(0.00022f, 0.00085f, 1.0f - loss), 0.00025f, 0.0022f);
            float slowTau = MathEx.Clamp(fastTau * MathEx.Lerp(3.2f, 1.6f, loss), 0.0012f, 0.0075f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(48, (int)(slowTau * 6.5f * sr)));

            // 連続物理帯域（ヤング率剛性が高いほど 10〜19kHz の超高域硬質エッジまで伸びる）
            float hpHz = MathEx.Clamp(centerHz * MathEx.Lerp(0.26f, 0.34f, stiff), 380f, 3600f);
            float lpHz = MathEx.Clamp(MathEx.Lerp(4200f, 19200f, stiff), 3400f, nyq);
            float coreBpHz = MathEx.Clamp(centerHz * MathEx.Lerp(0.82f, 0.52f, stiff), 850f, Math.Min(5600f, nyq * 0.55f));
            float edgeBpHz = MathEx.Clamp(Math.Max(centerHz * 1.45f, MathEx.Lerp(3200f, 9600f, stiff)), 2400f, nyq * 0.82f);

            var excHp = new SvfFilter();
            var outLp = new SvfFilter();
            var coreBp = new SvfFilter();
            var edgeBp = new SvfFilter();
            excHp.SetCoefficients(hpHz, 0.72f, sr);
            outLp.SetCoefficients(lpHz, 0.707f, sr);
            // Q は広く保ちコムフィルタ・音階感を排除（高密度・広帯域な実物接触音色）
            coreBp.SetCoefficients(coreBpHz, MathEx.Lerp(1.35f, 0.78f, stiff), sr);
            edgeBp.SetCoefficients(edgeBpHz, 0.75f, sr);

            // 4段オールパス拡散（疎なコムピークを作らずに高密度な構造散乱を生成）
            int ap0Len = MathEx.Clamp((int)(0.00017f * sr * rng.Range(0.88f, 1.12f)), 3, 24);
            int ap1Len = MathEx.Clamp((int)(0.00029f * sr * rng.Range(0.88f, 1.12f)), 4, 32);
            int ap2Len = MathEx.Clamp((int)(0.00047f * sr * rng.Range(0.88f, 1.12f)), 6, 48);
            int ap3Len = MathEx.Clamp((int)(0.00073f * sr * rng.Range(0.88f, 1.12f)), 8, 64);
            Span<float> ap0 = stackalloc float[ap0Len];
            Span<float> ap1 = stackalloc float[ap1Len];
            Span<float> ap2 = stackalloc float[ap2Len];
            Span<float> ap3 = stackalloc float[ap3Len];
            ap0.Clear(); ap1.Clear(); ap2.Clear(); ap3.Clear();
            int i0 = 0, i1 = 0, i2 = 0, i3 = 0;
            float apG = MathEx.Lerp(0.32f, 0.62f, stiff * (1.0f - loss * 0.65f));

            // 0〜1.3ms の非周期ミクロアスペリティ多点接触クラスター（4点）
            float m1T = rng.Range(0.00011f, 0.00026f);
            float m2T = rng.Range(0.00030f, 0.00058f);
            float m3T = rng.Range(0.00062f, 0.00108f);
            float m1A = rng.Range(0.42f, 0.72f) * (0.45f + 0.55f * stiff);
            float m2A = rng.Range(0.26f, 0.52f) * (0.35f + 0.65f * stiff);
            float m3A = rng.Range(0.16f, 0.34f) * (0.30f + 0.70f * stiff);

            float primaryWidth = MathEx.Clamp(cSec * 0.75f, 0.00006f, 0.00055f);
            float edgeWeight = MathEx.Lerp(0.18f, 0.68f, stiff);
            float scatterWeight = MathEx.Lerp(0.20f, 0.55f, (1.0f - loss) * (0.4f + 0.6f * stiff));
            float directWeight = MathEx.Lerp(0.95f, 1.12f, stiff);

            // 近接マイク初期反射 2タップのみ（材質共通）
            int er1 = (int)(0.0018f * sr);
            int er2 = (int)(0.0048f * sr);

            float prevN = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float n = rng.NextGaussian();
                float diffN = n - prevN * 0.42f; // 広帯域エッジ強調（中〜高域バランス維持）
                prevN = n;

                float imp = 0f;
                // 主接触バイポーラヘルツ衝撃
                if (t < primaryWidth)
                {
                    float u = t / primaryWidth;
                    float env0 = (float)Math.Sin(Math.PI * u);
                    float bip = (float)Math.Sin(TwoPi * u) * env0;
                    imp += bip * 1.55f + diffN * env0 * (0.75f + 0.55f * stiff);
                }

                // ミクロアスペリティ多点接触（0〜1.3ms の高密度「ジャキッ／カチッ」粒子）
                float dt1 = t - m1T;
                if (dt1 >= 0f && dt1 < 0.00016f)
                {
                    float u1 = dt1 / 0.00016f;
                    imp += m1A * ((float)Math.Sin(TwoPi * u1) * (float)Math.Sin(Math.PI * u1) + diffN * 0.65f);
                }
                float dt2 = t - m2T;
                if (dt2 >= 0f && dt2 < 0.00018f)
                {
                    float u2 = dt2 / 0.00018f;
                    imp += m2A * ((float)Math.Sin(TwoPi * u2) * (float)Math.Sin(Math.PI * u2) + diffN * 0.55f);
                }
                float dt3 = t - m3T;
                if (dt3 >= 0f && dt3 < 0.00020f)
                {
                    float u3 = dt3 / 0.00020f;
                    imp += m3A * ((float)Math.Sin(TwoPi * u3) * (float)Math.Sin(Math.PI * u3) + diffN * 0.45f);
                }

                // 接触直後の急速減衰広帯域摩擦・応力波バースト (0〜3ms)
                float burstEnv = (float)Math.Exp(-t / fastTau);
                imp += diffN * burstEnv * (0.28f + 0.42f * stiff);

                float exc = excHp.ProcessHighPass(imp);

                // 4段オールパス拡散（非周期・高密度散乱：コムフィルタ鳴りゼロ）
                float d0 = ap0[i0]; float y0 = -apG * exc + d0; ap0[i0] = exc + apG * y0; if (++i0 >= ap0Len) i0 = 0;
                float d1 = ap1[i1]; float y1 = -apG * y0 + d1;  ap1[i1] = y0 + apG * y1;  if (++i1 >= ap1Len) i1 = 0;
                float d2 = ap2[i2]; float y2 = -apG * y1 + d2;  ap2[i2] = y1 + apG * y2;  if (++i2 >= ap2Len) i2 = 0;
                float d3 = ap3[i3]; float y3 = -apG * y2 + d3;  ap3[i3] = y2 + apG * y3;  if (++i3 >= ap3Len) i3 = 0;

                // 2段階減衰エンベロープ（0-2ms の爆発的ピーク → 2-12ms で一気に -14〜-18dB 散逸）
                float twoStageEnv = 0.84f * burstEnv + 0.16f * (float)Math.Exp(-t / slowTau);

                float core = coreBp.ProcessBandPassUnity(exc) * 1.15f + exc * 0.30f;
                float edge = edgeBp.ProcessBandPassUnity(exc * 0.90f + y3 * 0.32f) * edgeWeight;
                // 基準ピーク ~1.0 に事前正規化してから任意の連続非線形ドライブを適用（初撃クレストファクタ保護・1.2ms 境界段差解消）
                float s = outLp.ProcessLowPass((core * directWeight + y3 * scatterWeight + edge * 0.65f) * twoStageEnv) * 0.32f;

                if (drive > 0.01f)
                    s = SoftSaturate(s, 1.0f + drive * 1.35f);

                s *= amp;
                if (MathEx.IsFinite(s))
                {
                    int fIdx = startFrame + i;
                    AddSample(buf, ch, fIdx, s, panL, panR);
                    if (fIdx + er1 < totalFrames)
                        AddSample(buf, ch, fIdx + er1, s * 0.10f, panR, panL);
                    if (fIdx + er2 < totalFrames)
                        AddSample(buf, ch, fIdx + er2, s * -0.05f, panL, panR);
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
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 60f) * 0.001f, 0.004f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 150f) * 0.001f, 0.008f, 3.0f);

            float stiffA = ComputeMaterialStiffnessNorm(defA);
            float lossA = ComputeMaterialInternalLoss(defA);
            float inharm = MathEx.Clamp01(ResolveNonNegative(p.Inharmonicity, stiffA));
            float effStiff = MathEx.Clamp01(stiffA * 0.75f + inharm * 0.25f);

            float v0 = MathEx.Clamp(ResolvePositive(p.SpeedMs, 1.5f), 0.05f, 80.0f);
            bool hasSpeedRamp = p.SpeedEndMs >= 0f && Math.Abs(p.SpeedEndMs - v0) > 0.02f;
            float v1 = hasSpeedRamp ? MathEx.Clamp(MathEx.Sanitize(p.SpeedEndMs, v0), 0.05f, 80.0f) : v0;
            bool isAccelerating = hasSpeedRamp && v1 > v0;
            bool isDecelerating = hasSpeedRamp && v1 < v0;
            float vRef = 0.5f * (v0 + v1);

            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float loadFrictionMul = (float)Math.Pow(2.0f, (load - 0.5f) * 0.90f);
            float loadFrameCouple = MathEx.Lerp(0.78f, 1.38f, load);

            float refSpeedBright = MathEx.Clamp((float)Math.Pow(vRef / 1.5f, 0.28), 0.68f, 1.75f);

            float cA = ComputeMaterialSoundSpeed(defA);
            float physLowHz = ClampFreq(MathEx.Clamp((cA / (float)Math.Pow(sizeAM, 0.72f)) * 0.055f * refSpeedBright * pitchScale, 500f, 11000f), sr);
            bool hasExplicitFreqStart = MathEx.IsFinite(p.FreqStartHz) && p.FreqStartHz > 20f;
            float lowHz = hasExplicitFreqStart
                ? ClampFreq(p.FreqStartHz * pitchScale, sr)
                : physLowHz;
            float highHz = p.FreqEndHz > lowHz + 200f
                ? ClampFreq(p.FreqEndHz * pitchScale, sr)
                : ClampFreq(Math.Max(lowHz * 3.2f, lowHz + 2400f), sr);

            float rough = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defA.DefaultRoughness;
            float uneven = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defA.DefaultUnevenness;
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float detentMix = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.0f));

            // 連続乾式クーロン摩擦（瞬時速度プロファイル連動・等エネルギー正規化SVFによる高域偏り解消）
            float cB = ComputeMaterialSoundSpeed(defB);
            float nyq = sr * 0.45f;
            float frameBodyHz = ClampFreq(MathEx.Clamp((cB / Math.Max(0.015f, sizeBM)) * 0.048f * pitchScale, 450f, 4200f), sr);
            float baseSurfHz = MathEx.Clamp((lowHz + highHz) * 0.46f, 1100f, 9200f);
            float baseEdgeHz = MathEx.Lerp(3200f, 10800f, effStiff);

            var frameBp = new SvfFilter();
            var surfaceBp = new SvfFilter();
            var edgeBp = new SvfFilter();
            frameBp.SetCoefficients(frameBodyHz, 1.35f, sr);

            // 平滑・高剛性表面では連続広帯域摩擦ノイズを抑制し、受け側構造帯域を保ちつつ高域ヒス暴走を防ぐ
            float smoothStiffAtten = MathEx.Clamp01(rough * rough) * MathEx.Lerp(0.85f, 0.14f, effStiff);
            float baseTexScale = (0.75f + 0.25f * drive) * loadFrictionMul * smoothStiffAtten * gain * 0.36f;
            float baseFrameGain = 0.26f * loadFrameCouple * baseTexScale;
            float baseSurfGain = 0.20f * baseTexScale;
            float baseEdgeGain = MathEx.Lerp(0.06f, 0.14f, effStiff) * baseTexScale;

            // 静摩擦から動摩擦へのブレイクアウェイ微小トランジェント（法線荷重が高いほど始動時の離脱衝撃が増大）
            if (load > 0.32f && (rough + uneven) > 0.20f)
            {
                float v0Scale = MathEx.Clamp((float)Math.Pow(v0 / 1.5f, 0.45), 0.40f, 1.85f);
                float breakawayAmp = (load - 0.28f) * (0.35f + 0.65f * uneven) * (0.55f + 0.45f * rough) * v0Scale * 0.85f * gain;
                float breakawayHz = ClampFreq(MathEx.Clamp(baseSurfHz * 1.15f, 1200f, nyq * 0.72f), sr);
                AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                    breakawayHz, MathEx.Lerp(0.42f, 0.18f, effStiff),
                    effStiff, lossA, drive * 0.5f, breakawayAmp, panL, panR, ref rng);
            }

            // 摺動中の接触圧力ゆらぎ（低周波ランダムウォーク：周期性ゼロ）
            float modLp = 0f;
            float modAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(18f, 55f, uneven), sr);
            float curSpeedGain = 1.0f;
            for (int i = 0; i < len; i++)
            {
                float u = (float)i / len;
                if ((i & 15) == 0)
                {
                    float vCur = isAccelerating
                        ? (v0 + (v1 - v0) * (float)Math.Pow(u, 1.35))
                        : (isDecelerating ? (v0 + (v1 - v0) * (float)Math.Pow(u, 0.72)) : v0);
                    float spBright = MathEx.Clamp((float)Math.Pow(vCur / 1.5f, 0.30), 0.65f, 1.85f);
                    curSpeedGain = MathEx.Clamp((float)Math.Pow(vCur / 1.5f, 0.46), 0.25f, 1.85f);

                    float surfHz = ClampFreq(MathEx.Clamp(baseSurfHz * (spBright / Math.Max(0.25f, refSpeedBright)), 900f, nyq * 0.78f), sr);
                    float edgeHz = ClampFreq(MathEx.Clamp(baseEdgeHz * spBright, 2200f, nyq * 0.82f), sr);
                    surfaceBp.SetCoefficients(surfHz, 1.05f, sr);
                    edgeBp.SetCoefficients(edgeHz, 0.82f, sr);
                }

                // 運動プロファイルに応じた非対称ストローク包絡（加速時は終端まで減衰させず急峻に駆動）
                float env = isAccelerating
                    ? (MathEx.Clamp01(u * 16.0f) * MathEx.Clamp01((1.0f - u) * 32.0f))
                    : (isDecelerating
                        ? (MathEx.Clamp01(u * 32.0f) * MathEx.Clamp01((1.0f - u) * 14.0f))
                        : (MathEx.Clamp01(u * 18.0f) * MathEx.Clamp01((1.0f - u) * 16.0f)));

                float n = rng.NextGaussian();

                modLp += modAlpha * (rng.NextGaussian() - modLp);
                float pressureMod = MathEx.Clamp(1.0f + modLp * MathEx.Lerp(0.18f, 0.55f, uneven), 0.35f, 1.65f);

                float s = (frameBp.ProcessBandPassNoiseNorm(n) * baseFrameGain
                         + surfaceBp.ProcessBandPassNoiseNorm(n) * baseSurfGain
                         + edgeBp.ProcessBandPassNoiseNorm(n) * baseEdgeGain) * curSpeedGain * env * pressureMod;
                if (MathEx.IsFinite(s)) AddSample(buf, ch, startFrame + i, s, panL, panR);
            }

            // 高剛性・凹凸表面の非周期ミクロアスペリティ引っ掛かり列（瞬時速度・法線荷重・剛性連動、周期音階化を防止）
            float durSec = (float)len / sr;
            float centerBase = MathEx.Clamp(Math.Max((lowHz + highHz) * 0.58f, MathEx.Lerp(1800f, 3800f, effStiff)), 1600f, sr * 0.36f);
            float asperityActivity = MathEx.Clamp01(uneven * 0.70f + effStiff * (0.28f + 0.52f * load));
            if (asperityActivity > 0.10f && durSec > 0.014f)
            {
                float tCur = rng.Range(0.002f, 0.008f);
                int hitCount = 0;
                int maxHits = 96;

                while (tCur < durSec - 0.004f && hitCount < maxHits)
                {
                    float u = MathEx.Clamp01(tCur / Math.Max(0.001f, durSec));
                    float vAt = isAccelerating
                        ? (v0 + (v1 - v0) * (float)Math.Pow(u, 1.35))
                        : (isDecelerating ? (v0 + (v1 - v0) * (float)Math.Pow(u, 0.72)) : v0);
                    float spGainAt = MathEx.Clamp((float)Math.Pow(vAt / 1.5f, 0.56), 0.24f, 2.20f);
                    float spBrightAt = MathEx.Clamp((float)Math.Pow(vAt / 1.5f, 0.24), 0.72f, 1.60f);
                    float hitAmp = rng.Range(0.10f, 0.30f) * 2.20f * (0.30f + 0.70f * effStiff) * (0.28f + 0.72f * uneven) * (0.70f + 0.30f * drive) * loadFrictionMul * spGainAt * gain;
                    float hitHz = ClampFreq(centerBase * spBrightAt * rng.Range(0.74f, 1.38f), sr);
                    int hFrame = startFrame + (int)(tCur * sr);
                    if (hFrame < totalFrames)
                    {
                        AddContactTransient(buf, ch, totalFrames, sr, hFrame,
                            hitHz, rng.Range(0.10f, 0.28f),
                            effStiff, lossA, drive * 0.45f,
                            hitAmp, panL, panR, ref rng);
                    }

                    // 瞬時速度 vAt 連動の非定常ポアソン間隔で金属引っ掛かりの自然な加速・減速密度を保持
                    float instRateMul = MathEx.Clamp((float)Math.Pow(vAt / 1.5f, 0.65), 0.35f, 2.80f);
                    float instCatchRate = MathEx.Clamp(MathEx.Lerp(14f, 72f, asperityActivity) * instRateMul, 8f, 140f);
                    float dt = (1.0f / instCatchRate) * rng.Range(0.30f, 2.15f);
                    tCur += Math.Max(0.0028f, dt);
                    hitCount++;
                }
            }

            if (detentMix > 0.08f && len > sr * 0.02f)
            {
                int detentFrame = startFrame + (int)(len * 0.48f);
                AddContactTransient(buf, ch, totalFrames, sr, detentFrame,
                    ClampFreq(Math.Max(lowHz * 1.4f, centerBase), sr), 0.38f,
                    effStiff, lossA, drive,
                    1.15f * detentMix * gain, panL, panR, ref rng);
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
            float pawlSize = MathEx.Clamp(ResolvePositive(p.SizeAMm, 24f) * 0.001f * sizeMul, 0.006f, 0.12f);
            float housingSize = MathEx.Clamp(ResolvePositive(p.SizeBMm, 95f) * 0.001f * sizeMul, 0.025f, 0.50f);

            float hard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : Math.Max(0.80f, defA.DefaultHardness);
            float res = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : 0.14f;
            float rough = MathEx.Clamp01(ResolveNonNegative(p.Roughness, defA.DefaultRoughness));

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

            float rateStart = MathEx.Clamp(ResolvePositive(p.RateStartHz, 18f) * tempo, 2.0f, RatchetMaxRateHz);
            float rateEnd = p.RateEndHz > 0.1f
                ? MathEx.Clamp(p.RateEndHz * tempo, 2.0f, RatchetMaxRateHz)
                : rateStart;
            float regularity = MathEx.Clamp01(ResolveNonNegative(p.Regularity, 0.85f));
            float strokeHz = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 0f), 0f, 20f);
            float strokeDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0f));
            float clickSpeed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 2.4f), 0.3f, 20.0f);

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
        // 14. CoilSpring (v6): 拘束金属コイルバネ導波管（サイレン/SFビブラート完全廃止）
        // =====================================================================
        private static void RenderCoilSpring(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, int layerSeed, ref FastDeterministicRng rng)
        {
            // 機構内部の拘束金属スプリングは「ビヨーン/サイレン」ではなく、短く硬質な金属線材弾き（25〜140ms）
            float baseHz = ClampFreq(ResolvePositive(p.FreqStartHz, 420f) * pitchScale, sr);
            if (baseHz < 260f) baseHz = 260f;
            float baseDecay = MathEx.Clamp(ResolvePositive(p.DecayMs, 75f) * 0.001f, 0.020f, 0.16f);
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));

            // 冒頭のバネ係合・解放の接触マイクロクリック
            AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                ClampFreq(Math.Max(2800f, baseHz * 6.5f), sr), 0.55f,
                0.85f, 0.12f, drive,
                0.68f * (0.45f + 0.55f * drive) * gain, panL, panR, ref rng);

            // 4ライン金属線材導波管FDN（LFOビブラート・大きなピッチベンドを完全撤去しサイレン化を永久防止）
            int maxLen = Math.Min(totalFrames - startFrame, Math.Max(48, (int)(baseDecay * 5.5f * sr)));
            if (maxLen <= 16) return;

            float invSr = 1.0f / sr;
            int d0 = MathEx.Clamp((int)(sr / (baseHz * 1.000f)), 8, 384);
            int d1 = MathEx.Clamp((int)(sr / (baseHz * 1.487f)), 6, 384);
            int d2 = MathEx.Clamp((int)(sr / (baseHz * 2.137f)), 5, 384);
            int d3 = MathEx.Clamp((int)(sr / (baseHz * 3.089f)), 4, 384);

            Span<float> l0 = stackalloc float[d0];
            Span<float> l1 = stackalloc float[d1];
            Span<float> l2 = stackalloc float[d2];
            Span<float> l3 = stackalloc float[d3];
            l0.Clear(); l1.Clear(); l2.Clear(); l3.Clear();
            int p0 = 0, p1 = 0, p2 = 0, p3 = 0;

            float g0 = MathEx.Clamp((float)Math.Exp(-d0 * invSr / baseDecay), 0.20f, 0.96f);
            float g1 = MathEx.Clamp((float)Math.Exp(-d1 * invSr / (baseDecay * 0.85f)), 0.20f, 0.96f);
            float g2 = MathEx.Clamp((float)Math.Exp(-d2 * invSr / (baseDecay * 0.70f)), 0.20f, 0.96f);
            float g3 = MathEx.Clamp((float)Math.Exp(-d3 * invSr / (baseDecay * 0.55f)), 0.20f, 0.96f);

            float dampAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Clamp(baseHz * 6.0f, 2200f, 9000f), sr);
            float f0 = 0f, f1 = 0f, f2 = 0f, f3 = 0f;
            var hp = new SvfFilter();
            hp.SetCoefficients(MathEx.Clamp(baseHz * 0.85f, 240f, 1800f), 0.70f, sr);

            for (int i = 0; i < maxLen; i++)
            {
                float t = i * invSr;
                float exc = t < 0.0008f ? (1.0f - t / 0.0008f) * rng.NextGaussian() * 1.2f : 0f;

                float y0 = l0[p0], y1 = l1[p1], y2 = l2[p2], y3 = l3[p3];
                float m0 = 0.5f * (y0 + y1 + y2 + y3) * g0;
                float m1 = 0.5f * (y0 - y1 + y2 - y3) * g1;
                float m2 = 0.5f * (y0 + y1 - y2 - y3) * g2;
                float m3 = 0.5f * (y0 - y1 - y2 + y3) * g3;

                f0 += dampAlpha * (m0 - f0);
                f1 += dampAlpha * (m1 - f1);
                f2 += dampAlpha * (m2 - f2);
                f3 += dampAlpha * (m3 - f3);

                l0[p0] = exc * 0.7f + f0;
                l1[p1] = exc * -0.6f + f1;
                l2[p2] = exc * 0.5f + f2;
                l3[p3] = exc * -0.4f + f3;

                if (++p0 >= d0) p0 = 0;
                if (++p1 >= d1) p1 = 0;
                if (++p2 >= d2) p2 = 0;
                if (++p3 >= d3) p3 = 0;

                float s = hp.ProcessHighPass((y0 - y1 + y2 - y3) * 0.28f) * (float)Math.Exp(-t / (baseDecay * 1.1f));
                int rem = maxLen - 1 - i;
                if (rem < 64) s *= rem / 64.0f;
                if (MathEx.IsFinite(s)) AddSample(buf, ch, startFrame + i, s * 0.45f * gain, panL, panR);
            }
        }


        // =====================================================================
        // 15. RotorHousing: 回転体・往復体の同期多次数励振＋固定筐体シェル共鳴
        // - 単一の回転位相 θ(t) = 2π∫f(t)dt に同期した多次数倍音・スロット/歯数側帯波・偏心AM・摺動ノイズ
        // - 回転数が掃引されても MaterialB / ShapeB / SizeBMm で決まる固定筐体シェル共鳴周波数は移動せず、
        //   加速・減速中に倍音が筐体フォルマントを横切ることで実物特有の立体的な共鳴変化を再現
        // =====================================================================
        private static void RenderRotorHousing(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            int tailFrames = (int)(0.12f * sr);
            int activeLen = Math.Min(totalFrames - startFrame, durFrames);
            int maxLen = Math.Min(totalFrames - startFrame, durFrames + tailFrames);
            if (activeLen <= 16 || maxLen <= 16) return;

            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 40f) * 0.001f, 0.003f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 140f) * 0.001f, 0.008f, 3.0f);

            float stiffA = ComputeMaterialStiffnessNorm(defA);
            float lossB = ComputeMaterialInternalLoss(defB);
            float cB = ComputeMaterialSoundSpeed(defB);

            float fStart = MathEx.Clamp(ResolvePositive(p.FreqStartHz, 60f) * pitchScale, 8f, sr * 0.25f);
            float fEnd = p.FreqEndHz > 1f
                ? MathEx.Clamp(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, 8f, sr * 0.25f)
                : fStart;

            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float rough = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defA.DefaultRoughness;
            float uneven = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defA.DefaultUnevenness;
            float effRes = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defB.DefaultResonance;
            float inharm = MathEx.Clamp01(ResolveNonNegative(p.Inharmonicity, 0.30f));
            float modRate = MathEx.Clamp(MathEx.Sanitize(p.ModRateHz, 0f), 0f, 120f);
            float modDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0f));

            // 固定筐体シェル共鳴周波数（回転数に依存しない静止フォルマント）
            float nyq = sr * 0.44f;
            float shapeFreqMul = p.ShapeB == ShapeKind.Plate ? 1.18f
                : (p.ShapeB == ShapeKind.Box ? 1.00f
                : (p.ShapeB == ShapeKind.Cylinder ? 0.92f : 0.85f));
            float baseShellHz = MathEx.Clamp((cB / (float)Math.Pow(Math.Max(0.012f, sizeBM), 1.32f)) * 0.022f * shapeFreqMul * pitchScale, 120f, 3800f);

            float fLow = MathEx.Clamp(baseShellHz * 0.54f * rng.Range(0.96f, 1.04f), 90f, nyq);
            float f0 = MathEx.Clamp(baseShellHz * ShellFormantRatios[0] * rng.Range(0.96f, 1.04f), 130f, nyq);
            float f1 = MathEx.Clamp(baseShellHz * ShellFormantRatios[1] * rng.Range(0.96f, 1.04f), 190f, nyq);
            float f2 = MathEx.Clamp(baseShellHz * ShellFormantRatios[2] * rng.Range(0.96f, 1.04f), 290f, nyq);
            float f3 = MathEx.Clamp(baseShellHz * ShellFormantRatios[3] * rng.Range(0.96f, 1.04f), 420f, nyq);

            float userQ = MathEx.Clamp(ResolvePositive(p.Q, 2.5f), 0.6f, 14.0f);
            float shellQ = MathEx.Clamp(MathEx.Lerp(4.8f, 2.4f, lossB) * MathEx.Lerp(0.65f, 1.45f, effRes) * (userQ / 2.5f), 1.0f, 12.0f);

            var bpLow = new SvfFilter();
            var bp0 = new SvfFilter();
            var bp1 = new SvfFilter();
            var bp2 = new SvfFilter();
            var bp3 = new SvfFilter();
            bpLow.SetCoefficients(fLow, Math.Max(0.9f, shellQ * 0.65f), sr);
            bp0.SetCoefficients(f0, shellQ * 0.90f, sr);
            bp1.SetCoefficients(f1, shellQ * 1.10f, sr);
            bp2.SetCoefficients(f2, shellQ * 1.00f, sr);
            bp3.SetCoefficients(f3, shellQ * 0.85f, sr);

            // ヘルムホルツ放射効率（大型筐体ほど低域が豊かに放射され、小型筐体は中高域中心）
            double kaLow = Math.PI * fLow * sizeBM / 343.0;
            float radLow = MathEx.Clamp((float)((kaLow * kaLow) / (0.28 + kaLow * kaLow)), 0.04f, 1.0f);
            float rad0 = MathEx.Clamp((float)(Math.PI * f0 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f0 * sizeBM / 343.0, 2)), 0.12f, 1.0f);
            float rad1 = MathEx.Clamp((float)(Math.PI * f1 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f1 * sizeBM / 343.0, 2)), 0.16f, 1.0f);
            float rad2 = MathEx.Clamp((float)(Math.PI * f2 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f2 * sizeBM / 343.0, 2)), 0.20f, 1.0f);
            float rad3 = MathEx.Clamp((float)(Math.PI * f3 * sizeBM / 343.0) / (float)Math.Sqrt(0.16 + Math.Pow(Math.PI * f3 * sizeBM / 343.0, 2)), 0.24f, 1.0f);

            float wLow = 0.82f * radLow;
            float w0 = ShellFormantWeights[0] * rad0;
            float w1 = ShellFormantWeights[1] * rad1;
            float w2 = ShellFormantWeights[2] * rad2 * MathEx.Lerp(1.0f, 0.72f, lossB);
            float w3 = ShellFormantWeights[3] * rad3 * MathEx.Lerp(1.0f, 0.50f, lossB);

            // ブラシ・ベアリング摺動＋冷却気流フィルタ（回転側サイズ・剛性に連動）
            var fricBp = new SvfFilter();
            var airBp = new SvfFilter();
            float fricBaseHz = MathEx.Clamp(MathEx.Lerp(1800f, 6800f, stiffA) * (float)Math.Pow(0.05f / Math.Max(0.008f, sizeAM), 0.25), 900f, nyq * 0.78f);
            fricBp.SetCoefficients(fricBaseHz, 0.95f, sr);
            airBp.SetCoefficients(MathEx.Clamp(baseShellHz * 1.35f, 350f, 4500f), 0.75f, sr);

            // 高次スロット／ギヤ噛み合い次数（Inharmonicity または RateStartHz で連続制御）
            float slotOrder = MathEx.Lerp(4.0f, 12.0f, inharm);
            float slotMix = (0.12f + 0.34f * inharm) * (0.55f + 0.45f * stiffA);

            int attFrames = Math.Max(8, Math.Min(activeLen / 2, (int)(MathEx.Clamp(ResolvePositive(p.AttackMs, 45f), 2f, 2500f) * 0.001f * sr)));
            int relFrames = Math.Max(16, Math.Min(activeLen / 2, (int)(MathEx.Clamp(ResolvePositive(p.DecayMs, 110f), 8f, 3000f) * 0.001f * sr)));

            float invSr = 1.0f / sr;
            float invActive = 1.0f / Math.Max(1, activeLen - 1);
            float logRatio = (float)Math.Log(fEnd / fStart);

            double theta = 0.0;
            double subTheta = 0.0;
            double lfoPhase = 0.0;
            double lfoInc = TwoPi * modRate * invSr;
            float jitLp = 0f;
            float jitAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(14f, 48f, uneven), sr);
            float prevN = 0f;
            var outLp = new SvfFilter();
            outLp.SetCoefficients(MathEx.Clamp(MathEx.Lerp(5500f, 15500f, stiffA), 3500f, nyq), 0.707f, sr);

            // 直接空気放射（吸排気・開口部）と固定筐体シェル共鳴の物理バランス
            float shellWet = MathEx.Clamp(0.45f + 0.45f * effRes, 0.25f, 0.92f);
            float directDry = MathEx.Clamp(0.38f - 0.16f * effRes + 0.20f * drive, 0.18f, 0.55f);

            for (int i = 0; i < maxLen; i++)
            {
                float exc = 0f;
                if (i < activeLen)
                {
                    float u = i * invActive;
                    float env = ComputeTrapezoidEnv(i, activeLen, attFrames, relFrames);

                    float n = rng.NextGaussian();
                    float diffN = n - prevN * 0.35f;
                    prevN = n;
                    jitLp += jitAlpha * (rng.NextGaussian() - jitLp);

                    float lfo = modRate > 0.05f ? (float)Math.Sin(lfoPhase) : 0f;
                    lfoPhase += lfoInc;

                    // 瞬時回転周波数 f(t)（指数掃引＋微小な回転ムラ）
                    float fCur = MathEx.Clamp(
                        fStart * (float)Math.Exp(logRatio * u)
                        * (1.0f + lfo * modDepth * 0.08f + jitLp * uneven * 0.035f),
                        6f, nyq * 0.48f);

                    double dTheta = TwoPi * fCur * invSr;
                    theta += dTheta;
                    if (theta > TwoPi * 64.0) theta -= TwoPi * 64.0;
                    subTheta += dTheta * 0.5;
                    if (subTheta > TwoPi * 64.0) subTheta -= TwoPi * 64.0;

                    float s1 = (float)Math.Sin(theta);
                    float s2 = (float)Math.Sin(theta * 2.0);
                    float s3 = (float)Math.Sin(theta * 3.0);
                    float s4 = (float)Math.Sin(theta * 4.0);
                    float s6 = (float)Math.Sin(theta * 6.0);

                    // 1) 基本＋多次数同期ハーモニクス（Drive で非線形・パルス性・高次倍音を増強）
                    float baseHarm = s1 * 0.72f
                        + s2 * (0.38f + 0.28f * drive)
                        + s3 * (0.20f + 0.26f * drive)
                        + s4 * (0.10f + 0.22f * drive)
                        + s6 * (0.05f + 0.16f * drive);

                    // 高 Drive 時は往復燃焼／磁気飽和に由来する非対称インパルス列成分を滑らかに加算
                    if (drive > 0.15f)
                    {
                        float pulse = (float)Math.Pow(0.5 + 0.5 * Math.Cos(theta), 2.0 + 4.0 * drive) * 2.0f - 0.55f;
                        float subPulse = (float)Math.Sin(subTheta) * (0.22f + 0.45f * uneven);
                        baseHarm = baseHarm * (1.0f - 0.35f * drive) + (pulse * 0.72f + subPulse * 0.32f) * drive;
                    }

                    // 2) 高次スロット／ギヤ歯噛み合い成分（1回転周期の側帯波AM付き）
                    float eccAm = 1.0f + (0.14f + 0.32f * uneven) * s1 + 0.08f * s2;
                    float slotTone = 0f;
                    if (fCur * slotOrder < nyq * 0.92f)
                    {
                        float st1 = (float)Math.Sin(theta * slotOrder);
                        float st2 = (fCur * slotOrder * 2.0f < nyq * 0.92f) ? (float)Math.Sin(theta * slotOrder * 2.0) * 0.35f : 0f;
                        slotTone = (st1 + st2) * slotMix * eccAm;
                    }

                    // 3) 回転数連動のベアリング・ブラシ摺動＋冷却気流（回転周期変調付き）
                    float speedNorm = MathEx.Clamp((float)Math.Sqrt(fCur / 60.0), 0.35f, 2.6f);
                    float fric = fricBp.ProcessBandPass(diffN) * (0.14f + 0.52f * rough) * speedNorm * eccAm;
                    float air = airBp.ProcessBandPass(n) * (0.08f + 0.26f * rough) * speedNorm;

                    // サイクルごとの微小なトルク／燃焼バラつき
                    float cycleVar = MathEx.Clamp(1.0f + jitLp * (0.10f + 0.38f * uneven), 0.45f, 1.55f);
                    exc = (baseHarm * 0.58f + slotTone * 0.42f + fric + air) * cycleVar * env;
                    if (drive > 0.05f)
                        exc = SoftSaturate(exc, 1.0f + drive * 1.85f);
                }

                // 固定筐体シェル共鳴バンクへ通す（静止フォルマント＋残響テール）
                float shellOut = bpLow.ProcessBandPass(exc) * wLow
                               + bp0.ProcessBandPass(exc) * w0
                               + bp1.ProcessBandPass(exc) * w1
                               + bp2.ProcessBandPass(exc) * w2
                               + bp3.ProcessBandPass(exc) * w3;

                float y = outLp.ProcessLowPass(shellOut * shellWet * 0.52f + exc * directDry);

                int rem = maxLen - 1 - i;
                if (rem < 96) y *= rem / 96.0f;

                if (MathEx.IsFinite(y))
                    AddSample(buf, ch, startFrame + i, y * gain * 0.85f, panL, panR);
            }
        }

        // =====================================================================
        // Helpers
        // =====================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ResolvePositive(float raw, float fallback)
        {
            return (MathEx.IsFinite(raw) && raw > 0f) ? raw : fallback;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ResolveNonNegative(float raw, float fallback)
        {
            return (MathEx.IsFinite(raw) && raw >= 0f) ? raw : fallback;
        }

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
