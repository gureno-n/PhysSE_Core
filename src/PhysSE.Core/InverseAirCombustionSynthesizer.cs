using System;
using static PhysSE.Core.InverseEnclosureSynthesizer;

namespace PhysSE.Core
{
    internal static class InverseAirCombustionSynthesizer
    {
        private const float Pi = (float)Math.PI;

        internal static float SumEnergy(System.Collections.Generic.List<float> energies)
        {
            float sum = 0f;
            foreach (float energy in energies) sum += Math.Max(0f, energy);
            return sum;
        }

        internal static float MeanAirSpeed(InverseAirflowEvent ev) =>
            0.5f * (Math.Max(0f, ev.FlowSpeedStartMs) + Math.Max(0f, ev.FlowSpeedEndMs));


        internal static void SynthesizeAirflowEvent(float[] target, int sr, InverseAirflowEvent af, float durationSec, int seed)
        {
            float vMean = MeanAirSpeed(af);
            float gain = InverseEnergyGain.ComputeAirflowGain(vMean);
            gain *= MathEx.Clamp(af.EffectiveIncidenceFactor > 0f ? af.EffectiveIncidenceFactor : 1f, 0.5f, 1.2f);
            if (gain <= 0f) return;
            int len = InverseEnergyGain.ComputeBoundedLocalSampleCount(af.StartTimeSec, af.DurationSec, 0.05f, durationSec, sr);
            if (len <= 0) return;
            var local = new float[len];
            AirWindSynthesizer.Synthesize(local, sr, af.DerivedAirWindParams, unchecked(seed + 211), 0f);
            Sanitize(local);
            if (af.CavityPart != null && af.CavityLengthM > CavityResonator.BypassLengthThresholdM)
            {
                CavityResonator.ApplyInPlace(local, sr, new CavityParams
                {
                    LengthM = af.CavityLengthM, Damping = 0.24f, ApertureBrightness = 0.58f,
                    WetMix = MathEx.Sanitize(af.CavityWetMix)
                }, 0f);
                float lockExcess = Math.Max(0f, MathEx.Sanitize(af.CavityLockInGain) - 1f) * af.EffectiveIncidenceFactor;
                if (lockExcess > 0.01f)
                {
                    var column = new SvfFilter();
                    column.SetCoefficients(MathEx.Sanitize(af.CavityFreqHz), 3.6f, sr);
                    for (int i = 0; i < len; i++)
                    {
                        float source = MathEx.Sanitize(local[i]);
                        float resonance = MathEx.Sanitize(column.ProcessBandPassUnity(source));
                        local[i] = MathEx.Sanitize(source + resonance * lockExcess * 0.22f);
                    }
                }
            }

            int start = Start(af.StartTimeSec, sr, target.Length);
            int count = Math.Min(len, target.Length - start);
            for (int i = 0; i < count; i++)
                target[start + i] = MathEx.Sanitize(target[start + i]
                    + MathEx.Sanitize(local[i]) * gain * EventFade(i, count, sr, 0.012f, 0.012f));
        }

