using System;

namespace PhysSE.Core
{
    public static class AudioPostProcessor
    {
        public static float[] Process(
            float[] interleavedSamples,
            int channels,
            int sampleRate,
            ExportSettings export,
            out float peakLinear,
            out float rmsLinear,
            out bool wasSoftLimited)
        {
            return Process(interleavedSamples, channels, sampleRate, export, out peakLinear, out rmsLinear, out wasSoftLimited, out _, bypassTrimSilence: false);
        }

        public static float[] Process(
            float[] interleavedSamples,
            int channels,
            int sampleRate,
            ExportSettings export,
            out float peakLinear,
            out float rmsLinear,
            out bool wasSoftLimited,
            out float trimLeadOffsetSec)
        {
            return Process(interleavedSamples, channels, sampleRate, export, out peakLinear, out rmsLinear, out wasSoftLimited, out trimLeadOffsetSec, bypassTrimSilence: false);
        }

        public static float[] Process(
            float[] interleavedSamples,
            int channels,
            int sampleRate,
            ExportSettings export,
            out float peakLinear,
            out float rmsLinear,
            out bool wasSoftLimited,
            out float trimLeadOffsetSec,
            bool bypassTrimSilence)
        {
            return Process(
                interleavedSamples,
                channels,
                sampleRate,
                export,
                out peakLinear,
                out rmsLinear,
                out wasSoftLimited,
                out trimLeadOffsetSec,
                bypassTrimSilence,
                bypassLeadingFade: false);
        }

        public static float[] Process(
            float[] interleavedSamples,
            int channels,
            int sampleRate,
            ExportSettings export,
            out float peakLinear,
            out float rmsLinear,
            out bool wasSoftLimited,
            out float trimLeadOffsetSec,
            bool bypassTrimSilence,
            bool bypassLeadingFade)
        {
            wasSoftLimited = false;
            trimLeadOffsetSec = 0f;
            int total = interleavedSamples.Length;
            if (total == 0)
            {
                peakLinear = 0f;
                rmsLinear = 0f;
                return interleavedSamples;
            }

            // 1. NaN/Inf サニタイズと事前ピーク計測
            float currentPeak = 0f;
            for (int i = 0; i < total; i++)
            {
                float s = interleavedSamples[i];
                if (float.IsNaN(s) || float.IsInfinity(s))
                {
                    interleavedSamples[i] = 0f;
                }
                else
                {
                    float a = Math.Abs(s);
                    if (a > currentPeak) currentPeak = a;
                }
            }

            // 2. オートノーマライズ（明示的に ON の場合のみ）
            bool normalized = export.AutoNormalize && currentPeak > 1e-5f;
            if (normalized)
            {
                float target = MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(export.TargetPeakDb, -1.0f), -24f, -0.05f));
                float normGain = target / currentPeak;
                for (int i = 0; i < total; i++)
                {
                    interleavedSamples[i] *= normGain;
                }
                currentPeak = target;
            }

