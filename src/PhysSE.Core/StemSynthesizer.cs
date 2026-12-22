using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>
    /// 複合音・原子レシピ・物理シーンを構成パーツ（レイヤー／ステップ／物理現象）単位に分解した 1 ステム結果。
    /// タイムライン上で <see cref="StartOffsetSec"/> に配置し、<see cref="Pan"/> を適用して加算合成すると元の相対バランスを再現する。
    /// </summary>
    public sealed class RenderedStem
    {
        public string Name { get; }
        public float StartOffsetSec { get; }
        public float Pan { get; }
        public RenderResult Render { get; }
        public int SourceIndex { get; }

        public RenderedStem(
            string name,
            float startOffsetSec,
            float pan,
            RenderResult render,
            int sourceIndex = -1)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Stem" : name;
            StartOffsetSec = Math.Max(0f, MathEx.Sanitize(startOffsetSec, 0f));
            Pan = MathEx.Clamp(MathEx.Sanitize(pan, 0f), -1f, 1f);
            Render = render ?? throw new ArgumentNullException(nameof(render));
            SourceIndex = sourceIndex;
        }
    }

    internal sealed class RawStemBuffer
    {
        public string Name;
        public float StartOffsetSec;
        public float Pan;
        public float[] Samples;
        public int Channels;
        public int SampleRate;
        public int SourceIndex = -1;
    }

    internal static class StemPackaging
    {
        /// <summary>
        /// 末尾の完全無音（既定 -84 dB 未満）を安全マージン付きで切り詰める。先頭位置は絶対に変更しない。
        /// </summary>
        public static float[] TrimTrailingSilence(float[] samples, int channels, int sampleRate, float thresholdLinear = 6.3e-5f, float tailMarginSec = 0.015f)
        {
            if (samples == null || samples.Length == 0) return Array.Empty<float>();
            int ch = Math.Max(1, channels);
            int totalFrames = samples.Length / ch;
            if (totalFrames <= 0) return Array.Empty<float>();

            int lastActiveFrame = -1;
            for (int f = totalFrames - 1; f >= 0; f--)
            {
                int baseIdx = f * ch;
                float peak = 0f;
                for (int c = 0; c < ch; c++)
                {
                    float a = Math.Abs(samples[baseIdx + c]);
                    if (a > peak) peak = a;
                }
                if (peak >= thresholdLinear)
                {
                    lastActiveFrame = f;
                    break;
                }
            }

            if (lastActiveFrame < 0)
                return Array.Empty<float>();

            int marginFrames = Math.Max(16, (int)(Math.Max(0f, tailMarginSec) * sampleRate));
            int keepFrames = Math.Min(totalFrames, lastActiveFrame + 1 + marginFrames);
            if (keepFrames >= totalFrames) return samples;

            float[] trimmed = new float[keepFrames * ch];
            Array.Copy(samples, 0, trimmed, 0, trimmed.Length);

            // 末尾クリック防止の極短 3ms コサインフェードアウト
            int fadeFrames = Math.Min(keepFrames / 4, Math.Max(8, (int)(0.003f * sampleRate)));
            for (int i = 0; i < fadeFrames; i++)
            {
                int f = keepFrames - fadeFrames + i;
                float u = (float)(fadeFrames - 1 - i) / Math.Max(1, fadeFrames);
                float g = 0.5f - 0.5f * (float)Math.Cos(u * Math.PI);
                int baseIdx = f * ch;
                for (int c = 0; c < ch; c++)
                    trimmed[baseIdx + c] *= g;
            }
            return trimmed;
        }

        /// <summary>
        /// 先頭無音を検出し、そのぶんを StartOffsetSec へ移して波形先頭を詰める。
        /// 元のタイムライン上の物理発音位置を正確に保持する。
        /// trimTrailingSilence が false の場合は末尾をフェードせず、元のタイムラインの終端まで保持する。
        /// </summary>
        public static RawStemBuffer ExtractTrimmedMonoStem(
            string name,
            float[] monoFullTimeline,
            int sampleRate,
            float baseOffsetSec = 0f,
            float pan = 0f,
            int sourceIndex = -1,
            float thresholdLinear = 6.3e-5f,
            bool trimTrailingSilence = true)
        {
            if (monoFullTimeline == null || monoFullTimeline.Length == 0) return null;

            int firstActive = -1;
            int lastActive = -1;
            for (int i = 0; i < monoFullTimeline.Length; i++)
            {
                if (Math.Abs(monoFullTimeline[i]) >= thresholdLinear)
                {
                    if (firstActive < 0) firstActive = i;
                    lastActive = i;
                }
            }
            if (firstActive < 0 || lastActive < firstActive) return null;

            int leadPad = Math.Min(firstActive, Math.Max(0, (int)(0.002f * sampleRate)));
            int startIdx = firstActive - leadPad;
            int endIdx = monoFullTimeline.Length;
            if (trimTrailingSilence)
            {
                int tailPad = Math.Max(16, (int)(0.015f * sampleRate));
                endIdx = Math.Min(monoFullTimeline.Length, lastActive + 1 + tailPad);
            }
            int len = endIdx - startIdx;
            if (len <= 0) return null;

            float[] clip = new float[len];
            Array.Copy(monoFullTimeline, startIdx, clip, 0, len);

            if (trimTrailingSilence)
            {
                int fadeLen = Math.Min(len / 4, Math.Max(8, (int)(0.003f * sampleRate)));
                for (int i = 0; i < fadeLen; i++)
                {
                    float u = (float)(fadeLen - 1 - i) / Math.Max(1, fadeLen);
                    float g = 0.5f - 0.5f * (float)Math.Cos(u * Math.PI);
                    clip[len - fadeLen + i] *= g;
                }
            }

            return new RawStemBuffer
            {
                Name = name,
                StartOffsetSec = Math.Max(0f, baseOffsetSec + (float)startIdx / sampleRate),
                Pan = pan,
                Samples = clip,
                Channels = 1,
                SampleRate = sampleRate,
                SourceIndex = sourceIndex
            };
        }

        /// <summary>
        /// 全ステムを合算した仮想ミックスのピークを基準に共通ゲインを計算し、
        /// 相対バランスを一切崩さずに各ステムを <see cref="RenderedStem"/> へパッケージングする。
        /// </summary>
        public static List<RenderedStem> PackageWithSharedGain(
            List<RawStemBuffer> rawStems,
            bool autoNormalize,
            float targetPeakDb,
            float outputGainDb,
            SimulationTimeline timeline = null)
        {
            var results = new List<RenderedStem>();
            if (rawStems == null || rawStems.Count == 0) return results;

            int refSr = rawStems[0].SampleRate;
            long maxEndFrame = 1;
            for (int i = 0; i < rawStems.Count; i++)
            {
                var st = rawStems[i];
                if (st?.Samples == null || st.Samples.Length == 0 || st.Channels <= 0 || st.SampleRate <= 0) continue;
                int frames = st.Samples.Length / st.Channels;
                long endFrame = (long)Math.Round(Math.Max(0f, st.StartOffsetSec) * refSr) + frames;
                if (endFrame > maxEndFrame) maxEndFrame = endFrame;
            }

            // 全ステム合算時の仮想ステレオピークを算出（単体正規化による小音量パーツの爆音化を防止）
            float mixPeak = 0f;
            if (maxEndFrame > 0 && maxEndFrame <= 10_000_000L)
            {
                float[] sumL = new float[maxEndFrame];
                float[] sumR = new float[maxEndFrame];
                for (int i = 0; i < rawStems.Count; i++)
                {
                    var st = rawStems[i];
                    if (st?.Samples == null || st.Samples.Length == 0 || st.Channels <= 0) continue;
                    int frames = st.Samples.Length / st.Channels;
                    int startFrame = Math.Max(0, (int)Math.Round(Math.Max(0f, st.StartOffsetSec) * refSr));
                    float panAngle = (MathEx.Clamp(st.Pan, -1f, 1f) + 1.0f) * 0.25f * (float)Math.PI;
                    float pL = (float)Math.Cos(panAngle);
                    float pR = (float)Math.Sin(panAngle);

                    for (int f = 0; f < frames; f++)
                    {
                        int dst = startFrame + f;
                        if (dst >= maxEndFrame) break;
                        if (st.Channels == 1)
                        {
                            float s = st.Samples[f];
                            sumL[dst] += s * pL;
                            sumR[dst] += s * pR;
                        }
                        else
                        {
                            sumL[dst] += st.Samples[f * 2];
                            sumR[dst] += st.Samples[f * 2 + 1];
                        }
                    }
                }
                for (long f = 0; f < maxEndFrame; f++)
                {
                    float aL = Math.Abs(sumL[f]);
                    float aR = Math.Abs(sumR[f]);
                    if (aL > mixPeak) mixPeak = aL;
                    if (aR > mixPeak) mixPeak = aR;
                }
            }
            else
            {
                for (int i = 0; i < rawStems.Count; i++)
                {
                    var st = rawStems[i];
                    if (st?.Samples == null) continue;
                    for (int s = 0; s < st.Samples.Length; s++)
                    {
                        float a = Math.Abs(st.Samples[s]);
                        if (a > mixPeak) mixPeak = a;
                    }
                }
            }

            float sharedGain = 1.0f;
            if (autoNormalize && mixPeak > 1e-6f)
            {
                float targetLinear = MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(targetPeakDb, -1.0f), -24f, -0.1f));
                sharedGain = MathEx.Clamp(targetLinear / mixPeak, 0.01f, 24.0f);
            }
            float outGainLinear = MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(outputGainDb, 0f), -24f, 24f));
            sharedGain *= outGainLinear;

            // 全ステムの先頭最小オフセットが 0.005s 以上ある場合はそのままタイムライン絶対位置を維持
            for (int i = 0; i < rawStems.Count; i++)
            {
                var st = rawStems[i];
                if (st?.Samples == null || st.Samples.Length == 0 || st.Channels <= 0 || st.SampleRate <= 0) continue;

                float[] scaled = new float[st.Samples.Length];
                float peak = 0f;
                double sumSq = 0.0;
                for (int n = 0; n < st.Samples.Length; n++)
                {
                    float v = st.Samples[n] * sharedGain;
                    if (!MathEx.IsFinite(v)) v = 0f;
                    scaled[n] = v;
                    float a = Math.Abs(v);
                    if (a > peak) peak = a;
                    sumSq += (double)v * v;
                }

                if (peak < 1e-6f) continue;

                float rms = (float)Math.Sqrt(sumSq / scaled.Length);
                var rr = new RenderResult(
                    scaled,
                    st.Channels,
                    st.SampleRate,
                    peak,
                    rms,
                    false,
                    timeline,
                    0.0,
                    0f);

                results.Add(new RenderedStem(st.Name, st.StartOffsetSec, st.Pan, rr, st.SourceIndex));
            }

            return results;
        }
    }
}
