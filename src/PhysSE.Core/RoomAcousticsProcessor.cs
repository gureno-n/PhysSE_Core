using System;

namespace PhysSE.Core
{
    /// <summary>
    /// マイク指向性・距離減衰・空気高域吸収・6面鏡像法初期反射・4x4 Hadamard FDN 後期残響を処理する。
    /// </summary>
    public static class RoomAcousticsProcessor
    {
        internal const float SpeedOfSound = 343.0f;

        // Retain the legacy ITD width at 48 kHz (12 samples per unit pan), but
        // represent it in seconds and maintain the fractional remainder.
        internal static float ItdSamples(float pan, int sampleRate)
        {
            return pan * (0.00025f * sampleRate);
        }

        public static float[] ProcessToOutputChannels(
            float[] monoDrySource,
            int sampleRate,
            Vec3 sourcePosition,
            MicrophoneParams mic,
            RoomParams room,
            bool forceMonoDry,
            out int outChannels)
        {
            int n = monoDrySource.Length;
            bool useStereo = !forceMonoDry && mic.StereoWidth > 0.02f;
            outChannels = useStereo ? 2 : 1;

            // 1. 直接音の距離減衰・パンニング・空気吸収
            Vec3 toSource = sourcePosition - mic.Position;
            float dist = Math.Max(0.25f, toSource.Length);
            float directGain = MathEx.Clamp(1.35f / (0.65f + dist), 0.12f, 1.6f);

            // マイク向きベクトルから左右パン (-1..+1) を計算
            float yawRad = (float)(mic.YawDeg * Math.PI / 180.0);
            float pitchRad = (float)(mic.PitchDeg * Math.PI / 180.0);
            Vec3 micForward = new Vec3((float)(Math.Sin(yawRad) * Math.Cos(pitchRad)), (float)Math.Sin(pitchRad), (float)(Math.Cos(yawRad) * Math.Cos(pitchRad)));
            float dirFactor = 0.78f + 0.22f * Vec3.Dot(toSource.Normalized, micForward);
            directGain *= dirFactor;
            Vec3 micRight = new Vec3((float)Math.Cos(yawRad), 0f, -(float)Math.Sin(yawRad));
            float pan = useStereo ? MathEx.Clamp(Vec3.Dot(toSource.Normalized, micRight) * mic.StereoWidth, -0.9f, 0.9f) : 0f;

            float directGainL = directGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 - pan)) : 1.0f);
            float directGainR = directGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 + pan)) : 1.0f);

            // 空気吸収（遠いほどわずかに高域が丸くなる）
            float airLpAlpha = MathEx.Clamp(1.0f - dist * 0.03f, 0.35f, 0.98f);

            if (!room.EnableReverb || forceMonoDry)
            {
                float[] directOut = new float[n * outChannels];
                float lp = 0f;
                for (int i = 0; i < n; i++)
                {
                    lp += airLpAlpha * (monoDrySource[i] - lp);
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

            // 2. 部屋反響（鏡像法 1次初期反射 + 4x4 Hadamard FDN 後期残響）
            // 反響音が -78dB 相当（明らかに聞こえない水準）へ減衰するまで出力長を自動確保する（上限20秒）
            float w = Math.Max(1.5f, room.Dimensions.X);
            float h = Math.Max(1.5f, room.Dimensions.Y);
            float d = Math.Max(1.5f, room.Dimensions.Z);
            float volume = w * h * d;
            float area = 2f * (w * h + h * d + w * d);
            float rt60 = MathEx.Clamp(0.161f * volume / Math.Max(1.0f, area * Math.Max(0.06f, room.Absorption)), 0.18f, 2.8f);

            int lastDryActive = 0;
            for (int i = n - 1; i >= 0; i--)
            {
                if (Math.Abs(monoDrySource[i]) > 1.5e-5f)
                {
                    lastDryActive = i;
                    break;
                }
            }

            float rtTailSec = rt60 * (78.0f / 60.0f) + 0.18f;
            int maxAllowedSamples = Math.Max(n, (int)(20.0f * sampleRate));
            int outLen = Math.Min(maxAllowedSamples, Math.Max(n, lastDryActive + (int)(rtTailSec * sampleRate)));

            float[] left = new float[outLen];
            float[] right = new float[outLen];

            // 直接音書き込み（ITD わずかに付与）
            float signedItd = ItdSamples(pan, sampleRate);
            float delayL = Math.Max(0f, signedItd);
            float delayR = Math.Max(0f, -signedItd);
            float lpDir = 0f;
            for (int i = 0; i < n; i++)
            {
                lpDir += airLpAlpha * (monoDrySource[i] - lpDir);
                AddFractionallyDelayed(left, i, delayL, lpDir * directGainL);
                AddFractionallyDelayed(right, i, delayR, lpDir * directGainR);
            }

            float wallReflect = MathEx.Clamp(1.0f - room.Absorption, 0.12f, 0.92f);
            float halfW = Math.Max(1.0f, room.Dimensions.X * 0.5f);
            float ceilY = Math.Max(1.5f, room.Dimensions.Y);
            float halfD = Math.Max(1.0f, room.Dimensions.Z * 0.5f);

            // 6面の鏡像音源
            Vec3[] images =
            {
                new Vec3(-2f * halfW - sourcePosition.X, sourcePosition.Y, sourcePosition.Z), // 左壁
                new Vec3( 2f * halfW - sourcePosition.X, sourcePosition.Y, sourcePosition.Z), // 右壁
                new Vec3(sourcePosition.X, -sourcePosition.Y, sourcePosition.Z),               // 床 (y=0)
                new Vec3(sourcePosition.X, 2f * ceilY - sourcePosition.Y, sourcePosition.Z),   // 天井
                new Vec3(sourcePosition.X, sourcePosition.Y, -2f * halfD - sourcePosition.Z), // 手前壁
                new Vec3(sourcePosition.X, sourcePosition.Y,  2f * halfD - sourcePosition.Z)  // 奥壁
            };

            for (int k = 0; k < images.Length; k++)
            {
                if (k == 2 && !room.EnableFloor) continue;
                Vec3 imgToMic = images[k] - mic.Position;
                float imgDist = Math.Max(dist + 0.3f, imgToMic.Length);
                int delaySamples = Math.Max(1, (int)(((imgDist - dist) / SpeedOfSound) * sampleRate));
                if (delaySamples >= outLen) continue;

                float refGain = wallReflect * MathEx.Clamp(1.1f / (0.8f + imgDist), 0.03f, 0.55f) * 0.52f;
                float refPan = useStereo ? MathEx.Clamp(Vec3.Dot(imgToMic.Normalized, micRight) * mic.StereoWidth, -0.95f, 0.95f) : 0f;
                float gL = refGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 - refPan)) : 1f);
                float gR = refGain * (useStereo ? (float)Math.Sqrt(0.5 * (1.0 + refPan)) : 1f);

                float refLp = 0f;
                int refEnd = Math.Min(outLen, n + delaySamples + (int)(0.02f * sampleRate));
                for (int i = delaySamples; i < refEnd; i++)
                {
                    int srcIdx = i - delaySamples;
                    float src = srcIdx < n ? monoDrySource[srcIdx] : 0f;
                    refLp += 0.55f * (src - refLp);
                    left[i] += refLp * gL;
                    right[i] += refLp * gR;
                }
            }

            // 3. Sabine 式に基づく 4x4 Hadamard FDN 後期残響
            ApplyFdnReverb(monoDrySource, left, right, sampleRate, rt60, wallReflect * 0.36f, (w + h + d) / 15f, room.Absorption);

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

        private static void AddFractionallyDelayed(float[] target, int sourceFrame, float delaySamples, float sample)
        {
            int delayFrames = (int)delaySamples;
            float fraction = delaySamples - delayFrames;
            int index = sourceFrame + delayFrames;
            if (index < target.Length)
                target[index] += sample * (1f - fraction);
            if (fraction > 0f && index + 1 < target.Length)
                target[index + 1] += sample * fraction;
        }

        /// <summary>
        /// Opt-in contact renderer: independent direct/early paths for fixed emissions,
        /// with one shared diffuse tail. The caller reuses its dry scratch buffer.
        /// </summary>
        internal sealed class ContactEmissionMixer
        {
            private readonly int _sampleRate;
            private readonly int _dryFrames;
            private readonly MicrophoneParams _mic;
            private readonly RoomParams _room;
            private readonly bool _stereo;
            private readonly bool _wet;
            private readonly Vec3 _micRight;
            private readonly Vec3 _micForward;
            private readonly float[] _left;
            private readonly float[] _right;
            private readonly float[] _send;
            private readonly CavityResonator _cavity;
            private readonly int _cavityTailFrames;
            private int _lastArrivalFrame;

            internal ContactEmissionMixer(int sampleRate, int dryFrames, MicrophoneParams mic, RoomParams room,
                bool forceMonoDry, CavityParams cavity, float resonanceSuppression)
            {
                _sampleRate = sampleRate;
                _dryFrames = dryFrames;
                _mic = mic;
                _room = room;
                _stereo = !forceMonoDry && mic.StereoWidth > 0.02f;
                _wet = !forceMonoDry && room.EnableReverb;
                float yaw = mic.YawDeg * (float)(Math.PI / 180.0);
                float pitch = (float)(mic.PitchDeg * Math.PI / 180.0);
                _micForward = new Vec3((float)(Math.Sin(yaw) * Math.Cos(pitch)), (float)Math.Sin(pitch), (float)(Math.Cos(yaw) * Math.Cos(pitch)));
                _micRight = new Vec3((float)Math.Cos(yaw), 0f, -(float)Math.Sin(yaw));

                int maxFrames = Math.Max(dryFrames, 20 * sampleRate);
                AudioProcessor.ValidatePcmBufferBudget(maxFrames, 5, AudioProcessor.MaxPcmBudgetBytes, "Contact emission spatialization");
                _left = new float[maxFrames];
                _right = _stereo || _wet ? new float[maxFrames] : null;
                _send = _wet ? new float[maxFrames] : null;
                if (cavity != null && cavity.LengthM > CavityResonator.BypassLengthThresholdM)
                {
                    _cavity = new CavityResonator(cavity, sampleRate, resonanceSuppression);
                    _cavityTailFrames = (int)Math.Ceiling(CavityResonator.EstimateTailSec(cavity, resonanceSuppression) * sampleRate);
                }
            }

            internal void MixAndClear(float[] dry, float startSec, Vec3 position)
            {
                // Synthesizers preserve natural time and emit no samples before their event.
                // Scan once and reuse the buffer instead of allocating a scene-sized WAV per event.
                int start = MathEx.Clamp((int)(startSec * _sampleRate), 0, dry.Length - 1);
                int stop = dry.Length;
                while (stop > start && dry[stop - 1] == 0f)
                    stop--;
                if (stop == start) return;

                if (_cavity != null && _cavity.IsActive)
                {
                    stop = Math.Min(dry.Length, stop + _cavityTailFrames);
                    _cavity.Reset();
                    _cavity.ProcessBuffer(dry.AsSpan(start, stop - start));
                }

                Vec3 toSource = position - _mic.Position;
                float dist = Math.Max(0.25f, toSource.Length);
                float gain = MathEx.Clamp(1.35f / (0.65f + dist), 0.12f, 1.6f);
                float dirFactor = 0.78f + 0.22f * Vec3.Dot(toSource.Normalized, _micForward);
                gain *= dirFactor;
                float alpha = MathEx.Clamp(1f - dist * 0.03f, 0.35f, 0.98f);
                MixPath(dry, start, stop, toSource, gain, alpha, 0.9f, direct: true);

                if (_wet)
                {
                    float halfW = Math.Max(1f, _room.Dimensions.X * 0.5f);
                    float ceilY = Math.Max(1.5f, _room.Dimensions.Y);
                    float halfD = Math.Max(1f, _room.Dimensions.Z * 0.5f);
                    float reflection = MathEx.Clamp(1f - _room.Absorption, 0.12f, 0.92f) * 0.52f;
                    for (int wall = 0; wall < 6; wall++)
                    {
                        if (wall == 2 && !_room.EnableFloor) continue;
                        Vec3 image = wall switch
                        {
                            0 => new Vec3(-2f * halfW - position.X, position.Y, position.Z),
                            1 => new Vec3(2f * halfW - position.X, position.Y, position.Z),
                            2 => new Vec3(position.X, -position.Y, position.Z),
                            3 => new Vec3(position.X, 2f * ceilY - position.Y, position.Z),
                            4 => new Vec3(position.X, position.Y, -2f * halfD - position.Z),
                            _ => new Vec3(position.X, position.Y, 2f * halfD - position.Z),
                        };
                        Vec3 fromMic = image - _mic.Position;
                        float reflectedGain = reflection * MathEx.Clamp(1.1f / (0.8f + fromMic.Length), 0.03f, 0.55f);
                        MixPath(dry, start, stop, fromMic, reflectedGain, 0.55f, 0.95f, direct: false);
                    }
                }

                Array.Clear(dry, start, stop - start);
            }

            internal void MixMovingAndClear(float[] dry, float startSec, float durationSec, Vec3 startPos, Vec3 endPos)
            {
                int start = MathEx.Clamp((int)(startSec * _sampleRate), 0, dry.Length - 1);
                int stop = dry.Length;
                while (stop > start && dry[stop - 1] == 0f) stop--;
                if (stop == start) return;

                if (Vec3.Distance(startPos, endPos) <= 0.02f || durationSec <= 0.02f)
                {
                    MixAndClear(dry, startSec, Vec3.Lerp(startPos, endPos, 0.5f));
                    return;
                }

                if (_cavity != null && _cavity.IsActive)
                {
                    stop = Math.Min(dry.Length, stop + _cavityTailFrames);
                    _cavity.Reset();
                    _cavity.ProcessBuffer(dry.AsSpan(start, stop - start));
                }

                float invDurSamples = 1f / Math.Max(1f, durationSec * _sampleRate);
                float lp = 0f;
                int filterTail = Math.Min((int)(0.02f * _sampleRate), 160);
                int maxEnd = Math.Min(stop + filterTail, _left.Length);
                for (int i = start; i < maxEnd; i++)
                {
                    float u = MathEx.Clamp01((i - start) * invDurSamples);
                    Vec3 pos = Vec3.Lerp(startPos, endPos, u);
                    Vec3 toSource = pos - _mic.Position;
                    float dist = Math.Max(0.25f, toSource.Length);
                    float pathDelay = MathEx.Sanitize(toSource.Length * (_sampleRate / SpeedOfSound), _left.Length);
                    if (i + (int)pathDelay >= _left.Length) continue;
                    float gain = MathEx.Clamp(1.35f / (0.65f + dist), 0.12f, 1.6f);
                    float dirFactor = 0.78f + 0.22f * Vec3.Dot(toSource.Normalized, _micForward);
                    gain *= dirFactor;
                    float alpha = MathEx.Clamp(1f - dist * 0.03f, 0.35f, 0.98f);
                    float pan = _stereo ? MathEx.Clamp(Vec3.Dot(toSource.Normalized, _micRight) * _mic.StereoWidth, -0.9f, 0.9f) : 0f;
                    float gainL = _stereo ? gain * (float)Math.Sqrt(0.5f * (1f - pan)) : gain;
                    float gainR = _stereo ? gain * (float)Math.Sqrt(0.5f * (1f + pan)) : gain;
                    float itd = _wet ? ItdSamples(pan, _sampleRate) : 0f;
                    float delayL = pathDelay + Math.Max(0f, itd);
                    float delayR = pathDelay + Math.Max(0f, -itd);
                    float input = i < stop ? dry[i] : 0f;
                    lp += alpha * (input - lp);
                    new EmissionDelay(delayL).Add(_left, i, lp * gainL);
                    if (_right != null)
                        new EmissionDelay(delayR).Add(_right, i, lp * gainR);
                    if (_wet && i < stop)
                        new EmissionDelay(pathDelay).Add(_send, i, input);
                    _lastArrivalFrame = Math.Max(_lastArrivalFrame,
                        Math.Min(_left.Length, i + (int)Math.Ceiling(Math.Max(delayL, delayR)) + 2));
                }

                Vec3 midPos = Vec3.Lerp(startPos, endPos, 0.5f);
                if (_wet)
                {
                    float halfW = Math.Max(1f, _room.Dimensions.X * 0.5f);
                    float ceilY = Math.Max(1.5f, _room.Dimensions.Y);
                    float halfD = Math.Max(1f, _room.Dimensions.Z * 0.5f);
                    float reflection = MathEx.Clamp(1f - _room.Absorption, 0.12f, 0.92f) * 0.52f;
                    for (int wall = 0; wall < 6; wall++)
                    {
                        if (wall == 2 && !_room.EnableFloor) continue;
                        Vec3 image = wall switch
                        {
                            0 => new Vec3(-2f * halfW - midPos.X, midPos.Y, midPos.Z),
                            1 => new Vec3(2f * halfW - midPos.X, midPos.Y, midPos.Z),
                            2 => new Vec3(midPos.X, -midPos.Y, midPos.Z),
                            3 => new Vec3(midPos.X, 2f * ceilY - midPos.Y, midPos.Z),
                            4 => new Vec3(midPos.X, midPos.Y, -2f * halfD - midPos.Z),
                            _ => new Vec3(midPos.X, midPos.Y, 2f * halfD - midPos.Z),
                        };
                        Vec3 fromMic = image - _mic.Position;
                        float reflectedGain = reflection * MathEx.Clamp(1.1f / (0.8f + fromMic.Length), 0.03f, 0.55f);
                        MixPath(dry, start, stop, fromMic, reflectedGain, 0.55f, 0.95f, direct: false);
                    }
                }

                Array.Clear(dry, start, stop - start);
            }

            // A two-tap delay is a moving average at a half sample (−3 dB at
            // one quarter the sample rate). Use a 4-tap Lagrange interpolation
            // here so positions do not act as different high-frequency filters.
            // The legacy single-source renderer retains its existing behavior.
            private readonly struct EmissionDelay
            {
                private readonly int _offset;
                private readonly float _w0, _w1, _w2, _w3;

                public EmissionDelay(float samples)
                {
                    int whole = (int)samples;
                    float t = samples - whole;
                    if (t == 0f || whole == 0)
                    {
                        // At distances below one sample avoid a tap before emission time.
                        _offset = whole;
                        _w0 = 1f - t;
                        _w1 = t;
                        _w2 = 0f;
                        _w3 = 0f;
                    }
                    else
                    {
                        _offset = whole - 1;
                        _w0 = -t * (t - 1f) * (t - 2f) / 6f;
                        _w1 = (t + 1f) * (t - 1f) * (t - 2f) * 0.5f;
                        _w2 = -(t + 1f) * t * (t - 2f) * 0.5f;
                        _w3 = (t + 1f) * t * (t - 1f) / 6f;
                    }
                }

                public void Add(float[] target, int frame, float value)
                {
                    int index = frame + _offset;
                    if (index < target.Length) target[index] += value * _w0;
                    if (_w1 != 0f && index + 1 < target.Length) target[index + 1] += value * _w1;
                    if (_w2 != 0f && index + 2 < target.Length) target[index + 2] += value * _w2;
                    if (_w3 != 0f && index + 3 < target.Length) target[index + 3] += value * _w3;
                }
            }

            private void MixPath(float[] dry, int start, int stop, Vec3 fromMic, float gain, float alpha, float panLimit, bool direct)
            {
                float pathDelay = MathEx.Sanitize(fromMic.Length * (_sampleRate / SpeedOfSound), _left.Length);
                if (pathDelay >= _left.Length - start) return;
                float pan = _stereo ? MathEx.Clamp(Vec3.Dot(fromMic.Normalized, _micRight) * _mic.StereoWidth, -panLimit, panLimit) : 0f;
                float gainL = _stereo ? gain * (float)Math.Sqrt(0.5f * (1f - pan)) : gain;
                float gainR = _stereo ? gain * (float)Math.Sqrt(0.5f * (1f + pan)) : gain;
                float itd = direct && _wet ? ItdSamples(pan, _sampleRate) : 0f;
                float delayL = pathDelay + Math.Max(0f, itd);
                float delayR = pathDelay + Math.Max(0f, -itd);
                var leftDelay = new EmissionDelay(delayL);
                var rightDelay = new EmissionDelay(delayR);
                var sendDelay = new EmissionDelay(pathDelay);
                float lp = 0f;
                int filterTail = Math.Min((int)(0.02f * _sampleRate), 160);
                int end = Math.Min(stop + filterTail, _left.Length - (int)pathDelay);
                for (int i = start; i < end; i++)
                {
                    float input = i < stop ? dry[i] : 0f;
                    lp += alpha * (input - lp);
                    leftDelay.Add(_left, i, lp * gainL);
                    if (_right != null)
                        rightDelay.Add(_right, i, lp * gainR);
                    if (direct && _wet && i < stop)
                        sendDelay.Add(_send, i, input);
                }

                _lastArrivalFrame = Math.Max(_lastArrivalFrame,
                    Math.Min(_left.Length, end + (int)Math.Ceiling(Math.Max(delayL, delayR)) + 1));
            }

            internal float[] Finish(out int channels)
            {
                int frames = Math.Max(_lastArrivalFrame, _dryFrames);
                if (_wet)
                {
                    float w = Math.Max(1.5f, _room.Dimensions.X);
                    float h = Math.Max(1.5f, _room.Dimensions.Y);
                    float d = Math.Max(1.5f, _room.Dimensions.Z);
                    float area = 2f * (w * h + h * d + w * d);
                    float rt60 = MathEx.Clamp(0.161f * w * h * d / Math.Max(1f, area * Math.Max(0.06f, _room.Absorption)), 0.18f, 2.8f);
                    int tailFrames = (int)((rt60 * 1.3f + 0.18f) * _sampleRate);
                    frames = Math.Min(_left.Length, Math.Max(_dryFrames, _lastArrivalFrame + tailFrames));
                    ApplyFdnReverb(_send, _left, _right, _sampleRate, rt60,
                        MathEx.Clamp(1f - _room.Absorption, 0.12f, 0.92f) * 0.36f,
                        (w + h + d) / 15f, _room.Absorption, frames);
                }

                channels = _stereo ? 2 : 1;
                float[] output = new float[frames * channels];
                if (_stereo)
                {
                    for (int i = 0; i < frames; i++)
                    {
                        output[i * 2] = _left[i];
                        output[i * 2 + 1] = _right[i];
                    }
                }
                else if (_wet)
                {
                    for (int i = 0; i < frames; i++)
                        output[i] = (_left[i] + _right[i]) * 0.5f;
                }
                else
                {
                    Array.Copy(_left, output, frames);
                }
                return output;
            }
        }

        private static void ApplyFdnReverb(
            float[] dryInput,
            float[] leftOut,
            float[] rightOut,
            int sampleRate,
            float rt60,
            float wetMix,
            float roomScale,
            float absorption,
            int frameCount = -1)
        {
            float scale = MathEx.Clamp(roomScale, 0.5f, 2.2f);
            int[] baseDelays =
            {
                Math.Max(120, (int)(0.023f * scale * sampleRate)),
                Math.Max(150, (int)(0.031f * scale * sampleRate)),
                Math.Max(190, (int)(0.041f * scale * sampleRate)),
                Math.Max(230, (int)(0.053f * scale * sampleRate))
            };

            float[][] lines = new float[4][];
            int[] idx = new int[4];
            float[] gains = new float[4];
            float[] dampState = new float[4];

            for (int c = 0; c < 4; c++)
            {
                lines[c] = new float[baseDelays[c]];
                float delaySec = (float)baseDelays[c] / sampleRate;
                // -60dB = 10^-3
                gains[c] = (float)Math.Pow(10.0, -3.0 * delaySec / Math.Max(0.15, rt60));
            }

            int dryLen = dryInput.Length;
            int outLen = frameCount >= 0 ? frameCount : leftOut.Length;
            const float norm = 0.5f; // 4x4 Hadamard 正規化係数 1/sqrt(4) = 0.5

            for (int i = 0; i < outLen; i++)
            {
                float x = i < dryLen ? dryInput[i] * 0.35f : 0f;

                float d0 = lines[0][idx[0]];
                float d1 = lines[1][idx[1]];
                float d2 = lines[2][idx[2]];
                float d3 = lines[3][idx[3]];

                // 空気・壁の高域減衰（低吸音の広い空間ほど高域残響も自然に長く伸び、吸音材が多いほど温かく早く減衰）
                float loopLp = MathEx.Lerp(0.84f, 0.42f, MathEx.Clamp01(absorption));
                dampState[0] += loopLp * (d0 - dampState[0]);
                dampState[1] += Math.Max(0.25f, loopLp - 0.03f) * (d1 - dampState[1]);
                dampState[2] += Math.Max(0.25f, loopLp - 0.06f) * (d2 - dampState[2]);
                dampState[3] += Math.Max(0.25f, loopLp - 0.09f) * (d3 - dampState[3]);

                float y0 = dampState[0] * gains[0];
                float y1 = dampState[1] * gains[1];
                float y2 = dampState[2] * gains[2];
                float y3 = dampState[3] * gains[3];

                // 4x4 Hadamard 行列
                float h0 = (y0 + y1 + y2 + y3) * norm;
                float h1 = (y0 - y1 + y2 - y3) * norm;
                float h2 = (y0 + y1 - y2 - y3) * norm;
                float h3 = (y0 - y1 - y2 + y3) * norm;

                lines[0][idx[0]] = x + h0;
                lines[1][idx[1]] = x + h1;
                lines[2][idx[2]] = x + h2;
                lines[3][idx[3]] = x + h3;

                for (int c = 0; c < 4; c++)
                {
                    idx[c]++;
                    if (idx[c] >= baseDelays[c]) idx[c] = 0;
                }

                leftOut[i] += (y0 + y2) * wetMix;
                rightOut[i] += (y1 + y3) * wetMix;
            }
        }
    }

    /// <summary>
    /// リアルタイム・ブロック単位処理用のステートフル 4x4 Hadamard FDN 残響器（GC アロケーションゼロ）。
    /// <see cref="RoomAcousticsProcessor"/> のオフライン FDN と同一の Sabine RT60・壁反射・高域減衰式を共有する。
    /// </summary>
    public sealed class RoomFdnReverbState
    {
        private readonly float[][] _lines = new float[4][];
        private readonly int[] _delays = new int[4];
        private readonly int[] _idx = new int[4];
        private readonly float[] _gains = new float[4];
        private readonly float[] _dampState = new float[4];
        private readonly float[] _loopLp = new float[4];
        private float _wetMix;
        private bool _enabled;
        private int _sampleRate;

        public bool Enabled => _enabled;
        public int SampleRate => _sampleRate;

        public RoomFdnReverbState(RoomParams room, int sampleRate)
        {
            Configure(room, sampleRate);
        }

        public void Configure(RoomParams room, int sampleRate)
        {
            _sampleRate = MathEx.Clamp(sampleRate, 8000, 192000);
            if (room == null || !room.EnableReverb)
            {
                _enabled = false;
                _wetMix = 0f;
                return;
            }

            float w = Math.Max(1.5f, room.Dimensions.X);
            float h = Math.Max(1.5f, room.Dimensions.Y);
            float d = Math.Max(1.5f, room.Dimensions.Z);
            float volume = w * h * d;
            float area = 2f * (w * h + h * d + w * d);
            float absorption = MathEx.Clamp(room.Absorption, 0.06f, 0.98f);
            float rt60 = MathEx.Clamp(0.161f * volume / Math.Max(1.0f, area * absorption), 0.18f, 2.8f);
            float wallReflect = MathEx.Clamp(1.0f - absorption, 0.12f, 0.92f);
            float scale = MathEx.Clamp((w + h + d) / 15f, 0.5f, 2.2f);

            int d0 = Math.Max(120, (int)(0.023f * scale * _sampleRate));
            int d1 = Math.Max(150, (int)(0.031f * scale * _sampleRate));
            int d2 = Math.Max(190, (int)(0.041f * scale * _sampleRate));
            int d3 = Math.Max(230, (int)(0.053f * scale * _sampleRate));
            int[] targetDelays = { d0, d1, d2, d3 };

            float baseLoopLp = MathEx.Lerp(0.84f, 0.42f, MathEx.Clamp01(absorption));
            for (int c = 0; c < 4; c++)
            {
                int len = targetDelays[c];
                if (_lines[c] == null || _lines[c].Length != len)
                {
                    _lines[c] = new float[len];
                    _idx[c] = 0;
                    _dampState[c] = 0f;
                }
                _delays[c] = len;
                float delaySec = (float)len / _sampleRate;
                _gains[c] = (float)Math.Pow(10.0, -3.0 * delaySec / Math.Max(0.15, rt60));
                _loopLp[c] = Math.Max(0.25f, baseLoopLp - c * 0.03f);
            }

            _wetMix = wallReflect * 0.36f;
            _enabled = _wetMix > 1e-4f;
        }

        /// <summary>
        /// 散布モード用の空間拡散リバーブ設定（SpatialReverbRt60Sec / Damping / WetMix）を直接適用する。
        /// </summary>
        public void ConfigureSpatial(float rt60Sec, float damping, float wetMix, int sampleRate)
        {
            _sampleRate = MathEx.Clamp(sampleRate, 8000, 192000);
            float safeWet = MathEx.Clamp01(MathEx.Sanitize(wetMix, 0f));
            if (safeWet <= 1e-4f)
            {
                _enabled = false;
                _wetMix = 0f;
                return;
            }

            float rt60 = MathEx.Clamp(MathEx.Sanitize(rt60Sec, 1.1f), 0.2f, 4.0f);
            float damp = MathEx.Clamp(MathEx.Sanitize(damping, 0.45f), 0.12f, 0.88f);
            float scale = MathEx.Clamp(0.85f + rt60 * 0.35f, 0.65f, 2.2f);

            int[] targetDelays =
            {
                Math.Max(120, (int)(0.023f * scale * _sampleRate)),
                Math.Max(150, (int)(0.031f * scale * _sampleRate)),
                Math.Max(190, (int)(0.041f * scale * _sampleRate)),
                Math.Max(230, (int)(0.053f * scale * _sampleRate))
            };

            float baseLoopLp = MathEx.Lerp(0.84f, 0.38f, damp);
            for (int c = 0; c < 4; c++)
            {
                int len = targetDelays[c];
                if (_lines[c] == null || _lines[c].Length != len)
                {
                    _lines[c] = new float[len];
                    _idx[c] = 0;
                    _dampState[c] = 0f;
                }
                _delays[c] = len;
                float delaySec = (float)len / _sampleRate;
                _gains[c] = (float)Math.Pow(10.0, -3.0 * delaySec / Math.Max(0.15, rt60));
                _loopLp[c] = Math.Max(0.22f, baseLoopLp - c * 0.03f);
            }

            _wetMix = safeWet * 0.55f;
            _enabled = true;
        }

        /// <summary>
        /// センド入力（sendInterleaved）から FDN 残響ウェット成分のみを算出し、outInterleaved へ加算する（GC ゼロ）。
        /// </summary>
        public void ProcessSendToOutput(ReadOnlySpan<float> sendInterleaved, Span<float> outInterleaved, int channels)
        {
            if (!_enabled || channels <= 0 || sendInterleaved.IsEmpty || outInterleaved.Length < sendInterleaved.Length) return;
            int frames = sendInterleaved.Length / channels;
            if (frames <= 0) return;

            float[] l0 = _lines[0], l1 = _lines[1], l2 = _lines[2], l3 = _lines[3];
            int len0 = _delays[0], len1 = _delays[1], len2 = _delays[2], len3 = _delays[3];
            int i0 = _idx[0], i1 = _idx[1], i2 = _idx[2], i3 = _idx[3];
            float g0 = _gains[0], g1 = _gains[1], g2 = _gains[2], g3 = _gains[3];
            float ds0 = _dampState[0], ds1 = _dampState[1], ds2 = _dampState[2], ds3 = _dampState[3];
            float lp0 = _loopLp[0], lp1 = _loopLp[1], lp2 = _loopLp[2], lp3 = _loopLp[3];
            float wet = _wetMix;
            const float norm = 0.5f;

            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * channels;
                float dryMono = channels == 1
                    ? sendInterleaved[baseIdx]
                    : 0.5f * (sendInterleaved[baseIdx] + sendInterleaved[baseIdx + 1]);
                float x = dryMono * 0.35f;

                float d0 = l0[i0];
                float d1 = l1[i1];
                float d2 = l2[i2];
                float d3 = l3[i3];

                ds0 += lp0 * (d0 - ds0);
                ds1 += lp1 * (d1 - ds1);
                ds2 += lp2 * (d2 - ds2);
                ds3 += lp3 * (d3 - ds3);

                float y0 = ds0 * g0;
                float y1 = ds1 * g1;
                float y2 = ds2 * g2;
                float y3 = ds3 * g3;

                float h0 = (y0 + y1 + y2 + y3) * norm;
                float h1 = (y0 - y1 + y2 - y3) * norm;
                float h2 = (y0 + y1 - y2 - y3) * norm;
                float h3 = (y0 - y1 - y2 + y3) * norm;

                l0[i0] = x + h0;
                l1[i1] = x + h1;
                l2[i2] = x + h2;
                l3[i3] = x + h3;

                if (++i0 >= len0) i0 = 0;
                if (++i1 >= len1) i1 = 0;
                if (++i2 >= len2) i2 = 0;
                if (++i3 >= len3) i3 = 0;

                float wetL = (y0 + y2) * wet;
                float wetR = (y1 + y3) * wet;
                if (channels == 1)
                {
                    outInterleaved[baseIdx] += 0.5f * (wetL + wetR);
                }
                else
                {
                    outInterleaved[baseIdx] += wetL;
                    outInterleaved[baseIdx + 1] += wetR;
                }
            }

            _idx[0] = i0; _idx[1] = i1; _idx[2] = i2; _idx[3] = i3;
            _dampState[0] = ds0; _dampState[1] = ds1; _dampState[2] = ds2; _dampState[3] = ds3;
        }

        public void Reset()
        {
            for (int c = 0; c < 4; c++)
            {
                if (_lines[c] != null) Array.Clear(_lines[c], 0, _lines[c].Length);
                _idx[c] = 0;
                _dampState[c] = 0f;
            }
        }

        /// <summary>
        /// インターリーブされたモノラルまたはステレオブロックにインプレースで FDN 残響を加算する（GC ゼロ）。
        /// </summary>
        public void ProcessBlockInPlace(Span<float> interleaved, int channels)
        {
            if (!_enabled || channels <= 0 || interleaved.IsEmpty) return;
            int frames = interleaved.Length / channels;
            if (frames <= 0) return;

            float[] l0 = _lines[0], l1 = _lines[1], l2 = _lines[2], l3 = _lines[3];
            int len0 = _delays[0], len1 = _delays[1], len2 = _delays[2], len3 = _delays[3];
            int i0 = _idx[0], i1 = _idx[1], i2 = _idx[2], i3 = _idx[3];
            float g0 = _gains[0], g1 = _gains[1], g2 = _gains[2], g3 = _gains[3];
            float ds0 = _dampState[0], ds1 = _dampState[1], ds2 = _dampState[2], ds3 = _dampState[3];
            float lp0 = _loopLp[0], lp1 = _loopLp[1], lp2 = _loopLp[2], lp3 = _loopLp[3];
            float wet = _wetMix;
            const float norm = 0.5f;

            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * channels;
                float dryMono = channels == 1
                    ? interleaved[baseIdx]
                    : 0.5f * (interleaved[baseIdx] + interleaved[baseIdx + 1]);
                float x = dryMono * 0.35f;

                float d0 = l0[i0];
                float d1 = l1[i1];
                float d2 = l2[i2];
                float d3 = l3[i3];

                ds0 += lp0 * (d0 - ds0);
                ds1 += lp1 * (d1 - ds1);
                ds2 += lp2 * (d2 - ds2);
                ds3 += lp3 * (d3 - ds3);

                float y0 = ds0 * g0;
                float y1 = ds1 * g1;
                float y2 = ds2 * g2;
                float y3 = ds3 * g3;

                float h0 = (y0 + y1 + y2 + y3) * norm;
                float h1 = (y0 - y1 + y2 - y3) * norm;
                float h2 = (y0 + y1 - y2 - y3) * norm;
                float h3 = (y0 - y1 - y2 + y3) * norm;

                l0[i0] = x + h0;
                l1[i1] = x + h1;
                l2[i2] = x + h2;
                l3[i3] = x + h3;

                if (++i0 >= len0) i0 = 0;
                if (++i1 >= len1) i1 = 0;
                if (++i2 >= len2) i2 = 0;
                if (++i3 >= len3) i3 = 0;

                float wetL = (y0 + y2) * wet;
                float wetR = (y1 + y3) * wet;
                if (channels == 1)
                {
                    interleaved[baseIdx] += 0.5f * (wetL + wetR);
                }
                else
                {
                    interleaved[baseIdx] += wetL;
                    interleaved[baseIdx + 1] += wetR;
                }
            }

            _idx[0] = i0; _idx[1] = i1; _idx[2] = i2; _idx[3] = i3;
            _dampState[0] = ds0; _dampState[1] = ds1; _dampState[2] = ds2; _dampState[3] = ds3;
        }
    }
}
