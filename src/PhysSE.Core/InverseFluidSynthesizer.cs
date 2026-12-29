using System;
using static PhysSE.Core.InverseEnclosureSynthesizer;

namespace PhysSE.Core
{
    internal static class InverseFluidSynthesizer
    {
        private const float Pi = (float)Math.PI;

        internal static void SynthesizeFluidPourEvent(float[] target, int sr, InverseFluidPourEvent fp, float durationSec, int seed)
        {
            float power = InverseEnergyGain.ComputeFluidJetPowerW(fp.VolumeFlowRateM3PerSec, fp.JetSpeedMs);
            float gain = InverseEnergyGain.ComputeFluidPourGain(power);
            if (gain <= 0f) return;
            float span = Math.Max(0f, MathEx.Sanitize(fp.DurationSec));
            if (span <= 0f || target.Length == 0 || fp.DerivedFlowParams == null) return;
            int localCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(fp.StartTimeSec, span, 0.25f, durationSec, sr);
            if (localCount <= 0) return;
            var local = new float[localCount];
            int active = (int)Math.Min(local.Length, Math.Ceiling((double)span * sr));
            var flowBuf = new float[local.Length];
            FlowingWaterSynthesizer.Synthesize(flowBuf, sr, fp.DerivedFlowParams, unchecked(seed + 29), 0f);

            if (fp.ContainerPart == null)
            {
                for (int i = 0; i < active; i++) local[i] = gain * flowBuf[i] * EventFade(i, active, sr, 0.035f, 0.055f);
                AddPhysicalLocal(target, local, sr, fp.StartTimeSec);
                return;
            }
            float inH = Math.Max(0.001f, MathEx.Sanitize(fp.ContainerInnerHeightM));
            float inR = Math.Max(0.001f, MathEx.Sanitize(fp.ContainerInnerRadiusM));
            float openR = Math.Max(0.0001f, MathEx.Sanitize(fp.ContainerOpenRadiusM));
            float wallM = Math.Max(0.0001f, MathEx.Sanitize(fp.ContainerWallThicknessM));
            int fillFrames = Math.Max(1, Math.Min(active, (int)Math.Ceiling((fp.FillEndTimeSec > 0f ? fp.FillEndTimeSec : span) * sr)));
            float Fill(int i) => MathEx.Clamp(MathEx.Sanitize(MathEx.Lerp(fp.InitialFillRatio, fp.FinalFillRatio, MathEx.Clamp01(i / (float)fillFrames))), 0f, 0.999f);
            float Cavity(int i) => WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - Fill(i)), inR, openR, wallM);
            float Wall(int i) => fp.ContainerPart.PanelFreqXyHz * WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(Fill(i), inR, wallM, Math.Max(1f, MathEx.Sanitize(fp.ContainerPart.MaterialDef.DensityKgM3)));
            var rng = new DeterministicRng(unchecked(seed + 71));
            // Minnaert oscillators: cavity-relative bubble sizes, independent arrivals and polarity.
            var ages = new float[32]; var frequencies = new float[32];
            var lives = new float[32]; var phases = new float[32]; var amps = new float[32];
            var fundamental = new PourResonator(); var odd = new PourResonator(); var wall = new PourResonator();
            var radiation = new SvfFilter(); radiation.SetCoefficients(1600f, 0.707f, sr);
            var turbulence = new SvfFilter(); turbulence.SetCoefficients(3800f, 0.707f, sr);
            float cavityHz = Cavity(0);
            float nextDrip = span - Math.Min(0.16f, span * 0.3f);
            int drips = 0;
            for (int i = 0; i < local.Length; i++)
            {
                if ((i & 7) == 0)
                {
                    int block = Math.Min(8, local.Length - i);
                    float f0 = Cavity(i), f1 = Cavity(i + block);
                    cavityHz = f0;
                    fundamental.Ramp(f0, f1, MathEx.Lerp(4.6f, 6.2f, Fill(i)), MathEx.Lerp(4.6f, 6.2f, Fill(i + block)), block, sr);
                    odd.Ramp(Math.Min(sr * 0.40f, f0 * 2.85f), Math.Min(sr * 0.40f, f1 * 2.85f), 4.2f, 4.2f, block, sr);
                    wall.Ramp(Wall(i), Wall(i + block), 6.5f, 6.5f, block, sr);
                }
                float time = i / (float)sr;
                float flowEnvelope = i < active ? EventFade(i, active, sr, 0.035f, 0.22f) : 0f;
                float rate = MathEx.Lerp(35f, 95f, MathEx.Clamp01(fp.DerivedFlowParams.Aeration));
                bool drip = drips < 3 && time >= nextDrip;
                if (drip || rng.NextFloat() < 1f - (float)Math.Exp(-rate * flowEnvelope / sr))
                {
                    int voice = 0;
                    for (int v = 0; v < ages.Length; v++)
                        if (amps[v] == 0f || ages[v] > ages[voice]) { voice = v; if (amps[v] == 0f) break; }
                    frequencies[voice] = Math.Min(sr * 0.32f, cavityHz * MathEx.Lerp(0.85f, 3.2f, rng.NextFloat()));
                    lives[voice] = MathEx.Lerp(0.006f, 0.018f, rng.NextFloat());
                    ages[voice] = phases[voice] = 0f;
                    amps[voice] = (rng.NextFloat() < 0.5f ? -1f : 1f) * MathEx.Lerp(0.35f, 1f, rng.NextFloat())
                        * (drip ? 0.55f : (float)Math.Sqrt(flowEnvelope));
                    if (drip) { drips++; nextDrip += MathEx.Lerp(0.045f, 0.085f, rng.NextFloat()); }
                }
                float bubbles = 0f;
                for (int v = 0; v < ages.Length; v++)
                {
                    if (amps[v] == 0f) continue;
                    float age = ages[v], life = lives[v];
                    if (age >= life) { amps[v] = 0f; continue; }
                    float hz = frequencies[v] * (1f + 0.22f * age / life);
                    phases[v] += 2f * Pi * hz / sr;
                    bubbles += amps[v] * (float)Math.Sin(phases[v])
                        * (1f - (float)Math.Exp(-age / 0.0004f)) * (float)Math.Exp(-5f * age / life)
                        * MathEx.Clamp01((life - age) / 0.001f);
                    ages[v] += 1f / sr;
                }
                float exc = turbulence.ProcessLowPass(i < active ? flowBuf[i] : 0f) * 0.38f * flowEnvelope + bubbles;
                // All liquid-surface excitation passes through the cavity before radiation.
                float primary = fundamental.Process(exc);
                float value = primary + 0.34f * odd.Process(primary) + 0.24f * radiation.ProcessHighPass(exc);
                value += fp.WallCouplingGain * 0.22f * wall.Process(exc);
                local[i] = MathEx.Sanitize(gain * value);
            }
            AddPhysicalLocal(target, local, sr, fp.StartTimeSec);
        }

        internal static void SynthesizeFluidImpactEvent(float[] target, int sr, InverseFluidImpactEvent fi, float durationSec, int seed)
        {
            float clipSec = MathEx.Clamp(MathEx.Sanitize(fi.EstimatedTailSec) + 0.35f, 0.45f, 6.0f);
            int localCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(fi.TimeSec, clipSec, 0f, durationSec, sr);
            if (localCount <= 0) return;
            var local = new float[localCount];
            BodyParams impBody = fi.ImpactorPart.EquivalentBody.Clone();
            BodyParams poolBody = fi.FluidPart != null ? fi.FluidPart.EquivalentBody.Clone() : new BodyParams
            {
                Material = MaterialId.Water, Shape = ShapeKind.WaterPool,
                Size = fi.ContainerPart != null ? fi.ContainerPart.EquivalentBody.Size : 1.2f,
                Hardness = 0.22f, Resonance = 0.55f, IsStatic = true
            };
            poolBody.Material = MaterialId.Water;
            poolBody.Shape = ShapeKind.WaterPool;
            poolBody.WaterDepth = MathEx.Sanitize(fi.WaterDepthM);
            poolBody.IsStatic = true;
            var impactEv = new ImpactEvent(0f, fi.EntryPositionM, Vec3.UnitY, fi.ImpactSpeedMs, 0f, 1f);
            WaterSynthesizer.SynthesizeWaterImpact(local, sr, impactEv, impBody, poolBody, fi.SplashAmount, unchecked(seed + 131));
            Sanitize(local);
            if (fi.ImpactSpeedMs < 0.35f)
            {
                float speedNorm = MathEx.Clamp(fi.ImpactSpeedMs / 0.35f, 1e-4f, 1f);
                float slowScale = (float)Math.Pow(speedNorm, 1.15);
                float fc = MathEx.Lerp(450f, 7500f, speedNorm);
                float alpha = DspPrimitives.ComputeOnePoleAlpha(fc, sr);
                float lp = 0f;
                for (int i = 0; i < local.Length; i++)
                {
                    lp = MathEx.Sanitize(lp + alpha * (local[i] - lp));
                    local[i] = lp * slowScale;
                }
            }
            if (fi.ContainerPart != null)
            {
                float wallGain = MathEx.Sanitize(fi.WallCouplingGain);
                // Retain the water pressure drive before adding acoustic cavity feedback.
                float[] drive = wallGain > 0.01f ? (float[])local.Clone() : null;
                if (fi.CavityLengthM > CavityResonator.BypassLengthThresholdM)
                    CavityResonator.ApplyInPlace(local, sr, new CavityParams
                    {
                        LengthM = fi.CavityLengthM, Damping = 0.22f, ApertureBrightness = 0.62f, WetMix = 0.58f
                    }, 0f);
                if (drive != null)
                {
                    float fWall = MathEx.Sanitize(fi.ContainerPart.PanelFreqXyHz * fi.WallFreqRatio);
                    var wall = new SvfFilter(); var second = new SvfFilter();
                    float loss = MathEx.Clamp01(fi.ContainerPart.MaterialDef.BaseDamping / 58f * 0.72f
                        + fi.ContainerPart.MaterialDef.ViscoelasticLoss * 0.90f);
                    wall.SetCoefficients(MathEx.Clamp(fWall, 20f, sr * 0.4f), MathEx.Lerp(14f, 4f, loss), sr);
                    second.SetCoefficients(MathEx.Clamp(1.72f * fWall, 20f, sr * 0.4f), 10f, sr);
                    for (int i = 0; i < local.Length; i++)
                    {
                        float response = MathEx.Sanitize(wall.ProcessBandPassUnity(drive[i])
                            + 0.5f * second.ProcessBandPassUnity(drive[i]));
                        local[i] = MathEx.Sanitize(local[i] + response * wallGain * 0.55f);
                    }
                }
            }
            int start = Start(fi.TimeSec, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++)
                target[start + i] = MathEx.Sanitize(target[start + i] + MathEx.Sanitize(local[i]) * 0.42f);
        }
    }
}