            // 3. ユーザー手動ゲイン (-24..+24 dB)
            float userGain = MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(export.OutputGainDb, 0f), -24.0f, 24.0f));
            if (Math.Abs(userGain - 1.0f) > 1e-4f)
            {
                for (int i = 0; i < total; i++)
                {
                    interleavedSamples[i] *= userGain;
                }
                currentPeak *= userGain;
            }

            // 4. スレッショルド型ソフトニーリミッタ（|x|<=0.90 は完全1:1通過し、速度による強弱を潰さない）
            const float kneeThreshold = 0.90f;
            const float kneeHeadroom = 0.095f;
            float postLimitPeak = 0f;
            // An intentional normalized peak below full scale does not need soft limiting.
            // Manual-only output retains the existing soft knee. Boosts past the ceiling still get protection.
            float limitAt = normalized ? MathEx.DbToLinear(-0.05f) + 1e-6f : kneeThreshold;
            if (currentPeak > limitAt)
            {
                for (int i = 0; i < total; i++)
                {
                    float x = interleavedSamples[i];
                    float ax = Math.Abs(x);
                    if (ax > kneeThreshold)
                    {
                        if (ax > 0.94f) wasSoftLimited = true;
                        float over = ax - kneeThreshold;
                        float limited = kneeThreshold + kneeHeadroom * (float)Math.Tanh(over / kneeHeadroom);
                        x = x >= 0f ? limited : -limited;
                        interleavedSamples[i] = x;
                        ax = limited;
                    }
                    if (ax > postLimitPeak) postLimitPeak = ax;
                }
            }
            else
            {
                postLimitPeak = currentPeak;
            }

            // 5. 先頭・末尾の無音トリム（SEとして即座に鳴るように頭出しし、残響・破片・転がりが完全に消えた後に切る）
            int validFrames = total / Math.Max(1, channels);
            if (!bypassTrimSilence && export.TrimSilence && validFrames > sampleRate / 10)
            {
                float leadThreshold = Math.Max(1e-5f, postLimitPeak * MathEx.DbToLinear(-66f));
                float tailThreshold = Math.Max(1.5e-6f, postLimitPeak * MathEx.DbToLinear(-82f));

                int firstLoudFrame = 0;
                while (firstLoudFrame < validFrames - 1)
                {
                    bool loud = false;
                    int baseIdx = firstLoudFrame * channels;
                    for (int c = 0; c < channels; c++)
                    {
                        if (Math.Abs(interleavedSamples[baseIdx + c]) > leadThreshold)
                        {
                            loud = true;
                            break;
                        }
                    }
                    if (loud) break;
                    firstLoudFrame++;
                }

                int leadMargin = (int)(0.003f * sampleRate); // 3ms の頭余裕
                int trimStartFrame = Math.Max(0, firstLoudFrame - leadMargin);
                trimLeadOffsetSec = (float)trimStartFrame / Math.Max(1, sampleRate);

                int lastLoudFrame = validFrames - 1;
                while (lastLoudFrame > trimStartFrame + sampleRate / 10)
                {
                    bool loud = false;
                    int baseIdx = lastLoudFrame * channels;
                    for (int c = 0; c < channels; c++)
                    {
                        if (Math.Abs(interleavedSamples[baseIdx + c]) > tailThreshold)
                        {
                            loud = true;
                            break;
                        }
                    }
                    if (loud) break;
                    lastLoudFrame--;
                }

                int tailMargin = (int)(0.16f * sampleRate);
                int trimEndFrame = Math.Min(validFrames, Math.Max(trimStartFrame + sampleRate / 8, lastLoudFrame + tailMargin));

                if (trimStartFrame > 0 || trimEndFrame < validFrames)
                {
                    int newFrames = Math.Max(1, trimEndFrame - trimStartFrame);
                    float[] trimmed = new float[newFrames * channels];
                    Array.Copy(interleavedSamples, trimStartFrame * channels, trimmed, 0, trimmed.Length);
                    interleavedSamples = trimmed;
                    validFrames = newFrames;
                }
            }

            // 始端 0.18ms（DCステップ除去のみ・t=0トランジェント保護）/ 終端 50ms 余弦滑らかフェード（自前アタックを持つ AtomicRecipe では先頭フェードをバイパス）
            if (!bypassLeadingFade)
            {
                int fadeInFrames = Math.Min(validFrames / 16, Math.Max(2, (int)(0.00018f * sampleRate)));
                for (int f = 0; f < fadeInFrames; f++)
                {
                    float w = (float)f / Math.Max(1, fadeInFrames);
                    int baseIdx = f * channels;
                    for (int c = 0; c < channels; c++)
                        interleavedSamples[baseIdx + c] *= w;
                }
            }

            int fadeFrames = Math.Min(validFrames / 4, (int)(0.050f * sampleRate));
            for (int f = 0; f < fadeFrames; f++)
            {
                float u = (float)f / Math.Max(1, fadeFrames);
                float w = 0.5f * (1.0f - (float)Math.Cos(Math.PI * u));
                int frameIdx = validFrames - 1 - f;
                int baseIdx = frameIdx * channels;
                for (int c = 0; c < channels; c++)
                    interleavedSamples[baseIdx + c] *= w;
            }

            // 4. 最終メータ算出
            double sumSq = 0.0;
            peakLinear = 0f;
            for (int i = 0; i < interleavedSamples.Length; i++)
            {
                float v = interleavedSamples[i];
                if (!MathEx.IsFinite(v))
                {
                    interleavedSamples[i] = 0f;
                    continue;
                }
                float a = Math.Abs(v);
                if (a > peakLinear) peakLinear = a;
                sumSq += (double)v * v;
            }
            // A fade can attenuate the frame that set the normalization target.
            // Restore the achieved safe target (after manual gain/limiting), bounded to avoid amplifying residual noise.
            if (normalized && peakLinear > 1e-8f && peakLinear < postLimitPeak)
            {
                float correction = Math.Min(postLimitPeak / peakLinear, 16.0f);
                if (correction > 1.000001f)
                {
                    for (int i = 0; i < interleavedSamples.Length; i++)
                        interleavedSamples[i] *= correction;
                    peakLinear *= correction;
                    sumSq *= (double)correction * correction;
                }
            }
            rmsLinear = interleavedSamples.Length > 0 ? (float)Math.Sqrt(sumSq / interleavedSamples.Length) : 0f;

            return interleavedSamples;
        }
    }
}
