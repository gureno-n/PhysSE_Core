using System;
using static PhysSE.Core.InverseEnclosureSynthesizer;

namespace PhysSE.Core
{
    internal static class InverseSheetSynthesizer
    {
        private const float Pi = (float)Math.PI;
        private const float PressureScale = InverseEnergyGain.ReferencePressureScale;

        internal static void SynthesizeSheetDeformationEvent(float[] target, int sr, InverseSheetDeformationEvent sh, float durationSec, int seed)
        {
            float span = Math.Max(0f, MathEx.Sanitize(sh.DurationSec));
            if (span <= 0f || target.Length == 0) return;
            int localCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(sh.StartTimeSec, span, 0.25f, durationSec, sr);
            if (localCount <= 0) return;
            var local = new float[localCount];
            int active = (int)Math.Min(local.Length, Math.Ceiling((double)span * sr));
            float por = MathEx.Clamp01(MathEx.Sanitize(sh.Porosity));
            float visco = MathEx.Clamp01(MathEx.Sanitize(sh.ViscoelasticLoss));
            float stiff = MathEx.Clamp01(MathEx.Sanitize(sh.Stiffness01));
            float thick = MathEx.Clamp01(MathEx.Sanitize(sh.ThicknessM) / 0.002f);
            float resSup = MathEx.Clamp(0.45f + 0.50f * por, 0.35f, 0.95f);
            var paper = sh.DerivedPaperParams;
            if (paper != null && (paper.FrictionMix > 1e-4f || paper.SnapMix > 1e-4f || paper.FlutterMix > 1e-4f))
            {
                var bendBuf = new float[active];
                PaperSheetSynthesizer.Synthesize(bendBuf, sr, paper, unchecked(seed + 17), resSup);
                var lp = new SvfFilter(); lp.SetCoefficients(MathEx.Lerp(7500f, 3200f, por), 0.707f, sr);
                float gain = 0.42f * (float)Math.Sqrt(Math.Max(0f, MathEx.Sanitize(sh.AreaM2)) / 0.045f) * (1f - 0.5f * por);
                bool bucklingDominant = sh.BucklingSnapTimesSec.Count >= 3;
                var bendHp = new SvfFilter(); bendHp.SetCoefficients(260f, 0.707f, sr);
                var tensionMode = new SvfFilter();
                float tensionMix = 0f;
                if (sh.InPlaneTensionNPerM > 1e-4f)
                {
                    tensionMode.SetCoefficients(MathEx.Clamp(sh.FlexFreqHz * 2.4f, 65f, Math.Min(4800f, sr * 0.35f)),
                        MathEx.Lerp(1.2f, 4.2f, MathEx.Clamp01(sh.InPlaneTensionNPerM / 600f)), sr);
                    tensionMix = MathEx.Clamp01(sh.InPlaneTensionNPerM / 450f) * 0.55f;
                }
                if (bucklingDominant) gain *= 0.28f;
                for (int i = 0; i < active; i++)
                {
                    float bend = por > 0.55f ? lp.ProcessLowPass(bendBuf[i]) : bendBuf[i];
                    if (sh.InPlaneTensionNPerM > 1e-4f)
                        bend = bend * (1f - 0.18f * tensionMix) + tensionMode.ProcessBandPassUnity(bend) * (0.45f * tensionMix);
                    local[i] += gain * (bucklingDominant ? bendHp.ProcessHighPass(bend) : bend);
                }
            }
            var rng = new DeterministicRng(unchecked(seed + 37));
            for (int k = 0; k < sh.BucklingSnapTimesSec.Count; k++)
            {
                if (k >= sh.BucklingSnapEnergiesJ.Count) break;
                float time = sh.BucklingSnapTimesSec[k] - sh.StartTimeSec;
                if (!MathEx.IsFinite(time) || time < 0f || time >= span) continue;
                float energy = Math.Max(0f, MathEx.Sanitize(sh.BucklingSnapEnergiesJ[k]));
                float thickness = Math.Max(1e-7f, MathEx.Sanitize(sh.ThicknessM));
                float patch = (float)Math.Sqrt(Math.Max(1e-6f, thickness * Math.Max(0f, sh.LengthM)));
                float eGpa = sh.BendingModulusGpa > 0f ? sh.BendingModulusGpa : (sh.SheetPart != null ? sh.SheetPart.MaterialDef.YoungsModulusGpa : 2.0f);
                float density = sh.SheetPart != null ? Math.Max(1f, sh.SheetPart.MaterialDef.DensityKgM3) : 900f;
                float waveSpeed = (float)Math.Sqrt(Math.Max(1f, eGpa * 1e9) / density);
                float hz = MathEx.Clamp(0.42f * waveSpeed * thickness / (patch * patch), 250f, 9000f);
                float tau = MathEx.Clamp(sh.SnapPulseWidthSec * 0.14f, 0.00035f, 0.0028f);
                float gain = MathEx.Clamp(0.095f * (float)Math.Sqrt(2f * energy / Math.Max(0.0003f, tau)) / (1f + 2.5f * visco), 0.04f, 0.85f);
                int chains = 2 + (int)(rng.NextFloat() * 3f);
                for (int chain = 0; chain <= chains; chain++)
                {
                    float delay = chain == 0 ? 0f : MathEx.Lerp(0.0015f, 0.014f, chain / (float)chains);
                    int start = Start(time + delay, sr, local.Length);
                    var hp = new SvfFilter(); hp.SetCoefficients(0.65f * hz, 0.707f, sr);
                    var lp = new SvfFilter(); lp.SetCoefficients(Math.Min(sr * 0.4f, Math.Min(11500f, 3.8f * hz)), 0.707f, sr);
                    var air = new SvfFilter(); air.SetCoefficients(MathEx.Lerp(420f, 1200f, rng.NextFloat()), 0.72f, sr);
                    var dipole = new SvfFilter(); dipole.SetCoefficients(260f, 0.707f, sr);
                    float amplitude = chain == 0 ? 1f : MathEx.Lerp(0.15f, 0.42f, rng.NextFloat());
                    int count = Math.Min(local.Length - start, (int)(0.022f * sr));
                    for (int i = 0; i < count; i++)
                    {
                        float t = i / (float)sr;
                        float force = t < tau ? (float)Math.Sin(2f * Pi * t / tau) : 0f;
                        float noise = (rng.NextFloat() * 2f - 1f) * (float)Math.Exp(-t / Math.Min(0.001f, tau));
                        float crack = lp.ProcessLowPass(hp.ProcessHighPass(force + noise));
                        float breath = dipole.ProcessHighPass(air.ProcessBandPassUnity(force));
                        local[start + i] += MathEx.Sanitize(gain * amplitude * (crack + 0.08f * breath));
                    }
                }
            }
            if (sh.SlidingSpeedMs > 1e-4f && sh.SheetPart != null)
            {
                var a = sh.SheetPart.EquivalentBody.Clone();
                var b = (sh.ContactPart ?? sh.SheetPart).EquivalentBody.Clone();
                b.IsStatic = true;
                var friction = new float[local.Length];
                var ev = new FrictionEvent(0f, span, sh.StartPositionM, sh.EndPositionM,
                    sh.SlidingSpeedMs, sh.SlidingSpeedMs, Math.Max(0f, sh.NormalContactForceN) / 12f);
                FrictionSynthesizer.SynthesizeFriction(friction, sr, ev, a, b, unchecked(seed + 41), resSup, 0.55f);
                bool fibers = por > 0.55f && stiff < 0.35f;
                var yarn = new PourResonator(); var silk = new PourResonator();
                var fiberHp = new SvfFilter(); fiberHp.SetCoefficients(950f, 0.707f, sr);
                float pitch = MathEx.Clamp(0.00028f + 0.00065f * (1f - sh.Roughness), 0.00022f, 0.00095f);
                var pink = new PinkNoiseFilter();
                var hp = new SvfFilter(); hp.SetCoefficients(MathEx.Lerp(2400f, 1200f, thick), 0.707f, sr);
                var lp = new SvfFilter(); lp.SetCoefficients(MathEx.Lerp(6800f, 3800f, visco), 0.707f, sr);
                var flutter = new SvfFilter(); flutter.SetCoefficients(MathEx.Clamp(sh.FlexFreqHz, 45f, 450f), 0.55f, sr);
                float gain = PressureScale * Math.Max(0f, MathEx.Sanitize(sh.SlidingSpeedMs))
                    * Math.Max(0f, MathEx.Sanitize(sh.NormalContactForceN)) * por * 0.12f;
                float handHz = MathEx.Lerp(3f, 9f, MathEx.Clamp01(sh.SlidingSpeedMs));
                for (int i = 0; i < local.Length; i++)
                {
                    float strokePhase = (i / (float)sr * MathEx.Lerp(1.4f, 2.8f, MathEx.Clamp01(sh.SlidingSpeedMs))) % 1f;
                    float stroke = strokePhase < 0.22f ? 0f : (float)Math.Pow(Math.Sin(Pi * (strokePhase - 0.22f) / 0.78f), 2.0);
                    stroke *= 0.8f + 0.2f * (float)Math.Sin(2f * Pi * 0.73f * i / sr);
                    local[i] += friction[i] * PressureScale * (fibers ? 0.12f * stroke : 1f);
                    if (fibers && i < active)
                    {
                        float hz = MathEx.Clamp(sh.SlidingSpeedMs * stroke / pitch, 1400f, 5200f);
                        yarn.Ramp(hz, hz, 0.72f, 0.72f, 1, sr);
                        silk.Ramp(hz * 1.9f, hz * 1.9f, 0.85f, 0.85f, 1, sr);
                        float source = fiberHp.ProcessHighPass(rng.NextFloat() * 2f - 1f);
                        local[i] += 0.42f * (float)Math.Sqrt(Math.Max(0f, sh.NormalContactForceN) / 12f)
                            * stroke * EventFade(i, active, sr, 0.025f, 0.04f)
                            * (yarn.Process(source) + 0.24f * silk.Process(source));
                        continue;
                    }
                    if (por <= 0.35f || i >= active) continue;
                    float noise = pink.Process(rng.NextFloat() * 2f - 1f);
                    float modulation = 0.7f + 0.3f * (float)Math.Sin(2f * Pi * handHz * i / sr);
                    float env = EventFade(i, active, sr, 0.025f, 0.04f);
                    local[i] += gain * env * modulation * (lp.ProcessLowPass(hp.ProcessHighPass(noise)) + 0.18f * flutter.ProcessBandPassUnity(noise));
                }
            }
            if (sh.TearSeverity > 1e-4f)
            {
                var tearBuf = new float[active];
                float severity = MathEx.Clamp01(MathEx.Sanitize(sh.TearSeverity));
                float tempo = MathEx.Clamp(0.46f / Math.Max(0.20f, sh.DurationSec), 0.35f, 2.2f);
                float force = MathEx.Clamp(severity * (0.4f + 1.2f * thick + 0.6f * stiff), 0.2f, 2.2f);
                float crisp = MathEx.Clamp01(stiff * (1f - 0.5f * por) + 0.2f * (1f - thick));
                PaperSheetSynthesizer.SynthesizePaperTear(tearBuf, sr, tempo, force, crisp, unchecked(seed + 53));
                var lp = new SvfFilter(); lp.SetCoefficients(MathEx.Lerp(11000f, 4200f, por), 0.707f, sr);
                for (int i = 0; i < active; i++) local[i] += 0.45f * severity * (por > 0.50f ? lp.ProcessLowPass(tearBuf[i]) : tearBuf[i]);
            }
            AddPhysicalLocal(target, local, sr, sh.StartTimeSec);
        }
    }
}
