using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public enum AudioOpType
    {
        Trim,
        AutoTrimSilence,
        Fade,
        Gain,
        PitchSpeed,
        Resample,
        Channels,
        Pan,
        NormalizePeak,
        Limiter,
        SpatialReverb
    }

    public enum FadeCurveKind
    {
        Linear,
        Cosine,
        Exponential
    }

    [Serializable]
    public sealed class AudioProcessingOperation
    {
        public AudioOpType Type;
        public float? StartSec;
        public float? EndSec;
        public float ThresholdDb = -66f;
        public float TailThresholdDb = -82f;
        public float LeadMarginMs = 3f;
        public float TailMarginMs = 160f;
        public float FadeInSec;
        public float FadeOutSec;
        public FadeCurveKind Curve = FadeCurveKind.Cosine;
        public float GainDb;
        public float? Rate;
        public float? Semitones;
        public int TargetSampleRate = 48000;
        public int TargetChannels = 2;
        public float Pan;
        public float TargetDb = -1.0f;
        public float CeilingDb = -0.3f;
        public float WetMix = 0.22f;
        public float DryMix = 1.0f;
        public float Rt60Sec = 1.1f;
        public float PreDelayMs = 12.0f;
        public float Damping = 0.45f;
        public float Diffusion = 0.80f;
        public float StereoWidth = 1.0f;
        public bool ExtendTail = false;
    }

    public sealed class AudioProcessingResult
    {
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }
        public int FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
        public float DurationSec => SampleRate > 0 ? (float)FrameCount / SampleRate : 0f;
        public float PeakLinear { get; }
        public float PeakDb { get; }
        public float RmsDb { get; }
        public int ClippedSamples { get; }

        public AudioProcessingResult(float[] samples, int channels, int sampleRate, float peakLinear, float rmsLinear, int clippedSamples)
        {
            Samples = samples;
            Channels = channels;
            SampleRate = sampleRate;
            PeakLinear = peakLinear;
            PeakDb = MathEx.LinearToDb(peakLinear);
            RmsDb = MathEx.LinearToDb(rmsLinear);
            ClippedSamples = clippedSamples;
        }
    }

    /// <summary>
    /// UnityEngine 非依存の Pure C# 簡易 DSP 音声加工エンジン (process_audio / mix_timeline 共用)。
    /// </summary>
    public static class AudioProcessor
    {
        /// <summary>
        /// 単一操作・パイプライン処理で確保を許可する最大作業 PCM メモリ予算（256 MiB）。
        /// </summary>
        public const long MaxPcmBudgetBytes = 256L * 1024L * 1024L;

        /// <summary>
        /// フレーム数とチャンネル数から必要バイト数を checked 64-bit 演算で見積もり、予算超過時は確保前に例外で拒否する。
        /// </summary>
        public static long ValidatePcmBufferBudget(long frames, int channels, long maxBudgetBytes = MaxPcmBudgetBytes, string context = "PCM buffer")
        {
            if (frames < 0)
                throw new ArgumentOutOfRangeException(nameof(frames), $"{context}: フレーム数が負です ({frames})。");
            if (channels < 1 || channels > 8)
                throw new ArgumentOutOfRangeException(nameof(channels), $"{context}: チャンネル数が範囲外です ({channels})。");

            long sampleCount;
            long bytes;
            try
            {
                sampleCount = checked(frames * channels);
                bytes = checked(sampleCount * sizeof(float));
            }
            catch (OverflowException ex)
            {
                throw new InvalidOperationException($"{context}: 必要メモリ量の計算が 64-bit 範囲を超過しました (frames={frames}, ch={channels})。", ex);
            }

            if (sampleCount > int.MaxValue || bytes > maxBudgetBytes)
            {
                throw new InvalidOperationException(
                    $"{context}: 推定メモリ量 {bytes / (1024.0 * 1024.0):F2} MiB が上限 {maxBudgetBytes / (1024.0 * 1024.0):F2} MiB を超過するため処理を拒否しました (frames={frames}, ch={channels})。");
            }
            return bytes;
        }

        /// <summary>
        /// operations 全体の各ステップにおける出力フレーム数とピーク作業メモリ量を配列確保前に 64-bit checked 計算で検証する。
        /// </summary>
        public static void ValidateOperationsBudget(
            long initialFrames,
            int initialChannels,
            int initialSampleRate,
            IReadOnlyList<AudioProcessingOperation> operations,
            long maxBudgetBytes = MaxPcmBudgetBytes)
        {
            int curCh = MathEx.Clamp(initialChannels, 1, 2);
            int curSr = MathEx.Clamp(initialSampleRate, 8000, 192000);
            long curFrames = Math.Max(0L, initialFrames);
            long curBytes = ValidatePcmBufferBudget(curFrames, curCh, maxBudgetBytes, "AudioProcessor 入力バッファ");

            if (operations == null) return;

            for (int i = 0; i < operations.Count; i++)
            {
                AudioProcessingOperation op = operations[i];
                if (op == null) continue;

                string opCtx = $"AudioProcessor.operations[{i}] ({op.Type})";
                long nextFrames = curFrames;
                int nextCh = curCh;
                int nextSr = curSr;
                long workingBytes = curBytes;

                switch (op.Type)
                {
                    case AudioOpType.Trim:
                    {
                        float startSec = MathEx.Sanitize(op.StartSec ?? 0f, 0f);
                        float? endSec = op.EndSec.HasValue && MathEx.IsFinite(op.EndSec.Value) ? op.EndSec : null;
                        long sFrame = Math.Max(0L, Math.Min(curFrames, (long)Math.Round(Math.Max(0.0, startSec) * curSr)));
                        long eFrame = endSec.HasValue
                            ? Math.Max(sFrame, Math.Min(curFrames, (long)Math.Round(endSec.Value * curSr)))
                            : curFrames;
                        nextFrames = Math.Max(1L, eFrame - sFrame);
                        long nextBytes = ValidatePcmBufferBudget(nextFrames, nextCh, maxBudgetBytes, opCtx);
                        workingBytes = checked(curBytes + nextBytes);
                        break;
                    }
                    case AudioOpType.AutoTrimSilence:
                    {
                        long nextBytes = ValidatePcmBufferBudget(curFrames, curCh, maxBudgetBytes, opCtx);
                        workingBytes = checked(curBytes + nextBytes);
                        break;
                    }
                    case AudioOpType.PitchSpeed:
                    {
                        float rawRate = op.Rate.HasValue
                            ? MathEx.Sanitize(op.Rate.Value, 1.0f)
                            : (op.Semitones.HasValue ? (float)Math.Pow(2.0, MathEx.Clamp(MathEx.Sanitize(op.Semitones.Value, 0f), -36f, 36f) / 12.0) : 1.0f);
                        float rate = MathEx.Clamp(rawRate, 0.25f, 4.0f);
                        if (Math.Abs(rate - 1.0f) >= 1e-4f && curFrames > 2)
                        {
                            double est = Math.Floor((curFrames - 1.0) / rate) + 1.0;
                            if (!MathEx.IsFinite(est) || est > long.MaxValue / 4)
                                throw new InvalidOperationException($"{opCtx}: 出力フレーム数が許容上限を超過しました。");
                            nextFrames = Math.Max(1L, (long)est);
                            long nextBytes = ValidatePcmBufferBudget(nextFrames, nextCh, maxBudgetBytes, opCtx);
                            long aaBytes = rate > 1.02f ? curBytes : 0L;
                            workingBytes = checked(curBytes + aaBytes + nextBytes);
                        }
                        break;
                    }
                    case AudioOpType.Resample:
                    {
                        int targetSr = MathEx.Clamp(op.TargetSampleRate, 8000, 192000);
                        if (targetSr != curSr && curFrames > 2)
                        {
                            double ratio = (double)curSr / targetSr;
                            double est = Math.Floor((curFrames - 1.0) / ratio) + 1.0;
                            if (!MathEx.IsFinite(est) || est > long.MaxValue / 4)
                                throw new InvalidOperationException($"{opCtx}: 出力フレーム数が許容上限を超過しました。");
                            nextFrames = Math.Max(1L, (long)est);
                            long nextBytes = ValidatePcmBufferBudget(nextFrames, nextCh, maxBudgetBytes, opCtx);
                            long aaBytes = ratio > 1.02 ? curBytes : 0L;
                            workingBytes = checked(curBytes + aaBytes + nextBytes);
                        }
                        nextSr = targetSr;
                        break;
                    }
                    case AudioOpType.Channels:
                    {
                        nextCh = MathEx.Clamp(op.TargetChannels, 1, 2);
                        if (nextCh != curCh)
                        {
                            long nextBytes = ValidatePcmBufferBudget(nextFrames, nextCh, maxBudgetBytes, opCtx);
                            workingBytes = checked(curBytes + nextBytes);
                        }
                        break;
                    }
                    case AudioOpType.Pan:
                    {
                        if (curCh == 1)
                        {
                            nextCh = 2;
                            long nextBytes = ValidatePcmBufferBudget(nextFrames, nextCh, maxBudgetBytes, opCtx);
                            workingBytes = checked(curBytes + nextBytes);
                        }
                        break;
                    }
                    case AudioOpType.SpatialReverb:
                    {
                        float wet = MathEx.Clamp01(MathEx.Sanitize(op.WetMix, 0.25f));
                        float dry = MathEx.Clamp01(MathEx.Sanitize(op.DryMix, 1.0f));
                        if (curFrames > 4 && !(wet < 1e-4f && Math.Abs(dry - 1.0f) < 1e-4f))
                        {
                            float safeRt60 = MathEx.Clamp(MathEx.Sanitize(op.Rt60Sec, 1.1f), 0.1f, 8.0f);
                            float safePreMs = MathEx.Clamp(MathEx.Sanitize(op.PreDelayMs, 12.0f), 0f, 120f);
                            long extraFrames = op.ExtendTail
                                ? Math.Min((long)(6.0 * curSr), (long)Math.Ceiling((safeRt60 * 1.15 + safePreMs * 0.001) * curSr))
                                : 0L;
                            nextFrames = checked(curFrames + extraFrames);
                            nextCh = 2;
                            long outBytes = ValidatePcmBufferBudget(nextFrames, nextCh, maxBudgetBytes, opCtx);
                            long stereoSrcBytes = curCh == 1 ? ValidatePcmBufferBudget(curFrames, 2, maxBudgetBytes, opCtx) : curBytes;
                            // stereoSrc + wetBuf + outBuf
                            workingBytes = checked(stereoSrcBytes + outBytes + outBytes);
                        }
                        break;
                    }
                }

                if (workingBytes > maxBudgetBytes)
                {
                    throw new InvalidOperationException(
                        $"{opCtx}: ピーク作業メモリ量 {workingBytes / (1024.0 * 1024.0):F2} MiB が上限 {maxBudgetBytes / (1024.0 * 1024.0):F2} MiB を超過するため配列確保前に拒否しました (frames={nextFrames}, ch={nextCh})。");
                }

                curFrames = nextFrames;
                curCh = nextCh;
                curSr = nextSr;
                curBytes = ValidatePcmBufferBudget(curFrames, curCh, maxBudgetBytes, opCtx);
            }
        }

        public static AudioProcessingResult Process(
            float[] inputSamples,
            int channels,
            int sampleRate,
            IReadOnlyList<AudioProcessingOperation> operations)
        {
            if (inputSamples == null) throw new ArgumentNullException(nameof(inputSamples));
            int ch = MathEx.Clamp(channels, 1, 2);
            int sr = MathEx.Clamp(sampleRate, 8000, 192000);

            long initialFrames = inputSamples.Length / ch;
            ValidateOperationsBudget(initialFrames, ch, sr, operations, MaxPcmBudgetBytes);

            float[] buf = new float[inputSamples.Length];
            Array.Copy(inputSamples, buf, inputSamples.Length);
            SanitizeSamplesInPlace(buf);

            if (operations != null)
            {
                for (int i = 0; i < operations.Count; i++)
                {
                    AudioProcessingOperation op = operations[i];
                    if (op == null) continue;
                    ApplyOperation(ref buf, ref ch, ref sr, op);
                }
            }

            Measure(buf, out float peak, out float rms, out int clips);
            return new AudioProcessingResult(buf, ch, sr, peak, rms, clips);
        }

        private static void SanitizeSamplesInPlace(float[] samples)
        {
            if (samples == null) return;
            for (int i = 0; i < samples.Length; i++)
            {
                if (!MathEx.IsFinite(samples[i]))
                    samples[i] = 0f;
            }
        }

        public static void Measure(float[] samples, out float peakLinear, out float rmsLinear, out int clippedSamples)
        {
            peakLinear = 0f;
            clippedSamples = 0;
            if (samples == null || samples.Length == 0)
            {
                rmsLinear = 0f;
                return;
            }

            double sumSq = 0.0;
            for (int i = 0; i < samples.Length; i++)
            {
                float s = samples[i];
                if (float.IsNaN(s) || float.IsInfinity(s))
                {
                    samples[i] = 0f;
                    continue;
                }
                float a = Math.Abs(s);
                if (a > peakLinear) peakLinear = a;
                if (a > 0.9999f) clippedSamples++;
                sumSq += (double)s * s;
            }
            rmsLinear = (float)Math.Sqrt(sumSq / samples.Length);
        }

        private static void ApplyOperation(ref float[] buf, ref int ch, ref int sr, AudioProcessingOperation op)
        {
            switch (op.Type)
            {
                case AudioOpType.Trim:
                {
                    float startSec = MathEx.Sanitize(op.StartSec ?? 0f, 0f);
                    float? endSec = op.EndSec.HasValue && MathEx.IsFinite(op.EndSec.Value) ? op.EndSec : null;
                    buf = ApplyTrim(buf, ch, sr, startSec, endSec);
                    break;
                }
                case AudioOpType.AutoTrimSilence:
                    buf = ApplyAutoTrim(
                        buf, ch, sr,
                        MathEx.Sanitize(op.ThresholdDb, -66f),
                        MathEx.Sanitize(op.TailThresholdDb, -82f),
                        MathEx.Sanitize(op.LeadMarginMs, 3f),
                        MathEx.Sanitize(op.TailMarginMs, 160f));
                    break;
                case AudioOpType.Fade:
                    ApplyFade(buf, ch, sr, MathEx.Sanitize(op.FadeInSec, 0f), MathEx.Sanitize(op.FadeOutSec, 0f), op.Curve);
                    break;
                case AudioOpType.Gain:
                    ApplyGain(buf, MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(op.GainDb, 0f), -60f, 48f)));
                    break;
                case AudioOpType.PitchSpeed:
                {
                    float rawRate = op.Rate.HasValue
                        ? MathEx.Sanitize(op.Rate.Value, 1.0f)
                        : (op.Semitones.HasValue ? (float)Math.Pow(2.0, MathEx.Clamp(MathEx.Sanitize(op.Semitones.Value, 0f), -36f, 36f) / 12.0) : 1.0f);
                    buf = ResamplePitchSpeed(buf, ch, sr, MathEx.Clamp(rawRate, 0.25f, 4.0f));
                    break;
                }
                case AudioOpType.Resample:
                    int targetSr = MathEx.Clamp(op.TargetSampleRate, 8000, 192000);
                    if (targetSr != sr)
                    {
                        float ratio = (float)sr / targetSr;
                        buf = ResamplePitchSpeed(buf, ch, sr, ratio);
                        sr = targetSr;
                    }
                    break;
                case AudioOpType.Channels:
                    buf = ConvertChannels(buf, ref ch, op.TargetChannels);
                    break;
                case AudioOpType.Pan:
                    buf = ApplyPan(buf, ref ch, MathEx.Sanitize(op.Pan, 0f));
                    break;
                case AudioOpType.NormalizePeak:
                    ApplyNormalizePeak(buf, MathEx.Sanitize(op.TargetDb, -1.0f));
                    break;
                case AudioOpType.Limiter:
                    ApplySoftLimiter(buf, MathEx.Sanitize(op.ThresholdDb, -1.5f), MathEx.Sanitize(op.CeilingDb, -0.3f));
                    break;
                case AudioOpType.SpatialReverb:
                    buf = ApplySpatialReverb(
                        buf, ref ch, sr,
                        MathEx.Sanitize(op.Rt60Sec, 1.1f),
                        MathEx.Sanitize(op.PreDelayMs, 12.0f),
                        MathEx.Sanitize(op.Damping, 0.45f),
                        MathEx.Sanitize(op.Diffusion, 0.80f),
                        MathEx.Sanitize(op.StereoWidth, 1.0f),
                        MathEx.Sanitize(op.WetMix, 0.25f),
                        MathEx.Sanitize(op.DryMix, 1.0f),
                        op.ExtendTail);
                    break;
            }
        }

        public static float[] ApplyTrim(float[] buf, int ch, int sr, float startSec, float? endSec)
        {
            int totalFrames = buf.Length / ch;
            if (totalFrames <= 0) return Array.Empty<float>();

            int startFrame = MathEx.Clamp((int)Math.Round(Math.Max(0f, startSec) * sr), 0, totalFrames);
            int endFrame = endSec.HasValue
                ? MathEx.Clamp((int)Math.Round(endSec.Value * sr), startFrame, totalFrames)
                : totalFrames;

            int newFrames = Math.Max(0, endFrame - startFrame);
            if (newFrames == 0) return new float[ch];

            float[] outBuf = new float[newFrames * ch];
            Array.Copy(buf, startFrame * ch, outBuf, 0, outBuf.Length);
            return outBuf;
        }

        public static float[] ApplyAutoTrim(
            float[] buf, int ch, int sr, float leadThreshDb, float tailThreshDb, float leadMarginMs, float tailMarginMs)
        {
            int frames = buf.Length / ch;
            if (frames <= sr / 20) return buf;

            Measure(buf, out float peak, out _, out _);
            if (peak < 1e-6f) return buf;

            float leadTh = Math.Max(1e-5f, peak * MathEx.DbToLinear(leadThreshDb));
            float tailTh = Math.Max(1.5e-6f, peak * MathEx.DbToLinear(tailThreshDb));

            int firstLoud = 0;
            while (firstLoud < frames - 1)
            {
                bool hit = false;
                int idx = firstLoud * ch;
                for (int c = 0; c < ch; c++)
                {
                    if (Math.Abs(buf[idx + c]) > leadTh) { hit = true; break; }
                }
                if (hit) break;
                firstLoud++;
            }

            int lastLoud = frames - 1;
            while (lastLoud > firstLoud)
            {
                bool hit = false;
                int idx = lastLoud * ch;
                for (int c = 0; c < ch; c++)
                {
                    if (Math.Abs(buf[idx + c]) > tailTh) { hit = true; break; }
                }
                if (hit) break;
                lastLoud--;
            }

            int sFrame = Math.Max(0, firstLoud - (int)(Math.Max(0f, leadMarginMs) * 0.001f * sr));
            int eFrame = Math.Min(frames, Math.Max(sFrame + 1, lastLoud + (int)(Math.Max(0f, tailMarginMs) * 0.001f * sr)));
            int len = eFrame - sFrame;
            if (sFrame == 0 && eFrame == frames) return buf;

            float[] outBuf = new float[len * ch];
            Array.Copy(buf, sFrame * ch, outBuf, 0, outBuf.Length);
            return outBuf;
        }

        public static void ApplyFade(float[] buf, int ch, int sr, float fadeInSec, float fadeOutSec, FadeCurveKind curve)
        {
            int frames = buf.Length / ch;
            if (frames <= 0) return;

            int inFrames = Math.Min(frames, Math.Max(0, (int)Math.Round(fadeInSec * sr)));
            for (int f = 0; f < inFrames; f++)
            {
                float u = inFrames > 1 ? (float)f / (inFrames - 1) : 1f;
                float w = EvalFadeWeight(u, curve);
                int idx = f * ch;
                for (int c = 0; c < ch; c++) buf[idx + c] *= w;
            }

            int outFrames = Math.Min(frames, Math.Max(0, (int)Math.Round(fadeOutSec * sr)));
            for (int f = 0; f < outFrames; f++)
            {
                float u = outFrames > 1 ? (float)f / (outFrames - 1) : 1f;
                float w = EvalFadeWeight(u, curve);
                int frameIdx = frames - 1 - f;
                int idx = frameIdx * ch;
                for (int c = 0; c < ch; c++) buf[idx + c] *= w;
            }
        }

        private static float EvalFadeWeight(float u, FadeCurveKind curve)
        {
            u = MathEx.Clamp01(u);
            switch (curve)
            {
                case FadeCurveKind.Cosine:
                    return 0.5f * (1.0f - (float)Math.Cos(Math.PI * u));
                case FadeCurveKind.Exponential:
                    return u * u;
                default:
                    return u;
            }
        }

        public static void ApplyGain(float[] buf, float gainLinear)
        {
            for (int i = 0; i < buf.Length; i++)
                buf[i] *= gainLinear;
        }

        /// <summary>
        /// 内部専用の 2次 / 4次 Butterworth LPF（空気吸収減衰・リサンプリング折り返し防止共用）。
        /// </summary>
        internal static void ApplyButterworthLpf(float[] buf, int ch, int sr, float cutoffHz, int order = 2)
        {
            if (buf == null) return;
            ApplyButterworthLpf(buf.AsSpan(), ch, sr, cutoffHz, order);
        }

        internal static void ApplyButterworthLpf(Span<float> buf, int ch, int sr, float cutoffHz, int order = 2)
        {
            int frames = buf.Length / ch;
            if (frames <= 2) return;

            double safeSr = Math.Max(8000, sr);
            double safeFreq = MathEx.Clamp(MathEx.Sanitize(cutoffHz, 8000f), 120f, (float)(safeSr * 0.46));
            int passes = order >= 4 ? 2 : 1;

            for (int p = 0; p < passes; p++)
            {
                double q = order >= 4 ? (p == 0 ? 0.5411961 : 1.3065630) : 0.70710678;
                double w0 = 2.0 * Math.PI * safeFreq / safeSr;
                double cosW = Math.Cos(w0);
                double sinW = Math.Sin(w0);
                double alpha = sinW / (2.0 * q);

                double rb0 = (1.0 - cosW) * 0.5;
                double rb1 = 1.0 - cosW;
                double rb2 = (1.0 - cosW) * 0.5;
                double ra0 = 1.0 + alpha;
                double ra1 = -2.0 * cosW;
                double ra2 = 1.0 - alpha;
                if (!MathEx.IsFinite(ra0) || Math.Abs(ra0) < 1e-12) continue;

                double invRa0 = 1.0 / ra0;
                double b0 = rb0 * invRa0;
                double b1 = rb1 * invRa0;
                double b2 = rb2 * invRa0;
                double a1 = ra1 * invRa0;
                double a2 = ra2 * invRa0;
                if (!MathEx.IsFinite(b0) || !MathEx.IsFinite(b1) || !MathEx.IsFinite(b2) || !MathEx.IsFinite(a1) || !MathEx.IsFinite(a2))
                    continue;

                if (ch == 1)
                {
                    double z1 = 0.0, z2 = 0.0;
                    for (int f = 0; f < frames; f++)
                    {
                        float raw = buf[f];
                        double x = (float.IsNaN(raw) || float.IsInfinity(raw)) ? 0.0 : raw;
                        double y = b0 * x + z1;
                        z1 = b1 * x - a1 * y + z2;
                        z2 = b2 * x - a2 * y;
                        buf[f] = (float)y;
                    }
                    if (!MathEx.IsFinite(z1) || !MathEx.IsFinite(z2))
                    {
                        for (int f = 0; f < frames; f++)
                            if (!MathEx.IsFinite(buf[f])) buf[f] = 0f;
                    }
                }
                else
                {
                    for (int c = 0; c < ch; c++)
                    {
                        double z1 = 0.0, z2 = 0.0;
                        for (int f = 0; f < frames; f++)
                        {
                            int idx = f * ch + c;
                            float raw = buf[idx];
                            double x = (float.IsNaN(raw) || float.IsInfinity(raw)) ? 0.0 : raw;
                            double y = b0 * x + z1;
                            z1 = b1 * x - a1 * y + z2;
                            z2 = b2 * x - a2 * y;
                            buf[idx] = (float)y;
                        }
                        if (!MathEx.IsFinite(z1) || !MathEx.IsFinite(z2))
                        {
                            for (int f = 0; f < frames; f++)
                            {
                                int idx = f * ch + c;
                                if (!MathEx.IsFinite(buf[idx])) buf[idx] = 0f;
                            }
                        }
                    }
                }
            }
        }

        public static float[] ResamplePitchSpeed(float[] buf, int ch, int sr, float rate)
        {
            if (Math.Abs(rate - 1.0f) < 1e-4f) return buf;
            int srcFrames = buf.Length / ch;
            if (srcFrames <= 2) return buf;

            double dstFramesDouble = Math.Floor((srcFrames - 1.0) / rate) + 1.0;
            if (!MathEx.IsFinite(dstFramesDouble) || dstFramesDouble < 1.0 || dstFramesDouble > int.MaxValue)
                throw new InvalidOperationException($"ResamplePitchSpeed: 出力フレーム数が許容範囲外です (srcFrames={srcFrames}, rate={rate})。");
            long dstFrames64 = Math.Max(1L, (long)dstFramesDouble);
            long dstBytes = ValidatePcmBufferBudget(dstFrames64, ch, MaxPcmBudgetBytes, "ResamplePitchSpeed 出力バッファ");
            long srcBytes = ValidatePcmBufferBudget(srcFrames, ch, MaxPcmBudgetBytes, "ResamplePitchSpeed 入力バッファ");
            long totalWork = checked(srcBytes + dstBytes + (rate > 1.02f ? srcBytes : 0L));
            if (totalWork > MaxPcmBudgetBytes)
            {
                throw new InvalidOperationException(
                    $"ResamplePitchSpeed: 作業メモリ量 {totalWork / (1024.0 * 1024.0):F2} MiB が上限 {MaxPcmBudgetBytes / (1024.0 * 1024.0):F2} MiB を超過します。");
            }

            float[] src = buf;
            // アップピッチ/倍速再生時は折り返し雑音防止の 4 次アンチエイリアス LPF を前段適用
            if (rate > 1.02f)
            {
                src = new float[buf.Length];
                Array.Copy(buf, src, buf.Length);
                float aaFreq = MathEx.Clamp((sr * 0.42f) / rate, 200f, sr * 0.45f);
                ApplyButterworthLpf(src, ch, sr, aaFreq, 4);
            }

            int dstFrames = (int)dstFrames64;
            float[] dst = new float[checked(dstFrames * ch)];

            for (int f = 0; f < dstFrames; f++)
            {
                double srcPos = f * (double)rate;
                int i1 = Math.Min(srcFrames - 1, (int)Math.Floor(srcPos));
                float mu = (float)(srcPos - i1);

                int i0 = Math.Max(0, i1 - 1);
                int i2 = Math.Min(srcFrames - 1, i1 + 1);
                int i3 = Math.Min(srcFrames - 1, i1 + 2);

                for (int c = 0; c < ch; c++)
                {
                    float y0 = src[i0 * ch + c];
                    float y1 = src[i1 * ch + c];
                    float y2 = src[i2 * ch + c];
                    float y3 = src[i3 * ch + c];
                    dst[f * ch + c] = CatmullRom(y0, y1, y2, y3, mu);
                }
            }
            return dst;
        }

        internal static float CatmullRom(float y0, float y1, float y2, float y3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * y1) +
                           (-y0 + y2) * t +
                           (2f * y0 - 5f * y1 + 4f * y2 - y3) * t2 +
                           (-y0 + 3f * y1 - 3f * y2 + y3) * t3);
        }

        public static float[] ConvertChannels(float[] buf, ref int ch, int targetChannels)
        {
            int dstCh = MathEx.Clamp(targetChannels, 1, 2);
            if (ch == dstCh) return buf;

            int frames = buf.Length / ch;
            float[] outBuf = new float[frames * dstCh];

            if (ch == 2 && dstCh == 1)
            {
                for (int f = 0; f < frames; f++)
                    outBuf[f] = (buf[f * 2] + buf[f * 2 + 1]) * 0.5f;
            }
            else if (ch == 1 && dstCh == 2)
            {
                for (int f = 0; f < frames; f++)
                {
                    outBuf[f * 2] = buf[f];
                    outBuf[f * 2 + 1] = buf[f];
                }
            }

            ch = dstCh;
            return outBuf;
        }

        public static float[] ApplyPan(float[] buf, ref int ch, float pan)
        {
            float p = MathEx.Clamp(pan, -1f, 1f);
            float angle = (p + 1f) * 0.25f * (float)Math.PI;
            float gL = (float)Math.Cos(angle);
            float gR = (float)Math.Sin(angle);

            int frames = buf.Length / ch;
            if (ch == 1)
            {
                float[] stereo = new float[frames * 2];
                for (int f = 0; f < frames; f++)
                {
                    stereo[f * 2] = buf[f] * gL;
                    stereo[f * 2 + 1] = buf[f] * gR;
                }
                ch = 2;
                return stereo;
            }

            float balL = p <= 0f ? 1.0f : MathEx.Clamp01(1.0f - p);
            float balR = p >= 0f ? 1.0f : MathEx.Clamp01(1.0f + p);
            for (int f = 0; f < frames; f++)
            {
                buf[f * 2] *= balL;
                buf[f * 2 + 1] *= balR;
            }
            return buf;
        }

        public static void ApplyNormalizePeak(float[] buf, float targetDb)
        {
            Measure(buf, out float peak, out _, out _);
            if (peak < 1e-6f) return;
            float target = MathEx.Clamp(MathEx.DbToLinear(targetDb), 0.01f, 0.999f);
            ApplyGain(buf, target / peak);
        }

        public static void ApplySoftLimiter(float[] buf, float thresholdDb, float ceilingDb)
        {
            float ceil = MathEx.Clamp(MathEx.DbToLinear(ceilingDb), 0.1f, 0.999f);
            float thresh = MathEx.Clamp(MathEx.DbToLinear(thresholdDb), 0.05f, ceil - 0.01f);
            float headroom = Math.Max(0.005f, ceil - thresh);

            for (int i = 0; i < buf.Length; i++)
            {
                float x = buf[i];
                float ax = Math.Abs(x);
                if (ax > thresh)
                {
                    float over = ax - thresh;
                    float limited = thresh + headroom * (float)Math.Tanh(over / headroom);
                    buf[i] = x >= 0f ? limited : -limited;
                }
            }
        }

        /// <summary>
        /// 4段オールパス拡散＋8x8 Walsh-Hadamard FDN による汎用ステレオ拡散リバーブ。
        /// フラッターエコーを抑えつつ、左右非相関の自然な空間広がり・残響を付与する。
        /// </summary>
        public static float[] ApplySpatialReverb(
            float[] buf,
            ref int ch,
            int sr,
            float rt60Sec,
            float preDelayMs,
            float damping,
            float diffusion,
            float stereoWidth,
            float wetMix,
            float dryMix = 1.0f,
            bool extendTail = false)
        {
            int inFrames = buf.Length / ch;
            if (inFrames <= 4) return buf;

            float wet = MathEx.Clamp01(wetMix);
            float dry = MathEx.Clamp01(dryMix);
            if (wet < 1e-4f && Math.Abs(dry - 1.0f) < 1e-4f) return buf;

            if (ch == 1)
                buf = ConvertChannels(buf, ref ch, 2);

            float safeRt60 = MathEx.Clamp(rt60Sec, 0.1f, 8.0f);
            float safePreMs = MathEx.Clamp(preDelayMs, 0f, 120f);
            long extraFrames64 = extendTail
                ? Math.Min((long)(6.0 * sr), (long)Math.Ceiling((safeRt60 * 1.15 + safePreMs * 0.001) * sr))
                : 0L;
            long outFrames64 = checked((long)inFrames + extraFrames64);
            long outBytes = ValidatePcmBufferBudget(outFrames64, 2, MaxPcmBudgetBytes, "ApplySpatialReverb 出力バッファ");
            if (checked(outBytes * 2L) > MaxPcmBudgetBytes)
            {
                throw new InvalidOperationException(
                    $"ApplySpatialReverb: 作業メモリ量 {(outBytes * 2L) / (1024.0 * 1024.0):F2} MiB が上限 {MaxPcmBudgetBytes / (1024.0 * 1024.0):F2} MiB を超過します。");
            }
            int outFrames = (int)outFrames64;

            float[] wetBuf = RenderSpatialReverbWetOnly(buf, inFrames, outFrames, sr, safeRt60, safePreMs, damping, diffusion, stereoWidth);
            float[] outBuf = new float[checked(outFrames * 2)];
            for (int f = 0; f < outFrames; f++)
            {
                float dL = f < inFrames ? buf[f * 2] * dry : 0f;
                float dR = f < inFrames ? buf[f * 2 + 1] * dry : 0f;
                outBuf[f * 2] = dL + wetBuf[f * 2] * wet;
                outBuf[f * 2 + 1] = dR + wetBuf[f * 2 + 1] * wet;
            }
            return outBuf;
        }

        /// <summary>
        /// ステレオ入力バスからウェット成分のみ（左右非相関 8x8 Hadamard FDN）をレンダリングする。
        /// TimelineMixer の距離連動 D/R リバーブセンドバスでも共用する。
        /// </summary>
        public static float[] RenderSpatialReverbWetOnly(
            float[] stereoIn,
            int inFrames,
            int outFrames,
            int sr,
            float rt60Sec,
            float preDelayMs,
            float damping,
            float diffusion,
            float stereoWidth)
        {
            float[] wetOut = new float[outFrames * 2];
            if (inFrames <= 0 || outFrames <= 0) return wetOut;

            float rt60 = MathEx.Clamp(MathEx.Sanitize(rt60Sec, 1.1f), 0.1f, 8.0f);
            float preMs = MathEx.Clamp(MathEx.Sanitize(preDelayMs, 12f), 0f, 120f);
            float damp = MathEx.Clamp(MathEx.Sanitize(damping, 0.45f), 0f, 0.95f);
            float diff = MathEx.Clamp01(MathEx.Sanitize(diffusion, 0.80f));
            float width = MathEx.Clamp01(MathEx.Sanitize(stereoWidth, 1.0f));

            double srScale = sr / 48000.0;
            int preDelaySamples = Math.Max(0, (int)Math.Round(preMs * 0.001 * sr));
            float[] preBufL = preDelaySamples > 0 ? new float[preDelaySamples] : null;
            float[] preBufR = preDelaySamples > 0 ? new float[preDelaySamples] : null;
            int preIdx = 0;

            // (1) 2〜42ms 初期反射・拡散ブリッジ（直接音から後期 FDN までの 15〜55ms 空白段差を物理的に埋める）
            float[] erTimesMsL = { 2.4f, 5.1f, 8.7f, 12.9f, 17.8f, 23.1f, 29.4f, 36.2f };
            float[] erTimesMsR = { 3.1f, 6.3f, 10.2f, 14.8f, 19.7f, 25.5f, 31.8f, 39.1f };
            float[] erSignsL = { 1f, -1f, 1f, -1f, -1f, 1f, -1f, 1f };
            float[] erSignsR = { -1f, 1f, -1f, 1f, 1f, -1f, 1f, -1f };
            int[] erTapL = new int[8];
            int[] erTapR = new int[8];
            float[] erGainL = new float[8];
            float[] erGainR = new float[8];
            float erOffsetMs = MathEx.Clamp(preMs * 0.25f, 0f, 8.0f);
            float erScaleByRt = MathEx.Clamp((float)Math.Pow(rt60 / 0.8f, 0.22), 0.72f, 1.35f);
            int maxErDelay = 16;
            for (int t = 0; t < 8; t++)
            {
                float msL = erTimesMsL[t] * erScaleByRt + erOffsetMs;
                float msR = erTimesMsR[t] * erScaleByRt + erOffsetMs;
                erTapL[t] = Math.Max(8, (int)Math.Round(msL * 0.001 * sr));
                erTapR[t] = Math.Max(8, (int)Math.Round(msR * 0.001 * sr));
                if (erTapL[t] > maxErDelay) maxErDelay = erTapL[t];
                if (erTapR[t] > maxErDelay) maxErDelay = erTapR[t];
                // サビーヌ減衰則 10^(-3t/T60) と幾何拡散減衰による連続的な初期反射重み
                float wDist = 1.0f / (1.0f + 0.16f * t);
                erGainL[t] = erSignsL[t] * 0.22f * wDist * (float)Math.Pow(10.0, -3.0 * (msL * 0.001) / Math.Max(0.1, rt60));
                erGainR[t] = erSignsR[t] * 0.22f * wDist * (float)Math.Pow(10.0, -3.0 * (msR * 0.001) / Math.Max(0.1, rt60));
            }
            int erRingLen = maxErDelay + 8;
            float[] erRingL = new float[erRingLen];
            float[] erRingR = new float[erRingLen];
            int erPos = 0;
            float erLpAlpha = MathEx.Clamp(MathEx.Lerp(0.84f, 0.24f, damp), 0.16f, 0.92f);
            float erLpL = 0f, erLpR = 0f;

            // (2) 入力 4 段オールパス拡散器（総遅延 ~10ms に短縮し、初期反射から滑らかに FDN へ接続）
            int[] apBaseL = { 53, 89, 137, 211 };
            int[] apBaseR = { 59, 97, 149, 223 };
            float[][] apL = new float[4][];
            float[][] apR = new float[4][];
            int[] apIdxL = new int[4];
            int[] apIdxR = new int[4];
            for (int s = 0; s < 4; s++)
            {
                apL[s] = new float[Math.Max(12, (int)Math.Round(apBaseL[s] * srScale))];
                apR[s] = new float[Math.Max(12, (int)Math.Round(apBaseR[s] * srScale))];
            }
            float apGain = 0.56f * diff;

            // (3) 8x8 Walsh-Hadamard FDN（互いに素な遅延長 13.4ms..49.5ms + ループ内短遅延拡散オールパスで周期コム筋を解消）
            int[] fdnBase = { 641, 797, 971, 1181, 1423, 1699, 2011, 2377 };
            int[] loopApBase = { 23, 31, 41, 53, 61, 73, 83, 97 };
            float[][] lines = new float[8][];
            int[] idx = new int[8];
            float[][] loopAp = new float[8][];
            int[] loopApIdx = new int[8];
            float[] gains = new float[8];
            float[] dampState = new float[8];
            float[] lpAlpha = new float[8];
            float baseLp = MathEx.Lerp(0.88f, 0.22f, damp);
            float loopApGain = 0.28f * diff;
            for (int c = 0; c < 8; c++)
            {
                int len = Math.Max(48, (int)Math.Round(fdnBase[c] * srScale));
                lines[c] = new float[len];
                loopAp[c] = new float[Math.Max(7, (int)Math.Round(loopApBase[c] * srScale))];
                double delaySec = (double)len / sr;
                gains[c] = (float)Math.Pow(10.0, -3.0 * delaySec / Math.Max(0.1, rt60));
                lpAlpha[c] = MathEx.Clamp(baseLp - c * 0.015f, 0.15f, 0.94f);
            }

            const float hNorm = 0.35355339f; // 1 / sqrt(8)
            float[] y = new float[8];

            for (int f = 0; f < outFrames; f++)
            {
                float dryInL = f < inFrames ? stereoIn[f * 2] : 0f;
                float dryInR = f < inFrames ? stereoIn[f * 2 + 1] : 0f;
                if (!MathEx.IsFinite(dryInL)) dryInL = 0f;
                if (!MathEx.IsFinite(dryInR)) dryInR = 0f;

                // 初期反射リング更新・読み出し（壁面吸収 LPF 付き）
                erLpL += erLpAlpha * (dryInL - erLpL);
                erLpR += erLpAlpha * (dryInR - erLpR);
                erRingL[erPos] = erLpL;
                erRingR[erPos] = erLpR;

                float earlyL = 0f, earlyR = 0f;
                for (int t = 0; t < 8; t++)
                {
                    int pL = erPos - erTapL[t]; if (pL < 0) pL += erRingLen;
                    int pR = erPos - erTapR[t]; if (pR < 0) pR += erRingLen;
                    // 奇数タップを反対側壁反射として微弱クロス結合し自然な空間広がりを形成
                    if ((t & 1) == 0)
                    {
                        earlyL += erRingL[pL] * erGainL[t];
                        earlyR += erRingR[pR] * erGainR[t];
                    }
                    else
                    {
                        earlyL += erRingR[pL] * erGainL[t];
                        earlyR += erRingL[pR] * erGainR[t];
                    }
                }
                if (++erPos >= erRingLen) erPos = 0;

                float inL = dryInL;
                float inR = dryInR;
                if (preDelaySamples > 0)
                {
                    float pL = preBufL[preIdx];
                    float pR = preBufR[preIdx];
                    preBufL[preIdx] = inL;
                    preBufR[preIdx] = inR;
                    preIdx++;
                    if (preIdx >= preDelaySamples) preIdx = 0;
                    inL = pL;
                    inR = pR;
                }

                // 4段オールパス拡散
                if (apGain > 0.01f)
                {
                    for (int s = 0; s < 4; s++)
                    {
                        float[] bL = apL[s];
                        int iL = apIdxL[s];
                        float dL = bL[iL];
                        float vL = inL + dL * apGain;
                        bL[iL] = vL;
                        inL = dL - vL * apGain;
                        if (++iL >= bL.Length) iL = 0;
                        apIdxL[s] = iL;

                        float[] bR = apR[s];
                        int iR = apIdxR[s];
                        float dR = bR[iR];
                        float vR = inR + dR * apGain;
                        bR[iR] = vR;
                        inR = dR - vR * apGain;
                        if (++iR >= bR.Length) iR = 0;
                        apIdxR[s] = iR;
                    }
                }

                for (int c = 0; c < 8; c++)
                {
                    float d = lines[c][idx[c]];
                    if (loopApGain > 0.01f)
                    {
                        float[] lb = loopAp[c];
                        int li = loopApIdx[c];
                        float ld = lb[li];
                        float lv = d + ld * loopApGain;
                        lb[li] = lv;
                        d = ld - lv * loopApGain;
                        if (++li >= lb.Length) li = 0;
                        loopApIdx[c] = li;
                    }
                    dampState[c] += lpAlpha[c] * (d - dampState[c]);
                    y[c] = dampState[c] * gains[c];
                }

                // 高速 8x8 Walsh-Hadamard 変換 (3段バタフライ)
                float a0 = y[0] + y[1], a1 = y[0] - y[1];
                float a2 = y[2] + y[3], a3 = y[2] - y[3];
                float a4 = y[4] + y[5], a5 = y[4] - y[5];
                float a6 = y[6] + y[7], a7 = y[6] - y[7];

                float b0 = a0 + a2, b1 = a1 + a3, b2 = a0 - a2, b3 = a1 - a3;
                float b4 = a4 + a6, b5 = a5 + a7, b6 = a4 - a6, b7 = a5 - a7;

                float fb0 = (b0 + b4) * hNorm;
                float fb1 = (b1 + b5) * hNorm;
                float fb2 = (b2 + b6) * hNorm;
                float fb3 = (b3 + b7) * hNorm;
                float fb4 = (b0 - b4) * hNorm;
                float fb5 = (b1 - b5) * hNorm;
                float fb6 = (b2 - b6) * hNorm;
                float fb7 = (b3 - b7) * hNorm;

                float xL = inL * 0.25f;
                float xR = inR * 0.25f;
                lines[0][idx[0]] = fb0 + xL;
                lines[1][idx[1]] = fb1 + xR;
                lines[2][idx[2]] = fb2 - xL;
                lines[3][idx[3]] = fb3 - xR;
                lines[4][idx[4]] = fb4 + xL;
                lines[5][idx[5]] = fb5 + xR;
                lines[6][idx[6]] = fb6 - xL;
                lines[7][idx[7]] = fb7 - xR;

                for (int c = 0; c < 8; c++)
                {
                    if (++idx[c] >= lines[c].Length) idx[c] = 0;
                }

                // 初期反射ブリッジ + 後期 FDN 左右直交タップ出力 + M/S ステレオ幅調整
                float rawL = earlyL + (y[0] - y[2] + y[4] - y[6]) * 0.45f;
                float rawR = earlyR + (y[1] - y[3] + y[5] - y[7]) * 0.45f;
                float mid = 0.5f * (rawL + rawR);
                float side = 0.5f * (rawL - rawR) * width;
                wetOut[f * 2] = mid + side;
                wetOut[f * 2 + 1] = mid - side;
            }

            return wetOut;
        }

        public static void MeasureTiming(
            float[] samples,
            int channels,
            int sampleRate,
            out float onsetSec,
            out float peakTimeSec,
            float onsetRelDb = -42.0f)
        {
            onsetSec = 0f;
            peakTimeSec = 0f;
            if (samples == null || samples.Length == 0 || sampleRate <= 0) return;

            int ch = MathEx.Clamp(channels, 1, 2);
            int frames = samples.Length / ch;
            if (frames <= 0) return;

            float peak = 0f;
            int peakFrame = 0;
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * ch;
                float a = ch == 1
                    ? Math.Abs(samples[baseIdx])
                    : Math.Max(Math.Abs(samples[baseIdx]), Math.Abs(samples[baseIdx + 1]));
                if (a > peak)
                {
                    peak = a;
                    peakFrame = f;
                }
            }

            peakTimeSec = (float)peakFrame / sampleRate;
            if (peak <= 1e-6f)
            {
                onsetSec = 0f;
                return;
            }

            float threshold = Math.Max(1e-5f, peak * MathEx.DbToLinear(onsetRelDb));
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * ch;
                float a = ch == 1
                    ? Math.Abs(samples[baseIdx])
                    : Math.Max(Math.Abs(samples[baseIdx]), Math.Abs(samples[baseIdx + 1]));
                if (a >= threshold)
                {
                    onsetSec = (float)f / sampleRate;
                    return;
                }
            }

            onsetSec = peakTimeSec;
        }
    }
}
