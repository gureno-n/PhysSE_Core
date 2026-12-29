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

        // 12 モード物理周波数比テーブル（調和 / 板・木 / 高剛性等方金属）
        private static readonly float[] HarmonicRatios = { 1.0f, 2.0f, 3.0f, 4.0f, 5.0f, 6.0f, 7.0f, 8.0f, 9.0f, 10.0f, 11.0f, 12.0f };
        private static readonly float[] PlateRatios = { 1.0f, 1.58f, 2.18f, 2.76f, 3.41f, 4.12f, 4.78f, 5.52f, 6.22f, 7.04f, 7.85f, 8.92f };
        private static readonly float[] MetallicRatios = { 1.000f, 1.078f, 1.158f, 1.482f, 1.835f, 2.290f, 2.756f, 3.314f, 4.180f, 5.404f, 6.890f, 8.933f };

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

            var motion = recipe.SliderMotion;
            var timeline = motion?.Compile();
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
                        ? MathEx.Clamp(ResolveModalDecayMs(layer) * 0.0045f, 0.03f, 2.5f)
                        : (layer.Kind == AtomicPrimitiveKind.MaterialImpact
                            ? (layer.EffectiveWallThicknessB > 0f ? Math.Max(0.45f, EstimateMechLatchTailSec(layer)) : 0.65f)
                            : (layer.Kind == AtomicPrimitiveKind.MaterialFriction
                                ? 0.35f
                                : (layer.Kind == AtomicPrimitiveKind.CoilSpring
                                    ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 75f) * 0.006f, 0.08f, 2.5f)
                                    : (layer.Kind == AtomicPrimitiveKind.RatchetTrain
                                        ? 0.22f
                                        : (layer.Kind == AtomicPrimitiveKind.MechLatch
                                            ? EstimateMechLatchTailSec(layer)
                                            : (layer.Kind == AtomicPrimitiveKind.RotorHousing
                                                ? 0.25f
                                                : (layer.Kind == AtomicPrimitiveKind.ShockPulse
                                                    ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 110f) * 0.003f, 0.02f, 1.0f)
                                                    : 0.06f)))))));
                    float end = t0 + dur + tail;
                    if (end > maxEnd) maxEnd = end;
                }
            }

            if (timeline != null)
            {
                maxEnd = Math.Max(maxEnd, timeline.DurationSec / tempo);
                if (timeline.HasMotion && motion.Friction != null && motion.Friction.Gain > 1e-4f)
                    maxEnd = Math.Max(maxEnd, timeline.Segments[timeline.LastMoving].End / tempo + 0.032f);
                var stop = motion.EndContact;
                if (stop != null && stop.Gain > 1e-4f)
                {
                    float tail = stop.Kind == AtomicPrimitiveKind.MechLatch ? EstimateMechLatchTailSec(stop) : 0.65f;
                    float duration = Math.Max(0.005f, MathEx.Sanitize(stop.DurationSec, 0.12f)) / tempo;
                    foreach (var segment in timeline.Segments)
                        if (segment.ArrivesAtStop && segment.SpeedMs * tempo >= motion.MinImpactSpeedMs)
                            maxEnd = Math.Max(maxEnd, segment.End / tempo + duration + tail);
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

                    RenderSingleLayer(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, i, gain, panL, panR, pitchScale, tempo, baseSeed);
                }
            }

            if (recipe.SliderMotion != null)
                RenderSliderMotion(interleavedBuffer, ch, totalFrames, sr, recipe.SliderMotion, tempo, pitchScale, baseSeed);

            ApplyPostChain(interleavedBuffer, ch, totalFrames, sr, recipe);
        }

        private static void RenderSingleLayer(
            float[] interleavedBuffer,
            int ch,
            int totalFrames,
            int sr,
            int startFrame,
            int durFrames,
            AtomicLayer layer,
            int layerIndex,
            float gain,
            float panL,
            float panR,
            float pitchScale,
            float tempo,
            int baseSeed)
        {
            var rng = new FastDeterministicRng(baseSeed ^ unchecked(layerIndex * 16777619 + 0x51F15E));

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
                    RenderMaterialImpact(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, baseSeed ^ unchecked(layerIndex * 9187 + 13));
                    break;
                case AtomicPrimitiveKind.MaterialFriction:
                    RenderMaterialFriction(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, baseSeed ^ unchecked(layerIndex * 9187 + 29));
                    break;
                case AtomicPrimitiveKind.MechLatch:
                    RenderMechLatch(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                    break;
                case AtomicPrimitiveKind.RailSlide:
                    RenderRailSlide(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                    break;
                case AtomicPrimitiveKind.RatchetTrain:
                    RenderRatchetTrain(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, tempo, baseSeed ^ unchecked(layerIndex * 9187 + 43));
                    break;
                case AtomicPrimitiveKind.CoilSpring:
                    RenderCoilSpring(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, baseSeed ^ unchecked(layerIndex * 9187 + 59), ref rng);
                    break;
                case AtomicPrimitiveKind.RotorHousing:
                    RenderRotorHousing(interleavedBuffer, ch, totalFrames, sr, startFrame, durFrames, layer, gain, panL, panR, pitchScale, ref rng);
                    break;
            }
        }

        private static void ApplyPostChain(float[] interleavedBuffer, int ch, int totalFrames, int sr, AtomicRecipe recipe)
        {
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

            // 観測距離伝搬フィルタ（ISO-9613 近似空気吸収 LPF + 近接効果低域シェルフ + ReverbMix>0 時のみ帯域制限初期反射）
            ApplyObservationDistanceFilter(interleavedBuffer, ch, totalFrames, sr, recipe.ListenerDistanceM, recipe.ReverbMix);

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

        internal static List<RawStemBuffer> SynthesizeRawStems(AtomicRecipe recipe, int sampleRate, bool forceMono)
        {
            var stems = new List<RawStemBuffer>();
            if (recipe == null) return stems;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            float tempo = MathEx.Clamp(MathEx.Sanitize(recipe.TempoScale, 1.0f), 0.25f, 4.0f);
            float pitchScale = MathEx.Clamp(MathEx.Sanitize(recipe.PitchScale, 1.0f), 0.25f, 4.0f);
            int baseSeed = recipe.Seed;
            float cavityTailSec = (recipe.Cavity != null && recipe.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
                ? CavityResonator.EstimateTailSec(recipe.Cavity, 0f)
                : 0f;

            if (recipe.Layers != null && recipe.Layers.Count > 0)
            {
                int count = Math.Min(recipe.Layers.Count, MaxLayers);
                for (int i = 0; i < count; i++)
                {
                    var layer = recipe.Layers[i];
                    if (layer == null) continue;

                    float gain = MathEx.Clamp(MathEx.Sanitize(layer.Gain, 0.8f), 0f, 3.0f);
                    if (gain <= 1e-4f) continue;

                    float startSec = Math.Max(0f, MathEx.Sanitize(layer.TimeSec, 0f)) / tempo;
                    float durSec = Math.Max(0.005f, MathEx.Sanitize(layer.DurationSec, 0.25f)) / tempo;
                    if (layer.Kind == AtomicPrimitiveKind.RailSlide)
                        durSec = MathEx.Clamp(durSec, RailSlideMinDurationSec, RailSlideMaxDurationSec);

                    float tailSec = EstimateLayerTailSec(layer) + cavityTailSec + 0.05f;
                    float clipSec = MathEx.Clamp(durSec + tailSec, 0.04f, 30.0f);
                    int totalFrames = Math.Max(16, (int)Math.Ceiling(clipSec * sr));
                    int durFrames = Math.Max(8, Math.Min(totalFrames, (int)Math.Ceiling(durSec * sr)));

                    // 各ステムはモノラル波形（中央定位）として合成し、layer.Pan はタイムライン定位属性へ渡す
                    float[] monoBuf = new float[totalFrames];
                    RenderSingleLayer(monoBuf, 1, totalFrames, sr, 0, durFrames, layer, i, gain, 1.0f, 1.0f, pitchScale, tempo, baseSeed);
                    ApplyPostChain(monoBuf, 1, totalFrames, sr, recipe);

                    float[] trimmed = StemPackaging.TrimTrailingSilence(monoBuf, 1, sr);
                    if (trimmed.Length == 0) continue;

                    float pan = forceMono ? 0f : MathEx.Clamp(MathEx.Sanitize(layer.Pan, 0f), -1f, 1f);
                    stems.Add(new RawStemBuffer
                    {
                        Name = BuildLayerStemName(layer, i),
                        StartOffsetSec = startSec,
                        Pan = pan,
                        Samples = trimmed,
                        Channels = 1,
                        SampleRate = sr,
                        SourceIndex = i
                    });
                }
            }

            if (recipe.SliderMotion != null)
            {
                var motion = recipe.SliderMotion;
                var timeline = motion.Compile();
                if (timeline.HasMotion)
                {
                    var slide = motion.Friction;
                    if (slide != null)
                    {
                        float gain = MathEx.Clamp(MathEx.Sanitize(slide.Gain, 0.8f), 0f, 3f);
                        float segStartSec = timeline.Segments[timeline.FirstMoving].Start / tempo;
                        float segEndSec = timeline.Segments[timeline.LastMoving].End / tempo;
                        float spanSec = segEndSec - segStartSec;
                        if (gain > 1e-4f && spanSec > 1e-4f)
                        {
                            float fullSec = MathEx.Clamp(segEndSec + cavityTailSec + 0.08f, 0.05f, 30f);
                            int fullFrames = Math.Max(16, (int)Math.Ceiling(fullSec * sr));
                            int startF = (int)Math.Floor(segStartSec * sr);
                            int endF = Math.Min(fullFrames, (int)Math.Ceiling(segEndSec * sr));
                            float[] monoBuf = new float[fullFrames];
                            var rng = new FastDeterministicRng(baseSeed ^ 0x547B76B);
                            RenderRailSlide(monoBuf, 1, fullFrames, sr, startF, Math.Max(1, endF - startF), slide, gain, 1f, 1f, pitchScale, ref rng, timeline, tempo);
                            ApplyPostChain(monoBuf, 1, fullFrames, sr, recipe);
                            float pan = forceMono ? 0f : MathEx.Clamp(MathEx.Sanitize(slide.Pan, 0f), -1f, 1f);
                            var extracted = StemPackaging.ExtractTrimmedMonoStem("Motion Slide", monoBuf, sr, 0f, pan, -1);
                            if (extracted != null) stems.Add(extracted);
                        }
                    }

                    var stop = motion.EndContact?.Clone();
                    if (stop != null)
                    {
                        float stopGain = MathEx.Clamp(MathEx.Sanitize(stop.Gain, 0.8f), 0f, 3f);
                        if (stopGain > 1e-4f)
                        {
                            int stopFrames = (int)Math.Ceiling(MathEx.Clamp(MathEx.Sanitize(stop.DurationSec, 0.12f) / tempo, 0.005f, 30f) * sr);
                            float tailSec = EstimateLayerTailSec(stop) + cavityTailSec + 0.06f;
                            int clipFrames = Math.Max(stopFrames + 16, (int)Math.Ceiling(((float)stopFrames / sr + tailSec) * sr));
                            var stopRng = new FastDeterministicRng(baseSeed ^ 0x625B19C);
                            int stopIdx = 0;
                            for (int i = 0; i < timeline.Segments.Length; i++)
                            {
                                var segment = timeline.Segments[i];
                                float speed = segment.SpeedMs * tempo;
                                if (!segment.ArrivesAtStop || speed < motion.MinImpactSpeedMs) continue;
                                stopIdx++;
                                stop.SpeedMs = speed;
                                float legacyMin = stop.Kind == AtomicPrimitiveKind.MaterialImpact ? 0.1f : 0.05f;
                                float gain = stopGain * MathEx.Clamp01(speed / legacyMin);

                                float[] monoBuf = new float[clipFrames];
                                if (stop.Kind == AtomicPrimitiveKind.MaterialImpact)
                                    RenderMaterialImpact(monoBuf, 1, clipFrames, sr, 0, stopFrames, stop, gain, 1f, 1f, pitchScale, baseSeed ^ unchecked(0x114FE27 + i * 9187));
                                else
                                    RenderMechLatch(monoBuf, 1, clipFrames, sr, 0, stopFrames, stop, gain, 1f, 1f, pitchScale, ref stopRng);
                                ApplyPostChain(monoBuf, 1, clipFrames, sr, recipe);

                                float[] trimmed = StemPackaging.TrimTrailingSilence(monoBuf, 1, sr);
                                if (trimmed.Length == 0) continue;

                                float pan = forceMono ? 0f : MathEx.Clamp(MathEx.Sanitize(stop.Pan, 0f), -1f, 1f);
                                stems.Add(new RawStemBuffer
                                {
                                    Name = $"Motion Stop #{stopIdx}",
                                    StartOffsetSec = Math.Max(0f, segment.End / tempo),
                                    Pan = pan,
                                    Samples = trimmed,
                                    Channels = 1,
                                    SampleRate = sr,
                                    SourceIndex = -1
                                });
                            }
                        }
                    }
                }
            }

            return stems;
        }

        private static float EstimateLayerTailSec(AtomicLayer layer)
        {
            if (layer == null) return 0.1f;
            return layer.Kind == AtomicPrimitiveKind.ModalBody
                ? MathEx.Clamp(ResolveModalDecayMs(layer) * 0.0045f, 0.03f, 2.5f)
                : (layer.Kind == AtomicPrimitiveKind.MaterialImpact
                    ? (layer.EffectiveWallThicknessB > 0f ? Math.Max(0.45f, EstimateMechLatchTailSec(layer)) : 0.65f)
                    : (layer.Kind == AtomicPrimitiveKind.MaterialFriction
                        ? 0.35f
                        : (layer.Kind == AtomicPrimitiveKind.CoilSpring
                            ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 75f) * 0.006f, 0.08f, 2.5f)
                            : (layer.Kind == AtomicPrimitiveKind.RatchetTrain
                                ? 0.22f
                                : (layer.Kind == AtomicPrimitiveKind.MechLatch
                                    ? EstimateMechLatchTailSec(layer)
                                    : (layer.Kind == AtomicPrimitiveKind.RotorHousing
                                        ? 0.25f
                                        : (layer.Kind == AtomicPrimitiveKind.ShockPulse
                                            ? MathEx.Clamp(ResolvePositive(layer.DecayMs, 110f) * 0.003f, 0.02f, 1.0f)
                                            : 0.08f)))))));
        }

        private static string BuildLayerStemName(AtomicLayer layer, int index)
        {
            int num = index + 1;
            switch (layer.Kind)
            {
                case AtomicPrimitiveKind.MaterialImpact:
                case AtomicPrimitiveKind.MaterialFriction:
                case AtomicPrimitiveKind.MechLatch:
                case AtomicPrimitiveKind.RailSlide:
                case AtomicPrimitiveKind.RatchetTrain:
                case AtomicPrimitiveKind.RotorHousing:
                    return $"#{num} {layer.Kind} ({layer.MaterialA}/{layer.MaterialB})";
                default:
                    if (layer.FreqStartHz > 0f)
                        return $"#{num} {layer.Kind} ({Math.Round(layer.FreqStartHz)}Hz)";
                    return $"#{num} {layer.Kind}";
            }
        }

        private static void RenderSliderMotion(
            float[] buf, int ch, int totalFrames, int sr, MechanismMotionRecipe motion,
            float tempo, float pitchScale, int baseSeed)
        {
            var timeline = motion.Compile();
            if (!timeline.HasMotion) return;

            var slide = motion.Friction;
            if (slide != null)
            {
                float gain = MathEx.Clamp(MathEx.Sanitize(slide.Gain, 0.8f), 0f, 3f);
                int start = (int)Math.Floor(timeline.Segments[timeline.FirstMoving].Start / (double)tempo * sr);
                int end = (int)Math.Ceiling(timeline.Segments[timeline.LastMoving].End / (double)tempo * sr);
                if (gain > 1e-4f && start < totalFrames && end > start)
                {
                    GetMotionPan(slide, ch, out float panL, out float panR);
                    var rng = new FastDeterministicRng(baseSeed ^ 0x547B76B);
                    RenderRailSlide(buf, ch, totalFrames, sr, start, end - start, slide, gain,
                        panL, panR, pitchScale, ref rng, timeline, tempo);
                }
            }

            var stop = motion.EndContact?.Clone();
            if (stop == null) return;
            float stopGain = MathEx.Clamp(MathEx.Sanitize(stop.Gain, 0.8f), 0f, 3f);
            if (stopGain <= 1e-4f) return;
            GetMotionPan(stop, ch, out float stopL, out float stopR);
            int stopFrames = (int)Math.Ceiling(MathEx.Clamp(MathEx.Sanitize(stop.DurationSec, 0.12f) / tempo, 0.005f, 30f) * sr);
            var stopRng = new FastDeterministicRng(baseSeed ^ 0x625B19C);
            for (int i = 0; i < timeline.Segments.Length; i++)
            {
                var segment = timeline.Segments[i];
                float speed = segment.SpeedMs * tempo;
                if (!segment.ArrivesAtStop || speed < motion.MinImpactSpeedMs) continue;
                int frame = (int)Math.Ceiling(segment.End / (double)tempo * sr);
                if (frame >= totalFrames) break;
                stop.SpeedMs = speed;
                // Avoid an audible floor when a user opts into impacts below the legacy speed floor.
                float legacyMin = stop.Kind == AtomicPrimitiveKind.MaterialImpact ? 0.1f : 0.05f;
                float gain = stopGain * MathEx.Clamp01(speed / legacyMin);
                if (stop.Kind == AtomicPrimitiveKind.MaterialImpact)
                    RenderMaterialImpact(buf, ch, totalFrames, sr, frame, stopFrames, stop, gain,
                        stopL, stopR, pitchScale, baseSeed ^ unchecked(0x114FE27 + i * 9187));
                else
                    RenderMechLatch(buf, ch, totalFrames, sr, frame, stopFrames, stop, gain,
                        stopL, stopR, pitchScale, ref stopRng);
            }
        }

        private static void GetMotionPan(AtomicLayer layer, int channels, out float left, out float right)
        {
            float angle = (MathEx.Clamp(MathEx.Sanitize(layer.Pan, 0f), -1f, 1f) + 1f) * 0.25f * (float)Math.PI;
            left = channels == 2 ? (float)Math.Cos(angle) : 1f;
            right = channels == 2 ? (float)Math.Sin(angle) : 1f;
        }

        // =====================================================================
        // 観測距離伝搬フィルタ（空気吸収 1次 LPF・近接効果低域シェルフ・任意帯域制限初期反射）
        // =====================================================================
        private static void ApplyObservationDistanceFilter(
            float[] buf, int ch, int totalFrames, int sr, float listenerDistanceM, float reverbMix)
        {
            float distM = MathEx.Sanitize(listenerDistanceM, 0.6f);
            if (distM <= 0.01f || totalFrames <= 4) return;
            distM = MathEx.Clamp(distM, 0.02f, 50.0f);

            // ISO-9613 近似の穏やかな 1 次空気吸収 LPF（0.6m -> ~14.5kHz, 3m -> ~8.9kHz, 10m -> ~4.6kHz）
            float airCutHz = MathEx.Clamp(18500.0f / (1.0f + 0.42f * (float)Math.Pow(distM, 0.85)), 1200.0f, sr * 0.45f);
            float airAlpha = DspPrimitives.ComputeOnePoleAlpha(airCutHz, sr);

            // 球面波近接効果（0.6m 基準で 0 dB、近接で穏やかに低域上昇、遠方で引き締まり）
            float proxAlpha = DspPrimitives.ComputeOnePoleAlpha(220.0f, sr);
            float proxLog = MathEx.Clamp((float)Math.Log(0.60f / Math.Max(0.05f, distM)), -0.95f, 1.35f);
            float lowShelfGain = MathEx.Clamp(proxLog * 0.22f, -0.20f, 0.34f);

            // 帯域制限初期反射（ReverbMix > 0.005 の空間指定時のみ補助的に薄く適用、主初期反射は SpatialReverb 側で統合生成）
            float rev = MathEx.Clamp01(MathEx.Sanitize(reverbMix, 0f));
            bool applyEr = rev > 0.005f;
            float erMix = applyEr
                ? (rev * MathEx.Clamp(0.22f + 0.14f * (float)Math.Sqrt(distM), 0.15f, 0.50f) * 0.16f)
                : 0f;
            float erLpAlpha = applyEr ? DspPrimitives.ComputeOnePoleAlpha(3600.0f, sr) : 1.0f;

            int dL1 = MathEx.Clamp((int)(0.0041f * sr), 8, 2048);
            int dL2 = MathEx.Clamp((int)(0.0107f * sr), 16, 4096);
            int dR1 = MathEx.Clamp((int)(0.0059f * sr), 8, 2048);
            int dR2 = MathEx.Clamp((int)(0.0133f * sr), 16, 4096);
            int ringLen = Math.Max(dL2, dR2) + 8;
            float[] ringL = applyEr ? new float[ringLen] : null;
            float[] ringR = (applyEr && ch == 2) ? new float[ringLen] : null;
            int rPos = 0;
            float erStateL = 0f, erStateR = 0f;

            float airL = 0f, airR = 0f;
            float lowL = 0f, lowR = 0f;

            if (ch == 1)
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    float x = buf[f];
                    airL += airAlpha * (x - airL);
                    lowL += proxAlpha * (airL - lowL);
                    float y = airL + lowL * lowShelfGain;

                    if (applyEr)
                    {
                        erStateL += erLpAlpha * (y - erStateL);
                        ringL[rPos] = erStateL;
                        int idx1 = rPos - dL1; if (idx1 < 0) idx1 += ringLen;
                        int idx2 = rPos - dL2; if (idx2 < 0) idx2 += ringLen;
                        y += (ringL[idx1] * 0.65f - ringL[idx2] * 0.42f) * erMix;
                        if (++rPos >= ringLen) rPos = 0;
                    }
                    buf[f] = y;
                }
            }
            else
            {
                for (int f = 0; f < totalFrames; f++)
                {
                    int idx = f * 2;
                    float xL = buf[idx];
                    float xR = buf[idx + 1];

                    airL += airAlpha * (xL - airL);
                    airR += airAlpha * (xR - airR);
                    lowL += proxAlpha * (airL - lowL);
                    lowR += proxAlpha * (airR - lowR);

                    float yL = airL + lowL * lowShelfGain;
                    float yR = airR + lowR * lowShelfGain;

                    if (applyEr)
                    {
                        erStateL += erLpAlpha * (yL - erStateL);
                        erStateR += erLpAlpha * (yR - erStateR);
                        ringL[rPos] = erStateL;
                        ringR[rPos] = erStateR;

                        int iL1 = rPos - dL1; if (iL1 < 0) iL1 += ringLen;
                        int iL2 = rPos - dL2; if (iL2 < 0) iL2 += ringLen;
                        int iR1 = rPos - dR1; if (iR1 < 0) iR1 += ringLen;
                        int iR2 = rPos - dR2; if (iR2 < 0) iR2 += ringLen;

                        yL += (ringR[iL1] * 0.62f - ringL[iL2] * 0.40f) * erMix;
                        yR += (ringL[iR1] * 0.62f - ringR[iR2] * 0.40f) * erMix;
                        if (++rPos >= ringLen) rPos = 0;
                    }

                    buf[idx] = yL;
                    buf[idx + 1] = yR;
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
            // HardClick has a single contact transient, not a separate decay envelope.
            // DecayMs supplies its contact time only when AttackMs is absent.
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
        private static float ResolveModalDecayMs(AtomicLayer p)
        {
            float decayMs = ResolvePositive(p.DecayMs, 180f);
            // A modal resonator's linewidth decreases as its decay time increases.
            // Q is a relative sharpness control; 1.4 and omission retain the legacy decay.
            if (MathEx.IsFinite(p.Q) && p.Q > 0f)
                decayMs *= (float)Math.Sqrt(MathEx.Clamp(p.Q, 0.4f, 32f) / 1.4f);
            return decayMs;
        }

        private static void RenderModalBody(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            float fStart = ClampFreq(ResolvePositive(p.FreqStartHz, 440f) * pitchScale, sr);
            float fEnd = p.FreqEndHz > 1f ? ClampFreq(MathEx.Sanitize(p.FreqEndHz, fStart) * pitchScale, sr) : fStart;
            float decayMs = MathEx.Clamp(ResolveModalDecayMs(p), 6.0f, 4000f);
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
        // 3. FrictionSlide: 汎用連続摩擦合成（広帯域擦れ〜非調和構造モード励振の連続補間）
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

            // 非調和度 inharm (0..1) に応じて広帯域帯域掃引摩擦から固定構造モード群の空間位置結合摩擦へ連続遷移
            float modalBlend = SmoothStep01((inharm - 0.25f) / 0.55f);
            int tailFrames = modalBlend > 0.02f
                ? Math.Min((int)(decayMs * 0.0025f * modalBlend * sr), (int)(0.40f * sr))
                : 0;
            int len = Math.Min(totalFrames - startFrame, durFrames + tailFrames);
            int activeLen = Math.Min(len, durFrames);
            if (activeLen <= 4) return;

            int attFrames = Math.Max(4, Math.Min(activeLen / 2, (int)(attackMs * 0.001f * sr)));
            int relFrames = Math.Max(8, Math.Min(activeLen / 2, (int)(Math.Min(decayMs, 150f) * 0.001f * sr)));
            float invActive = 1.0f / Math.Max(1, activeLen - 1);
            float logRatio = (float)Math.Log(fEnd / fStart);

            // 広帯域摩擦用フィルタ（Q 上限 2.6 で非物理サイレン発振を防止）
            float broadQ = MathEx.Clamp(q, 0.5f, 2.6f);
            var pink = new PinkNoiseFilter();
            var svf1 = new SvfFilter();
            var svf2 = new SvfFilter();
            var gritLpf = new SvfFilter();
            gritLpf.SetCoefficients(MathEx.Clamp(16f + rough * 90f, 10f, 150f), 0.707f, sr);

            // 固定構造モードバンク（板比 PlateRatios 〜 金属比 MetallicRatios を inharm で連続補間）
            const int modeCount = 8;
            Span<SvfFilter> modes = stackalloc SvfFilter[modeCount];
            Span<float> modePos = stackalloc float[modeCount];
            Span<float> modeGain = stackalloc float[modeCount];

            var hpScrape = new SvfFilter();
            var bpScrape = new SvfFilter();
            if (modalBlend > 0.01f)
            {
                float baseQ = MathEx.Clamp(MathEx.Lerp(3.5f, 16.0f, modalBlend) + q * 0.65f, 3.0f, 28.0f);
                float ratioInterp = MathEx.Clamp01((inharm - 0.35f) / 0.65f);
                float tipScale = MathEx.Clamp(fEnd / Math.Max(100f, fStart), 0.70f, 1.60f);
                for (int m = 0; m < modeCount; m++)
                {
                    // 基準周波数 fStart を中心に板〜金属固有比へ連続展開（0.5x..3.3x）
                    float baseR = MathEx.Lerp(PlateRatios[m], MetallicRatios[m], ratioInterp) * 0.55f;
                    if (m >= 5) baseR *= MathEx.Lerp(1.0f, tipScale, 0.45f);
                    float fm = ClampFreq(fStart * baseR * (1.0f + (rng.NextFloat() - 0.5f) * 0.016f), sr);
                    float qm = MathEx.Clamp(baseQ * (0.72f + 0.56f * rng.NextFloat()), 2.5f, 30.0f);
                    modes[m] = new SvfFilter();
                    modes[m].SetCoefficients(fm, qm, sr);
                    modePos[m] = (float)m / (modeCount - 1);
                    modeGain[m] = 1.0f / (1.0f + 0.16f * m);
                }
                hpScrape.SetCoefficients(MathEx.Clamp(fStart * 0.38f, 350f, 3200f), 0.707f, sr);
                bpScrape.SetCoefficients(ClampFreq(fStart * 1.05f, sr), 1.30f, sr);
            }

            float burstRatePerSec = (0.014f + rough * 0.032f) * 48000.0f;
            float burstProb = 1.0f - (float)Math.Exp(-burstRatePerSec / sr);

            for (int i = 0; i < len; i++)
            {
                bool exciting = i < activeLen;
                float u = exciting ? i * invActive : 1.0f;
                float env = exciting ? ComputeTrapezoidEnv(i, activeLen, attFrames, relFrames) : 0f;

                if (exciting && (i & 31) == 0 && modalBlend < 0.99f)
                {
                    float fCur = fStart * (float)Math.Exp(logRatio * u);
                    svf1.SetCoefficients(fCur, broadQ, sr);
                    svf2.SetCoefficients(ClampFreq(fCur * 1.63f, sr), Math.Max(0.8f, broadQ * 0.72f), sr);
                }

                float w = rng.NextGaussian();
                float grit = 0.65f + 0.50f * Math.Abs(gritLpf.ProcessLowPass(rng.NextGaussian()));

                float broadOut = 0f;
                if (exciting && modalBlend < 0.99f)
                {
                    float exc = pink.Process(w) * 1.5f + w * (0.25f + rough * 0.45f);
                    float res = svf1.ProcessBandPass(exc) * 0.75f + svf2.ProcessBandPass(exc) * 0.45f;
                    broadOut = res * grit * env * 0.65f;
                }

                float modalOut = 0f;
                if (modalBlend > 0.01f)
                {
                    float excModal = 0f;
                    float dryScrape = 0f;
                    if (env > 1e-4f)
                    {
                        float microBurst = rng.NextFloat() < burstProb ? (rng.NextGaussian() * 2.2f) : 0f;
                        float raw = (w + microBurst) * grit * env;
                        excModal = hpScrape.ProcessHighPass(raw);
                        dryScrape = bpScrape.ProcessBandPass(raw) * (0.16f + rough * 0.28f);
                    }

                    float modalSum = 0f;
                    for (int m = 0; m < modeCount; m++)
                    {
                        float dist = Math.Abs(u - modePos[m]);
                        float spatialWeight = 0.28f + 0.72f * (float)Math.Exp(-dist * dist * 4.2f);
                        modalSum += modes[m].ProcessBandPass(excModal * spatialWeight) * modeGain[m];
                    }
                    modalOut = (modalSum * 0.26f + dryScrape) * 0.78f;
                }

                float s = MathEx.Lerp(broadOut, modalOut, modalBlend);
                if (drive > 0.01f) s = SoftSaturate(s, 1.0f + drive * 3.0f);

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
            if (MathEx.IsFinite(p.SpeedMs) && p.SpeedMs == 0f) return;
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
                SupportDecayMs = p.SupportDecayMs,
                Roughness = roughA,
                Unevenness = unevenA
            };
            var bodyB = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB,
                Size = sizeBM,
                Hardness = p.HardnessB >= 0f ? MathEx.Clamp01(p.HardnessB) : (p.Hardness >= 0f ? hard : defB.DefaultHardness),
                SupportDecayMs = p.SupportDecayBMs >= 0f ? p.SupportDecayBMs : p.SupportDecayMs,
                Resonance = p.ResonanceB >= 0f ? MathEx.Clamp01(p.ResonanceB) : (p.Resonance >= 0f ? res : defB.DefaultResonance),
                Roughness = p.RoughnessB >= 0f ? MathEx.Clamp01(p.RoughnessB) : (roughB),
                Unevenness = p.UnevennessB >= 0f ? MathEx.Clamp01(p.UnevennessB) : (unevenB),
                IsStatic = true
            };

            bool explicitShort = p.DurationSec > 0.008f && p.DurationSec < 1.25f;
            float userDecaySec = (MathEx.IsFinite(p.DecayMs) && p.DecayMs > 0f)
                ? MathEx.Clamp(p.DecayMs * 0.001f, 0.005f, 2.5f)
                : -1f;
            float effDurForTail = userDecaySec > 0f
                ? Math.Max(p.DurationSec, userDecaySec * 2.4f)
                : p.DurationSec;
            int tailPad = explicitShort ? (int)(0.035f * sr) : 0;
            int targetLen = explicitShort
                ? Math.Max(durFrames + tailPad, (int)(0.045f * sr))
                : Math.Max(durFrames, (int)(1.35f * sr));
            if (userDecaySec > 0f && !explicitShort)
                targetLen = Math.Max(durFrames, Math.Min((int)(2.5f * sr), (int)(userDecaySec * 5.0f * sr)));
            int maxLen = Math.Min(totalFrames - startFrame, targetLen);
            if (maxLen <= 16) return;

            // 短いdurationSec指定時（短打・連打）は余韻を物理的に抑制してサイレン化を防ぐ
            float shortSup = explicitShort && effDurForTail < 0.25f
                ? MathEx.Clamp01((0.25f - effDurForTail) / 0.22f) * 0.65f
                : 0.0f;

            // 法線予圧・締結荷重 (NormalLoad > 0.5) および明示 DecayMs に応じた界面摩擦減衰を連続適用（未指定/中立 0.5 では 0.0）
            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float loadOver = MathEx.Clamp01((load - 0.50f) / 0.50f);
            float jointDamp = (float)Math.Pow(loadOver, 1.20) * 0.85f;
            float decayJointAdd = (userDecaySec > 0f && userDecaySec < 0.26f)
                ? MathEx.Clamp01((0.26f - userDecaySec) / 0.23f) * 0.52f
                : 0f;

            // WallThicknessMm 明示時の薄肉シェル連続遷移（省略時は thinShellBlend = 0 で従来の無垢ソリッド挙動を完全保持）
            bool hasExplicitWall = MathEx.IsFinite(p.EffectiveWallThicknessB) && p.EffectiveWallThicknessB > 0f && !defB.IsLiquid;
            float wallM = hasExplicitWall ? EstimateWallThicknessM(p.ShapeB, sizeBM, p.EffectiveWallThicknessB) : 0f;
            float thinRatio = hasExplicitWall ? (wallM / Math.Max(0.002f, sizeBM)) : 1.0f;
            float thinShellBlend = hasExplicitWall ? MathEx.Clamp01((0.18f - thinRatio) / 0.14f) : 0f;
            float effJointDamp = MathEx.Clamp01(jointDamp + decayJointAdd + thinShellBlend * 0.42f);

            // New A/B thickness inputs are independent. Keep the old A inference only for
            // recipes using the old unsuffixed field, so existing files keep their waveform.
            bool shellShapeA = p.ShapeA == ShapeKind.Box || p.ShapeA == ShapeKind.Cylinder;
            bool legacyInferA = !p.HasExplicitWallA && !p.HasExplicitWallB && hasExplicitWall && shellShapeA;
            bool explicitShellA = p.HasExplicitWallA && shellShapeA && !defA.IsLiquid;
            float wallAM = explicitShellA ? EstimateWallThicknessM(p.ShapeA, sizeAM, p.WallThicknessAMm)
                : (legacyInferA ? wallM : 0f);
            float thinRatioA = wallAM > 0f ? wallAM / Math.Max(0.002f, sizeAM) : 1.0f;
            if (explicitShellA || (legacyInferA && thinRatioA < 0.12f))
                bodyA.WallThicknessM = wallAM;
            if (p.HasExplicitWallB && hasExplicitWall)
                bodyB.WallThicknessM = wallM;

            float[] local = new float[maxLen];
            var ev = new ImpactEvent(0f, Vec3.Zero, Vec3.UnitY, speed, 0f, 1.0f);
            ModalSynthesizer.SynthesizeImpactPair(local, sr, ev, bodyA, bodyB, layerSeed, shortSup, effJointDamp);

            // 他プリミティブと揃えた実効レベルへ自動スケーリング
            float peak = 0f;
            for (int i = 0; i < maxLen; i++)
            {
                float a = Math.Abs(local[i]);
                if (a > peak) peak = a;
            }
            // 速度と法線荷重に応じた物理エネルギー差を保持（一律正規化によるダイナミクス圧縮を防ぐ）
            float loadMul = (float)Math.Pow(2.0f, (load - 0.5f) * 1.2f);
            float physTarget = MathEx.Clamp((float)Math.Pow(speed / 4.2f, 0.90) * 0.88f * loadMul, 0.06f, 2.20f);
            float norm = peak > 1e-5f ? Math.Min(physTarget / peak, 6.0f) : 1.0f;
            // 薄肉筐体指定時はソリッド塊の高Q棒モード寄与を連続抑制し、下段の薄肉シェル曲げ＋空洞モードへ滑らかに移行
            float solidMix = MathEx.Lerp(1.0f, 0.38f, thinShellBlend);
            int fadeStart = explicitShort ? (int)(maxLen * 0.62f) : (maxLen - 64);
            int fadeSpan = Math.Max(64, maxLen - fadeStart);

            for (int i = 0; i < maxLen; i++)
            {
                float s = local[i] * norm * solidMix;
                if (i >= fadeStart)
                {
                    float u = MathEx.Clamp01((float)(maxLen - 1 - i) / fadeSpan);
                    s *= u * u;
                }
                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }

            // 剛体同士の広帯域ヘルツ接触アタック・運動量伝達 J = (1+e) m* v_n（構造加速度ダイポール初撃）・薄肉シェル／空洞モーダル共鳴
            if (!defA.IsLiquid && !defB.IsLiquid)
            {
                var rng = new FastDeterministicRng(layerSeed ^ 0x2F6E2B1);
                float volA = ModalSynthesizer.ComputeShapeVolumeFactor(p.ShapeA);
                float volB = ModalSynthesizer.ComputeShapeVolumeFactor(p.ShapeB);
                float thinBlendA = MathEx.Clamp01((0.18f - thinRatioA) / 0.14f);
                float shellVolA = thinBlendA > 0.01f ? Math.Min(volA, 6.0f * thinRatioA) : volA;
                float effVolA = MathEx.Lerp(volA, shellVolA, thinBlendA);
                float shellVolB = hasExplicitWall ? Math.Min(volB, 6.0f * thinRatio) : volB;
                float effVolB = MathEx.Lerp(volB, shellVolB, thinShellBlend);

                float massA = Math.Max(1e-7f, defA.DensityKgM3 * sizeAM * sizeAM * sizeAM * effVolA);
                float massB = Math.Max(1e-7f, defB.DensityKgM3 * sizeBM * sizeBM * sizeBM * effVolB);
                double mStar = ((double)massA * massB) / Math.Max(1e-12, (double)massA + massB);

                double eAPa = Math.Max(0.05, defA.YoungsModulusGpa) * MathEx.Lerp(0.45f, 1.40f, hard) * 1e9;
                double eBPa = Math.Max(0.05, defB.YoungsModulusGpa) * MathEx.Lerp(0.45f, 1.40f, bodyB.Hardness) * 1e9;
                double eStarPa = 1.0 / ((0.91 / eAPa) + (0.91 / eBPa));
                // 実機械部品の接触曲率半径は部品外寸より局所エッジ/面取り曲率で上限される
                double rStar = Math.Min(0.020, (0.5 * sizeAM * 0.5 * sizeBM) / Math.Max(0.0005, 0.5 * sizeAM + 0.5 * sizeBM));
                float contactSec = MathEx.Clamp((float)(2.87 * Math.Pow((mStar * mStar) / Math.Max(1e-9, rStar * eStarPa * eStarPa * speed), 0.2)), 0.000035f, 0.0045f);

                float restit = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.04f, defA.Restitution * defB.Restitution)), 0.15f, 0.78f);
                float impulseJ = (float)((1.0 + restit) * mStar * speed);

                float cA = ComputeMaterialSoundSpeed(defA);
                float cB = ComputeMaterialSoundSpeed(defB);
                float stiffA = ComputeMaterialStiffnessNorm(defA);
                float lossA = ComputeMaterialInternalLoss(defA);
                float stiffB = ComputeMaterialStiffnessNorm(defB);
                float lossB = ComputeMaterialInternalLoss(defB);
                float effResB = bodyB.Resonance;
                float loadShellCouple = MathEx.Lerp(0.82f, 1.32f, load);
                float enclosureScale = MathEx.Clamp01((sizeBM - 0.03f) / 0.27f);
                float physScale = physTarget * gain;
                float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));

                float softLoss = MathEx.Clamp01(Math.Max(
                    Math.Max(defA.ViscoelasticLoss, defB.ViscoelasticLoss),
                    Math.Max(defA.Porosity, defB.Porosity)));
                float rigidWeight = 1.0f - softLoss;

                double zA = defA.DensityKgM3 * (double)cA;
                double zB = defB.DensityKgM3 * (double)cB;
                float transAB = (float)((4.0 * zA * zB) / Math.Max(1.0, (zA + zB) * (zA + zB)));
                float impedanceCouple = 0.32f + 0.68f * (float)Math.Sqrt(MathEx.Clamp01(transAB));

                // ヘルツ合成ヤング率 E* と打撃子剛性のバランス結合（異材衝突の過大高域を抑えつつ金属部品の輪郭を維持）
                float pairStiffRaw = ComputePairContactStiffnessNorm(eStarPa, hard);
                float effStiffPair = MathEx.Clamp01(0.35f * stiffA + 0.65f * pairStiffRaw);
                float complianceLossPair = ComputePairContactLoss(eAPa, eBPa, lossA, lossB);
                float contactLossPair = MathEx.Clamp01(0.42f * lossA + 0.58f * complianceLossPair);
                float cEffPair = (float)Math.Sqrt(Math.Max(10000.0, (double)cA * cB));
                float cRadPair = 0.62f * cA + 0.38f * cEffPair;

                // 広帯域ヘルツ接触アタック（締結荷重・薄肉筐体・高速剛体衝突でモーダル純音や低域ダイポールに埋もれない初撃インパクトと硬質エッジを提供）
                float supportSigma = ModalSynthesizer.ComputeSupportSigma(p.SupportDecayMs);
                float impactAttackCouple = MathEx.Clamp01(0.36f + 0.40f * MathEx.Clamp01(effJointDamp) + 0.24f * MathEx.Clamp01((speed - 1.0f) / 4.5f));
                if (rigidWeight > 0.15f && effStiffPair > 0.22f)
                {
                    float speedBright = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.24), 0.75f, 1.50f);
                    // 接触エッジ帯域はペア実効音速 cRadPair と代表寸法で決定し、大寸法の硬質金属でも高域の硬さを維持
                    float clickHz = ClampFreq(MathEx.Clamp(cRadPair * 0.56f * (float)Math.Pow(0.03f / Math.Max(0.002f, sizeAM), 0.40) * (0.76f + 0.44f * hard) * speedBright * pitchScale, 1200f, 13800f), sr);
                    float contactMs = MathEx.Clamp(contactSec * 1000.0f * MathEx.Lerp(1.05f, 0.72f, load), 0.10f, 1.6f);
                    float attackAmp = 0.96f * impactAttackCouple * rigidWeight * (0.35f + 0.65f * effStiffPair) * physScale;
                    AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                        clickHz, contactMs, effStiffPair, contactLossPair, drive, attackAmp, panL, panR, ref rng, unevenA);

                    // 接触局所の高次応力波モード結合（大寸法硬質部品 L_A > 35mm で全体モードが低域へ下がった際の 2.5〜10kHz 接触域モードを物理補完）
                    float largeSpanBlend = SmoothStep01((sizeAM - 0.035f) / 0.065f);
                    if (largeSpanBlend > 0.02f)
                    {
                        float localContactM = MathEx.Clamp(sizeAM * 0.34f, 0.026f, 0.075f);
                        float localModeAmp = largeSpanBlend * (0.35f + 0.65f * effStiffPair) * rigidWeight
                            * MathEx.Lerp(0.95f, 1.45f, load) * MathEx.Lerp(1.00f, 0.48f, enclosureScale) * physScale;
                        AddStrikerLocalModes(buf, ch, totalFrames, sr, startFrame,
                            cRadPair, localContactM, Math.Min(sizeAM, sizeBM), p.ShapeA,
                            contactSec, contactLossPair, Math.Min(res, effResB), Math.Max(load, 0.55f), pitchScale,
                            localModeAmp, panL, panR, supportSigma, ref rng);
                    }

                    // 高速・高反発剛体衝突の微小着座リバウンド（面／角の段階的密着による 1.5〜5.0ms 実効エネルギー充填）
                    if (speed > 1.15f && restit > 0.28f && load > 0.38f)
                    {
                        float settleGapSec = MathEx.Clamp(contactSec * 5.5f + 0.0014f * MathEx.Lerp(1.3f, 0.65f, load), 0.0012f, 0.0052f);
                        int settleFrame = startFrame + (int)(settleGapSec * sr);
                        float settleAmp = attackAmp * restit * MathEx.Lerp(0.28f, 0.44f, MathEx.Clamp01((speed - 1.0f) / 3.0f));
                        if (settleFrame < totalFrames && settleAmp > 1e-4f)
                        {
                            AddContactTransient(buf, ch, totalFrames, sr, settleFrame,
                                ClampFreq(clickHz * rng.Range(0.88f, 1.06f), sr),
                                MathEx.Clamp(contactMs * 1.25f, 0.14f, 2.4f),
                                effStiffPair, contactLossPair, drive * 0.5f, settleAmp, panL, panR, ref rng, unevenA);
                        }
                    }
                }

                float shellHz = hasExplicitWall
                    ? ClampFreq(ComputeShellBaseFreqHz(p.ShapeB, cB, sizeBM, wallM, pitchScale), sr)
                    : ClampFreq(MathEx.Clamp((cB / Math.Max(0.01f, sizeBM)) * 0.0095f * pitchScale, 75f, 420f), sr);

                if (thinShellBlend > 0.01f)
                {
                    float shapeShellFactor = p.ShapeB == ShapeKind.Box ? 1.00f
                        : (p.ShapeB == ShapeKind.Cylinder ? 0.88f
                        : (p.ShapeB == ShapeKind.Plate ? 0.82f
                        : (p.ShapeB == ShapeKind.Sphere ? 0.42f : 0.10f)));
                    float momShellScale = MathEx.Clamp01(((float)Math.Log10(Math.Max(1e-4f, impulseJ)) + 2.6f) / 3.8f);
                    float sizeMomCouple = 0.22f + 0.78f * (0.55f * enclosureScale + 0.45f * momShellScale);
                    float resCouple = 0.25f + 0.75f * effResB;
                    float matRadFactor = MathEx.Lerp(1.05f, 0.42f, lossB);
                    // 大型薄板筐体（sizeB >= 250mm）の重厚共鳴は維持しつつ、中小型硬質部品の中域箱鳴り肥大を抑える連続スケーリング
                    float shellBodyScale = MathEx.Lerp(0.72f, 1.38f, enclosureScale);
                    float shellGainRatio = MathEx.Clamp(
                        shapeShellFactor * impedanceCouple * sizeMomCouple * resCouple * matRadFactor * loadShellCouple * shellBodyScale * thinShellBlend,
                        0.0f, 1.85f);

                    if (shellGainRatio > 0.02f)
                    {
                        AddHollowShellResonance(buf, ch, totalFrames, sr, startFrame,
                            shellHz, userDecaySec, sizeBM, wallM, p.ShapeB, contactSec, lossB, effResB, load,
                            shellGainRatio * physScale, panL, panR, supportSigma, ref rng);
                    }
                }

                // 軟質多孔質（専用 AddSoftPorousImpact 済み）以外の剛体衝突へ、二次側筐体＋支持構造の過減衰低域反動衝撃（60〜220Hz）を結合
                if (rigidWeight > 0.05f)
                {
                    float momLog = MathEx.Clamp01(((float)Math.Log10(Math.Max(1e-5f, impulseJ)) + 3.4f) / 4.6f);
                    float momCouple = MathEx.Lerp(0.30f, 1.15f, (float)Math.Pow(momLog, 0.72));
                    float recoilHz = ClampFreq(ComputeHousingRecoilFreqHz(sizeBM, cB, pitchScale), sr);
                    double kaDip = Math.PI * recoilHz * sizeBM / 343.0;
                    float radDip = MathEx.Clamp((float)(kaDip / Math.Sqrt(0.14 + kaDip * kaDip)), 0.36f, 1.0f);
                    float recoilCouple = 0.55f + 0.45f * (float)Math.Sqrt(MathEx.Clamp01(transAB));
                    float momAmp = 0.42f * momCouple * recoilCouple * radDip * loadShellCouple * rigidWeight * physScale;
                    float structTau = MathEx.Lerp(0.014f, 0.030f, enclosureScale) * MathEx.Lerp(1.12f, 0.72f, lossB);
                    AddStructuralMomentumImpulse(buf, ch, totalFrames, sr, startFrame,
                        recoilHz, contactSec, structTau, stiffB, lossB, momAmp, panL, panR, ref rng);
                }
            }
        }

        // =====================================================================
        // 10. MaterialFriction: 既存 MaterialLibrary + FrictionSynthesizer 直接呼び出し
        // =====================================================================
        private static void RenderMaterialFriction(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, int layerSeed)
        {
            if (MathEx.IsFinite(p.SpeedMs) && p.SpeedMs == 0f && (!MathEx.IsFinite(p.SpeedEndMs) || p.SpeedEndMs <= 0f)) return;
            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);

            float sizeMul = 1.0f / MathEx.Clamp(pitchScale, 0.25f, 4.0f);
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 200f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 1200f) * 0.001f * sizeMul, 0.002f, 3.0f);
            float slideSpeed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 0.45f), 0.05f, 20.0f);
            float slideEndSpeed = (MathEx.IsFinite(p.SpeedEndMs) && p.SpeedEndMs >= 0f)
                ? MathEx.Clamp(p.SpeedEndMs, 0.05f, 20.0f)
                : slideSpeed;
            float avgSlideSpeed = 0.5f * (slideSpeed + slideEndSpeed);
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
                Hardness = p.HardnessB >= 0f ? MathEx.Clamp01(p.HardnessB) : (p.Hardness >= 0f ? hard : defB.DefaultHardness),
                Resonance = p.ResonanceB >= 0f ? MathEx.Clamp01(p.ResonanceB) : (p.Resonance >= 0f ? res : defB.DefaultResonance),
                Roughness = p.RoughnessB >= 0f ? MathEx.Clamp01(p.RoughnessB) : (roughB),
                Unevenness = p.UnevennessB >= 0f ? MathEx.Clamp01(p.UnevennessB) : (unevenB),
                IsStatic = true
            };

            float durSec = (float)durFrames / sr;
            int tailFrames = (int)(0.35f * sr);
            int maxLen = Math.Min(totalFrames - startFrame, durFrames + tailFrames);
            if (maxLen <= 16) return;

            // 面接触・組付け状態における界面摩擦ダンピングを連続算出（resonance 省略時の自由振動・弓弾き金属鳴りを防止）
            bool hasExplicitRes = p.Resonance >= 0f;
            float resRelease = hasExplicitRes ? MathEx.Clamp01((res - 0.55f) / 0.45f) * 0.55f : 0f;
            float thinConstraint = (MathEx.IsFinite(p.EffectiveWallThicknessB) && p.EffectiveWallThicknessB > 0f) ? 0.18f : 0f;
            float contactDamp = MathEx.Clamp01((0.38f + 0.44f * load + thinConstraint) * (1.0f - resRelease));

            float[] local = new float[maxLen];
            var ev = new FrictionEvent(0f, durSec, Vec3.Zero, new Vec3(avgSlideSpeed * durSec, 0f, 0f), slideSpeed, slideEndSpeed, forceScale);
            FrictionSynthesizer.SynthesizeFriction(local, sr, ev, bodyA, bodyB, layerSeed, 0f, contactDamp);

            float peak = 0f;
            for (int i = 0; i < maxLen; i++)
            {
                float a = Math.Abs(local[i]);
                if (a > peak) peak = a;
            }
            // 摺動速度・押付力に応じた物理レベルを保持（弱摺動が終端衝突と同じ音量に潰れるのを防ぐ）
            float physTarget = MathEx.Clamp((float)Math.Pow(avgSlideSpeed / 2.2f, 0.65) * 0.42f * MathEx.Clamp(forceScale, 0.4f, 1.6f), 0.06f, 0.78f);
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

        private static float ComputePairContactStiffnessNorm(double eStarPa, float effHard)
        {
            // ヘルツ合成ヤング率 E* = 1/((1-nu^2)/E_A + (1-nu^2)/E_B) を等価単材スケールへ換算し対数正規化
            float eEqGpa = (float)(eStarPa * 1.82e-9);
            float pairStiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05f, eEqGpa)) + 1.0f) / 3.65f);
            return MathEx.Clamp01(pairStiff * 0.78f + effHard * 0.22f);
        }

        private static float ComputePairContactLoss(double eAPa, double eBPa, float lossA, float lossB)
        {
            // 接触時の弾性歪みエネルギー分担比 w_A = E_B/(E_A+E_B), w_B = E_A/(E_A+E_B) に従う実効接触損失
            double denom = Math.Max(1.0, eAPa + eBPa);
            float wA = (float)(eBPa / denom);
            float wB = 1.0f - wA;
            return MathEx.Clamp01(wA * lossA + wB * lossB);
        }

        private static float ComputeHousingRecoilFreqHz(float sizeBM, float cB, float pitchScale)
        {
            // 筐体・保持体（支持構造含む）の過減衰剛体反動固有周波数（60〜220Hz、筐体サイズ・音速の連続則）
            float raw = 128.0f * (float)Math.Pow(0.16 / Math.Max(0.015, sizeBM), 0.38)
                               * (float)Math.Pow(Math.Max(200f, cB) / 5000.0, 0.12)
                               * pitchScale;
            return MathEx.Clamp(raw, 55f, 225f);
        }

        private static float EstimateWallThicknessM(ShapeKind shapeB, float sizeBM, float wallThicknessMm)
        {
            if (MathEx.IsFinite(wallThicknessMm) && wallThicknessMm > 0f)
                return MathEx.Clamp(wallThicknessMm * 0.001f, 0.0002f, Math.Min(0.50f, sizeBM * 0.45f));

            switch (shapeB)
            {
                case ShapeKind.Box:
                    // 薄肉成型筐体・鋼板キャビネットの代表板厚 (65mm->1.6mm, 120mm->1.9mm, 320mm->2.2mm)
                    return MathEx.Clamp(0.0014f + 0.0025f * sizeBM, 0.0010f, sizeBM * 0.14f);
                case ShapeKind.Cylinder:
                    return MathEx.Clamp(0.0014f + 0.0045f * sizeBM, 0.0010f, sizeBM * 0.16f);
                case ShapeKind.Plate:
                    return MathEx.Clamp(0.0012f + 0.0065f * sizeBM, 0.0008f, sizeBM * 0.20f);
                case ShapeKind.Sphere:
                    return MathEx.Clamp(0.08f * sizeBM, 0.0020f, sizeBM * 0.25f);
                default:
                    return MathEx.Clamp(0.01f * sizeBM, 0.0010f, sizeBM * 0.15f);
            }
        }

        private static float ComputeShellBaseFreqHz(ShapeKind shapeB, float cB, float sizeBM, float wallM, float pitchScale)
        {
            // 辺拘束薄板（固定端矩形板 f_{1,1} ≈ 1.73 * cB * h / a^2、アスペクト比込み係数 ~2.10）
            float shapeMul = shapeB == ShapeKind.Box ? 2.10f
                : (shapeB == ShapeKind.Cylinder ? 1.85f
                : (shapeB == ShapeKind.Plate ? 1.65f : 2.25f));
            float raw = shapeMul * cB * (wallM / Math.Max(1e-5f, sizeBM * sizeBM)) * pitchScale;
            return MathEx.Clamp(raw, 65f, 6500f);
        }

        private static float ComputeLargeThinShellFactor(float sizeBM, float wallM, ShapeKind shapeB)
        {
            // SEA 統計エネルギー解析の薄板モード密度 n(f) ∝ A/(h c_L) に従う大型薄肉筐体係数（0=小型/厚肉、1=大型薄板筐体）
            if (shapeB != ShapeKind.Box && shapeB != ShapeKind.Cylinder && shapeB != ShapeKind.Plate) return 0f;
            float sizeNorm = SmoothStep01((sizeBM - 0.18f) / 0.18f);
            float thinRatio = wallM / Math.Max(0.004f, sizeBM);
            float thinNorm = SmoothStep01((0.016f - thinRatio) / 0.011f);
            return sizeNorm * thinNorm;
        }

        private static float ComputeShellBaseDampingRate(float baseHz, float lossB, float effRes, float load, float largeShellFactor = 0f)
        {
            float etaBase = (0.008f + 0.140f * (lossB * lossB)) * MathEx.Lerp(1.0f, 0.38f, largeShellFactor * (1.0f - lossB));
            float loadOver = MathEx.Clamp01((load - 0.50f) / 0.50f);
            // 局所接点予圧による境界損失（大型薄肉筐体では自由振動パネル面積が大きく局所接点拘束が希釈される）
            float etaMount = loadOver * 0.055f * MathEx.Lerp(1.0f, 0.07f, largeShellFactor);
            float resDampScale = MathEx.Lerp(2.40f, 0.55f, effRes);
            float floorDamp = MathEx.Lerp(4.5f, 2.0f, largeShellFactor);
            return Math.Max(2.2f, ((float)Math.PI * baseHz * (etaBase + etaMount) + floorDamp) * resDampScale);
        }

        private static float EstimateMechLatchTailSec(AtomicLayer layer)
        {
            var defB = MaterialLibrary.Get(layer.MaterialB);
            float sizeBM = MathEx.Clamp(ResolvePositive(layer.SizeBMm, 120f) * 0.001f, 0.005f, 3.0f);
            float wallM = EstimateWallThicknessM(layer.ShapeB, sizeBM, layer.EffectiveWallThicknessB);
            float cB = ComputeMaterialSoundSpeed(defB);
            float lossB = ComputeMaterialInternalLoss(defB);
            float effRes = layer.Resonance >= 0f ? MathEx.Clamp01(layer.Resonance) : defB.DefaultResonance;
            float load = layer.NormalLoad >= 0f ? MathEx.Clamp01(layer.NormalLoad) : 0.5f;
            float largeShell = ComputeLargeThinShellFactor(sizeBM, wallM, layer.ShapeB);
            float baseHz = layer.FreqEndHz > 25f
                ? MathEx.Clamp(layer.FreqEndHz, 65f, 6500f)
                : ComputeShellBaseFreqHz(layer.ShapeB, cB, sizeBM, wallM, 1.0f);
            float sigma0 = ComputeShellBaseDampingRate(baseHz, lossB, effRes, load, largeShell) + ModalSynthesizer.ComputeSupportSigma(layer.SupportDecayMs);
            if (MathEx.IsFinite(layer.DecayMs) && layer.DecayMs > 0f)
            {
                // 受動減衰則: DecayMs 指定で減衰を速める（追加ダンピング）のは自由だが、高周波モードの物理減衰を反物理的に大幅伸長させない
                float decayScale = MathEx.Clamp((1.0f / sigma0) / Math.Max(0.003f, layer.DecayMs * 0.001f), 0.72f, 6.0f);
                sigma0 *= decayScale;
            }
            return MathEx.Clamp(7.0f / sigma0, 0.05f, 1.35f);
        }

        // =====================================================================
        // 11. MechLatch: 汎用剛体ヘルツ接触＋局所高周波モード＋薄肉シェル／空洞モーダル共鳴
        // =====================================================================
        private static void RenderMechLatch(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng)
        {
            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 25f) * 0.001f, 0.002f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 120f) * 0.001f, 0.005f, 3.0f);
            float wallM = EstimateWallThicknessM(p.ShapeB, sizeBM, p.EffectiveWallThicknessB);

            float stiffA = ComputeMaterialStiffnessNorm(defA);
            float lossA = ComputeMaterialInternalLoss(defA);
            float stiffB = ComputeMaterialStiffnessNorm(defB);
            float lossB = ComputeMaterialInternalLoss(defB);

            float effHard = p.Hardness >= 0f ? MathEx.Clamp01(p.Hardness) : defA.DefaultHardness;
            float effRes = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defB.DefaultResonance;
            float unevenA = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defA.DefaultUnevenness;
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float speed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 3.0f), 0.05f, 80.0f);
            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;

            // ShapeA/ShapeB 体積係数を反映した実効質量 mA, mB・換算質量 m*・厳密ヘルツ接触時間 τc
            float volA = ModalSynthesizer.ComputeShapeVolumeFactor(p.ShapeA);
            float volB = ModalSynthesizer.ComputeShapeVolumeFactor(p.ShapeB);
            float massA = Math.Max(1e-7f, defA.DensityKgM3 * sizeAM * sizeAM * sizeAM * volA);
            float massB = Math.Max(1e-7f, defB.DensityKgM3 * sizeBM * sizeBM * sizeBM * volB);
            double mStar = ((double)massA * massB) / Math.Max(1e-12, (double)massA + massB);

            double eAPa = Math.Max(0.05, defA.YoungsModulusGpa) * MathEx.Lerp(0.45f, 1.40f, effHard) * 1e9;
            double eBPa = Math.Max(0.05, defB.YoungsModulusGpa) * MathEx.Lerp(0.45f, 1.40f, defB.DefaultHardness) * 1e9;
            double eStarPa = 1.0 / ((0.91 / eAPa) + (0.91 / eBPa)); // ν ≈ 0.30
            double rStar = (0.5 * sizeAM * 0.5 * sizeBM) / Math.Max(0.0005, 0.5 * sizeAM + 0.5 * sizeBM);
            double hertzSec = 2.87 * Math.Pow((mStar * mStar) / Math.Max(1e-9, rStar * eStarPa * eStarPa * speed), 0.2);

            float restit = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.04f, defA.Restitution * defB.Restitution)), 0.20f, 0.78f);
            float impulseJ = (float)((1.0 + restit) * mStar * speed);

            // 速度・法線荷重に応じた連続物理スケーリング（NormalLoad は Drive へ混入させない）
            float speedBright = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.24), 0.72f, 1.52f);
            float speedEnergy = MathEx.Clamp((float)Math.Pow(speed / 3.0f, 0.76), 0.18f, 2.80f);
            float loadEnergy = (float)Math.Pow(2.0f, (load - 0.5f) * 1.10f);
            float loadSharp = MathEx.Lerp(1.15f, 0.78f, load);
            float loadShellCouple = MathEx.Lerp(0.80f, 1.32f, load);
            float effDrive = drive;

            // 打撃子音速 cA とペア音速 cEff の物理ブレンド + 局所接触スケール L_click = L_A^0.82 * max(L_A,L_B)^0.18
            float cA = ComputeMaterialSoundSpeed(defA);
            float cB = ComputeMaterialSoundSpeed(defB);
            float cEff = (float)Math.Sqrt(Math.Max(10000.0, (double)cA * cB));
            float cRad = 0.65f * cA + 0.35f * cEff;
            float lClick = (float)(Math.Pow(sizeAM, 0.82) * Math.Pow(Math.Max(sizeAM, sizeBM), 0.18));
            float shapeStiffBright = p.ShapeA == ShapeKind.Plate ? 1.15f
                : (p.ShapeA == ShapeKind.Cylinder ? 1.05f
                : (p.ShapeA == ShapeKind.Sphere ? 1.08f : 0.94f));
            float physClickHz = ClampFreq(MathEx.Clamp((cRad / (float)Math.Pow(lClick, 0.65f)) * 0.072f * shapeStiffBright * (0.76f + 0.42f * effHard) * speedBright * pitchScale, 950f, 13200f), sr);
            bool hasExplicitFreqStart = MathEx.IsFinite(p.FreqStartHz) && p.FreqStartHz > 20f;
            float clickHz = hasExplicitFreqStart
                ? ClampFreq(p.FreqStartHz * pitchScale, sr)
                : physClickHz;

            float physShellHz = ClampFreq(ComputeShellBaseFreqHz(p.ShapeB, cB, sizeBM, wallM, pitchScale), sr);
            float shellHz = p.FreqEndHz > 25f
                ? ClampFreq(p.FreqEndHz * pitchScale, sr)
                : physShellHz;

            // AttackMs: <= 4.0ms（または未指定）は純粋な接触時間 [ms]、> 4.0ms 明示時は着座前の連続弾塑性乗り上げ時間 [ms]
            float defaultContactMs = MathEx.Clamp((float)(hertzSec * 1000.0), 0.045f, 3.6f);
            bool hasPreloadRamp = MathEx.IsFinite(p.AttackMs) && p.AttackMs > 4.0f;
            float contactMs = hasPreloadRamp
                ? MathEx.Clamp(defaultContactMs * loadSharp, 0.045f, 3.6f)
                : MathEx.Clamp(ResolvePositive(p.AttackMs, defaultContactMs) * loadSharp, 0.045f, 3.6f);
            float contactSec = contactMs * 0.001f;

            float bounceDepth = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.0f));
            float bounceGapSec = p.ModRateHz > 5f
                ? MathEx.Clamp(1.0f / p.ModRateHz, 0.0018f, 0.040f)
                : 0.0042f;
            // ヘルツ合成ヤング率 E* と打撃子剛性のバランス結合（異材衝突時の金属スナップエッジと樹脂緩衝を両立）
            float pairStiffRaw = ComputePairContactStiffnessNorm(eStarPa, effHard);
            float effStiff = MathEx.Clamp01(0.38f * stiffA + 0.62f * pairStiffRaw);
            float complianceLoss = ComputePairContactLoss(eAPa, eBPa, lossA, lossB);
            float pairContactLoss = MathEx.Clamp01(0.45f * lossA + 0.55f * complianceLoss);
            float strikerEffLoss = MathEx.Clamp01(Math.Max(lossA, complianceLoss * 0.48f));
            float clickGain = gain * speedEnergy * loadEnergy;

            int seatFrame = startFrame;
            if (hasPreloadRamp)
            {
                float preloadSec = MathEx.Clamp((p.AttackMs - defaultContactMs) * 0.001f, 0.002f, 0.080f);
                int preloadFrames = Math.Min(Math.Max(0, totalFrames - startFrame - 16), (int)(preloadSec * sr));
                if (preloadFrames >= 16)
                {
                    AddElastoPlasticPreloadRamp(buf, ch, totalFrames, sr, startFrame, preloadFrames,
                        clickHz, shellHz, effStiff, pairContactLoss, load, unevenA,
                        clickGain * 0.24f, panL, panR, ref rng);
                    seatFrame = startFrame + preloadFrames;
                }
            }

            // 1) 主接触トランジェント（有限接触時間・非対称ヘルツ衝撃＋微小多点接触＋分散伝播）
            AddContactTransient(buf, ch, totalFrames, sr, seatFrame,
                clickHz, contactMs, effStiff, pairContactLoss, effDrive, clickGain, panL, panR, ref rng, unevenA);

            // 2) 打撃子（部品 A）＋接触近傍の局所高周波モーダルバンク（2〜8kHz 帯の明瞭な構造固有モード立ち上げ）
            float supportSigma = ModalSynthesizer.ComputeSupportSigma(p.SupportDecayMs);
            float strikerModalRatio = 0.34f * (0.45f + 0.55f * effStiff) * (0.35f + 0.65f * (1.0f - strikerEffLoss)) * (0.55f + 0.45f * effRes);
            if (strikerModalRatio > 0.02f)
            {
                AddStrikerLocalModes(buf, ch, totalFrames, sr, seatFrame,
                    cA, sizeAM, sizeBM, p.ShapeA, contactSec, strikerEffLoss, effRes, load, pitchScale,
                    strikerModalRatio * clickGain, panL, panR, supportSigma, ref rng);
            }

            // 3) 物理微小バウンス（ModDepth 指定時のみ、反発係数 e に従う幾何等比収縮と接触時間スケーリング）
            if (bounceDepth > 0.04f)
            {
                float t1 = bounceGapSec;
                float a1 = restit * bounceDepth * clickGain;
                float c1Ms = MathEx.Clamp(contactMs * (float)Math.Pow(restit, -0.2), 0.045f, 3.6f);
                int b1Start = seatFrame + (int)(t1 * sr);
                if (b1Start < totalFrames && a1 > 1e-4f)
                {
                    AddContactTransient(buf, ch, totalFrames, sr, b1Start,
                        ClampFreq(clickHz * rng.Range(0.96f, 1.06f), sr), c1Ms,
                        effStiff, pairContactLoss, effDrive * 0.65f, a1, panL, panR, ref rng, unevenA);
                    if (strikerModalRatio > 0.02f)
                    {
                        AddStrikerLocalModes(buf, ch, totalFrames, sr, b1Start,
                            cA, sizeAM, sizeBM, p.ShapeA, c1Ms * 0.001f, strikerEffLoss, effRes, load, pitchScale,
                            strikerModalRatio * a1 * 0.65f, panL, panR, supportSigma, ref rng);
                    }
                }
                if (bounceDepth > 0.35f)
                {
                    float t2 = bounceGapSec * (1.0f + restit);
                    float a2 = restit * restit * bounceDepth * clickGain;
                    float c2Ms = MathEx.Clamp(contactMs * (float)Math.Pow(restit, -0.4), 0.045f, 3.6f);
                    int b2Start = seatFrame + (int)(t2 * sr);
                    if (b2Start < totalFrames && a2 > 1e-4f)
                    {
                        AddContactTransient(buf, ch, totalFrames, sr, b2Start,
                            ClampFreq(clickHz * rng.Range(0.92f, 1.02f), sr), c2Ms,
                            effStiff, pairContactLoss, effDrive * 0.45f, a2, panL, panR, ref rng, unevenA);
                    }
                }
                if (bounceDepth > 0.72f)
                {
                    float t3 = bounceGapSec * (1.0f + restit + restit * restit);
                    float a3 = restit * restit * restit * bounceDepth * clickGain;
                    float c3Ms = MathEx.Clamp(contactMs * (float)Math.Pow(restit, -0.6), 0.045f, 3.6f);
                    int b3Start = seatFrame + (int)(t3 * sr);
                    if (b3Start < totalFrames && a3 > 1e-4f)
                    {
                        AddContactTransient(buf, ch, totalFrames, sr, b3Start,
                            ClampFreq(clickHz * rng.Range(0.88f, 0.99f), sr), c3Ms,
                            effStiff, pairContactLoss, effDrive * 0.30f, a3, panL, panR, ref rng, unevenA);
                    }
                }
            }

            // 4) 薄肉シェル曲げ＋内部空気空洞モーダル共鳴
            // 音響インピーダンス透過率 T_AB × 放射面積 × 運動量 J × 低損失放射係数（lossB 反転バグを解消）
            float shapeShellFactor = p.ShapeB == ShapeKind.Box ? 1.00f
                : (p.ShapeB == ShapeKind.Cylinder ? 0.88f
                : (p.ShapeB == ShapeKind.Plate ? 0.82f
                : (p.ShapeB == ShapeKind.Sphere ? 0.42f : 0.10f)));
            double zA = defA.DensityKgM3 * (double)cA;
            double zB = defB.DensityKgM3 * (double)cB;
            float transAB = (float)((4.0 * zA * zB) / Math.Max(1.0, (zA + zB) * (zA + zB)));
            float impedanceCouple = 0.32f + 0.68f * (float)Math.Sqrt(MathEx.Clamp01(transAB));
            float enclosureScale = MathEx.Clamp01((sizeBM - 0.03f) / 0.27f);
            float momShellScale = MathEx.Clamp01(((float)Math.Log10(Math.Max(1e-4f, impulseJ)) + 2.6f) / 3.8f);
            float sizeMomCouple = 0.22f + 0.78f * (0.55f * enclosureScale + 0.45f * momShellScale);
            float resCouple = 0.25f + 0.75f * effRes;
            float matRadFactor = MathEx.Lerp(1.05f, 0.42f, lossB);
            float shellGainRatio = MathEx.Clamp(
                shapeShellFactor * impedanceCouple * sizeMomCouple * resCouple * matRadFactor * loadShellCouple * 1.15f,
                0.04f, 1.85f);

            if (shellGainRatio > 0.03f)
            {
                float userDecaySec = (MathEx.IsFinite(p.DecayMs) && p.DecayMs > 0f)
                    ? MathEx.Clamp(p.DecayMs * 0.001f, 0.003f, 2.0f)
                    : -1f;
                AddHollowShellResonance(buf, ch, totalFrames, sr, seatFrame,
                    shellHz, userDecaySec, sizeBM, wallM, p.ShapeB, contactSec, lossB, effRes, load,
                    shellGainRatio * clickGain, panL, panR, supportSigma, ref rng);
            }

            // 5) 剛体運動量伝達 J = (1+e) m* v_n に基づく二次側筐体＋支持構造の過減衰低域反動衝撃（60〜220Hz）
            {
                float momLog = MathEx.Clamp01(((float)Math.Log10(Math.Max(1e-5f, impulseJ)) + 3.4f) / 4.6f);
                float momCouple = MathEx.Lerp(0.42f, 1.18f, (float)Math.Pow(momLog, 0.68));
                float recoilHz = ClampFreq(ComputeHousingRecoilFreqHz(sizeBM, cB, pitchScale), sr);
                double kaDip = Math.PI * recoilHz * sizeBM / 343.0;
                float radDip = MathEx.Clamp((float)(kaDip / Math.Sqrt(0.14 + kaDip * kaDip)), 0.42f, 1.0f);
                float recoilCouple = 0.58f + 0.42f * (float)Math.Sqrt(MathEx.Clamp01(transAB));
                float momAmp = 0.52f * momCouple * recoilCouple * radDip * loadShellCouple * clickGain;
                float structTau = MathEx.Lerp(0.015f, 0.032f, enclosureScale) * MathEx.Lerp(1.12f, 0.72f, lossB);
                AddStructuralMomentumImpulse(buf, ch, totalFrames, sr, seatFrame,
                    recoilHz, contactSec, structTau, stiffB, lossB, momAmp, panL, panR, ref rng);
            }
        }

        // =====================================================================
        // 着座直前の連続弾塑性予荷重スリップ（AttackMs > 4.0ms 明示時のみ、同一材質ペアから生成）
        // =====================================================================
        private static void AddElastoPlasticPreloadRamp(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int preloadFrames,
            float clickHz, float shellHz, float stiff, float loss, float load, float uneven,
            float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (preloadFrames < 16 || amp <= 1e-5f || startFrame >= totalFrames) return;
            int len = Math.Min(totalFrames - startFrame, preloadFrames);
            float nyq = sr * 0.44f;
            float invLen = 1.0f / Math.Max(1, len - 1);

            var bpCore = new SvfFilter();
            var bpBody = new SvfFilter();
            var hpEdge = new SvfFilter();
            bpCore.SetCoefficients(MathEx.Clamp(clickHz * 0.72f, 900f, Math.Min(6500f, nyq * 0.65f)), MathEx.Lerp(1.6f, 2.8f, stiff * (1.0f - loss * 0.5f)), sr);
            bpBody.SetCoefficients(MathEx.Clamp(Math.Max(shellHz * 1.35f, 650f), 450f, Math.Min(3200f, nyq * 0.45f)), 1.8f, sr);
            hpEdge.SetCoefficients(MathEx.Clamp(clickHz * 0.95f, 1800f, nyq * 0.72f), 0.707f, sr);

            // 非周期マイクロ・スリップ（予荷重の上昇に伴い頻度と振幅が連続的に増大して着座へ接続）
            int minGap = Math.Max(4, (int)(0.00055f * sr));
            int countdown = rng.RangeInt(minGap, Math.Max(minGap + 2, (int)(0.0022f * sr)));
            int pulseAge = 0, pulseLen = 0;
            float pulseAmp = 0f;
            float envSmooth = 0f;
            float smoothAlpha = DspPrimitives.ComputeOnePoleAlpha(110f, sr);

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                // 着座直前へ向かう弾塑性応力カーブ（先頭フェードイン＋終端は着座へ滑らかに連続接続）
                float fadeIn = MathEx.Clamp01(u * 5.0f);
                float stressCurve = (0.14f + 0.86f * u * u) * fadeIn;

                if (--countdown <= 0)
                {
                    float rateHz = MathEx.Lerp(140f, 520f, u) * MathEx.Lerp(0.75f, 1.35f, uneven);
                    float expDraw = (float)(-Math.Log(Math.Max(1e-4f, rng.NextFloat())));
                    countdown = Math.Max(minGap, (int)(expDraw * sr / rateHz));
                    pulseLen = Math.Max(3, (int)(rng.Range(0.00009f, 0.00028f) * sr));
                    pulseAge = 0;
                    float sign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f;
                    pulseAmp = sign * rng.Range(0.55f, 1.45f) * (0.45f + 0.55f * load) * stressCurve;
                }

                float slipImpulse = 0f;
                if (pulseAge < pulseLen)
                {
                    float pu = (pulseAge + 0.5f) / pulseLen;
                    slipImpulse = pulseAmp * (float)(Math.Sin(TwoPi * pu) * Math.Sin(Math.PI * pu));
                    pulseAge++;
                }

                float n = rng.NextGaussian();
                float targetMod = 0.72f + 0.55f * Math.Abs(n) * (0.4f + 0.6f * uneven);
                envSmooth += smoothAlpha * (targetMod - envSmooth);

                float exc = (slipImpulse * 1.45f + n * (0.18f + 0.24f * uneven) * stressCurve) * envSmooth;
                float core = bpCore.ProcessBandPass(exc) * 0.65f;
                float body = bpBody.ProcessBandPass(exc) * 0.42f;
                float edge = hpEdge.ProcessHighPass(exc) * MathEx.Lerp(0.10f, 0.34f, stiff * (1.0f - loss * 0.4f));
                float y = (core + body + edge) * amp;

                if (MathEx.IsFinite(y))
                    AddSample(buf, ch, startFrame + i, y, panL, panR);
            }
        }

        // =====================================================================
        // 打撃子（部品 A）＋接触近傍の局所高周波モーダルバンク（10 本複素回転・ゼロ GC）
        // 拘束梁・薄板曲げモード＋ヘルツローパス＋分散伝播遅延＋高域熱弾性内部摩擦
        // =====================================================================
        private static readonly float[] StrikerPlateRatios = { 0.74f, 0.96f, 1.22f, 1.54f, 1.92f, 2.38f, 2.94f, 3.62f, 4.45f, 5.42f };
        private static readonly float[] StrikerCylRatios   = { 0.76f, 1.00f, 1.32f, 1.72f, 2.18f, 2.74f, 3.42f, 4.20f, 5.12f, 6.18f };
        private static readonly float[] StrikerBlockRatios = { 0.72f, 0.94f, 1.18f, 1.46f, 1.80f, 2.22f, 2.72f, 3.30f, 4.02f, 4.88f };

        private static void AddStrikerLocalModes(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float cA, float sizeAM, float sizeBM, ShapeKind shapeA,
            float contactSec, float lossA, float effRes, float load, float pitchScale,
            float amp, float panL, float panR, float supportSigma, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-4f) return;
            int remaining = totalFrames - startFrame;
            if (remaining <= 4) return;
            float safeSupSigma = Math.Max(0f, supportSigma);

            float nyq = sr * 0.44f;
            float invSr = 1.0f / sr;
            // 打撃子と受容部接触域の連成代表長さ（支持端付き部品の曲げ・ねじり固有モードを実域へ配置）
            float lEff = (float)(Math.Pow(sizeAM, 0.62) * Math.Pow(Math.Max(sizeAM, sizeBM), 0.38));

            float[] ratios;
            float fBase;
            switch (shapeA)
            {
                case ShapeKind.Plate:
                    ratios = StrikerPlateRatios;
                    fBase = 0.025f * cA / Math.Max(0.002f, lEff) * pitchScale;
                    break;
                case ShapeKind.Cylinder:
                    ratios = StrikerCylRatios;
                    fBase = 0.031f * cA / Math.Max(0.002f, lEff) * pitchScale;
                    break;
                case ShapeKind.Sphere:
                    ratios = StrikerBlockRatios;
                    fBase = 0.042f * cA / Math.Max(0.003f, lEff) * pitchScale;
                    break;
                default:
                    ratios = StrikerBlockRatios;
                    fBase = 0.033f * cA / Math.Max(0.003f, lEff) * pitchScale;
                    break;
            }
            fBase = MathEx.Clamp(fBase, 320f, nyq * 0.52f);

            // 材料内部損失 + 予圧支持境界減衰（支配的 2〜6kHz モードを明瞭に立てつつ、>8kHz の高域過多を抑える）
            float etaMat = 0.0035f + 0.072f * (lossA * lossA);
            float etaMount = MathEx.Lerp(0.008f, 0.036f, load) * MathEx.Lerp(1.65f, 0.58f, effRes);
            float etaTotal = etaMat + etaMount;
            float hertzCutHz = MathEx.Clamp(1.32f / Math.Max(0.000045f, contactSec), 1800f, 13800f);

            float transitSpanSec = MathEx.Clamp(0.45f * lEff / Math.Max(250f, cA), 0.00004f, 0.00042f);
            float riseTau = MathEx.Clamp(Math.Max(contactSec * 0.55f, 0.00011f), 0.00011f, 0.00060f);
            double riseDecay = Math.Exp(-invSr / riseTau);
            int riseLen = Math.Max(2, (int)(riseTau * 5.0f * sr));

            for (int m = 0; m < ratios.Length; m++)
            {
                float freq = fBase * ratios[m] * rng.Range(0.97f, 1.03f);
                if (freq < 220f || freq > nyq) continue;

                float fRatio = freq / hertzCutHz;
                float hertzGain = 1.0f / (float)Math.Pow(1.0f + fRatio * fRatio, 1.25);
                double ka = Math.PI * freq * sizeAM / 343.0;
                float radEff = MathEx.Clamp((float)(ka / Math.Sqrt(0.22 + ka * ka)), 0.08f, 1.0f);
                // 高周波域 (>8kHz) の熱弾性・境界散逸加速
                float hfExcess = Math.Max(0f, (freq - 8000f) / 6500f);
                float hfDampAdd = hfExcess * hfExcess * MathEx.Lerp(85f, 260f, lossA);
                // 低次（支配的曲げ・ねじりモード）ほど Q を僅かに保ち、高次ほど速やかに収束させる
                float orderDampMul = m < 3 ? 0.86f : (1.0f + 0.09f * (m - 2));
                float sigmaBase = MathEx.Clamp((float)Math.PI * freq * etaTotal * orderDampMul + 38.0f + hfDampAdd, 45.0f, 2200.0f);
                float energyNorm = (float)Math.Sqrt(sigmaBase / 240.0f);
                float sigma = MathEx.Clamp(sigmaBase + safeSupSigma, 45.0f, 6000.0f);
                float modeWeight = (m < 4 ? 1.18f : 0.86f) / (1.0f + 0.14f * m) * rng.Range(0.76f, 1.24f);
                float modeSign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f;
                float modeAmp = amp * 0.145f * energyNorm * modeWeight * hertzGain * radEff * modeSign;
                if (Math.Abs(modeAmp) < 1e-4f) continue;

                float dispDelaySec = MathEx.Clamp(transitSpanSec * (0.10f + 0.90f * rng.NextFloat()), 0f, 0.00048f);
                int mStart = startFrame + (int)(dispDelaySec * sr);
                if (mStart >= totalFrames) continue;
                int mRem = totalFrames - mStart;
                int modeLen = Math.Min(mRem, (int)(7.6f / sigma * sr) + 1);
                if (modeLen <= 2) continue;

                double omega = TwoPi * freq * invSr;
                double decay = Math.Exp(-sigma * invSr);
                double cosW = Math.Cos(omega) * decay;
                double sinW = Math.Sin(omega) * decay;
                double c = modeAmp;
                double s = 0.0;
                int rLim = Math.Min(modeLen, riseLen);
                double riseRem = 1.0;

                if (ch == 1)
                {
                    for (int i = 0; i < rLim; i++)
                    {
                        riseRem *= riseDecay;
                        buf[mStart + i] += (float)(s * (1.0 - riseRem));
                        double cNext = c * cosW - s * sinW;
                        double sNext = s * cosW + c * sinW;
                        c = cNext;
                        s = sNext;
                    }
                    for (int i = rLim; i < modeLen; i++)
                    {
                        buf[mStart + i] += (float)s;
                        double cNext = c * cosW - s * sinW;
                        double sNext = s * cosW + c * sinW;
                        c = cNext;
                        s = sNext;
                    }
                }
                else
                {
                    for (int i = 0; i < rLim; i++)
                    {
                        riseRem *= riseDecay;
                        float val = (float)(s * (1.0 - riseRem));
                        int idx = (mStart + i) * 2;
                        buf[idx] += val * panL;
                        buf[idx + 1] += val * panR;
                        double cNext = c * cosW - s * sinW;
                        double sNext = s * cosW + c * sinW;
                        c = cNext;
                        s = sNext;
                    }
                    for (int i = rLim; i < modeLen; i++)
                    {
                        float val = (float)s;
                        int idx = (mStart + i) * 2;
                        buf[idx] += val * panL;
                        buf[idx + 1] += val * panR;
                        double cNext = c * cosW - s * sinW;
                        double sNext = s * cosW + c * sinW;
                        c = cNext;
                        s = sNext;
                    }
                }
            }
        }

        // =====================================================================
        // 薄肉中空シェル＋内部空洞モーダル共鳴（10 薄板曲げモード + 4 内部空気空洞モード）
        // 固定低 Q SVF を廃止し、真の物理減衰率 σ_k = π f_k η_eff を持つ複素回転モーダルバンクで合成
        // =====================================================================
        private static readonly float[] ShellFormantRatios = { 1.00f, 1.46f, 2.08f, 2.86f };
        private static readonly float[] ShellFormantWeights = { 0.85f, 1.00f, 0.62f, 0.34f };

        private static readonly float[] ShellBoxModes   = { 1.00f, 1.24f, 1.56f, 1.94f, 2.42f, 3.05f, 3.78f, 4.72f, 5.85f, 7.20f };
        private static readonly float[] ShellCylModes   = { 1.00f, 1.38f, 1.82f, 2.34f, 2.98f, 3.66f, 4.55f, 5.60f, 6.85f, 8.30f };
        private static readonly float[] ShellPlateModes = { 1.00f, 1.72f, 2.38f, 3.10f, 4.05f, 5.12f, 6.28f, 7.65f, 9.20f, 11.00f };
        private static readonly float[] ShellSphereModes = { 1.00f, 1.48f, 2.02f, 2.64f, 3.35f, 4.18f, 5.10f, 6.15f, 7.35f, 8.70f };
        private static readonly float[] AirCavityModes  = { 0.58f, 1.00f, 1.41f, 1.82f };

        private static void AddHollowShellResonance(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float baseHz, float userDecaySec, float sizeBM, float wallM, ShapeKind shapeB,
            float contactSec, float internalLoss, float effRes, float load,
            float amp, float panL, float panR, float supportSigma, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-4f) return;
            int remaining = totalFrames - startFrame;
            if (remaining <= 4) return;
            float safeSupSigma = Math.Max(0f, supportSigma);

            float invSr = 1.0f / sr;
            float nyq = sr * 0.44f;

            float[] shellRatios = shapeB == ShapeKind.Plate ? ShellPlateModes
                : (shapeB == ShapeKind.Cylinder ? ShellCylModes
                : (shapeB == ShapeKind.Sphere ? ShellSphereModes : ShellBoxModes));

            float largeShell = ComputeLargeThinShellFactor(sizeBM, wallM, shapeB);
            float etaBase = (0.008f + 0.140f * (internalLoss * internalLoss)) * MathEx.Lerp(1.0f, 0.38f, largeShell * (1.0f - internalLoss));
            float loadOver = MathEx.Clamp01((load - 0.50f) / 0.50f);
            float etaMount = loadOver * 0.055f * MathEx.Lerp(1.0f, 0.07f, largeShell);
            float resDampScale = MathEx.Lerp(2.40f, 0.55f, effRes);

            float physSigma0 = ComputeShellBaseDampingRate(baseHz, internalLoss, effRes, load, largeShell);
            float decayOverrideScale = userDecaySec > 0f
                ? MathEx.Clamp((1.0f / physSigma0) / Math.Max(0.003f, userDecaySec), 0.72f, 6.0f)
                : 1.0f;

            float hertzCutHz = MathEx.Clamp(1.32f / Math.Max(0.000045f, contactSec), 1800f, 14000f);
            float shellTransitSec = MathEx.Clamp(sizeBM * 0.0018f, 0.00008f, 0.00062f);
            float shellRiseTau = MathEx.Clamp(Math.Max(contactSec * 0.55f, 0.00014f), 0.00014f, 0.00075f);
            double shellRiseDecay = Math.Exp(-invSr / shellRiseTau);
            int shellRiseLen = Math.Max(2, (int)(shellRiseTau * 5.0f * sr));

            // (A) 薄肉シェル曲げモード（大型薄肉筐体時はスプリット・ダブレットを含めてモード密度を拡張）
            int passCount = largeShell > 0.05f ? 2 : 1;
            float floorDamp = MathEx.Lerp(4.5f, 2.0f, largeShell);
            for (int pass = 0; pass < passCount; pass++)
            {
                float doubletGain = pass == 0 ? 1.0f : (0.64f * largeShell);
                for (int k = 0; k < shellRatios.Length; k++)
                {
                    float splitShift = pass == 0 ? 1.0f : (1.0f + rng.Range(0.032f, 0.088f) * (rng.NextFloat() < 0.5f ? 1f : -1f));
                    float freq = baseHz * shellRatios[k] * splitShift * rng.Range(0.965f, 1.035f);
                    if (freq < 48f || freq > nyq) continue;

                    // 二乗型音響放射効率 R_rad(ka) = ka^2 / (0.32 + ka^2): 小型筐体の低域箱鳴りを物理的に急峻カット
                    double ka = Math.PI * freq * sizeBM / 343.0;
                    double ka2 = ka * ka;
                    float radEff = MathEx.Clamp((float)(ka2 / (0.32 + ka2)), 0.015f, 1.0f);

                    float fRatio = freq / hertzCutHz;
                    float hertzGain = 1.0f / (float)Math.Pow(1.0f + fRatio * fRatio, 1.25);
                    float etaMode = (etaBase * (1.0f + 0.08f * k) + etaMount + 0.006f * radEff);
                    float fDamp = largeShell > 0.01f
                        ? MathEx.Lerp(freq, (float)Math.Pow(Math.Max(60f, freq), 0.70) * 5.6f, largeShell)
                        : freq;
                    float hfExcess = Math.Max(0f, (freq - 7800f) / 6800f);
                    float hfDampAdd = hfExcess * hfExcess * MathEx.Lerp(55f, 180f, internalLoss);
                    float sigmaBase = MathEx.Clamp(((float)Math.PI * fDamp * etaMode + floorDamp) * resDampScale * decayOverrideScale + hfDampAdd, 2.2f, 1250.0f);

                    // モード等エネルギー正規化 (A_k ∝ sqrt(σ_base)) + 接触点モード形状符号 (±1)。外部支持減衰は初期振幅を変えず余韻率のみ加算する
                    float energyNorm = (float)Math.Sqrt(sigmaBase / 120.0f);
                    float sigma = MathEx.Clamp(sigmaBase + safeSupSigma, 2.2f, 6000.0f);
                    float modeWeight = (1.0f / (1.0f + 0.14f * k)) * rng.Range(0.75f, 1.25f);
                    float modeSign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f;
                    float modeAmp = amp * 0.062f * doubletGain * energyNorm * modeWeight * radEff * hertzGain * modeSign;
                    if (Math.Abs(modeAmp) < 1e-4f) continue;

                    float dispDelaySec = MathEx.Clamp(shellTransitSec * (0.12f + 0.88f * rng.NextFloat()) + (pass == 1 ? 0.00055f * largeShell : 0f), 0f, 0.0014f);
                    int mStart = startFrame + (int)(dispDelaySec * sr);
                    if (mStart >= totalFrames) continue;
                    int mRem = totalFrames - mStart;
                    int modeLen = Math.Min(mRem, (int)(7.6f / sigma * sr) + 1);
                    if (modeLen <= 2) continue;

                    double omega = TwoPi * freq * invSr;
                    double decay = Math.Exp(-sigma * invSr);
                    double cosW = Math.Cos(omega) * decay;
                    double sinW = Math.Sin(omega) * decay;
                    double c = modeAmp;
                    double s = 0.0;
                    int rLim = Math.Min(modeLen, shellRiseLen);
                    double riseRem = 1.0;

                    if (ch == 1)
                    {
                        for (int i = 0; i < rLim; i++)
                        {
                            riseRem *= shellRiseDecay;
                            buf[mStart + i] += (float)(s * (1.0 - riseRem));
                            double cNext = c * cosW - s * sinW;
                            double sNext = s * cosW + c * sinW;
                            c = cNext;
                            s = sNext;
                        }
                        for (int i = rLim; i < modeLen; i++)
                        {
                            buf[mStart + i] += (float)s;
                            double cNext = c * cosW - s * sinW;
                            double sNext = s * cosW + c * sinW;
                            c = cNext;
                            s = sNext;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < rLim; i++)
                        {
                            riseRem *= shellRiseDecay;
                            float val = (float)(s * (1.0 - riseRem));
                            int idx = (mStart + i) * 2;
                            buf[idx] += val * panL;
                            buf[idx + 1] += val * panR;
                            double cNext = c * cosW - s * sinW;
                            double sNext = s * cosW + c * sinW;
                            c = cNext;
                            s = sNext;
                        }
                        for (int i = rLim; i < modeLen; i++)
                        {
                            float val = (float)s;
                            int idx = (mStart + i) * 2;
                            buf[idx] += val * panL;
                            buf[idx + 1] += val * panR;
                            double cNext = c * cosW - s * sinW;
                            double sNext = s * cosW + c * sinW;
                            c = cNext;
                            s = sNext;
                        }
                    }
                }
            }

            // (B) 4 本の内部空気空洞モード（Box / Cylinder 中空構造のみ弱結合）
            float cavShapeMix = shapeB == ShapeKind.Box ? 0.38f : (shapeB == ShapeKind.Cylinder ? 0.28f : 0.0f);
            if (cavShapeMix > 0.01f)
            {
                float cavBaseHz = 343.0f / (2.0f * Math.Max(0.012f, sizeBM));
                float cavQ = MathEx.Lerp(10.5f, 4.8f, internalLoss) * MathEx.Lerp(0.65f, 1.35f, effRes);

                for (int pIdx = 0; pIdx < AirCavityModes.Length; pIdx++)
                {
                    float freq = cavBaseHz * AirCavityModes[pIdx] * rng.Range(0.96f, 1.04f);
                    if (freq < 60f || freq > nyq) continue;

                    double ka = Math.PI * freq * sizeBM / 343.0;
                    double ka2 = ka * ka;
                    float radEff = MathEx.Clamp((float)(ka2 / (0.36 + ka2)), 0.02f, 1.0f);
                    float fRatio = freq / hertzCutHz;
                    float hertzGain = 1.0f / (1.0f + fRatio * fRatio);
                    float sigmaBase = MathEx.Clamp(((float)Math.PI * freq / Math.Max(2.5f, cavQ)) * decayOverrideScale, 6.0f, 900.0f);
                    float energyNorm = (float)Math.Sqrt(sigmaBase / 140.0f);
                    float sigma = MathEx.Clamp(sigmaBase + safeSupSigma, 6.0f, 6000.0f);
                    float wCav = (pIdx == 0 ? 0.85f : 1.0f / (1.0f + 0.30f * pIdx)) * rng.Range(0.80f, 1.20f);
                    float cavSign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f;
                    float modeAmp = amp * 0.048f * energyNorm * cavShapeMix * wCav * radEff * hertzGain * cavSign;
                    if (Math.Abs(modeAmp) < 1e-4f) continue;

                    int modeLen = Math.Min(remaining, (int)(7.6f / sigma * sr) + 1);
                    if (modeLen <= 2) continue;

                    double omega = TwoPi * freq * invSr;
                    double decay = Math.Exp(-sigma * invSr);
                    double cosW = Math.Cos(omega) * decay;
                    double sinW = Math.Sin(omega) * decay;
                    double c = modeAmp;
                    double s = 0.0;

                    if (ch == 1)
                    {
                        for (int i = 0; i < modeLen; i++)
                        {
                            buf[startFrame + i] += (float)s;
                            double cNext = c * cosW - s * sinW;
                            double sNext = s * cosW + c * sinW;
                            c = cNext;
                            s = sNext;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < modeLen; i++)
                        {
                            float val = (float)s;
                            int idx = (startFrame + i) * 2;
                            buf[idx] += val * panL;
                            buf[idx + 1] += val * panR;
                            double cNext = c * cosW - s * sinW;
                            double sNext = s * cosW + c * sinW;
                            c = cNext;
                            s = sNext;
                        }
                    }
                }
            }

            // (C) 大型薄肉筐体の高密度拡散パネル残響場（4ライン Hadamard 構造導波路・ゼロ GC）
            // SEA 高モード重なり領域（200〜2500Hz）を疎な純音筋にせず連続な金属筐体残響雲として物理合成
            if (largeShell > 0.02f)
            {
                float shellT60 = MathEx.Clamp(
                    MathEx.Lerp(0.84f, 0.16f, internalLoss)
                    * MathEx.Lerp(0.45f, 1.38f, effRes)
                    * MathEx.Clamp(sizeBM / 0.35f, 0.65f, 1.65f),
                    0.08f, 1.35f);
                if (userDecaySec > 0f)
                {
                    shellT60 = Math.Min(shellT60, Math.Max(0.06f, userDecaySec * 3.4f));
                }
                if (safeSupSigma > 0f)
                {
                    float supT60 = 6.907755f / safeSupSigma;
                    shellT60 = MathEx.Clamp(1.0f / (1.0f / Math.Max(0.002f, shellT60) + 1.0f / Math.Max(0.002f, supT60)), 0.002f, 1.35f);
                }

                int fieldLen = Math.Min(remaining, Math.Max(128, (int)(shellT60 * 0.92f * sr)));
                float panelTransit = MathEx.Clamp(sizeBM / 140.0f, 0.0014f, 0.0052f);
                int d0 = MathEx.Clamp((int)(panelTransit * 0.63f * sr * rng.Range(0.95f, 1.05f)), 16, 480);
                int d1 = MathEx.Clamp((int)(panelTransit * 1.00f * sr * rng.Range(0.95f, 1.05f)), 24, 640);
                int d2 = MathEx.Clamp((int)(panelTransit * 1.49f * sr * rng.Range(0.95f, 1.05f)), 32, 860);
                int d3 = MathEx.Clamp((int)(panelTransit * 2.13f * sr * rng.Range(0.95f, 1.05f)), 48, 1120);

                Span<float> w0 = stackalloc float[d0];
                Span<float> w1 = stackalloc float[d1];
                Span<float> w2 = stackalloc float[d2];
                Span<float> w3 = stackalloc float[d3];
                w0.Clear(); w1.Clear(); w2.Clear(); w3.Clear();
                int p0 = 0, p1 = 0, p2 = 0, p3 = 0;

                float g0 = (float)Math.Pow(10.0, -3.0 * ((double)d0 / sr) / shellT60);
                float g1 = (float)Math.Pow(10.0, -3.0 * ((double)d1 / sr) / shellT60);
                float g2 = (float)Math.Pow(10.0, -3.0 * ((double)d2 / sr) / shellT60);
                float g3 = (float)Math.Pow(10.0, -3.0 * ((double)d3 / sr) / shellT60);

                // パネル曲げ波の高域内部吸収 LPF（250〜2000Hz 帯を厚く保ちながら高域を自然減衰）
                float loopLpHz = MathEx.Clamp(MathEx.Lerp(3600f, 1150f, internalLoss) * MathEx.Clamp(0.38f / sizeBM, 0.72f, 1.35f), 780f, nyq * 0.45f);
                float lpA0 = DspPrimitives.ComputeOnePoleAlpha(loopLpHz * 1.14f, sr);
                float lpA1 = DspPrimitives.ComputeOnePoleAlpha(loopLpHz * 0.98f, sr);
                float lpA2 = DspPrimitives.ComputeOnePoleAlpha(loopLpHz * 0.85f, sr);
                float lpA3 = DspPrimitives.ComputeOnePoleAlpha(loopLpHz * 0.74f, sr);
                float s0 = 0f, s1 = 0f, s2 = 0f, s3 = 0f;

                // 励振帯域整形（250〜750Hz の薄肉パネル主放射帯域へ重心配置 + 90Hz HPF で超低域ドリフト防止）
                var excBp = new SvfFilter();
                float panelCenterHz = MathEx.Clamp(baseHz * 3.2f, 260f, 700f);
                excBp.SetCoefficients(panelCenterHz, 0.72f, sr);
                float hpAlpha = DspPrimitives.ComputeOnePoleAlpha(88f, sr);
                float hpState = 0f;

                float excDur = MathEx.Clamp(panelTransit * 2.2f, 0.0032f, 0.011f);
                float swellTau = MathEx.Clamp(panelTransit * 1.45f, 0.0022f, 0.0075f);
                float fieldAmp = amp * 0.56f * largeShell * MathEx.Lerp(1.05f, 0.35f, internalLoss);
                int fadeTail = Math.Min(fieldLen / 4, (int)(0.018f * sr));

                for (int i = 0; i < fieldLen; i++)
                {
                    float t = i * invSr;
                    float exc = 0f;
                    if (t < excDur)
                    {
                        float u = t / excDur;
                        float win = (float)Math.Sin(Math.PI * u);
                        exc = excBp.ProcessBandPassUnity(rng.NextGaussian() * win) * 1.45f;
                    }

                    s0 += lpA0 * (w0[p0] - s0);
                    s1 += lpA1 * (w1[p1] - s1);
                    s2 += lpA2 * (w2[p2] - s2);
                    s3 += lpA3 * (w3[p3] - s3);

                    float y0 = s0 * g0;
                    float y1 = s1 * g1;
                    float y2 = s2 * g2;
                    float y3 = s3 * g3;

                    // 4x4 直交 Hadamard 散乱行列（受動・エネルギー保存）
                    float u0 = y0 + y1, u1 = y0 - y1;
                    float u2 = y2 + y3, u3 = y2 - y3;
                    float f0 = 0.5f * (u0 + u2);
                    float f1 = 0.5f * (u1 + u3);
                    float f2 = 0.5f * (u0 - u2);
                    float f3 = 0.5f * (u1 - u3);

                    w0[p0] = f0 + exc * 0.55f;
                    w1[p1] = f1 - exc * 0.50f;
                    w2[p2] = f2 + exc * 0.45f;
                    w3[p3] = f3 - exc * 0.40f;

                    if (++p0 >= d0) p0 = 0;
                    if (++p1 >= d1) p1 = 0;
                    if (++p2 >= d2) p2 = 0;
                    if (++p3 >= d3) p3 = 0;

                    float raw = (y0 - y1 + y2 - y3) * 0.5f;
                    hpState += hpAlpha * (raw - hpState);
                    float hpOut = raw - hpState;
                    float swell = 1.0f - (float)Math.Exp(-t / swellTau);
                    float endFade = (fadeTail > 0 && i > fieldLen - fadeTail)
                        ? (float)(fieldLen - i) / fadeTail
                        : 1.0f;
                    float sample = hpOut * swell * endFade * fieldAmp;
                    if (MathEx.IsFinite(sample))
                    {
                        AddSample(buf, ch, startFrame + i, sample, panL, panR);
                    }
                }
            }
        }

        // =====================================================================
        // 二次側筐体＋支持構造の過減衰低域構造反動衝撃（60〜220Hz, Q = 0.85..1.65, T20 ≈ 12〜24ms）
        // 中低域（250〜800Hz）へ不要な箱鳴りピークを漏らさず、実体質量に基づく低域の土台のみを放射する
        // =====================================================================
        private static void AddStructuralMomentumImpulse(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float structHz, float contactSec, float structTauSec, float stiffnessNorm, float internalLoss,
            float amp, float panL, float panR, ref FastDeterministicRng rng)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-4f) return;
            float tau = MathEx.Clamp(structTauSec, 0.010f, 0.048f);
            float f1 = MathEx.Clamp(structHz, 58f, Math.Min(220f, sr * 0.40f));
            float f0 = MathEx.Clamp(f1 * 0.62f, 45f, 145f);
            float pulseDur = MathEx.Clamp(Math.Max(contactSec * 2.5f, 0.36f / f1), 0.0018f, 0.0058f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(96, (int)(Math.Max(tau * 5.8f, pulseDur * 4.0f) * sr)));
            float invSr = 1.0f / sr;

            // 主筐体反動モード (f1: 60..220Hz) + 支持・保持体連成サブモード (f0: 45..145Hz)
            var recoilBp1 = new SvfFilter();
            var recoilBp0 = new SvfFilter();
            recoilBp1.SetCoefficients(f1, MathEx.Lerp(1.60f, 0.92f, internalLoss), sr);
            recoilBp0.SetCoefficients(f0, MathEx.Lerp(1.35f, 0.80f, internalLoss), sr);

            // 250Hz 以上の不要な中低域漏れを完全に防ぐ 1 次帯域制限 LPF
            float outLpAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Clamp(f1 * 1.45f, 150f, 255f), sr);
            float outLpState = 0f;
            float w1 = MathEx.Lerp(0.68f, 0.56f, internalLoss);
            float w0 = MathEx.Lerp(0.56f, 0.66f, internalLoss) * MathEx.Lerp(0.85f, 1.08f, stiffnessNorm);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float exc = 0f;
                if (t < pulseDur)
                {
                    float u = t / pulseDur;
                    // 非対称ヘルツ接触力微分（ゼロ平均・滑らか端・DCゼロ）
                    double dF = Math.Sqrt(u) * Math.Pow(1.0 - u, 1.2) * (1.5 - 3.7 * u) * 3.26;
                    float microNoise = rng.NextGaussian() * (float)Math.Sin(Math.PI * u) * 0.18f;
                    exc = (float)dF + microNoise;
                }

                float tailEnv = (float)Math.Exp(-t / tau);
                float r1 = recoilBp1.ProcessBandPassUnity(exc) * w1;
                float r0 = recoilBp0.ProcessBandPassUnity(exc) * w0;
                float raw = (r1 + r0) * tailEnv;

                outLpState += outLpAlpha * (raw - outLpState);
                float s = outLpState * amp;
                if (MathEx.IsFinite(s))
                    AddSample(buf, ch, startFrame + i, s, panL, panR);
            }
        }

        // =====================================================================
        // 統一汎用物理接触トランジェント合成（全材質・全機構プリミティブ共通）
        // - (A) 有限接触時間 τc を持つ非対称ヘルツ接触パルス＋微小多点着座クラスター（0.1〜1.6ms）
        // - (B) 2段短遅延分散オールパス（sample 0 の位相過剰整列・針スパイクを物理的に解消）
        // - (C) 材質剛性・内部損失に連続連動する帯域制御＋4段高密度構造散乱
        // =====================================================================
        private static void AddContactTransient(
            float[] buf, int ch, int totalFrames, int sr, int startFrame,
            float centerHz, float contactMs, float stiffnessNorm, float internalLoss,
            float drive, float amp, float panL, float panR, ref FastDeterministicRng rng,
            float unevenness = 0.15f)
        {
            if (startFrame < 0 || startFrame >= totalFrames || amp <= 1e-5f) return;
            float invSr = 1.0f / sr;
            float nyq = sr * 0.45f;
            float stiff = MathEx.Clamp01(stiffnessNorm);
            float loss = MathEx.Clamp01(internalLoss);
            float uneven = MathEx.Clamp01(unevenness);
            float cSec = MathEx.Clamp(contactMs * 0.001f, 0.000045f, 0.0038f);

            // 有限接触エッジ幅（2〜4サンプル針スパイクを排除しつつ、大型剛体の接触エッジが低域鈍りしないよう物理上限を分離）
            float primaryWidth = MathEx.Clamp(Math.Max(cSec * 0.96f, MathEx.Lerp(0.00054f, 0.00024f, stiff)), 0.00022f, 0.00078f);
            float riseTau = MathEx.Clamp(primaryWidth * 0.48f, 0.00012f, 0.00062f);

            // 2段階減衰時定数：接触直後 (0-3.5ms) の実効エネルギー密度と、短い構造散乱残響 (3.5-15ms)
            float fastTau = MathEx.Clamp(primaryWidth * 2.1f + MathEx.Lerp(0.00055f, 0.00125f, 1.0f - loss), 0.00075f, 0.0032f);
            float slowTau = MathEx.Clamp(fastTau * MathEx.Lerp(3.6f, 1.9f, loss), 0.0026f, 0.0120f);
            int len = Math.Min(totalFrames - startFrame, Math.Max(64, (int)(slowTau * 6.5f * sr)));

            // 連続物理帯域（2.5〜6kHz の芯と 6〜12kHz の硬質エッジを剛性・内部損失に連続連動）
            float hpHz = MathEx.Clamp(centerHz * MathEx.Lerp(0.32f, 0.42f, stiff), 420f, 3000f);
            float lpHz = MathEx.Clamp(MathEx.Lerp(4400f, 16500f, stiff) * MathEx.Lerp(1.04f, 0.74f, loss), 3000f, nyq * 0.88f);
            float excNoiseLpHz = MathEx.Clamp(MathEx.Lerp(4000f, 14800f, stiff) * MathEx.Lerp(1.03f, 0.72f, loss), 2600f, nyq * 0.84f);
            float coreBpHz = MathEx.Clamp(centerHz * MathEx.Lerp(0.92f, 1.06f, stiff), 1400f, Math.Min(5600f, nyq * 0.56f));
            float edgeBpHz = MathEx.Clamp(Math.Max(centerHz * 1.78f, MathEx.Lerp(3400f, 8600f, stiff)), 2800f, Math.Min(11200f, nyq * 0.72f));

            var excHp = new SvfFilter();
            var outLp = new SvfFilter();
            var coreBp = new SvfFilter();
            var edgeBp = new SvfFilter();
            excHp.SetCoefficients(hpHz, 0.72f, sr);
            outLp.SetCoefficients(lpHz, 0.707f, sr);
            coreBp.SetCoefficients(coreBpHz, MathEx.Lerp(1.20f, 0.78f, stiff), sr);
            edgeBp.SetCoefficients(edgeBpHz, 0.78f, sr);
            float excNoiseAlpha = DspPrimitives.ComputeOnePoleAlpha(excNoiseLpHz, sr);
            float excNoiseState = 0f;

            // 2段直列・短遅延分散オールパス（接触波の曲げ分散伝播を模擬し、sample 0 の位相過剰整列を自然に崩す）
            int disp0Len = MathEx.Clamp((int)(0.00012f * sr * rng.Range(0.86f, 1.14f)), 3, 20);
            int disp1Len = MathEx.Clamp((int)(0.00021f * sr * rng.Range(0.86f, 1.14f)), 4, 28);
            Span<float> disp0 = stackalloc float[disp0Len];
            Span<float> disp1 = stackalloc float[disp1Len];
            disp0.Clear(); disp1.Clear();
            int di0 = 0, di1 = 0;
            float dispG = MathEx.Lerp(0.42f, 0.60f, stiff);

            // 4段オールパス拡散（疎なコムピークを作らずに高密度な構造散乱を生成）
            int ap0Len = MathEx.Clamp((int)(0.00023f * sr * rng.Range(0.88f, 1.12f)), 4, 28);
            int ap1Len = MathEx.Clamp((int)(0.00037f * sr * rng.Range(0.88f, 1.12f)), 5, 40);
            int ap2Len = MathEx.Clamp((int)(0.00059f * sr * rng.Range(0.88f, 1.12f)), 7, 56);
            int ap3Len = MathEx.Clamp((int)(0.00089f * sr * rng.Range(0.88f, 1.12f)), 9, 76);
            Span<float> ap0 = stackalloc float[ap0Len];
            Span<float> ap1 = stackalloc float[ap1Len];
            Span<float> ap2 = stackalloc float[ap2Len];
            Span<float> ap3 = stackalloc float[ap3Len];
            ap0.Clear(); ap1.Clear(); ap2.Clear(); ap3.Clear();
            int i0 = 0, i1 = 0, i2 = 0, i3 = 0;
            float apG = MathEx.Lerp(0.38f, 0.66f, stiff * (1.0f - loss * 0.58f));

            // 0.1〜1.7ms の微小多点着座クラスター（5点：非周期分散＋独立符号＋有限幅非対称ヘルツパルス）
            float spreadScale = MathEx.Lerp(0.76f, 1.42f, uneven);
            float asperityAmpScale = MathEx.Lerp(0.82f, 1.28f, uneven);
            float m1T = rng.Range(0.00010f, 0.00022f) * spreadScale;
            float m2T = rng.Range(0.00026f, 0.00046f) * spreadScale;
            float m3T = rng.Range(0.00052f, 0.00084f) * spreadScale;
            float m4T = rng.Range(0.00088f, 0.00132f) * spreadScale;
            float m5T = rng.Range(0.00138f, 0.00195f) * spreadScale;
            float m1A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.46f, 0.72f) * (0.45f + 0.55f * stiff) * asperityAmpScale;
            float m2A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.36f, 0.58f) * (0.38f + 0.62f * stiff) * asperityAmpScale;
            float m3A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.26f, 0.44f) * (0.35f + 0.65f * stiff) * asperityAmpScale;
            float m4A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.18f, 0.30f) * (0.30f + 0.70f * stiff) * asperityAmpScale;
            float m5A = (rng.NextFloat() < 0.5f ? 1f : -1f) * rng.Range(0.12f, 0.22f) * (0.28f + 0.72f * stiff) * asperityAmpScale;
            // 表面微細アスペリティの局所接触幅はマクロ部品寸法ではなく材質剛性で決まる（大寸法金属でも硬質エッジを維持）
            float subW1 = MathEx.Lerp(0.00034f, 0.00014f, stiff);
            float subW2 = MathEx.Lerp(0.00040f, 0.00017f, stiff);
            float subW3 = MathEx.Lerp(0.00046f, 0.00021f, stiff);

            float edgeWeight = MathEx.Lerp(0.18f, 0.66f, stiff * (1.0f - loss * 0.38f));
            float scatterWeight = MathEx.Lerp(0.28f, 0.64f, (1.0f - loss) * (0.4f + 0.6f * stiff));
            float directWeight = MathEx.Lerp(0.84f, 0.96f, stiff);
            float contactYieldDrive = 1.0f + 0.28f * stiff + drive * 1.25f;

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float n = rng.NextGaussian();
                excNoiseState += excNoiseAlpha * (n - excNoiseState);
                float shapedN = excNoiseState;

                float imp = 0f;
                // 主接触・非対称ヘルツ接触パルス（ゼロ平均・滑らか立ち上がり）
                if (t < primaryWidth)
                {
                    float u = t / primaryWidth;
                    double dF = Math.Sqrt(u) * Math.Pow(1.0 - u, 1.2) * (1.5 - 3.7 * u) * 3.26;
                    float env0 = (float)Math.Sin(Math.PI * u);
                    imp += (float)dF * 0.92f + shapedN * env0 * (0.45f + 0.32f * stiff);
                }

                // 微小多点着座クラスター（0.1〜1.9ms）
                float dt1 = t - m1T;
                if (dt1 > 0f && dt1 < subW1)
                {
                    float u1 = dt1 / subW1;
                    float p1 = (float)(Math.Sqrt(u1) * Math.Pow(1.0 - u1, 1.2) * (1.5 - 3.7 * u1) * 3.26);
                    imp += m1A * (p1 * 0.78f + shapedN * (float)Math.Sin(Math.PI * u1) * 0.36f);
                }
                float dt2 = t - m2T;
                if (dt2 > 0f && dt2 < subW1)
                {
                    float u2 = dt2 / subW1;
                    float p2 = (float)(Math.Sqrt(u2) * Math.Pow(1.0 - u2, 1.2) * (1.5 - 3.7 * u2) * 3.26);
                    imp += m2A * (p2 * 0.76f + shapedN * (float)Math.Sin(Math.PI * u2) * 0.32f);
                }
                float dt3 = t - m3T;
                if (dt3 > 0f && dt3 < subW2)
                {
                    float u3 = dt3 / subW2;
                    float p3 = (float)(Math.Sqrt(u3) * Math.Pow(1.0 - u3, 1.2) * (1.5 - 3.7 * u3) * 3.26);
                    imp += m3A * (p3 * 0.74f + shapedN * (float)Math.Sin(Math.PI * u3) * 0.28f);
                }
                float dt4 = t - m4T;
                if (dt4 > 0f && dt4 < subW2)
                {
                    float u4 = dt4 / subW2;
                    float p4 = (float)(Math.Sqrt(u4) * Math.Pow(1.0 - u4, 1.2) * (1.5 - 3.7 * u4) * 3.26);
                    imp += m4A * (p4 * 0.72f + shapedN * (float)Math.Sin(Math.PI * u4) * 0.24f);
                }
                float dt5 = t - m5T;
                if (dt5 > 0f && dt5 < subW3)
                {
                    float u5 = dt5 / subW3;
                    float p5 = (float)(Math.Sqrt(u5) * Math.Pow(1.0 - u5, 1.2) * (1.5 - 3.7 * u5) * 3.26);
                    imp += m5A * (p5 * 0.70f + shapedN * (float)Math.Sin(Math.PI * u5) * 0.20f);
                }

                // 接触直後の滑らか立ち上がり広帯域応力波バースト（i=0 のステップ不連続を排除）
                float riseRamp = 1.0f - (float)Math.Exp(-t / riseTau);
                float burstEnv = riseRamp * (float)Math.Exp(-t / fastTau);
                imp += shapedN * burstEnv * (0.26f + 0.34f * stiff);

                float exc = excHp.ProcessHighPass(imp);

                // 直列2段分散オールパス（全経路の位相整列を自然に分散させ、物理的な波束立ち上がりを形成）
                float dd0 = disp0[di0]; float dy0 = -dispG * exc + dd0; disp0[di0] = exc + dispG * dy0; if (++di0 >= disp0Len) di0 = 0;
                float dd1 = disp1[di1]; float dispExc = -dispG * dy0 + dd1; disp1[di1] = dy0 + dispG * dispExc; if (++di1 >= disp1Len) di1 = 0;

                // 4段オールパス拡散（非周期・高密度散乱：コムフィルタ鳴りゼロ）
                float d0 = ap0[i0]; float y0 = -apG * dispExc + d0; ap0[i0] = dispExc + apG * y0; if (++i0 >= ap0Len) i0 = 0;
                float d1 = ap1[i1]; float y1 = -apG * y0 + d1;      ap1[i1] = y0 + apG * y1;      if (++i1 >= ap1Len) i1 = 0;
                float d2 = ap2[i2]; float y2 = -apG * y1 + d2;      ap2[i2] = y1 + apG * y2;      if (++i2 >= ap2Len) i2 = 0;
                float d3 = ap3[i3]; float y3 = -apG * y2 + d3;      ap3[i3] = y2 + apG * y3;      if (++i3 >= ap3Len) i3 = 0;

                // 2段階減衰エンベロープ（0-3.5ms の高密度波束 → 3.5-15ms で自然に散逸）
                float twoStageEnv = 0.68f * burstEnv + 0.32f * riseRamp * (float)Math.Exp(-t / slowTau);

                float core = coreBp.ProcessBandPassUnity(dispExc) * 1.24f + dispExc * 0.22f;
                float edge = edgeBp.ProcessBandPassUnity(dispExc * 0.72f + y3 * 0.42f) * edgeWeight;
                float s = outLp.ProcessLowPass((core * directWeight + y3 * scatterWeight + edge * 0.58f) * twoStageEnv) * 0.52f;

                s = SoftSaturate(s, contactYieldDrive);

                s *= amp;
                if (MathEx.IsFinite(s))
                {
                    AddSample(buf, ch, startFrame + i, s, panL, panR);
                }
            }
        }

        private struct SlideModalResonator
        {
            public float Xr;
            public float Xi;
            public float CosW;
            public float SinW;
            public float BaseGain;
            public float RadSign;
            public float ModePhase;
            public float PhiCur;
            public bool IsPartA;
            public int OrderIdx;
        }

        // =====================================================================
        // 12. RailSlide: 構造モード結合型・汎用剛体レール摺動
        // - 3成分励振: 非定常ポアソン重尾アスペリティ衝突 + 質量クリアランス・ラトル + 低レベル微細摩擦フロア
        // - 移動体 A (6モード) + 固定ガイド/筐体 B (8モード, WallThicknessMm対応) を接触位置 u_pos(t) 連動で連続励振
        // - 摺動接触減衰 (NormalLoad連動) + 等エネルギー正規化 (sqrt(4σ/sr)) により鐘鳴り・ヒス暴走を物理防止
        // =====================================================================
        private static void RenderRailSlide(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, ref FastDeterministicRng rng,
            SliderTimeline timeline = null, float motionTempo = 1f)
        {
            bool hasMotion = timeline != null;
            int minStroke = Math.Max(16, (int)(RailSlideMinDurationSec * sr));
            int maxStroke = Math.Max(minStroke, (int)(RailSlideMaxDurationSec * sr));
            int activeLen = Math.Min(totalFrames - startFrame, hasMotion ? durFrames : MathEx.Clamp(durFrames, minStroke, maxStroke));
            if (activeLen <= 8) return;
            int motionSegmentIndex = hasMotion ? timeline.FirstMoving : 0;
            int tailFrames = Math.Min(totalFrames - startFrame - activeLen, (int)(0.032f * sr));
            int totalLen = activeLen + tailFrames;

            var defA = MaterialLibrary.Get(p.MaterialA);
            var defB = MaterialLibrary.Get(p.MaterialB);
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 60f) * 0.001f, 0.004f, 3.0f);
            float sizeBM = MathEx.Clamp(ResolvePositive(p.SizeBMm, 150f) * 0.001f, 0.008f, 3.0f);
            float wallM = EstimateWallThicknessM(p.ShapeB, sizeBM, p.EffectiveWallThicknessB);
            bool hasExplicitWall = MathEx.IsFinite(p.EffectiveWallThicknessB) && p.EffectiveWallThicknessB > 0f;

            float stiffA = ComputeMaterialStiffnessNorm(defA);
            float lossA = ComputeMaterialInternalLoss(defA);
            float lossB = ComputeMaterialInternalLoss(defB);
            float cA = ComputeMaterialSoundSpeed(defA);
            float cB = ComputeMaterialSoundSpeed(defB);

            float inharm = MathEx.Clamp01(ResolveNonNegative(p.Inharmonicity, stiffA));
            float effStiff = MathEx.Clamp01(stiffA * 0.75f + inharm * 0.25f);
            float effRes = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : MathEx.Clamp01(0.5f * (defA.DefaultResonance + defB.DefaultResonance));
            float rough = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defA.DefaultRoughness;
            float uneven = p.Unevenness >= 0f ? MathEx.Clamp01(p.Unevenness) : defA.DefaultUnevenness;
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float detentMix = MathEx.Clamp01(MathEx.Sanitize(p.ModDepth, 0.0f));

            float v0 = hasMotion ? MathEx.Clamp(timeline.Segments[motionSegmentIndex].SpeedMs * motionTempo, 0.001f, 80f)
                : MathEx.Clamp(ResolvePositive(p.SpeedMs, 1.5f), 0.05f, 80.0f);
            bool hasSpeedRamp = !hasMotion && p.SpeedEndMs >= 0f && Math.Abs(p.SpeedEndMs - v0) > 0.02f;
            float v1 = hasSpeedRamp ? MathEx.Clamp(MathEx.Sanitize(p.SpeedEndMs, v0), 0.05f, 80.0f) : v0;
            bool isAccelerating = hasSpeedRamp && v1 > v0;
            bool isDecelerating = hasSpeedRamp && v1 < v0;
            float vRef = 0.5f * (v0 + v1);

            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float loadFricMul = (float)Math.Pow(2.0f, (load - 0.5f) * 0.85f);
            float clearanceFactor = 1.0f - 0.58f * load;

            float volA = ModalSynthesizer.ComputeShapeVolumeFactor(p.ShapeA);
            float massA = Math.Max(1e-6f, defA.DensityKgM3 * sizeAM * sizeAM * sizeAM * volA);
            float massRattleScale = MathEx.Clamp((float)Math.Pow(massA / 0.08f, 0.22), 0.42f, 1.85f);

            float nyq = sr * 0.44f;
            float invSr = 1.0f / sr;
            float refSpeedBright = MathEx.Clamp((float)Math.Pow(vRef / 1.5f, 0.26), 0.68f, 1.70f);
            bool hasExplicitFreqStart = MathEx.IsFinite(p.FreqStartHz) && p.FreqStartHz > 20f;

            // --- 1) 共有構造モーダルバンク構築（移動体 A: 4モード + 固定ガイド/筐体 B: 6モード + 接触エッジ局所高次: 6モード） ---
            const int maxModes = 16;
            Span<SlideModalResonator> modes = stackalloc SlideModalResonator[maxModes];
            int modeCount = 0;

            float[] ratiosA = p.ShapeA == ShapeKind.Plate ? StrikerPlateRatios
                : (p.ShapeA == ShapeKind.Cylinder ? StrikerCylRatios : StrikerBlockRatios);
            float fBaseA = hasExplicitFreqStart
                ? ClampFreq(p.FreqStartHz * pitchScale, sr)
                : MathEx.Clamp(
                    (p.ShapeA == ShapeKind.Plate ? 0.032f : (p.ShapeA == ShapeKind.Cylinder ? 0.042f : 0.045f))
                    * cA / Math.Max(0.004f, sizeAM) * pitchScale,
                    220f, Math.Min(5800f, nyq * 0.65f));

            float[] ratiosB = p.ShapeB == ShapeKind.Plate ? ShellPlateModes
                : (p.ShapeB == ShapeKind.Cylinder ? ShellCylModes
                : (p.ShapeB == ShapeKind.Sphere ? ShellSphereModes : ShellBoxModes));
            float fBaseB = p.FreqEndHz > 40f
                ? ClampFreq(p.FreqEndHz * pitchScale, sr)
                : (hasExplicitWall
                    ? ComputeShellBaseFreqHz(p.ShapeB, cB, sizeBM, wallM, pitchScale)
                    : MathEx.Clamp(0.038f * cB / Math.Max(0.008f, sizeBM) * pitchScale, 140f, Math.Min(4200f, nyq * 0.55f)));

            // 摺動中の強い面接触摩擦ダンピング（Q ≈ 2.2..5.5 へ物理制振し、単一周波数の鐘鳴り・金属リングを完全防止）
            float sigmaSupSlide = ModalSynthesizer.ComputeSupportSigma(p.SupportDecayMs);
            float etaSlideA = (0.012f + 0.095f * lossA * lossA) + MathEx.Lerp(0.085f, 0.220f, load) * MathEx.Lerp(1.45f, 0.72f, effRes);
            float etaSlideB = (0.014f + 0.115f * lossB * lossB) + MathEx.Lerp(0.075f, 0.195f, load) * MathEx.Lerp(1.45f, 0.72f, effRes);
            float sigmaFloor = MathEx.Lerp(210.0f, 440.0f, load) + sigmaSupSlide * 0.65f;

            for (int k = 0; k < 4 && modeCount < maxModes; k++)
            {
                float freq = fBaseA * ratiosA[k] * rng.Range(0.96f, 1.04f);
                if (freq < 90f || freq > nyq) continue;
                double ka = Math.PI * freq * sizeAM / 343.0;
                float radEff = MathEx.Clamp((float)(ka / Math.Sqrt(0.24 + ka * ka)), 0.08f, 1.0f);
                float sigma = MathEx.Clamp((float)Math.PI * freq * etaSlideA * (1.0f + 0.06f * k) + sigmaFloor, 210.0f, 4200.0f);
                // 等エネルギー正規化: sqrt(4 * sigma / sr) で白色/インパルス励振時の出力 RMS を減衰率・SR 非依存に正規化
                float eqEnergy = (float)Math.Sqrt(4.0 * sigma * invSr);
                float w = (1.0f / (1.0f + 0.16f * k)) * rng.Range(0.75f, 1.25f);
                double omega = TwoPi * freq * invSr;
                double dec = Math.Exp(-sigma * invSr);
                modes[modeCount++] = new SlideModalResonator
                {
                    CosW = (float)(Math.Cos(omega) * dec),
                    SinW = (float)(Math.Sin(omega) * dec),
                    BaseGain = eqEnergy * w * radEff * 0.48f,
                    RadSign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f,
                    ModePhase = rng.Range(0f, (float)Math.PI),
                    PhiCur = 0.65f,
                    IsPartA = true,
                    OrderIdx = k
                };
            }

            // ガイド/筐体 B（インピーダンス結合 + 面積放射）
            double zA = defA.DensityKgM3 * (double)cA;
            double zB = defB.DensityKgM3 * (double)cB;
            float transAB = (float)((4.0 * zA * zB) / Math.Max(1.0, (zA + zB) * (zA + zB)));
            float guideCouple = (0.38f + 0.62f * (float)Math.Sqrt(MathEx.Clamp01(transAB))) * MathEx.Lerp(0.82f, 1.32f, load);
            for (int k = 0; k < 6 && modeCount < maxModes; k++)
            {
                float freq = fBaseB * ratiosB[k] * rng.Range(0.96f, 1.04f);
                if (freq < 75f || freq > nyq) continue;
                double ka = Math.PI * freq * sizeBM / 343.0;
                double ka2 = ka * ka;
                float radEff = MathEx.Clamp((float)(ka2 / (0.30 + ka2)), 0.04f, 1.0f);
                float sigma = MathEx.Clamp((float)Math.PI * freq * etaSlideB * (1.0f + 0.07f * k) + sigmaFloor * 0.85f, 185.0f, 3800.0f);
                float eqEnergy = (float)Math.Sqrt(4.0 * sigma * invSr);
                float w = (1.0f / (1.0f + 0.14f * k)) * rng.Range(0.75f, 1.25f);
                double omega = TwoPi * freq * invSr;
                double dec = Math.Exp(-sigma * invSr);
                modes[modeCount++] = new SlideModalResonator
                {
                    CosW = (float)(Math.Cos(omega) * dec),
                    SinW = (float)(Math.Sin(omega) * dec),
                    BaseGain = eqEnergy * w * radEff * guideCouple * 0.56f,
                    RadSign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f,
                    ModePhase = rng.Range(0f, (float)Math.PI),
                    PhiCur = 0.65f,
                    IsPartA = false,
                    OrderIdx = k
                };
            }

            // 接触エッジ・局所剛性スケールの高次モード（6本：大寸法硬質部品の摺動でも 2.8〜14kHz の乾いた硬質エッジを物理的に維持）
            float localSlideM = MathEx.Clamp(Math.Min(sizeAM, sizeBM) * 0.38f, 0.024f, 0.078f);
            float fBaseEdge = MathEx.Clamp(0.036f * Math.Max(cA, cB) / Math.Max(0.004f, localSlideM) * pitchScale, 2200f, nyq * 0.42f);
            float etaEdge = (0.018f + 0.14f * Math.Min(lossA, lossB)) + MathEx.Lerp(0.09f, 0.20f, load);
            float edgeModeCouple = (0.28f + 0.72f * effStiff) * (1.0f - 0.55f * Math.Min(lossA, lossB));
            for (int k = 0; k < 6 && modeCount < maxModes; k++)
            {
                float freq = fBaseEdge * StrikerPlateRatios[k] * rng.Range(0.95f, 1.05f);
                if (freq < 1800f || freq > nyq) continue;
                float sigma = MathEx.Clamp((float)Math.PI * freq * etaEdge * (1.0f + 0.05f * k) + 520.0f, 520.0f, 5800.0f);
                float eqEnergy = (float)Math.Sqrt(4.0 * sigma * invSr);
                float w = (1.0f / (1.0f + 0.10f * k)) * rng.Range(0.78f, 1.22f);
                double omega = TwoPi * freq * invSr;
                double dec = Math.Exp(-sigma * invSr);
                modes[modeCount++] = new SlideModalResonator
                {
                    CosW = (float)(Math.Cos(omega) * dec),
                    SinW = (float)(Math.Sin(omega) * dec),
                    BaseGain = eqEnergy * w * edgeModeCouple * 0.96f,
                    RadSign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f,
                    ModePhase = rng.Range(0f, (float)Math.PI),
                    PhiCur = 0.75f,
                    IsPartA = (k & 1) == 0,
                    OrderIdx = k + 2
                };
            }

            float modalNorm = modeCount > 0 ? (1.0f / (float)Math.Sqrt(modeCount)) : 1.0f;

            // --- 2) 始動静摩擦ブレイクアウェイ微小トランジェント（法線荷重が高いほど離脱衝撃が出る） ---
            float breakHz = ClampFreq(MathEx.Clamp(Math.Max(fBaseA * 1.45f, 1600f), 1100f, nyq * 0.72f), sr);
            if (!hasMotion && load > 0.32f && (rough + uneven) > 0.18f)
            {
                float v0Scale = MathEx.Clamp((float)Math.Pow(v0 / 1.5f, 0.55), 0.35f, 1.95f);
                float breakawayAmp = (load - 0.28f) * (0.35f + 0.65f * uneven) * (0.50f + 0.50f * rough) * v0Scale * 0.72f * gain;
                AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                    breakHz, MathEx.Lerp(0.38f, 0.15f, effStiff),
                    effStiff, lossA, drive * 0.45f, breakawayAmp, panL, panR, ref rng, uneven);
            }

            // --- 3) 3成分連続・離散励振 → 共有モーダルバンク＋直接接触エッジ放射 ---
            // ストローク総移動距離（位置正規化 uPos ∈ [0,1] の分母を事前積分）
            float totalDistNorm = isAccelerating
                ? (v0 + (v1 - v0) / 2.35f)
                : (isDecelerating ? (v0 + (v1 - v0) / 1.72f) : v0);
            totalDistNorm = Math.Max(0.05f, totalDistNorm);
            float invActive = 1.0f / Math.Max(1, activeLen);

            var excLp = new SvfFilter();
            var edgeHp = new SvfFilter();
            var outLp = new SvfFilter();
            edgeHp.SetCoefficients(MathEx.Clamp(MathEx.Lerp(1500f, 2800f, effStiff), 1000f, nyq * 0.45f), 0.707f, sr);
            outLp.SetCoefficients(MathEx.Clamp(MathEx.Lerp(5600f, 16200f, effStiff), 3800f, nyq), 0.707f, sr);

            // 平滑高剛性表面では連続ヒスノイズフロアを抑制しつつ、鋭いアスペリティ衝突＋ラトルでスピード感と乾いた実体感を出す
            float smoothFloorAtten = MathEx.Clamp01(rough * rough) * MathEx.Lerp(0.88f, 0.15f, effStiff);
            float aspActivity = MathEx.Clamp01(0.58f * uneven + 0.42f * rough);
            float baseAspRate = MathEx.Lerp(36f, 155f, aspActivity);
            float baseRattleRate = MathEx.Lerp(18f, 72f, MathEx.Clamp01(0.55f * clearanceFactor + 0.45f * uneven));
            int minAspSamples = Math.Max(3, (int)(0.0014f * sr));
            int minRattleSamples = Math.Max(6, (int)(0.0042f * sr));

            float modLp = 0f;
            float modAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(18f, 58f, uneven), sr);
            // 非周期スティック・スリップ（uneven・荷重・速度変化に連動した微小引っ掛かり→解放変調）
            float stickCatchDepth = SmoothStep01((uneven - 0.08f) / 0.35f) * MathEx.Lerp(0.55f, 1.25f, load);
            float stickPhaseAcc = 0f;
            float stickReleasePulse = 0f;
            float stickReleaseDecay = (float)Math.Exp(-2.0 * Math.PI * 165.0 / sr);
            float stickCatchEnv = 1.0f;
            float stickCatchAlpha = DspPrimitives.ComputeOnePoleAlpha(28f, sr);
            float prevVCur = v0;
            float accelFactor = 0f;
            float distAccum = 0f;
            float vCur = v0;
            float vAmp = 1.0f;
            float vRattleAmp = 1.0f;
            float vRate = 1.0f;
            float vEdgeScale = 1.0f;

            // アクティブパルス状態（アスペリティ微小衝突・クリアランスラトル）
            int aspCountdown = rng.RangeInt(Math.Max(2, (int)(0.0008f * sr)), Math.Max(5, (int)(0.004f * sr)));
            int aspAge = 0, aspLen = 0;
            float aspPeak = 0f;

            int rattleCountdown = rng.RangeInt(Math.Max(4, (int)(0.0020f * sr)), Math.Max(10, (int)(0.009f * sr)));
            int rattleAge = 0, rattleLen = 0;
            float rattlePeak = 0f;

            float directEdgeWeight = MathEx.Lerp(0.24f, 0.58f, effStiff) * (0.48f + 0.52f * (rough * 0.4f + uneven * 0.6f));
            float masterScale = (0.75f + 0.25f * drive) * gain;
            bool motionWasActive = false;
            float motionVelocityGain = 0f;

            for (int i = 0; i < totalLen; i++)
            {
                bool active = i < activeLen;
                bool changedMotionSegment = false;
                double motionTime = 0;
                var motionSegment = default(SliderTimeline.Segment);
                if (hasMotion && active)
                {
                    motionTime = (startFrame + i) / (double)sr * motionTempo;
                    while (motionSegmentIndex < timeline.LastMoving && motionTime >= timeline.Segments[motionSegmentIndex].End)
                    {
                        motionSegmentIndex++;
                        changedMotionSegment = true;
                    }
                    motionSegment = timeline.Segments[motionSegmentIndex];
                    active = motionTime >= motionSegment.Start && motionTime < motionSegment.End && motionSegment.SpeedMs > 0f;
                    changedMotionSegment |= active != motionWasActive;
                    if (changedMotionSegment)
                    {
                        // Frictional power is proportional to speed. Supplement the
                        // legacy speed floor for slow motion without altering manual RailSlide.
                        motionVelocityGain = (float)Math.Sqrt(MathEx.Clamp01(motionSegment.SpeedMs * motionTempo / 0.25f));
                    }
                    motionWasActive = active;
                }
                float fExc = 0f;
                float directRaw = 0f;

                if (active)
                {
                    float u = i * invActive;
                    if (changedMotionSegment || (i & 15) == 0)
                    {
                        prevVCur = vCur;
                        vCur = hasMotion ? MathEx.Clamp(motionSegment.SpeedMs * motionTempo, 0.001f, 80f) : isAccelerating
                            ? (v0 + (v1 - v0) * (float)Math.Pow(u, 1.35))
                            : (isDecelerating ? (v0 + (v1 - v0) * (float)Math.Pow(u, 0.72)) : v0);
                        accelFactor = MathEx.Clamp(Math.Abs(vCur - prevVCur) * (sr / 16.0f) * 0.045f, 0f, 1.2f);
                        // 摩擦仕事率 P ∝ F_N * v に基づく音圧振幅則 (A ∝ v^0.55..0.78)：低速摺動が埋もれず高速とのコントラストも両立
                        vAmp = MathEx.Clamp((float)Math.Pow(vCur / 1.5f, 0.62), 0.34f, 2.35f);
                        vRattleAmp = MathEx.Clamp((float)Math.Pow(vCur / 1.5f, 0.78), 0.28f, 2.60f);
                        vRate = MathEx.Clamp((float)Math.Pow(vCur / 1.5f, 0.58), 0.45f, 2.60f);
                        vEdgeScale = MathEx.Clamp((float)Math.Pow(vCur / 1.6f, 0.42), 0.45f, 1.48f);
                        float spBright = MathEx.Clamp((float)Math.Pow(vCur / 1.5f, 0.26), 0.72f, 1.75f);
                        float lpCut = MathEx.Clamp(MathEx.Lerp(3600f, 15200f, effStiff) * spBright, 1800f, nyq);
                        excLp.SetCoefficients(lpCut, 0.707f, sr);
                    }

                    distAccum += vCur * invActive;
                    if (changedMotionSegment || (i & 31) == 0)
                    {
                        float uPos = hasMotion ? motionSegment.GetPosition01(motionTime) : MathEx.Clamp01(distAccum / totalDistNorm);
                        // ストローク位置 uPos に応じた構造モード形状結合 φ_k(uPos) の連続遷移（移動感の物理的手がかり）
                        for (int m = 0; m < modeCount; m++)
                        {
                            ref SlideModalResonator mr = ref modes[m];
                            float posArg = mr.IsPartA
                                ? (0.18f + 0.64f * uPos)
                                : (0.12f + 0.76f * uPos);
                            float cosPhi = Math.Abs((float)Math.Cos(Math.PI * (mr.OrderIdx + 0.5f) * posArg + mr.ModePhase));
                            mr.PhiCur = mr.IsPartA ? (0.35f + 0.65f * cosPhi) : (0.25f + 0.75f * cosPhi);
                        }
                    }

                    float env = hasMotion
                        ? MathEx.Clamp01((float)((motionTime - motionSegment.RunStart) / motionTempo) * 220f)
                          * MathEx.Clamp01((float)((motionSegment.RunEnd - motionTime) / motionTempo) * 220f)
                          * motionVelocityGain
                        : isAccelerating
                        ? (MathEx.Clamp01(u * 14.0f) * MathEx.Clamp01((1.0f - u) * 36.0f))
                        : (isDecelerating
                            ? (MathEx.Clamp01(u * 32.0f) * MathEx.Clamp01((1.0f - u) * 14.0f))
                            : (MathEx.Clamp01(u * 18.0f) * MathEx.Clamp01((1.0f - u) * 18.0f)));

                    float n = rng.NextGaussian();
                    modLp += modAlpha * (rng.NextGaussian() - modLp);
                    float pressureMod = MathEx.Clamp(1.0f + modLp * MathEx.Lerp(0.18f, 0.55f, uneven), 0.35f, 1.65f);
                    float slipBurstExc = 0f;
                    if (stickCatchDepth > 0.01f)
                    {
                        float localResist = Math.Max(0f, modLp + 0.35f) * (0.65f + 0.55f * accelFactor);
                        stickPhaseAcc += localResist * (0.45f + 0.55f * vRate) * invSr * 42.0f;
                        if (stickPhaseAcc >= 1.0f)
                        {
                            float relMag = MathEx.Clamp(0.65f + 0.85f * rng.NextFloat(), 0.5f, 1.65f) * stickCatchDepth;
                            stickReleasePulse += relMag;
                            stickPhaseAcc = 0f;
                        }
                        stickReleasePulse *= stickReleaseDecay;
                        float targetStickEnv = MathEx.Clamp(1.0f - 0.36f * stickCatchDepth * MathEx.Clamp01(stickPhaseAcc) + 0.62f * stickReleasePulse, 0.42f, 1.95f);
                        stickCatchEnv += stickCatchAlpha * (targetStickEnv - stickCatchEnv);
                        pressureMod *= stickCatchEnv;
                        slipBurstExc = stickReleasePulse * n * (0.42f + 0.58f * effStiff) * loadFricMul * vAmp * 0.58f;
                    }

                    // (A) 非定常ポアソン重尾アスペリティ微細衝突パルス（鋭い広帯域エッジ＋速度急増ダイナミクス）
                    if (--aspCountdown <= 0)
                    {
                        float instRate = MathEx.Clamp(baseAspRate * vRate * (1.0f + 0.45f * stickReleasePulse), 10f, 380f);
                        float expDraw = (float)(-Math.Log(Math.Max(1e-4f, rng.NextFloat())));
                        aspCountdown = Math.Max(minAspSamples, (int)(expDraw * sr / instRate));
                        aspLen = Math.Max(2, (int)(rng.Range(0.000055f, 0.00016f) * sr));
                        aspAge = 0;
                        float heavyTail = 0.35f + 1.65f * (float)Math.Pow(rng.NextFloat(), 2.0);
                        float sign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f;
                        aspPeak = sign * heavyTail * (0.32f + 0.68f * uneven) * (0.42f + 0.58f * effStiff) * loadFricMul * vAmp * 1.65f;
                    }
                    float aspVal = 0f;
                    if (aspAge < aspLen)
                    {
                        float pu = (aspAge + 0.5f) / aspLen;
                        aspVal = aspPeak * ((float)Math.Sin(TwoPi * pu) * (float)Math.Sin(Math.PI * pu) + n * 0.12f);
                        aspAge++;
                    }

                    // (B) 質量体のクリアランス・ラトル微小衝撃（ガイド壁への断続接触）
                    if (--rattleCountdown <= 0)
                    {
                        float rRate = MathEx.Clamp(baseRattleRate * vRate, 8f, 145f);
                        float expDraw = (float)(-Math.Log(Math.Max(1e-4f, rng.NextFloat())));
                        rattleCountdown = Math.Max(minRattleSamples, (int)(expDraw * sr / rRate));
                        rattleLen = Math.Max(5, (int)(rng.Range(0.00024f, 0.00058f) * sr));
                        rattleAge = 0;
                        float heavyTail = 0.40f + 1.45f * (float)Math.Pow(rng.NextFloat(), 1.8);
                        float sign = rng.NextFloat() < 0.5f ? 1.0f : -1.0f;
                        rattlePeak = sign * heavyTail * massRattleScale * clearanceFactor * vRattleAmp * 1.05f;
                    }
                    float rattleVal = 0f;
                    if (rattleAge < rattleLen)
                    {
                        float ru = (rattleAge + 0.5f) / rattleLen;
                        rattleVal = rattlePeak * ((float)Math.Sin(TwoPi * ru) * (float)Math.Sin(Math.PI * ru) + n * 0.25f);
                        rattleAge++;
                    }

                    // (C) 低レベル微細摩擦フロア（滑らか硬質面ではヒス抑制）
                    float floorVal = n * smoothFloorAtten * loadFricMul * vAmp * 0.52f;

                    float rawForce = (aspVal + rattleVal * 1.15f + floorVal + slipBurstExc) * pressureMod * env;
                    fExc = excLp.ProcessLowPass(rawForce);
                    directRaw = (aspVal * 0.82f + rattleVal * 0.30f + floorVal * 0.18f + slipBurstExc * 0.65f) * pressureMod * env;
                }

                // 共有モーダル共振器バンク更新（位置連動結合 φ_k(uPos)）
                float modalSum = 0f;
                for (int m = 0; m < modeCount; m++)
                {
                    ref SlideModalResonator mr = ref modes[m];
                    float nextR = mr.Xr * mr.CosW - mr.Xi * mr.SinW + fExc * mr.BaseGain * mr.PhiCur;
                    float nextI = mr.Xi * mr.CosW + mr.Xr * mr.SinW;
                    mr.Xr = nextR;
                    mr.Xi = nextI;
                    modalSum += nextI * mr.RadSign;
                }

                float directEdge = edgeHp.ProcessHighPass(directRaw) * directEdgeWeight * vEdgeScale;
                float y = outLp.ProcessLowPass(modalSum * modalNorm * 0.58f + directEdge * 0.52f) * masterScale;

                if (drive > 0.02f)
                    y = SoftSaturate(y, 1.0f + drive * 1.35f);

                int rem = totalLen - 1 - i;
                if (rem < 64) y *= rem / 64.0f;

                if (MathEx.IsFinite(y))
                    AddSample(buf, ch, startFrame + i, y, panL, panR);
            }

            // 任意のデテント通過（ModDepth 指定時のみ）
            if (!hasMotion && detentMix > 0.08f && activeLen > sr * 0.02f)
            {
                int detentFrame = startFrame + (int)(activeLen * 0.48f);
                float detentHz = ClampFreq(Math.Max(fBaseA * 1.5f, 1800f) * refSpeedBright, sr);
                AddContactTransient(buf, ch, totalFrames, sr, detentFrame,
                    detentHz, 0.30f,
                    effStiff, lossA, drive * 0.5f,
                    1.05f * detentMix * gain, panL, panR, ref rng, uneven);
            }
        }

        // =====================================================================
        // 13. RatchetTrain: 実物理 Modal 歯車クリック連打（速度・荷重連続連動）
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
                SupportDecayMs = p.SupportDecayMs,
                Roughness = rough,
                Unevenness = defA.DefaultUnevenness
            };
            var housingBody = new BodyParams
            {
                Material = p.MaterialB,
                Shape = p.ShapeB == ShapeKind.WaterPool ? ShapeKind.Cylinder : p.ShapeB,
                Size = housingSize,
                Hardness = Math.Max(0.75f, defB.DefaultHardness),
                SupportDecayMs = p.SupportDecayMs,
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
            float clickSpeedStart = MathEx.Clamp(ResolvePositive(p.SpeedMs, 2.4f), 0.2f, 20.0f);
            float clickSpeedEnd = (MathEx.IsFinite(p.SpeedEndMs) && p.SpeedEndMs >= 0f)
                ? MathEx.Clamp(p.SpeedEndMs, 0.2f, 20.0f)
                : clickSpeedStart;
            float avgSpeed = 0.5f * (clickSpeedStart + clickSpeedEnd);

            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float loadOver = MathEx.Clamp01((load - 0.50f) / 0.50f);
            float jointDamp = (float)Math.Pow(loadOver, 1.15) * 0.75f;
            float loadMul = (float)Math.Pow(2.0f, (load - 0.5f) * 1.10f);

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
                float instSpeed = MathEx.Lerp(clickSpeedStart, clickSpeedEnd, u);

                float ampJit = rng.Range(0.78f, 1.14f) * strokeEnv;
                var ev = new ImpactEvent(tCur, Vec3.Zero, Vec3.UnitY, instSpeed * ampJit, 0.35f, 0.72f * ampJit);
                ModalSynthesizer.SynthesizeImpactPair(local, sr, ev, pawlBody, housingBody, layerSeed + clickIdx * 97, effSup, jointDamp);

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
            // 一律 0.82/peak 正規化を廃止し、速度・法線荷重に応じた物理ダイナミクスを保持
            float physTarget = MathEx.Clamp((float)Math.Pow(avgSpeed / 2.8f, 0.85) * 0.76f * loadMul, 0.08f, 1.85f);
            float norm = peak > 1e-5f ? Math.Min(physTarget / peak, 5.0f) : 1.0f;

            for (int i = 0; i < maxLen; i++)
            {
                float s = local[i] * norm;
                int rem = maxLen - 1 - i;
                if (rem < 64) s *= rem / 64.0f;
                AddSample(buf, ch, startFrame + i, s * gain, panL, panR);
            }
        }

        // =====================================================================
        // 14. CoilSpring: 分散オールパス導波管 FDN（二重減衰撤去・全物理パラメータ連動）
        // - らせん線材の曲げ波分散 (v_g ∝ sqrt(ω)) を各ループ内 2 段 1 次オールパスで物理再現
        // - MaterialA / SizeAMm / SpeedMs / NormalLoad / Resonance / AttackMs / DecayMs を連続反映
        // =====================================================================
        private static void RenderCoilSpring(
            float[] buf, int ch, int totalFrames, int sr, int startFrame, int durFrames,
            AtomicLayer p, float gain, float panL, float panR, float pitchScale, int layerSeed, ref FastDeterministicRng rng)
        {
            if (MathEx.IsFinite(p.SpeedMs) && p.SpeedMs == 0f) return;
            var defA = MaterialLibrary.Get(p.MaterialA);
            float sizeAM = MathEx.Clamp(ResolvePositive(p.SizeAMm, 65f) * 0.001f, 0.006f, 2.0f);
            float cA = ComputeMaterialSoundSpeed(defA);
            float stiffA = ComputeMaterialStiffnessNorm(defA);
            float lossA = ComputeMaterialInternalLoss(defA);
            float effRes = p.Resonance >= 0f ? MathEx.Clamp01(p.Resonance) : defA.DefaultResonance;
            float speed = MathEx.Clamp(ResolvePositive(p.SpeedMs, 1.8f), 0.05f, 80.0f);
            float load = p.NormalLoad >= 0f ? MathEx.Clamp01(p.NormalLoad) : 0.5f;
            float drive = MathEx.Clamp01(ResolveNonNegative(p.Drive, 0.0f));
            float rough = p.Roughness >= 0f ? MathEx.Clamp01(p.Roughness) : defA.DefaultRoughness;

            // 基本周波数: 未指定時は材質音速 cA とコイル実寸 L から算出
            float physBaseHz = MathEx.Clamp((0.0085f * cA / Math.Max(0.008f, sizeAM)) * pitchScale, 140f, 2600f);
            float baseHz = ClampFreq(ResolvePositive(p.FreqStartHz, physBaseHz) * (p.FreqStartHz > 0f ? pitchScale : 1.0f), sr);
            if (baseHz < 120f) baseHz = 120f;
            float endHz = (MathEx.IsFinite(p.FreqEndHz) && p.FreqEndHz > 20f)
                ? MathEx.Clamp(p.FreqEndHz * pitchScale, 100f, sr * 0.30f)
                : baseHz;

            float speedEnergy = MathEx.Clamp((float)Math.Pow(speed / 1.8f, 0.78), 0.20f, 2.50f);
            float loadEnergy = (float)Math.Pow(2.0f, (load - 0.5f) * 0.85f);
            float loadDampMul = MathEx.Lerp(0.75f, 1.48f, load);

            // 物理減衰時定数（単一ループ内減衰のみ使用、二重減衰は行わない）
            float autoDecay = MathEx.Clamp((0.042f + 0.145f * effRes) * MathEx.Lerp(1.18f, 0.38f, lossA) / loadDampMul, 0.018f, 0.32f);
            float baseDecay = (MathEx.IsFinite(p.DecayMs) && p.DecayMs > 0f)
                ? MathEx.Clamp(p.DecayMs * 0.001f, 0.014f, 0.65f)
                : autoDecay;

            float attackSec = MathEx.Clamp(ResolvePositive(p.AttackMs, 2.5f) * 0.001f, 0.0004f, 0.12f);
            // attackSec に応じた連続遷移（二値分岐を廃止し、急峻解放→緩慢荷重の励振形態を滑らかに移行）
            float gradualW = SmoothStep01((attackSec - 0.002f) / 0.010f);

            // 冒頭のバネ端座・係合マイクロクリック（高周波ノイズ化を防ぐため上限帯域を線材物理レンジに収める）
            float clickWeight = MathEx.Lerp(0.45f, 0.14f, gradualW);
            float clickHz = ClampFreq(MathEx.Clamp(baseHz * 2.4f, 1500f, 5200f), sr);
            AddContactTransient(buf, ch, totalFrames, sr, startFrame,
                clickHz,
                MathEx.Lerp(0.42f, 0.18f, stiffA),
                stiffA, lossA, drive * 0.45f,
                clickWeight * speedEnergy * loadEnergy * gain, panL, panR, ref rng, rough * 0.4f);

            int activeExcFrames = Math.Min(durFrames, Math.Max(12, (int)(attackSec * 1.6f * sr)));
            int tailFrames = Math.Max(64, (int)(baseDecay * 6.5f * sr));
            int maxLen = Math.Min(totalFrames - startFrame, Math.Max(durFrames, activeExcFrames) + tailFrames);
            if (maxLen <= 16) return;

            float invSr = 1.0f / sr;
            int d0 = MathEx.Clamp((int)(sr / (baseHz * 1.000f)), 8, 512);
            int d1 = MathEx.Clamp((int)(sr / (baseHz * 1.487f)), 6, 512);
            int d2 = MathEx.Clamp((int)(sr / (baseHz * 2.137f)), 5, 512);
            int d3 = MathEx.Clamp((int)(sr / (baseHz * 3.089f)), 4, 512);

            Span<float> l0 = stackalloc float[d0];
            Span<float> l1 = stackalloc float[d1];
            Span<float> l2 = stackalloc float[d2];
            Span<float> l3 = stackalloc float[d3];
            l0.Clear(); l1.Clear(); l2.Clear(); l3.Clear();
            int p0 = 0, p1 = 0, p2 = 0, p3 = 0;

            // 分散オールパス係数（高周波極短ループで拡散ホワイトノイズ化するのを抑えつつ曲げ波分散を保持）
            float highFreqDispTaper = MathEx.Lerp(1.0f, 0.55f, SmoothStep01((baseHz - 900f) / 1400f));
            float dispBase = MathEx.Clamp(MathEx.Lerp(0.30f, 0.64f, stiffA) * (1.0f - 0.20f * lossA) * highFreqDispTaper, 0.18f, 0.72f);
            float dispShift = MathEx.Clamp((endHz - baseHz) / Math.Max(120f, baseHz) * 0.10f, -0.12f, 0.12f);
            float apGroupDelay = 2.0f * (1.0f - dispBase) / (1.0f + dispBase);

            // ループ 1 巡当たりの物理減衰係数のみ（外部二重減衰を撤去）
            float g0 = MathEx.Clamp((float)Math.Exp(-((d0 + apGroupDelay) * invSr) / baseDecay), 0.15f, 0.985f);
            float g1 = MathEx.Clamp((float)Math.Exp(-((d1 + apGroupDelay) * invSr) / (baseDecay * 0.86f)), 0.15f, 0.985f);
            float g2 = MathEx.Clamp((float)Math.Exp(-((d2 + apGroupDelay) * invSr) / (baseDecay * 0.72f)), 0.15f, 0.985f);
            float g3 = MathEx.Clamp((float)Math.Exp(-((d3 + apGroupDelay) * invSr) / (baseDecay * 0.58f)), 0.15f, 0.985f);

            // 線材のせん断・空気粘性損失による高域ダンピング（高周波帯域での摩擦ノイズ化を物理的に防止）
            float dampCeiling = MathEx.Lerp(2600f, 5200f, stiffA);
            float dampCutHz = MathEx.Clamp(Math.Min(baseHz * MathEx.Lerp(2.8f, 4.2f, stiffA), dampCeiling) * (1.0f - 0.30f * lossA), 950f, Math.Min(5400f, sr * 0.30f));
            float dampAlpha = DspPrimitives.ComputeOnePoleAlpha(dampCutHz, sr);
            float f0 = 0f, f1 = 0f, f2 = 0f, f3 = 0f;

            // 各ループ内 2 段 1 次オールパス状態
            float ap0a = 0f, ap0b = 0f, ap1a = 0f, ap1b = 0f, ap2a = 0f, ap2b = 0f, ap3a = 0f, ap3b = 0f;

            var hp = new SvfFilter();
            hp.SetCoefficients(MathEx.Clamp(baseHz * 0.78f, 110f, 1800f), 0.707f, sr);
            float excLpAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Clamp(Math.Min(baseHz * 2.6f, 3400f), 900f, 3600f), sr);
            float excLpState = 0f;

            float invActive = 1.0f / Math.Max(1, activeExcFrames);
            float coilGain = 0.34f * speedEnergy * loadEnergy * (0.78f + 0.22f * drive) * gain;
            float slipRatePerSec = MathEx.Lerp(55f, 165f, rough) * MathEx.Clamp((float)Math.Pow(speed / 1.8f, 0.65), 0.35f, 2.2f);
            float slipProb = 1.0f - (float)Math.Exp(-slipRatePerSec * invSr);

            for (int i = 0; i < maxLen; i++)
            {
                float excRaw = 0f;
                if (i < activeExcFrames)
                {
                    float u = i * invActive;
                    // 短アタック側の単発線材弾きインパルス + 長アタック側の離散線間スリップ列を連続ブレンド（連続白色ノイズ注入なし）
                    float pluckEnv = (float)Math.Exp(-u * 4.5f) * (1.0f - u);
                    float pluck = pluckEnv * rng.NextGaussian() * 1.10f;
                    float slipEnv = (float)Math.Sin(Math.PI * u);
                    float slip = rng.NextFloat() < slipProb ? (rng.NextGaussian() * 1.85f * slipEnv) : 0f;
                    excRaw = MathEx.Lerp(pluck, slip, gradualW);
                }
                excLpState += excLpAlpha * (excRaw - excLpState);
                float exc = excLpState;

                float uTotal = (float)i / maxLen;
                float aDisp = MathEx.Clamp(dispBase + dispShift * uTotal, 0.18f, 0.76f);

                float y0 = l0[p0], y1 = l1[p1], y2 = l2[p2], y3 = l3[p3];

                // 4x4 直交 Hadamard 混合
                float m0 = 0.5f * (y0 + y1 + y2 + y3) * g0;
                float m1 = 0.5f * (y0 - y1 + y2 - y3) * g1;
                float m2 = 0.5f * (y0 + y1 - y2 - y3) * g2;
                float m3 = 0.5f * (y0 - y1 - y2 + y3) * g3;

                // ループ内 2 段 1 次オールパス分散
                float t0 = -aDisp * m0 + ap0a; ap0a = m0 + aDisp * t0; float w0 = -aDisp * t0 + ap0b; ap0b = t0 + aDisp * w0;
                float t1 = -aDisp * m1 + ap1a; ap1a = m1 + aDisp * t1; float w1 = -aDisp * t1 + ap1b; ap1b = t1 + aDisp * w1;
                float t2 = -aDisp * m2 + ap2a; ap2a = m2 + aDisp * t2; float w2 = -aDisp * t2 + ap2b; ap2b = t2 + aDisp * w2;
                float t3 = -aDisp * m3 + ap3a; ap3a = m3 + aDisp * t3; float w3 = -aDisp * t3 + ap3b; ap3b = t3 + aDisp * w3;

                // 高域内部損失ダンピング
                f0 += dampAlpha * (w0 - f0);
                f1 += dampAlpha * (w1 - f1);
                f2 += dampAlpha * (w2 - f2);
                f3 += dampAlpha * (w3 - f3);

                l0[p0] = exc * 0.70f + f0;
                l1[p1] = exc * -0.60f + f1;
                l2[p2] = exc * 0.50f + f2;
                l3[p3] = exc * -0.40f + f3;

                if (++p0 >= d0) p0 = 0;
                if (++p1 >= d1) p1 = 0;
                if (++p2 >= d2) p2 = 0;
                if (++p3 >= d3) p3 = 0;

                float s = hp.ProcessHighPass((y0 - y1 + y2 - y3) * 0.30f);
                if (drive > 0.02f)
                    s = SoftSaturate(s, 1.0f + drive * 1.4f);

                int rem = maxLen - 1 - i;
                if (rem < 96) s *= rem / 96.0f;
                if (MathEx.IsFinite(s)) AddSample(buf, ch, startFrame + i, s * coilGain, panL, panR);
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
        private static float SmoothStep01(float x)
        {
            float t = MathEx.Clamp01(x);
            return t * t * (3.0f - 2.0f * t);
        }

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