        internal static void SynthesizeCombustionEvent(float[] target, int sr, InverseCombustionEvent cb, float durationSec, int seed)
        {
            float gain = InverseEnergyGain.ComputeCombustionGain(cb.IsSingleShot, cb.ReleaseEnergyJ, cb.HeatReleaseRateW);
            if (gain <= 0f) return;
            int len = InverseEnergyGain.ComputeBoundedLocalSampleCount(cb.StartTimeSec, cb.DurationSec, 0.12f, durationSec, sr);
            if (len <= 0) return;
            var local = new float[len];
            PhenomenonId phen = cb.IsPressureBurst ? PhenomenonId.BalloonBurst : PhenomenonId.FlameCombustion;
            CombustionSynthesizer.Synthesize(local, sr, phen, cb.DerivedCombustionParams, unchecked(seed + 307), 0f);
            Sanitize(local);
            if (cb.EnclosurePart != null && cb.CavityLengthM > CavityResonator.BypassLengthThresholdM)
            {
                bool exciteWalls = cb.IsSingleShot && cb.EnclosurePart.IsHollow;
                float[] drive = exciteWalls ? (float[])local.Clone() : null;
                float coupling = MathEx.Sanitize(cb.EnclosureCouplingGain);
                CavityResonator.ApplyInPlace(local, sr, new CavityParams
                {
                    LengthM = cb.CavityLengthM, Damping = 0.34f, ApertureBrightness = 0.55f,
                    WetMix = MathEx.Clamp(coupling, 0.15f, 0.65f)
                }, 0f);
                if (drive != null)
                {
                    var xy = new SvfFilter(); var xz = new SvfFilter();
                    xy.SetCoefficients(MathEx.Sanitize(cb.EnclosurePart.PanelFreqXyHz), 1.8f, sr);
                    xz.SetCoefficients(MathEx.Sanitize(cb.EnclosurePart.PanelFreqXzHz), 1.6f, sr);
                    for (int i = 0; i < len; i++)
                    {
                        // Stable low-Q modes decay naturally after the pressure pulse.
                        float response = MathEx.Sanitize(xy.ProcessBandPassUnity(drive[i])
                            + 0.5f * xz.ProcessBandPassUnity(drive[i]));
                        local[i] = MathEx.Sanitize(local[i] + response * MathEx.Clamp01(coupling) * 0.18f);
                    }
                }
            }
            if (!cb.IsSingleShot && cb.DerivedCombustionParams != null && cb.DerivedCombustionParams.Regularity < 0.45f)
            {
                for (int i = 0; i < len; i++) local[i] *= 1.45f;
                var rng = new DeterministicRng(unchecked(seed + 331));
                float mix = MathEx.Clamp01(cb.DerivedCombustionParams.CrackleMix);
                float rate = MathEx.Lerp(12f, 28f, mix);
                float powerCrackleScale = cb.HeatReleaseRateW > 0f ? MathEx.Clamp((float)Math.Pow(cb.HeatReleaseRateW / 180f, 0.28), 0.02f, 1.15f) : 1f;
                int active = Math.Min(len, Math.Max(0, (int)(cb.DurationSec * sr)));
                for (int i = 0; i < active; i++)
                {
                    if (rng.NextFloat() >= 1f - (float)Math.Exp(-rate / sr)) continue;
                    float life = MathEx.Lerp(0.0004f, 0.0018f, rng.NextFloat());
                    float hz = MathEx.Lerp(2500f, 7500f, rng.NextFloat());
                    float amplitude = 0.62f * mix * powerCrackleScale * MathEx.Lerp(0.12f, 0.75f, rng.NextFloat());
                    var hp = new SvfFilter(); hp.SetCoefficients(2500f, 0.707f, sr);
                    var bp = new SvfFilter(); bp.SetCoefficients(Math.Min(sr * 0.4f, hz), 0.85f, sr);
                    int count = Math.Min(len - i, (int)(0.006f * sr));
                    for (int j = 0; j < count; j++)
                    {
                        float t = j / (float)sr;
                        float source = t < life ? (rng.NextFloat() * 2f - 1f) * (float)Math.Sin(Pi * t / life) : 0f;
                        local[i + j] += amplitude * bp.ProcessBandPassUnity(hp.ProcessHighPass(source))
                            * (float)Math.Exp(-t / life) * EventFade(i + j, active, sr, 0.01f, 0.02f);
                    }
                }
            }

            int start = Start(cb.StartTimeSec, sr, target.Length);
            for (int i = 0; i < len && start + i < target.Length; i++)
                target[start + i] = MathEx.Sanitize(target[start + i] + MathEx.Sanitize(local[i]) * gain);
            if (!cb.IsSingleShot && cb.OverpressurePa > 1e-4f)
            {
                float pressureGain = MathEx.Clamp01(cb.OverpressurePa / 120f) * 0.22f;
                float alpha = DspPrimitives.ComputeOnePoleAlpha(900f, sr), pressure = 0f;
                int count = Math.Min(len, (int)Math.Ceiling(0.020 * sr));
                for (int i = 0; i < count && start + i < target.Length; i++)
                {
                    float u = i / (0.020f * sr);
                    float wave = (float)Math.Sin(2f * Pi * u) * (float)Math.Exp(-4f * u);
                    pressure += alpha * (wave - pressure);
                    float taper = MathEx.Clamp01((1f - u) / 0.15f);
                    target[start + i] = MathEx.Sanitize(target[start + i] + pressureGain * pressure * taper);
                }
            }
        }

    }
}
