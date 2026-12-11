using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 汎用 1D 音響管・空洞共鳴フィルタ（Pure C#, GC ゼロ処理）。
    /// 往復伝播遅延ライン・サンプルレート連動管内高域吸収 LPF・開口端放射 HPF・DC ブロッカーで構成される。
    /// </summary>
    public sealed class CavityResonator
    {
        public const float SpeedOfSoundMs = 343.0f;
        public const float BypassLengthThresholdM = 0.002f;
        public const float MinActiveLengthM = 0.005f;
        public const float MaxActiveLengthM = 5.0f;

        private const float DenormalGuard = 1e-24f;
        private const float MaxFeedbackGain = 0.94f;
        private const float LoopSoftClipThreshold = 4.0f;

        private float[] _delayLine;
        private int _bufferMask;
        private int _writeIndex;

        private bool _bypass;
        private int _sampleRate;
        private float _delaySamples;
        private float _feedbackGain;
        private float _lpAlpha;
        private float _radHpAlpha;
        private float _dcAlpha;
        private float _wetMix;
        private float _apertureBrightness;
        private float _inputScale;

        private float _lpState;
        private float _radLpState;
        private float _dcLpState;

        public bool IsActive => !_bypass;
        public int SampleRate => _sampleRate;

        public CavityResonator()
        {
            _bypass = true;
            _sampleRate = 48000;
            _delayLine = Array.Empty<float>();
        }

        public CavityResonator(CavityParams cavity, int sampleRate, float resonanceSuppression = 0f)
        {
            _delayLine = Array.Empty<float>();
            Configure(cavity, sampleRate, resonanceSuppression);
        }

        /// <summary>
        /// パラメータとサンプルレートからフィルタ係数を再構成する。
        /// 遅延バッファは不足時のみ拡張し、以降の ProcessSample / ProcessBuffer は GC ゼロで動作する。
        /// </summary>
        public void Configure(CavityParams cavity, int sampleRate, float resonanceSuppression = 0f)
        {
            _sampleRate = MathEx.Clamp(sampleRate, 8000, 192000);

            if (cavity == null)
            {
                _bypass = true;
                return;
            }

            float rawLength = MathEx.Sanitize(cavity.LengthM, 0f);
            float wetMix = MathEx.Clamp01(MathEx.Sanitize(cavity.WetMix, 0.75f));
            if (rawLength <= BypassLengthThresholdM || wetMix <= 1e-4f)
            {
                _bypass = true;
                return;
            }

            float lengthM = MathEx.Clamp(rawLength, MinActiveLengthM, MaxActiveLengthM);
            float damping = MathEx.Clamp01(MathEx.Sanitize(cavity.Damping, 0.35f));
            float brightness = MathEx.Clamp01(MathEx.Sanitize(cavity.ApertureBrightness, 0.5f));
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            // 往復伝播遅延（2L / c）
            float roundTripSec = (2.0f * lengthM) / SpeedOfSoundMs;
            float delaySamples = roundTripSec * _sampleRate;
            delaySamples = MathEx.Clamp(delaySamples, 2.0f, (2.0f * MaxActiveLengthM / SpeedOfSoundMs) * _sampleRate + 4.0f);

            int requiredSize = (int)Math.Ceiling(delaySamples) + 4;
            int pow2Size = NextPowerOfTwo(Math.Max(16, requiredSize));
            if (_delayLine == null || _delayLine.Length < pow2Size)
            {
                _delayLine = new float[pow2Size];
                _bufferMask = pow2Size - 1;
                _writeIndex = 0;
                _lpState = 0f;
                _radLpState = 0f;
                _dcLpState = 0f;
            }
            else
            {
                _bufferMask = _delayLine.Length - 1;
            }

            // 共鳴抑制を統合した実効ダンピング
            float effDamping = MathEx.Clamp01(damping + (1.0f - damping) * resSup * 0.72f);

            // ループ反射ゲイン（安全上限 0.94 で発散を完全防止）
            float baseGain = MathEx.Lerp(0.92f, 0.26f, effDamping) * MathEx.Lerp(1.0f, 0.68f, resSup);
            _feedbackGain = MathEx.Clamp(baseGain, 0.05f, MaxFeedbackGain);

            // 管内高域吸収 LPF カットオフ（長い管・高ダンピングほど低く、開口明るさで若干上昇）
            float lengthAtten = MathEx.Clamp((float)Math.Pow(0.25 / Math.Max(0.02, lengthM), 0.16), 0.55f, 1.35f);
            float lpBaseHz = MathEx.Lerp(12500f, 1100f, effDamping) * lengthAtten * MathEx.Lerp(0.85f, 1.25f, brightness);
            float lpCutoffHz = MathEx.Clamp(lpBaseHz, 120f, _sampleRate * 0.42f);
            _lpAlpha = ComputeOnePoleAlpha(lpCutoffHz, _sampleRate);

            // 開口端放射 HPF カットオフ（サンプルレートおよび空洞スケール連動：小型空洞ほど低中域放射効率が下がる）
            float apertureScale = MathEx.Clamp((float)Math.Pow(0.25 / Math.Max(0.025, lengthM), 0.35), 0.65f, 1.85f);
            float radHpHz = MathEx.Clamp(MathEx.Lerp(160f, 1450f, brightness) * apertureScale, 40f, _sampleRate * 0.35f);
            _radHpAlpha = ComputeOnePoleAlpha(radHpHz, _sampleRate);

            // ループ内 DC ブロッカー（20Hz、サンプルレート連動）
            _dcAlpha = ComputeOnePoleAlpha(20f, _sampleRate);

            _delaySamples = delaySamples;
            _wetMix = wetMix;
            _apertureBrightness = brightness;
            // コム共振ループの理論 RMS エネルギーゲイン 1/sqrt(1-g^2) に基づく正規化（小口径・低 wetMix 時の箱鳴り肥大を防止）
            float rmsNorm = (float)Math.Sqrt(Math.Max(0.08f, 1.0f - _feedbackGain * _feedbackGain));
            _inputScale = MathEx.Clamp(rmsNorm * 0.86f, 0.24f, 0.88f);
            _bypass = false;
        }

        public void Reset()
        {
            if (_delayLine != null && _delayLine.Length > 0)
            {
                Array.Clear(_delayLine, 0, _delayLine.Length);
            }
            _writeIndex = 0;
            _lpState = 0f;
            _radLpState = 0f;
            _dcLpState = 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ProcessSample(float input)
        {
            if (_bypass) return MathEx.IsFinite(input) ? input : 0f;

            float x = MathEx.IsFinite(input) ? input : 0f;
            if (Math.Abs(x) < DenormalGuard) x = 0f;

            int mask = _bufferMask;
            float[] line = _delayLine;

            // 小数遅延の線形補間読み出し
            float readPos = _writeIndex - _delaySamples;
            int idx0 = ((int)Math.Floor(readPos)) & mask;
            int idx1 = (idx0 + 1) & mask;
            float frac = readPos - (float)Math.Floor(readPos);
            float delayed = line[idx0] + (line[idx1] - line[idx0]) * frac;

            // 管内高域吸収 LPF
            _lpState += _lpAlpha * (delayed - _lpState);
            if (Math.Abs(_lpState) < DenormalGuard) _lpState = 0f;

            // DC ブロッカー
            _dcLpState += _dcAlpha * (_lpState - _dcLpState);
            if (Math.Abs(_dcLpState) < DenormalGuard) _dcLpState = 0f;
            float loopFiltered = _lpState - _dcLpState;

            // 開口端での圧力位相反転フィードバック（1/4 波長共鳴基調）
            float fb = -loopFiltered * _feedbackGain;
            float writeVal = x * _inputScale + fb;

            // 発散・NaN 完全防止のソフトクランプ
            if (!MathEx.IsFinite(writeVal))
            {
                writeVal = 0f;
                _lpState = 0f;
                _radLpState = 0f;
                _dcLpState = 0f;
            }
            else
            {
                float absW = Math.Abs(writeVal);
                if (absW > LoopSoftClipThreshold)
                {
                    float sign = writeVal >= 0f ? 1f : -1f;
                    writeVal = sign * (LoopSoftClipThreshold + (float)Math.Tanh((absW - LoopSoftClipThreshold) * 0.5f));
                }
                else if (absW < DenormalGuard)
                {
                    writeVal = 0f;
                }
            }

            line[_writeIndex] = writeVal;
            _writeIndex = (_writeIndex + 1) & mask;

            // 開口端放射 HPF（高域が外へ放射される物理特性）
            float tubeOut = writeVal;
            _radLpState += _radHpAlpha * (tubeOut - _radLpState);
            if (Math.Abs(_radLpState) < DenormalGuard) _radLpState = 0f;
            float radiatedHp = tubeOut - _radLpState;

            // 管内共鳴と開口端放射の正規化ブレンド（合計重み 1.0 を維持）
            float wet = tubeOut * MathEx.Lerp(0.62f, 0.26f, _apertureBrightness)
                      + radiatedHp * MathEx.Lerp(0.38f, 0.74f, _apertureBrightness);

            float output = x * (1.0f - _wetMix) + wet * _wetMix;
            return MathEx.IsFinite(output) ? output : 0f;
        }

        public void ProcessBuffer(float[] buffer)
        {
            if (_bypass || buffer == null || buffer.Length == 0) return;
            ProcessBuffer(buffer.AsSpan());
        }

        public void ProcessBuffer(Span<float> buffer)
        {
            if (_bypass || buffer.IsEmpty) return;

            for (int i = 0; i < buffer.Length; i++)
            {
                buffer[i] = ProcessSample(buffer[i]);
            }
        }

        /// <summary>
        /// モノラルバッファに対してインプレースで空洞共鳴を適用するヘルパー。
        /// </summary>
        public static void ApplyInPlace(float[] monoBuffer, int sampleRate, CavityParams cavity, float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0 || cavity == null) return;
            if (MathEx.Sanitize(cavity.LengthM, 0f) <= BypassLengthThresholdM) return;

            var resonator = new CavityResonator(cavity, sampleRate, resonanceSuppression);
            if (!resonator.IsActive) return;
            resonator.ProcessBuffer(monoBuffer);
        }

        /// <summary>
        /// 空洞共鳴の -60dB 減衰余韻時間 [秒] を見積もる（バイパス時は 0）。
        /// </summary>
        public static float EstimateTailSec(CavityParams cavity, float resonanceSuppression = 0f)
        {
            if (cavity == null) return 0f;
            float rawLength = MathEx.Sanitize(cavity.LengthM, 0f);
            float wetMix = MathEx.Clamp01(MathEx.Sanitize(cavity.WetMix, 0.75f));
            if (rawLength <= BypassLengthThresholdM || wetMix <= 1e-4f) return 0f;

            float lengthM = MathEx.Clamp(rawLength, MinActiveLengthM, MaxActiveLengthM);
            float damping = MathEx.Clamp01(MathEx.Sanitize(cavity.Damping, 0.35f));
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            float effDamping = MathEx.Clamp01(damping + (1.0f - damping) * resSup * 0.72f);
            float gain = MathEx.Clamp(MathEx.Lerp(0.92f, 0.26f, effDamping) * MathEx.Lerp(1.0f, 0.68f, resSup), 0.05f, MaxFeedbackGain);
            float roundTripSec = (2.0f * lengthM) / SpeedOfSoundMs;

            double logG = Math.Log10(gain);
            if (logG >= -1e-6) return 0.5f;
            float rt60 = (float)(-3.0 * roundTripSec / logG);
            return MathEx.Clamp(rt60, 0.02f, 2.5f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ComputeOnePoleAlpha(float cutoffHz, int sampleRate)
        {
            double alpha = 1.0 - Math.Exp(-2.0 * Math.PI * cutoffHz / Math.Max(1, sampleRate));
            return MathEx.Clamp((float)alpha, 1e-5f, 0.9999f);
        }

        private static int NextPowerOfTwo(int value)
        {
            int n = 1;
            while (n < value && n < (1 << 24))
                n <<= 1;
            return n;
        }
    }
}
