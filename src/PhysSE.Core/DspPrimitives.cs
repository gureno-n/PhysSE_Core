using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// Core 物理シンセサイザー群が共有するゼロ GC の基本 DSP プリミティブ。
    /// TPT State-Variable Filter (SVF)、1次IIR係数計算、6段ピンクノイズフィルタを一元化する。
    /// </summary>
    internal static class DspPrimitives
    {
        internal const float DenormalGuard = 1e-24f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float ComputeOnePoleAlpha(float cutoffHz, int sampleRate)
        {
            double alpha = 1.0 - Math.Exp(-2.0 * Math.PI * cutoffHz / Math.Max(1, sampleRate));
            return MathEx.Clamp((float)alpha, 1e-5f, 0.9999f);
        }
    }

    /// <summary>
    /// 時間変化・高Q対応の Topology-Preserving Transform (TPT) State-Variable Filter。
    /// </summary>
    internal struct SvfFilter
    {
        private float _a1;
        private float _a2;
        private float _a3;
        private float _k;
        private float _bpNoiseNorm;
        private float _ic1eq;
        private float _ic2eq;

        public void SetCoefficients(float cutoffHz, float q, int sampleRate)
        {
            float safeFc = MathEx.Clamp(cutoffHz, 20f, sampleRate * 0.44f);
            float safeQ = MathEx.Clamp(q, 0.35f, 36.0f);
            float g = (float)Math.Tan(Math.PI * safeFc / sampleRate);
            _k = 1.0f / safeQ;
            _a1 = 1.0f / (1.0f + g * (g + _k));
            _a2 = g * _a1;
            _a3 = g * _a2;
            // 離散 TPT SVF の v1 出力の単位白色雑音分散は厳密に a2 / k = a2 * Q
            _bpNoiseNorm = 1.0f / (float)Math.Sqrt(Math.Max(1e-6f, _a2 * safeQ));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ProcessLowPass(float x)
        {
            if (!MathEx.IsFinite(x)) x = 0f;
            float v3 = x - _ic2eq;
            float v1 = _a1 * _ic1eq + _a2 * v3;
            float v2 = _ic2eq + _a2 * _ic1eq + _a3 * v3;
            _ic1eq = 2.0f * v1 - _ic1eq;
            _ic2eq = 2.0f * v2 - _ic2eq;
            if (!MathEx.IsFinite(v2) || !MathEx.IsFinite(_ic1eq) || !MathEx.IsFinite(_ic2eq))
            {
                _ic1eq = 0f;
                _ic2eq = 0f;
                return 0f;
            }
            if (Math.Abs(_ic1eq) < DspPrimitives.DenormalGuard) _ic1eq = 0f;
            if (Math.Abs(_ic2eq) < DspPrimitives.DenormalGuard) _ic2eq = 0f;
            return v2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ProcessBandPass(float x)
        {
            if (!MathEx.IsFinite(x)) x = 0f;
            float v3 = x - _ic2eq;
            float v1 = _a1 * _ic1eq + _a2 * v3;
            float v2 = _ic2eq + _a2 * _ic1eq + _a3 * v3;
            _ic1eq = 2.0f * v1 - _ic1eq;
            _ic2eq = 2.0f * v2 - _ic2eq;
            if (!MathEx.IsFinite(v1) || !MathEx.IsFinite(_ic1eq) || !MathEx.IsFinite(_ic2eq))
            {
                _ic1eq = 0f;
                _ic2eq = 0f;
                return 0f;
            }
            if (Math.Abs(_ic1eq) < DspPrimitives.DenormalGuard) _ic1eq = 0f;
            if (Math.Abs(_ic2eq) < DspPrimitives.DenormalGuard) _ic2eq = 0f;
            return v1;
        }

        /// <summary>
        /// 共振中心周波数でピークゲイン 1.0 (0 dB) となる正規化バンドパス出力 (k * v1)。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ProcessBandPassUnity(float x)
        {
            return ProcessBandPass(x) * _k;
        }

        /// <summary>
        /// 単位分散ホワイトノイズ入力に対し、中心周波数・Q・サンプルレートに依存せず
        /// 出力 RMS が一定 (1.0) となる等エネルギー正規化バンドパス出力。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ProcessBandPassNoiseNorm(float x)
        {
            return ProcessBandPass(x) * _bpNoiseNorm;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ProcessHighPass(float x)
        {
            if (!MathEx.IsFinite(x)) x = 0f;
            float v3 = x - _ic2eq;
            float v1 = _a1 * _ic1eq + _a2 * v3;
            float v2 = _ic2eq + _a2 * _ic1eq + _a3 * v3;
            _ic1eq = 2.0f * v1 - _ic1eq;
            _ic2eq = 2.0f * v2 - _ic2eq;
            float hp = x - _k * v1 - v2;
            if (!MathEx.IsFinite(hp) || !MathEx.IsFinite(_ic1eq) || !MathEx.IsFinite(_ic2eq))
            {
                _ic1eq = 0f;
                _ic2eq = 0f;
                return 0f;
            }
            if (Math.Abs(_ic1eq) < DspPrimitives.DenormalGuard) _ic1eq = 0f;
            if (Math.Abs(_ic2eq) < DspPrimitives.DenormalGuard) _ic2eq = 0f;
            return hp;
        }
    }

    /// <summary>
    /// Paul Kellet 6段 IIR ピンクノイズ成形フィルタ（-3dB/oct 滑らか傾斜）。
    /// </summary>
    internal struct PinkNoiseFilter
    {
        private float _b0, _b1, _b2, _b3, _b4, _b5, _b6;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Process(float white)
        {
            _b0 = 0.99886f * _b0 + white * 0.0555179f;
            _b1 = 0.99332f * _b1 + white * 0.0750759f;
            _b2 = 0.96900f * _b2 + white * 0.1538520f;
            _b3 = 0.86650f * _b3 + white * 0.3104856f;
            _b4 = 0.55000f * _b4 + white * 0.5329522f;
            _b5 = -0.7616f * _b5 - white * 0.0168980f;

            float pink = _b0 + _b1 + _b2 + _b3 + _b4 + _b5 + _b6 + white * 0.5362f;
            _b6 = white * 0.115926f;

            if (Math.Abs(_b0) < DspPrimitives.DenormalGuard) _b0 = 0f;
            if (Math.Abs(_b1) < DspPrimitives.DenormalGuard) _b1 = 0f;
            if (Math.Abs(_b2) < DspPrimitives.DenormalGuard) _b2 = 0f;
            if (Math.Abs(_b3) < DspPrimitives.DenormalGuard) _b3 = 0f;
            if (Math.Abs(_b4) < DspPrimitives.DenormalGuard) _b4 = 0f;
            if (Math.Abs(_b5) < DspPrimitives.DenormalGuard) _b5 = 0f;

            float outVal = pink * 0.11f;
            return MathEx.IsFinite(outVal) ? outVal : 0f;
        }
    }
}
