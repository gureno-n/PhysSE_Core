using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>
    /// 3D マイク移動録音（WASD 移動・視点回転など）における 1 サンプル点の軌跡情報。
    /// </summary>
    [Serializable]
    public struct MicrophoneTrajectorySample
    {
        public float TimeSec;
        public Vec3 Position;
        public float YawDeg;
        public float PitchDeg;

        public MicrophoneTrajectorySample(float timeSec, Vec3 position, float yawDeg, float pitchDeg)
        {
            TimeSec = timeSec;
            Position = position;
            YawDeg = yawDeg;
            PitchDeg = pitchDeg;
        }
    }

    /// <summary>
    /// 時間変化するマイク軌跡（位置・向き）に応じて、距離減衰・両耳パン・空気高域吸収・
    /// 移動速度に応じた微小ドップラー（分数ディレイ補間）および部屋残響を処理する DSP プロセッサ。
    /// </summary>
    public static class DynamicMicrophoneProcessor
    {
        private const float SpeedOfSound = RoomAcousticsProcessor.SpeedOfSound;

        public static float[] ProcessWithTrajectory(
            float[] dryMono,
            int sampleRate,
            Vec3 sourcePosition,
            IReadOnlyList<MicrophoneTrajectorySample> trajectory,
            float stereoWidth,
            RoomParams room,
            bool forceMonoDry,
            out int outChannels)
        {
            int safeSampleRate = MathEx.Clamp(sampleRate <= 0 ? 48000 : sampleRate, 8000, 192000);
            float clampedWidth = MathEx.Clamp(MathEx.Sanitize(stereoWidth, 0.85f), 0f, 1.5f);
            RoomParams safeRoom = room ?? new RoomParams { EnableReverb = false };

            if (dryMono == null || dryMono.Length == 0)
            {
                bool stereoEmpty = !forceMonoDry && clampedWidth > 0.02f;
                outChannels = stereoEmpty ? 2 : 1;
                return Array.Empty<float>();
            }

            // 軌跡が空または 1 点のみの場合は既存の RoomAcousticsProcessor.ProcessToOutputChannels にフォールバック
            if (trajectory == null || trajectory.Count == 0)
            {
                var fallbackMic = new MicrophoneParams
                {
                    StereoWidth = clampedWidth
                };
                return RoomAcousticsProcessor.ProcessToOutputChannels(
                    dryMono, safeSampleRate, sourcePosition, fallbackMic, safeRoom, forceMonoDry, out outChannels);
            }

            if (trajectory.Count == 1)
            {
                MicrophoneTrajectorySample s0 = trajectory[0];
                var singleMic = new MicrophoneParams
                {
                    Position = SanitizeVec3(s0.Position),
                    YawDeg = MathEx.Sanitize(s0.YawDeg, 0f),
                    PitchDeg = MathEx.Sanitize(s0.PitchDeg, 0f),
                    StereoWidth = clampedWidth
                };
                return RoomAcousticsProcessor.ProcessToOutputChannels(
                    dryMono, safeSampleRate, sourcePosition, singleMic, safeRoom, forceMonoDry, out outChannels);
            }

            // 軌跡を時刻順に正規化（既に昇順ならコピーのみ、逆転がある場合のみソート）
            MicrophoneTrajectorySample[] samples = PrepareSortedTrajectory(trajectory);

            int n = dryMono.Length;
            bool useStereo = !forceMonoDry && clampedWidth > 0.02f;
            outChannels = useStereo ? 2 : 1;

            // 基準時刻 t=0 における音源-マイク間距離（絶対オフセットを相殺し相対遅延でドップラーを適用）
            SampleAtTime(samples, 0f, 0, out Vec3 initPos, out _, out _, out _);
            float initialDist = (sourcePosition - initPos).Length;

            bool enableReverb = safeRoom.EnableReverb && !forceMonoDry;
            if (!enableReverb)
            {
                float[] directOut = new float[n * outChannels];
                float lp = 0f;
                int segHint = 0;

                for (int i = 0; i < n; i++)
                {
                    float tSec = (float)i / safeSampleRate;
                    segHint = SampleAtTime(samples, tSec, segHint, out Vec3 micPos, out float yawDeg, out _, out _);

                    Vec3 toSource = sourcePosition - micPos;
                    float dist = Math.Max(0.25f, toSource.Length);
                    float directGain = MathEx.Clamp(1.35f / (0.65f + dist), 0.12f, 1.6f);

                    float yawRad = (float)(yawDeg * Math.PI / 180.0);
                    Vec3 micRight = new Vec3((float)Math.Cos(yawRad), 0f, -(float)Math.Sin(yawRad));
                    float pan = useStereo ? MathEx.Clamp(Vec3.Dot(toSource.Normalized, micRight) * clampedWidth, -0.9f, 0.9f) : 0f;

                    float directGainL = directGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 - pan)) : 1.0f);
                    float directGainR = directGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 + pan)) : 1.0f);

                    float airLpAlpha = MathEx.Clamp(1.0f - dist * 0.03f, 0.35f, 0.98f);

                    // 移動速度に応じた微小ドップラー（相対伝播遅延の分数ディレイ補間）
                    float delaySamples = ((toSource.Length - initialDist) / SpeedOfSound) * safeSampleRate;
                    float readPos = i - delaySamples;
                    float delayed = ReadCubicInterpolated(dryMono, readPos);

                    lp += airLpAlpha * (delayed - lp);
                    if (outChannels == 1)
                    {
                        directOut[i] = lp * directGain;
                    }
                    else
                    {
                        directOut[i * 2] = lp * directGainL;
                        directOut[i * 2 + 1] = lp * directGainR;
                    }
                }
                return directOut;
            }

            // 部屋反響あり（鏡像法 1次初期反射 + 4x4 Hadamard FDN 後期残響）
            float w = Math.Max(1.5f, safeRoom.Dimensions.X);
            float h = Math.Max(1.5f, safeRoom.Dimensions.Y);
            float d = Math.Max(1.5f, safeRoom.Dimensions.Z);
            float volume = w * h * d;
            float area = 2f * (w * h + h * d + w * d);
            float rt60 = MathEx.Clamp(0.161f * volume / Math.Max(1.0f, area * Math.Max(0.06f, safeRoom.Absorption)), 0.18f, 2.8f);

            int lastDryActive = 0;
            for (int i = n - 1; i >= 0; i--)
            {
                if (Math.Abs(dryMono[i]) > 1.5e-5f)
                {
                    lastDryActive = i;
                    break;
                }
            }

            float rtTailSec = rt60 * (78.0f / 60.0f) + 0.18f;
            float halfW = Math.Max(1.0f, safeRoom.Dimensions.X * 0.5f);
            float ceilY = Math.Max(1.5f, safeRoom.Dimensions.Y);
            float halfD = Math.Max(1.0f, safeRoom.Dimensions.Z * 0.5f);
            Vec3[] images =
            {
                new Vec3(-2f * halfW - sourcePosition.X, sourcePosition.Y, sourcePosition.Z),
                new Vec3( 2f * halfW - sourcePosition.X, sourcePosition.Y, sourcePosition.Z),
                new Vec3(sourcePosition.X, -sourcePosition.Y, sourcePosition.Z),
                new Vec3(sourcePosition.X, 2f * ceilY - sourcePosition.Y, sourcePosition.Z),
                new Vec3(sourcePosition.X, sourcePosition.Y, -2f * halfD - sourcePosition.Z),
                new Vec3(sourcePosition.X, sourcePosition.Y,  2f * halfD - sourcePosition.Z)
            };

            // The maximum distance from a fixed image source along a straight
            // segment is at an endpoint. Budget for the actual longest path,
            // including the floor in tall rooms, rather than a fixed 120 ms.
            float longestImageDist = initialDist;
            foreach (Vec3 image in images)
            {
                foreach (MicrophoneTrajectorySample sample in samples)
                    longestImageDist = Math.Max(longestImageDist, (image - sample.Position).Length);
            }
            float longestDelaySec = MathEx.Clamp((longestImageDist - initialDist) / SpeedOfSound, 0f, 20f);
            int maxAllowedSamples = Math.Max(n, (int)(20.0f * safeSampleRate));
            int longestDelayFrames = (int)Math.Ceiling(longestDelaySec * safeSampleRate);
            int outLen = Math.Min(maxAllowedSamples, longestDelayFrames + Math.Max(n, lastDryActive + (int)(rtTailSec * safeSampleRate)));

            float[] left = new float[outLen];
            float[] right = new float[outLen];

            // 1. 直接音（毎サンプル補間 + ドップラー分数ディレイ + 微小 ITD）
            float lpDir = 0f;
            float lpDirR = 0f;
            int dirSegHint = 0;
            for (int i = 0; i < outLen; i++)
            {
                float tSec = (float)i / safeSampleRate;
                dirSegHint = SampleAtTime(samples, tSec, dirSegHint, out Vec3 micPos, out float yawDeg, out _, out _);

                Vec3 toSource = sourcePosition - micPos;
                float dist = Math.Max(0.25f, toSource.Length);
                float delaySamples = ((toSource.Length - initialDist) / SpeedOfSound) * safeSampleRate;
                float baseReadPos = i - delaySamples;

                float directGain = MathEx.Clamp(1.35f / (0.65f + dist), 0.12f, 1.6f);
                float yawRad = (float)(yawDeg * Math.PI / 180.0);
                Vec3 micRight = new Vec3((float)Math.Cos(yawRad), 0f, -(float)Math.Sin(yawRad));
                float pan = useStereo ? MathEx.Clamp(Vec3.Dot(toSource.Normalized, micRight) * clampedWidth, -0.9f, 0.9f) : 0f;

                float directGainL = directGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 - pan)) : 1.0f);
                float directGainR = directGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 + pan)) : 1.0f);
                float airLpAlpha = MathEx.Clamp(1.0f - dist * 0.03f, 0.35f, 0.98f);

                if (useStereo)
                {
                    float signedItd = RoomAcousticsProcessor.ItdSamples(pan, safeSampleRate);
                    float rawL = ReadCubicInterpolated(dryMono, baseReadPos - Math.Max(0f, signedItd));
                    float rawR = ReadCubicInterpolated(dryMono, baseReadPos - Math.Max(0f, -signedItd));

                    lpDir += airLpAlpha * (rawL - lpDir);
                    lpDirR += airLpAlpha * (rawR - lpDirR);

                    left[i] += lpDir * directGainL;
                    right[i] += lpDirR * directGainR;
                }
                else
                {
                    float raw = ReadCubicInterpolated(dryMono, baseReadPos);
                    lpDir += airLpAlpha * (raw - lpDir);
                    left[i] += lpDir * directGainL;
                    right[i] += lpDir * directGainR;
                }
            }

            // 2. 6面鏡像法 1次初期反射（軌跡追従）
            float wallReflect = MathEx.Clamp(1.0f - safeRoom.Absorption, 0.12f, 0.92f);

            for (int k = 0; k < images.Length; k++)
            {
                float refLp = 0f;
                int refSegHint = 0;
                int refEnd = Math.Min(outLen, n + longestDelayFrames + (int)(0.02f * safeSampleRate));

                for (int i = 0; i < refEnd; i++)
                {
                    float tSec = (float)i / safeSampleRate;
                    refSegHint = SampleAtTime(samples, tSec, refSegHint, out Vec3 micPos, out float yawDeg, out _, out _);

                    Vec3 imgToMic = images[k] - micPos;
                    float imgDist = imgToMic.Length;

                    // Reference the same direct path at t=0 in both branches.
                    // A moving receiver can shorten even the reflected path
                    // below that reference; a signed offset must be retained.
                    double delaySamples = ((double)imgDist - initialDist) / SpeedOfSound * safeSampleRate;
                    float readPos = (float)(i - delaySamples);
                    float src = ReadCubicInterpolated(dryMono, readPos);
                    refLp += 0.55f * (src - refLp);
                    if (src == 0f && Math.Abs(refLp) < 1e-12f)
                        continue;

                    float refGain = wallReflect * MathEx.Clamp(1.1f / (0.8f + imgDist), 0.03f, 0.55f) * 0.52f;
                    float yawRad = (float)(yawDeg * Math.PI / 180.0);
                    Vec3 micRight = new Vec3((float)Math.Cos(yawRad), 0f, -(float)Math.Sin(yawRad));
                    float refPan = useStereo ? MathEx.Clamp(Vec3.Dot(imgToMic.Normalized, micRight) * clampedWidth, -0.95f, 0.95f) : 0f;

                    float gL = refGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 - refPan)) : 1f);
                    float gR = refGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 + refPan)) : 1f);

                    left[i] += refLp * gL;
                    right[i] += refLp * gR;
                }
            }

            // 3. 既存の RoomFdnReverbState とシームレスに連携し、Sabine 式 4x4 Hadamard FDN 後期残響を付加
            var fdn = new RoomFdnReverbState(safeRoom, safeSampleRate);
            if (fdn.Enabled)
            {
                float[] interleaved = new float[outLen * 2];
                float[] fdnSend = new float[outLen * 2];
                for (int i = 0; i < outLen; i++)
                {
                    interleaved[i * 2] = left[i];
                    interleaved[i * 2 + 1] = right[i];
                    if (i < n)
                    {
                        float dSample = dryMono[i];
                        fdnSend[i * 2] = dSample;
                        fdnSend[i * 2 + 1] = dSample;
                    }
                }

                fdn.ProcessSendToOutput(fdnSend, interleaved, 2);

                if (outChannels == 1)
                {
                    float[] monoOut = new float[outLen];
                    for (int i = 0; i < outLen; i++)
                        monoOut[i] = (interleaved[i * 2] + interleaved[i * 2 + 1]) * 0.5f;
                    return monoOut;
                }
                return interleaved;
            }

            if (outChannels == 1)
            {
                float[] monoOut = new float[outLen];
                for (int i = 0; i < outLen; i++)
                    monoOut[i] = (left[i] + right[i]) * 0.5f;
                return monoOut;
            }

            float[] stereoOut = new float[outLen * 2];
            for (int i = 0; i < outLen; i++)
            {
                stereoOut[i * 2] = left[i];
                stereoOut[i * 2 + 1] = right[i];
            }
            return stereoOut;
        }

        private static MicrophoneTrajectorySample[] PrepareSortedTrajectory(IReadOnlyList<MicrophoneTrajectorySample> trajectory)
        {
            int count = trajectory.Count;
            var arr = new MicrophoneTrajectorySample[count];
            bool sorted = true;
            float prevTime = float.NegativeInfinity;

            for (int i = 0; i < count; i++)
            {
                MicrophoneTrajectorySample s = trajectory[i];
                float t = MathEx.Sanitize(s.TimeSec, 0f);
                arr[i] = new MicrophoneTrajectorySample(
                    t,
                    SanitizeVec3(s.Position),
                    MathEx.Sanitize(s.YawDeg, 0f),
                    MathEx.Sanitize(s.PitchDeg, 0f));
                if (t < prevTime) sorted = false;
                prevTime = t;
            }

            if (!sorted)
            {
                Array.Sort(arr, (a, b) => a.TimeSec.CompareTo(b.TimeSec));
            }
            return arr;
        }

        private static int SampleAtTime(
            MicrophoneTrajectorySample[] samples,
            float timeSec,
            int segHint,
            out Vec3 position,
            out float yawDeg,
            out float pitchDeg,
            out float segmentDuration)
        {
            int last = samples.Length - 1;
            if (timeSec <= samples[0].TimeSec)
            {
                position = samples[0].Position;
                yawDeg = samples[0].YawDeg;
                pitchDeg = samples[0].PitchDeg;
                segmentDuration = 0f;
                return 0;
            }
            if (timeSec >= samples[last].TimeSec)
            {
                position = samples[last].Position;
                yawDeg = samples[last].YawDeg;
                pitchDeg = samples[last].PitchDeg;
                segmentDuration = 0f;
                return last - 1;
            }

            int idx = MathEx.Clamp(segHint, 0, last - 1);
            while (idx > 0 && timeSec < samples[idx].TimeSec)
                idx--;
            while (idx < last - 1 && timeSec > samples[idx + 1].TimeSec)
                idx++;

            MicrophoneTrajectorySample a = samples[idx];
            MicrophoneTrajectorySample b = samples[idx + 1];
            float dt = b.TimeSec - a.TimeSec;
            segmentDuration = dt;

            if (dt <= 1e-7f)
            {
                position = b.Position;
                yawDeg = b.YawDeg;
                pitchDeg = b.PitchDeg;
                return idx;
            }

            float u = MathEx.Clamp01((timeSec - a.TimeSec) / dt);
            position = Vec3.Lerp(a.Position, b.Position, u);
            yawDeg = LerpAngleDeg(a.YawDeg, b.YawDeg, u);
            pitchDeg = LerpAngleDeg(a.PitchDeg, b.PitchDeg, u);
            return idx;
        }

        private static float LerpAngleDeg(float a, float b, float t)
        {
            float delta = ((b - a + 180f) % 360f + 360f) % 360f - 180f;
            return a + delta * t;
        }

        /// <summary>
        /// 4点 Catmull-Rom スプライン補間による分数ディレイ読み出し（範囲外は 0）。
        /// </summary>
        private static float ReadCubicInterpolated(float[] buffer, float pos)
        {
            int len = buffer.Length;
            if (pos <= -1f || pos >= len) return 0f;

            int i1 = (int)Math.Floor(pos);
            float f = pos - i1;

            float y0 = (i1 - 1 >= 0 && i1 - 1 < len) ? buffer[i1 - 1] : 0f;
            float y1 = (i1 >= 0 && i1 < len) ? buffer[i1] : 0f;
            float y2 = (i1 + 1 >= 0 && i1 + 1 < len) ? buffer[i1 + 1] : 0f;
            float y3 = (i1 + 2 >= 0 && i1 + 2 < len) ? buffer[i1 + 2] : 0f;

            // Catmull-Rom 補間
            float c0 = y1;
            float c1 = 0.5f * (y2 - y0);
            float c2 = y0 - 2.5f * y1 + 2.0f * y2 - 0.5f * y3;
            float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);

            return ((c3 * f + c2) * f + c1) * f + c0;
        }

        private static Vec3 SanitizeVec3(Vec3 v)
        {
            return new Vec3(
                MathEx.Sanitize(v.X, 0f),
                MathEx.Sanitize(v.Y, 0f),
                MathEx.Sanitize(v.Z, 0f));
        }
    }
}
