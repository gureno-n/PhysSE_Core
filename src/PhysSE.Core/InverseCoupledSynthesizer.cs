using System;
using System.Diagnostics;

namespace PhysSE.Core
{
    /// <summary>Couples contact synthesis to structural and acoustic energy paths.</summary>
    public static class InverseCoupledSynthesizer
    {
        private const float Pi = (float)Math.PI;
        // One common pressure calibration for the additional mechanical paths.
        private const float PressureScale = 0.045f;

        public static RenderResult Render(InverseSceneSpec spec)
        {
            var sw = Stopwatch.StartNew();
            CompiledInversePlan plan = InverseAcousticsCompiler.Compile(spec);
            return RenderCore(plan, sw);
        }

        public static RenderResult RenderPlan(CompiledInversePlan plan)
        {
            var sw = Stopwatch.StartNew();
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (plan.Scene == null) throw new ArgumentException("A scene is required.", nameof(plan));
            plan.Scene.Validate();
            return RenderCore(plan, sw);
        }

        private static RenderResult RenderCore(CompiledInversePlan plan, Stopwatch sw)
        {
            var spec = plan.Scene;
            int sr = MathEx.Clamp(spec.Export.SampleRate, 22050, 96000);
            float durationSec = MathEx.Clamp(MathEx.Sanitize(plan.EstimatedDurationSec, 0.25f), 0.25f, 20f);
            int totalSamples = Math.Max(64, (int)Math.Ceiling(durationSec * sr));
            bool forceMonoDry = spec.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            bool useSpatialMixer = !forceMonoDry && spec.Microphone.StereoWidth > 0.02f && HasSpatialSpread(plan, out Vec3 repPos);
            float[] output;
            int channels;
            if (!useSpatialMixer)
            {
                var dryMono = new float[totalSamples];
                for (int idx = 0; idx < plan.Impacts.Count; idx++)
                {
                    var ev = plan.Impacts[idx];
                    if (ev.TimeSec >= durationSec) continue;
                    int seed = unchecked(spec.Seed + idx * 197 + 31);
                    SynthesizeImpactEvent(dryMono, sr, ev, seed);
                }
                for (int idx = 0; idx < plan.Fractures.Count; idx++)
                    if (plan.Fractures[idx].TimeSec < durationSec)
                        SynthesizeFractureEvent(dryMono, sr, plan.Fractures[idx], unchecked(spec.Seed + idx * 401 + 109));
                for (int idx = 0; idx < plan.Rolls.Count; idx++)
                    if (plan.Rolls[idx].StartTimeSec < durationSec && plan.Rolls[idx].DurationSec > 0f)
                        SynthesizeRollingEvent(dryMono, sr, plan.Rolls[idx], unchecked(spec.Seed + idx * 419 + 127));
                for (int idx = 0; idx < plan.RotaryRatchets.Count; idx++)
                    if (plan.RotaryRatchets[idx].StartTimeSec < durationSec)
                        SynthesizeRotaryRatchetEvent(dryMono, sr, plan.RotaryRatchets[idx], unchecked(spec.Seed + idx * 431 + 149));
                for (int idx = 0; idx < plan.ElasticRings.Count; idx++)
                    if (plan.ElasticRings[idx].TimeSec < durationSec)
                        SynthesizeElasticRingEvent(dryMono, sr, plan.ElasticRings[idx], unchecked(spec.Seed + idx * 443 + 167));
                for (int idx = 0; idx < plan.Slides.Count; idx++)
                {
                    var sl = plan.Slides[idx];
                    if (sl.StartTimeSec >= durationSec || sl.DurationSec <= 0f) continue;
                    int seed = unchecked(spec.Seed + idx * 311 + 73);
                    SynthesizeSlideEvent(dryMono, sr, sl, durationSec, seed);
                }
                for (int idx = 0; idx < plan.SheetDeformations.Count; idx++)
                    if (plan.SheetDeformations[idx].StartTimeSec < durationSec)
                        SynthesizeSheetDeformationEvent(dryMono, sr, plan.SheetDeformations[idx], durationSec, unchecked(spec.Seed + idx * 457 + 457));
                for (int idx = 0; idx < plan.FluidPours.Count; idx++)
                    if (plan.FluidPours[idx].StartTimeSec < durationSec)
                        SynthesizeFluidPourEvent(dryMono, sr, plan.FluidPours[idx], durationSec, unchecked(spec.Seed + idx * 467 + 467));
                for (int idx = 0; idx < plan.FluidImpacts.Count; idx++)
                    if (plan.FluidImpacts[idx].TimeSec < durationSec)
                        SynthesizeFluidImpactEvent(dryMono, sr, plan.FluidImpacts[idx], durationSec, unchecked(spec.Seed + idx * 479 + 479));
                for (int idx = 0; idx < plan.Airflows.Count; idx++)
                    if (plan.Airflows[idx].StartTimeSec < durationSec)
                        SynthesizeAirflowEvent(dryMono, sr, plan.Airflows[idx], durationSec, unchecked(spec.Seed + idx * 487 + 487));
                for (int idx = 0; idx < plan.Combustions.Count; idx++)
                    if (plan.Combustions[idx].StartTimeSec < durationSec)
                        SynthesizeCombustionEvent(dryMono, sr, plan.Combustions[idx], durationSec, unchecked(spec.Seed + idx * 499 + 499));
                for (int i = 0; i < plan.AirEvents.Count; i++) AddAir(dryMono, sr, plan.AirEvents[i], unchecked(spec.Seed + i * 137));
                if (plan.DynamicCavities != null)
                    foreach (var track in plan.DynamicCavities) ApplyDynamicCavity(dryMono, sr, track);
                Sanitize(dryMono);
                Vec3 monoRepPos = plan.Impacts.Count > 0 ? plan.Impacts[0].ContactPositionM : spec.Parts[0].PositionM;
                output = RoomAcousticsProcessor.ProcessToOutputChannels(dryMono, sr, monoRepPos,
                    spec.Microphone, spec.Room, forceMonoDry, out channels);
            }
            else
            {
                var mixer = new RoomAcousticsProcessor.ContactEmissionMixer(sr, totalSamples, spec.Microphone, spec.Room,
                    forceMonoDry: false, cavity: null, resonanceSuppression: 0f);
                var scratch = new float[totalSamples];
                void ApplyCavities(float[] target, int startSample, DerivedPartPhysics enclosureA, DerivedPartPhysics enclosureB)
                {
                    if (plan.DynamicCavities == null) return;
                    foreach (var track in plan.DynamicCavities)
                        if (track != null && track.EnclosurePart != null
                            && (track.EnclosurePart == enclosureA || track.EnclosurePart == enclosureB))
                            ApplyDynamicCavity(target, sr, track, startSample);
                }
                void Flush(float startSec, Vec3 pos, DerivedPartPhysics enclosureA, DerivedPartPhysics enclosureB)
                {
                    int startSample = Start(startSec, sr, scratch.Length);
                    ApplyCavities(scratch, startSample, enclosureA, enclosureB);
                    Sanitize(scratch, startSample);
                    mixer.MixAndClear(scratch, startSec, pos);
                }
                for (int idx = 0; idx < plan.Impacts.Count; idx++)
                {
                    var ev = plan.Impacts[idx];
                    if (ev.TimeSec >= durationSec) continue;
                    SynthesizeImpactEvent(scratch, sr, ev, unchecked(spec.Seed + idx * 197 + 31));
                    Flush(ev.TimeSec, ev.ContactPositionM, ev.Receiver, ev.HostEnclosure);
                }
                for (int idx = 0; idx < plan.Fractures.Count; idx++)
                {
                    var frac = plan.Fractures[idx];
                    if (frac.TimeSec >= durationSec) continue;
                    int seed = unchecked(spec.Seed + idx * 401 + 109);
                    var a = frac.Striker.EquivalentBody.Clone();
                    var b = frac.Receiver.EquivalentBody.Clone();
                    b.IsStatic = true;
                    int fracIdx = frac.FracturedIsStriker ? 0 : 1;
                    var debBody = frac.FracturedIsStriker ? a : b;
                    var flrBody = frac.FracturedIsStriker ? b : a;
                    float crackSpanSec = Math.Max(0.68f, DebrisSynthesizer.FractureWindowSec(debBody.Material) + 0.58f);
                    var local = new float[Math.Min(totalSamples, Math.Max(64, (int)Math.Ceiling(crackSpanSec * sr)))];
                    var impactEv = new ImpactEvent(0f, frac.ContactPositionM, Vec3.UnitY, frac.NormalSpeedMs, 0f, 1f);
                    DebrisSynthesizer.SynthesizeFractureCrack(local, sr, impactEv, a, b, frac.FragmentScale, frac.Severity, fracIdx, seed + 701);
                    DebrisSynthesizer.SynthesizeMicroDebrisCloud(local, sr, impactEv, a, b, frac.FragmentScale, frac.Severity, fracIdx, seed + 907);
                    int start = Start(frac.TimeSec, sr, scratch.Length);
                    for (int i = 0; i < local.Length && start + i < scratch.Length; i++) scratch[start + i] += local[i] * 0.68f;
                    Flush(frac.TimeSec, frac.ContactPositionM, frac.Receiver, frac.HostEnclosure);
                    foreach (var drop in frac.DebrisDrops)
                    {
                        if (drop.FloorHitTimeSec >= durationSec) continue;
                        local = new float[Math.Max(64, (int)Math.Ceiling(0.25f * sr))];
                        var shifted = new DebrisDropEvent(Math.Max(0f, drop.LaunchTimeSec - drop.FloorHitTimeSec), 0f,
                            drop.LaunchPos, drop.HitPos, drop.HitSpeed, drop.PieceSize, drop.IsWaterDrop, drop.BounceIndex, drop.ScaleTier, drop.Seed);
                        DebrisSynthesizer.SynthesizeDebrisBounce(local, sr, shifted, debBody.Material, flrBody.Material, debBody.Hardness, flrBody.Hardness, debBody.Resonance, frac.Severity, 0f);
                        start = Start(drop.FloorHitTimeSec, sr, scratch.Length);
                        for (int i = 0; i < local.Length && start + i < scratch.Length; i++) scratch[start + i] += local[i] * 0.68f;
                        Flush(drop.FloorHitTimeSec, drop.HitPos, null, null);
                    }
                    foreach (var roll in frac.DebrisRolls)
                    {
                        if (roll.StartTimeSec >= durationSec) continue;
                        local = new float[Math.Max(64, (int)Math.Ceiling((roll.DurationSec + 0.08f) * sr))];
                        var shifted = new RollingEvent(0f, roll.DurationSec, roll.StartPosition, roll.EndPosition,
                            roll.InitialSpeed, roll.BodyRadius, roll.PieceSize, roll.IsDebris, roll.IsRollableShape, roll.Seed);
                        DebrisSynthesizer.SynthesizeDebrisRoll(local, sr, shifted, debBody.Material, flrBody.Material, debBody.Hardness, debBody.Resonance, frac.Severity, 0f);
                        start = Start(roll.StartTimeSec, sr, scratch.Length);
                        for (int i = 0; i < local.Length && start + i < scratch.Length; i++) scratch[start + i] += local[i] * 0.68f;
                        Flush(roll.StartTimeSec, Vec3.Lerp(roll.StartPosition, roll.EndPosition, 0.5f), null, null);
                    }
                }
                for (int idx = 0; idx < plan.Rolls.Count; idx++)
                {
                    var rl = plan.Rolls[idx];
                    if (rl.StartTimeSec >= durationSec || rl.DurationSec <= 0f) continue;
                    int seed = unchecked(spec.Seed + idx * 419 + 127);
                    SynthesizeRollingEvent(scratch, sr, rl, seed);
                    int startSample = Start(rl.StartTimeSec, sr, scratch.Length);
                    ApplyCavities(scratch, startSample, rl.SurfacePart, null);
                    Sanitize(scratch, startSample);
                    if (Vec3.Distance(rl.StartPositionM, rl.EndPositionM) > 0.04f && rl.DurationSec > 0.04f)
                        mixer.MixMovingAndClear(scratch, rl.StartTimeSec, rl.DurationSec, rl.StartPositionM, rl.EndPositionM);
                    else
                        mixer.MixAndClear(scratch, rl.StartTimeSec, Vec3.Lerp(rl.StartPositionM, rl.EndPositionM, 0.5f));
                }
                for (int idx = 0; idx < plan.RotaryRatchets.Count; idx++)
                {
                    var rr = plan.RotaryRatchets[idx];
                    if (rr.StartTimeSec >= durationSec) continue;
                    SynthesizeRotaryRatchetEvent(scratch, sr, rr, unchecked(spec.Seed + idx * 431 + 149));
                    Flush(rr.StartTimeSec, rr.ContactPositionM, rr.StatorPart, rr.HostEnclosure);
                }
                for (int idx = 0; idx < plan.ElasticRings.Count; idx++)
                {
                    var er = plan.ElasticRings[idx];
                    if (er.TimeSec >= durationSec) continue;
                    SynthesizeElasticRingEvent(scratch, sr, er, unchecked(spec.Seed + idx * 443 + 167));
                    Flush(er.TimeSec, er.PositionM, er.ElasticPart, er.HostEnclosure);
                }
                for (int idx = 0; idx < plan.Slides.Count; idx++)
                {
                    var sl = plan.Slides[idx];
                    if (sl.StartTimeSec >= durationSec || sl.DurationSec <= 0f) continue;
                    SynthesizeSlideEvent(scratch, sr, sl, durationSec, unchecked(spec.Seed + idx * 311 + 73));
                    Flush(sl.StartTimeSec, Vec3.Lerp(sl.StartPositionM, sl.EndPositionM, 0.5f), sl.GuidePart, sl.MovingPart);
                }
                for (int idx = 0; idx < plan.AirEvents.Count; idx++)
                {
                    var ae = plan.AirEvents[idx];
                    AddAir(scratch, sr, ae, unchecked(spec.Seed + idx * 137));
                    Flush(Math.Max(0f, ae.PeakTimeSec - ae.DurationSec * 0.5f), ae.PositionM, null, null);
                }
                for (int idx = 0; idx < plan.SheetDeformations.Count; idx++)
                {
                    var ev = plan.SheetDeformations[idx];
                    if (ev.StartTimeSec >= durationSec) continue;
                    SynthesizeSheetDeformationEvent(scratch, sr, ev, durationSec, unchecked(spec.Seed + idx * 457 + 457));
                    if (Vec3.Distance(ev.StartPositionM, ev.EndPositionM) > 0.04f && ev.DurationSec > 0.04f)
                    {
                        int startSample = Start(ev.StartTimeSec, sr, scratch.Length);
                        ApplyCavities(scratch, startSample, ev.SheetPart, ev.ContactPart);
                        Sanitize(scratch, startSample);
                        mixer.MixMovingAndClear(scratch, ev.StartTimeSec, ev.DurationSec, ev.StartPositionM, ev.EndPositionM);
                    }
                    else Flush(ev.StartTimeSec, Vec3.Lerp(ev.StartPositionM, ev.EndPositionM, 0.5f), ev.SheetPart, ev.ContactPart);
                }
                for (int idx = 0; idx < plan.FluidPours.Count; idx++)
                {
                    var ev = plan.FluidPours[idx];
                    if (ev.StartTimeSec >= durationSec) continue;
                    SynthesizeFluidPourEvent(scratch, sr, ev, durationSec, unchecked(spec.Seed + idx * 467 + 467));
                    Flush(ev.StartTimeSec, ev.EntryPositionM, ev.ContainerPart, ev.FluidPart);
                }
                for (int idx = 0; idx < plan.FluidImpacts.Count; idx++)
                {
                    var ev = plan.FluidImpacts[idx];
                    if (ev.TimeSec >= durationSec) continue;
                    SynthesizeFluidImpactEvent(scratch, sr, ev, durationSec, unchecked(spec.Seed + idx * 479 + 479));
                    Flush(ev.TimeSec, ev.EntryPositionM, ev.ContainerPart, ev.FluidPart);
                }
                for (int idx = 0; idx < plan.Airflows.Count; idx++)
                {
                    var ev = plan.Airflows[idx];
                    if (ev.StartTimeSec >= durationSec) continue;
                    SynthesizeAirflowEvent(scratch, sr, ev, durationSec, unchecked(spec.Seed + idx * 487 + 487));
                    if (Vec3.Distance(ev.StartPositionM, ev.EndPositionM) > 0.04f && ev.DurationSec > 0.04f)
                    {
                        int startSample = Start(ev.StartTimeSec, sr, scratch.Length);
                        ApplyCavities(scratch, startSample, ev.ObstaclePart, ev.CavityPart);
                        Sanitize(scratch, startSample);
                        mixer.MixMovingAndClear(scratch, ev.StartTimeSec, ev.DurationSec, ev.StartPositionM, ev.EndPositionM);
                    }
                    else Flush(ev.StartTimeSec, Vec3.Lerp(ev.StartPositionM, ev.EndPositionM, 0.5f), ev.ObstaclePart, ev.CavityPart);
                }
                for (int idx = 0; idx < plan.Combustions.Count; idx++)
                {
                    var ev = plan.Combustions[idx];
                    if (ev.StartTimeSec >= durationSec) continue;
                    SynthesizeCombustionEvent(scratch, sr, ev, durationSec, unchecked(spec.Seed + idx * 499 + 499));
                    Flush(ev.StartTimeSec, ev.PositionM, ev.SourcePart, ev.EnclosurePart);
                }
                output = mixer.Finish(out channels);
            }
            Sanitize(output);
            output = AudioPostProcessor.Process(output, channels, sr, spec.Export,
                out float peak, out float rms, out bool limited, out float trim);
            // A single linear safety attenuation preserves all pressure ratios without hard clipping.
            Sanitize(output);
            peak = 0f;
            for (int i = 0; i < output.Length; i++) peak = Math.Max(peak, Math.Abs(output[i]));
            float scale = peak > 0.999f ? 0.999f / peak : 1f;
            double energy = 0;
            for (int i = 0; i < output.Length; i++) { output[i] *= scale; energy += (double)output[i] * output[i]; }
            rms = (float)Math.Sqrt(energy / Math.Max(1, output.Length));
            sw.Stop();
            return new RenderResult(output, channels, sr, peak * scale, rms, limited || scale < 1f,
                null, sw.Elapsed.TotalMilliseconds, trim);
        }

        private static bool HasSpatialSpread(CompiledInversePlan plan, out Vec3 repPos)
        {
            Vec3 first = default, min = default, max = default;
            int count = 0;
            void Include(Vec3 position)
            {
                if (count++ == 0) first = min = max = position;
                else
                {
                    min = new Vec3(Math.Min(min.X, position.X), Math.Min(min.Y, position.Y), Math.Min(min.Z, position.Z));
                    max = new Vec3(Math.Max(max.X, position.X), Math.Max(max.Y, position.Y), Math.Max(max.Z, position.Z));
                }
            }
            foreach (var ev in plan.Impacts) Include(ev.ContactPositionM);
            foreach (var sl in plan.Slides) Include(Vec3.Lerp(sl.StartPositionM, sl.EndPositionM, 0.5f));
            foreach (var frac in plan.Fractures)
            {
                Include(frac.ContactPositionM);
                foreach (var drop in frac.DebrisDrops) Include(drop.HitPos);
            }
            foreach (var rl in plan.Rolls)
            {
                Include(rl.StartPositionM);
                Include(rl.EndPositionM);
            }
            foreach (var rr in plan.RotaryRatchets) Include(rr.ContactPositionM);
            foreach (var er in plan.ElasticRings) Include(er.PositionM);
            foreach (var ae in plan.AirEvents) Include(ae.PositionM);
            foreach (var ev in plan.SheetDeformations) { Include(ev.StartPositionM); Include(ev.EndPositionM); }
            foreach (var ev in plan.FluidPours) Include(ev.EntryPositionM);
            foreach (var ev in plan.FluidImpacts) Include(ev.EntryPositionM);
            foreach (var ev in plan.Airflows) { Include(ev.StartPositionM); Include(ev.EndPositionM); }
            foreach (var ev in plan.Combustions) Include(ev.PositionM);
            repPos = plan.Impacts.Count > 0 ? plan.Impacts[0].ContactPositionM
                : count > 0 ? first : plan.Scene.Parts[0].PositionM;
            return count >= 2 && (max - min).Length > 0.10f;
        }


        private static void SynthesizeSheetDeformationEvent(float[] target, int sr, InverseSheetDeformationEvent sh, float durationSec, int seed)
        {
            float span = Math.Max(0f, MathEx.Sanitize(sh.DurationSec));
            if (span <= 0f || target.Length == 0) return;
            var local = new float[(int)Math.Min(target.Length, Math.Ceiling(((double)span + 0.25) * sr))];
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
                if (bucklingDominant) gain *= 0.28f;
                for (int i = 0; i < active; i++)
                {
                    float bend = por > 0.55f ? lp.ProcessLowPass(bendBuf[i]) : bendBuf[i];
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
                float waveSpeed = sh.SheetPart != null
                    ? (float)Math.Sqrt(Math.Max(1f, sh.SheetPart.MaterialDef.YoungsModulusGpa * 1e9)
                        / Math.Max(1f, sh.SheetPart.MaterialDef.DensityKgM3)) : 1000f;
                float hz = MathEx.Clamp(0.42f * waveSpeed * thickness / (patch * patch), 850f, 5200f);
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

        private static float EventFade(int i, int count, int sr, float attack, float release)
        {
            float a = MathEx.Clamp01(i / (attack * sr));
            float b = MathEx.Clamp01((count - 1 - i) / (release * sr));
            return a * a * (3f - 2f * a) * b * b * (3f - 2f * b);
        }

        private static void AddPhysicalLocal(float[] target, float[] local, int sr, float time)
        {
            // Remove residual finite-window DC without introducing a constant offset at either edge.
            double sum = 0, windowSum = 0;
            for (int i = 0; i < local.Length; i++)
            {
                local[i] = MathEx.Sanitize(local[i]);
                sum += local[i];
                windowSum += Math.Sin(Math.PI * i / Math.Max(1, local.Length - 1));
            }
            int start = Start(time, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++)
            {
                float dc = windowSum > 0 ? (float)(sum / windowSum * Math.Sin(Math.PI * i / Math.Max(1, local.Length - 1))) : 0f;
                target[start + i] = MathEx.Sanitize(target[start + i] + local[i] - dc);
            }
        }

        // TPT SVF: interpolate its stable integrator and damping coefficients over each control block.
        private struct PourResonator
        {
            private float g, k, dg, dk, s1, s2;
            public void Ramp(float fromHz, float toHz, float fromQ, float toQ, int count, int sr)
            {
                g = (float)Math.Tan(Pi * MathEx.Clamp(MathEx.Sanitize(fromHz), 20f, sr * 0.4f) / sr);
                float end = (float)Math.Tan(Pi * MathEx.Clamp(MathEx.Sanitize(toHz), 20f, sr * 0.4f) / sr);
                k = 1f / fromQ; dg = (end - g) / count; dk = (1f / toQ - k) / count;
            }
            public float Process(float x)
            {
                float a = 1f / (1f + g * (g + k));
                float v1 = a * (s1 + g * (x - s2));
                float v2 = s2 + g * v1;
                s1 = MathEx.Sanitize(2f * v1 - s1); s2 = MathEx.Sanitize(2f * v2 - s2);
                float result = MathEx.Sanitize(k * v1);
                g += dg; k += dk;
                return result;
            }
        }

        private static void SynthesizeFluidPourEvent(float[] target, int sr, InverseFluidPourEvent fp, float durationSec, int seed)
        {
            float span = Math.Max(0f, MathEx.Sanitize(fp.DurationSec));
            if (span <= 0f || target.Length == 0 || fp.DerivedFlowParams == null) return;
            var local = new float[(int)Math.Min(target.Length, Math.Ceiling(((double)span + 0.25) * sr))];
            int active = (int)Math.Min(local.Length, Math.Ceiling((double)span * sr));
            var flowBuf = new float[local.Length];
            FlowingWaterSynthesizer.Synthesize(flowBuf, sr, fp.DerivedFlowParams, unchecked(seed + 29), 0f);
            float power = 0.5f * 1000f * Math.Max(0f, MathEx.Sanitize(fp.VolumeFlowRateM3PerSec))
                * Math.Max(0f, MathEx.Sanitize(fp.JetSpeedMs * fp.JetSpeedMs));
            float gain = 0.38f * (float)Math.Sqrt(power);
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
            float Fill(int i) => MathEx.Clamp(MathEx.Sanitize(MathEx.Lerp(fp.InitialFillRatio, fp.FinalFillRatio, MathEx.Clamp01(i / Math.Max(1f, active - 1f)))), 0f, 0.999f);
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

        private static void SynthesizeFluidImpactEvent(float[] target, int sr, InverseFluidImpactEvent fi, float durationSec, int seed)
        {
            float clipSec = MathEx.Clamp(MathEx.Sanitize(fi.EstimatedTailSec) + 0.35f, 0.45f, 6.0f);
            var local = new float[Math.Min(target.Length, Math.Max(64, (int)Math.Ceiling(clipSec * sr)))];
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

        private static void SynthesizeAirflowEvent(float[] target, int sr, InverseAirflowEvent af, float durationSec, int seed)
        {
            int len = Math.Min(target.Length, Math.Max(64, (int)Math.Ceiling(MathEx.Sanitize(af.DurationSec) * sr)));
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
                float lockExcess = Math.Max(0f, MathEx.Sanitize(af.CavityLockInGain) - 1f);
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
            float vMean = 0.5f * (Math.Max(0f, MathEx.Sanitize(af.FlowSpeedStartMs))
                + Math.Max(0f, MathEx.Sanitize(af.FlowSpeedEndMs)));
            float gain = 0.14f * MathEx.Clamp((float)Math.Pow(vMean / 15f, 0.85), 0.25f, 1.8f);
            int start = Start(af.StartTimeSec, sr, target.Length);
            int count = Math.Min(len, target.Length - start);
            for (int i = 0; i < count; i++)
                target[start + i] = MathEx.Sanitize(target[start + i]
                    + MathEx.Sanitize(local[i]) * gain * EventFade(i, count, sr, 0.012f, 0.012f));
        }

        private static void SynthesizeCombustionEvent(float[] target, int sr, InverseCombustionEvent cb, float durationSec, int seed)
        {
            int len = Math.Min(target.Length, Math.Max(64, (int)Math.Ceiling((MathEx.Sanitize(cb.DurationSec) + 0.12f) * sr)));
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
                int active = Math.Min(len, Math.Max(0, (int)(cb.DurationSec * sr)));
                for (int i = 0; i < active; i++)
                {
                    if (rng.NextFloat() >= 1f - (float)Math.Exp(-rate / sr)) continue;
                    float life = MathEx.Lerp(0.0004f, 0.0018f, rng.NextFloat());
                    float hz = MathEx.Lerp(2500f, 7500f, rng.NextFloat());
                    float amplitude = 0.62f * mix * MathEx.Lerp(0.12f, 0.75f, rng.NextFloat());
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
            float gain = cb.IsSingleShot ? 0.55f : 0.36f;
            int start = Start(cb.StartTimeSec, sr, target.Length);
            for (int i = 0; i < len && start + i < target.Length; i++)
                target[start + i] = MathEx.Sanitize(target[start + i] + MathEx.Sanitize(local[i]) * gain);
        }

        private static void SynthesizeSlideEvent(float[] target, int sr, InverseContinuousSlideEvent sl, float durationSec, int seed)
        {
            var a = sl.MovingPart.EquivalentBody.Clone();
            var b = sl.GuidePart.EquivalentBody.Clone();
            b.IsStatic = true;
            if (sl.DurationSec >= 0.025f) AddSlideMotion(target, sr, sl, seed);
            int count = Math.Max(64, (int)(Math.Min(sl.DurationSec, durationSec) * sr));
            var local = new float[count];
            var friction = new FrictionEvent(0f, sl.DurationSec, sl.StartPositionM, sl.EndPositionM,
                Math.Max(0.05f, sl.PeakSpeedMs), Math.Max(0.05f, sl.PeakSpeedMs),
                MathEx.Clamp(sl.NormalForceN / 12f, 0.15f, 2.4f));
            FrictionSynthesizer.SynthesizeFriction(local, sr, friction, a, b, seed, 0f, 0.58f);
            float localPeak = 0f;
            for (int i = 0; i < local.Length; i++) localPeak = Math.Max(localPeak, Math.Abs(local[i]));
            // Calibrate the standalone friction signal before applying the velocity envelope.
            float fricTargetPeak = MathEx.Clamp(0.036f
                * (float)Math.Pow(Math.Max(0.1f, sl.NormalForceN) / 14.0, 0.50)
                * (float)Math.Pow(Math.Max(0.025f, sl.PeakSpeedMs) / 0.55, 0.42), 0.004f, 0.16f);
            float norm = localPeak > 1e-5f ? Math.Min(fricTargetPeak / localPeak, 1.5f) : 1f;
            int start = Start(sl.StartTimeSec, sr, target.Length);
            for (int i = 0; i < count && start + i < target.Length; i++)
            {
                float u = i / Math.Max(1f, sl.DurationSec * sr);
                float speed = SlideSpeed(sl, u);
                local[i] *= norm * (float)Math.Sqrt(speed / Math.Max(0.05f, sl.PeakSpeedMs));
                target[start + i] += local[i];
            }
            if ((sl.MovingPart.IsHollow || sl.GuidePart.IsHollow) && sl.NormalForceN >= 2f)
                AddSoundboard(target, sr, sl, seed);
        }

        private static void SynthesizeImpactEvent(float[] target, int sr, InverseImpactContactEvent ev, int seed)
        {
            var a = ev.Striker.EquivalentBody.Clone();
            var b = ev.Receiver.EquivalentBody.Clone();
            b.IsStatic = true;
            float massRatio = MathEx.Clamp(ev.EffectiveMassKg / Math.Max(1e-5f, ev.Striker.MassKg), 0.05f, 1.2f);
            float tau = ContactTime(ev);
            if (ev.IsFreeImpact)
            {
                float strikerIntact = ev.FractureDampingStriker > 0f ? 1f / (1f + ev.FractureDampingStriker * 0.12f) : 1f;
                float receiverIntact = ev.FractureDampingReceiver > 0f ? 1f / (1f + ev.FractureDampingReceiver * 0.12f) : 1f;
                float maxFracDamp = Math.Max(ev.FractureDampingStriker, ev.FractureDampingReceiver);
                float recoilIntact = maxFracDamp > 0f ? MathEx.Clamp(1f / (1f + maxFracDamp * 0.08f), 0.12f, 1f) : 1f;
                float freeScale = MathEx.Clamp((float)Math.Pow(massRatio, 0.45) * 0.62f, 0.06f, 0.90f);
                if (maxFracDamp > 0f) freeScale *= MathEx.Lerp(1f, 0.68f, MathEx.Clamp01(maxFracDamp / 45f));
                if (ev.NormalSpeedMs < 0.25f) freeScale *= ev.NormalSpeedMs / 0.25f;
                var impactEv = new ImpactEvent(ev.TimeSec, ev.ContactPositionM, new Vec3(0f, 1f, 0f), ev.NormalSpeedMs, ev.TangentialSpeedMs, freeScale);
                ModalSynthesizer.SynthesizeImpactPair(target, sr, impactEv, a, b, seed, 0f, 0f, ev.FractureDampingStriker, ev.FractureDampingReceiver);
                if (ev.Receiver.IsHollow && receiverIntact >= 0.12f) Synthesize3DHollowEnclosure(target, sr, ev, ev.Receiver, tau, 0.85f * receiverIntact, seed + 2);
                if (ev.Striker.IsHollow && strikerIntact >= 0.12f) Synthesize3DHollowEnclosure(target, sr, ev, ev.Striker, tau, 0.68f * strikerIntact, seed + 1);
                if (ev.HostEnclosure != null && ev.HostEnclosure.IsHollow && ev.HostEnclosure != ev.Receiver && ev.HostEnclosure != ev.Striker)
                {
                    float z1 = ev.Receiver.DrivingPointImpedanceNsPerM;
                    float z2 = ev.HostEnclosure.DrivingPointImpedanceNsPerM;
                    float transmission = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
                    Synthesize3DHollowEnclosure(target, sr, ev, ev.HostEnclosure, tau, 0.24f * transmission, seed + 3);
                }
                SynthesizeSupportSurfaceRecoil(target, sr, ev, tau, recoilIntact);
            }
            else if (ev.IsDetentImpact)
            {
                float detScale = MathEx.Clamp((float)Math.Pow(massRatio, 0.42) * 0.24f, 0.03f, 0.42f);
                if (ev.NormalSpeedMs < 0.25f) detScale *= ev.NormalSpeedMs / 0.25f;
                var impactEv = new ImpactEvent(ev.TimeSec, ev.ContactPositionM, new Vec3(0f, 1f, 0f), ev.NormalSpeedMs, 0.25f, detScale);
                ModalSynthesizer.SynthesizeImpactPair(target, sr, impactEv, a, b, seed, MathEx.Clamp(ev.DetentResonanceSuppression, 0.55f, 0.92f), 0.52f);
                if (ev.HostEnclosure != null && ev.HostEnclosure.IsHollow && ev.HostEnclosure != ev.Receiver && ev.HostEnclosure != ev.Striker)
                {
                    float z1 = ev.Receiver.DrivingPointImpedanceNsPerM;
                    float z2 = ev.HostEnclosure.DrivingPointImpedanceNsPerM;
                    float transmission = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
                    Synthesize3DHollowEnclosure(target, sr, ev, ev.HostEnclosure, tau, 0.18f * transmission, seed + 3);
                }
            }
            else
            {
                float impulseScale = (float)Math.Pow(massRatio, 0.45) * (ev.IsElasticSnapRelease ? 0.95f : 0.65f);
                // Counter the modal velocity floor continuously for small clearance contacts.
                if (ev.NormalSpeedMs < 0.25f) impulseScale *= ev.NormalSpeedMs / 0.25f;
                AddContactAndShell(target, sr, ev, seed);
                if (!ev.Striker.IsHollow && !ev.Receiver.IsHollow && Math.Min(a.Size, b.Size) >= 0.075f)
                {
                    var impactEv = new ImpactEvent(ev.TimeSec, ev.ContactPositionM, new Vec3(0f, 1f, 0f),
                        ev.NormalSpeedMs, 0f, impulseScale * 0.35f);
                    ModalSynthesizer.SynthesizeImpactPair(target, sr, impactEv, a, b, seed,
                        0.12f, MathEx.Clamp01(0.45f * ev.PreloadRatio));
                }
                if (ev.Receiver.IsHollow) Synthesize3DHollowEnclosure(target, sr, ev, ev.Receiver, tau, 1f, seed);
                if (ev.Striker.IsHollow) Synthesize3DHollowEnclosure(target, sr, ev, ev.Striker, tau, 0.38f, seed + 1);
                if (ev.HostEnclosure != null && ev.HostEnclosure.IsHollow
                    && ev.HostEnclosure != ev.Receiver && ev.HostEnclosure != ev.Striker)
                {
                    float z1 = ev.Receiver.DrivingPointImpedanceNsPerM;
                    float z2 = ev.HostEnclosure.DrivingPointImpedanceNsPerM;
                    float transmission = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
                    float hostMax = Math.Max(ev.HostEnclosure.Spec.DimensionsM.X, Math.Max(ev.HostEnclosure.Spec.DimensionsM.Y, ev.HostEnclosure.Spec.DimensionsM.Z));
                    float thinHost = MathEx.Clamp01((0.018f - ev.HostEnclosure.EffectiveWallM / Math.Max(0.05f, hostMax)) / 0.014f);
                    float hostGain = (0.36f + (ev.IsElasticSnapRelease ? 1.45f * thinHost * (0.45f + 0.55f * ev.SealedRatioAtImpact) : 0.24f * thinHost)) * transmission;
                    Synthesize3DHollowEnclosure(target, sr, ev, ev.HostEnclosure, tau, hostGain, seed + 2);
                }
                SynthesizeSupportSurfaceRecoil(target, sr, ev, tau);
            }
        }

        private static void SynthesizeFractureEvent(float[] target, int sr, InverseFractureEvent frac, int seed)
        {
            var a = frac.Striker.EquivalentBody.Clone();
            var b = frac.Receiver.EquivalentBody.Clone();
            b.IsStatic = true;
            int fracIdx = frac.FracturedIsStriker ? 0 : 1;
            var debBody = frac.FracturedIsStriker ? a : b;
            var flrBody = frac.FracturedIsStriker ? b : a;
            float clipSec = DebrisSynthesizer.FractureWindowSec(debBody.Material);
            foreach (var drop in frac.DebrisDrops)
                clipSec = Math.Max(clipSec, drop.FloorHitTimeSec - frac.TimeSec + 0.25f);
            foreach (var roll in frac.DebrisRolls)
                clipSec = Math.Max(clipSec, roll.StartTimeSec + roll.DurationSec - frac.TimeSec + 0.15f);
            clipSec = MathEx.Clamp(clipSec, 0.35f, 5.5f);
            var local = new float[Math.Min(target.Length, Math.Max(64, (int)Math.Ceiling(clipSec * sr)))];
            var impactEv = new ImpactEvent(0f, frac.ContactPositionM, Vec3.UnitY, frac.NormalSpeedMs, 0f, 1f);
            DebrisSynthesizer.SynthesizeFractureCrack(local, sr, impactEv, a, b, frac.FragmentScale, frac.Severity, fracIdx, seed + 701);
            DebrisSynthesizer.SynthesizeMicroDebrisCloud(local, sr, impactEv, a, b, frac.FragmentScale, frac.Severity, fracIdx, seed + 907);
            foreach (var drop in frac.DebrisDrops)
            {
                var shifted = new DebrisDropEvent(Math.Max(0f, drop.LaunchTimeSec - frac.TimeSec), Math.Max(0f, drop.FloorHitTimeSec - frac.TimeSec),
                    drop.LaunchPos, drop.HitPos, drop.HitSpeed, drop.PieceSize, drop.IsWaterDrop, drop.BounceIndex, drop.ScaleTier, drop.Seed);
                DebrisSynthesizer.SynthesizeDebrisBounce(local, sr, shifted, debBody.Material, flrBody.Material, debBody.Hardness, flrBody.Hardness, debBody.Resonance, frac.Severity, 0f);
            }
            foreach (var roll in frac.DebrisRolls)
            {
                var shifted = new RollingEvent(Math.Max(0f, roll.StartTimeSec - frac.TimeSec), roll.DurationSec, roll.StartPosition, roll.EndPosition,
                    roll.InitialSpeed, roll.BodyRadius, roll.PieceSize, roll.IsDebris, roll.IsRollableShape, roll.Seed);
                DebrisSynthesizer.SynthesizeDebrisRoll(local, sr, shifted, debBody.Material, flrBody.Material, debBody.Hardness, debBody.Resonance, frac.Severity, 0f);
            }
            int start = Start(frac.TimeSec, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) target[start + i] += local[i] * 0.68f;
        }

        private static void SynthesizeRollingEvent(float[] target, int sr, InverseRollingEvent rl, int seed)
        {
            var local = new float[Math.Min(target.Length, Math.Max(64, (int)Math.Ceiling((rl.DurationSec + 0.14f) * sr)))];
            var a = rl.MovingPart.EquivalentBody.Clone();
            var b = rl.SurfacePart.EquivalentBody.Clone();
            b.IsStatic = true;
            float resSup = (rl.SurfacePart.IsHollow || rl.SurfacePart.Spec.Shape == ShapeKind.Plate) ? 0.45f : 0.28f;
            FrictionSynthesizer.SynthesizeRolling(local, sr, new RollingEvent(0f, rl.DurationSec, rl.StartPositionM, rl.EndPositionM,
                rl.InitialSpeedMs, rl.BodyRadiusM, a.Size, false, rl.IsRollableShape, seed), a, b, seed, resSup);
            for (int i = 0; i < local.Length; i++) local[i] *= 1.15f;
            if (rl.SurfacePart.IsHollow || rl.SurfacePart.Spec.Shape == ShapeKind.Plate || rl.SurfacePart.Spec.Support.Kind == InverseSupportKind.RestingOnSurface)
            {
                var modes = new SvfFilter[3];
                float[] ratios = { 0.85f, 1.48f, 2.25f };
                for (int k = 0; k < modes.Length; k++)
                    modes[k].SetCoefficients(MathEx.Clamp(rl.SurfacePart.PanelFreqXzHz * ratios[k], 95f, 720f), 1.05f, sr);
                float gain = 0.035f * MathEx.Clamp((float)Math.Sqrt(Math.Max(0.05f, rl.NormalForceN) / 3.0f), 0.2f, 0.85f);
                for (int i = 0; i < local.Length; i++)
                {
                    float rawDrive = local[i], coupled = 0f;
                    for (int k = 0; k < modes.Length; k++) coupled += modes[k].ProcessBandPassNoiseNorm(rawDrive) / (k + 1f);
                    local[i] += gain * coupled;
                }
            }
            int start = Start(rl.StartTimeSec, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) target[start + i] += local[i];
        }

        private static void SynthesizeRotaryRatchetEvent(float[] target, int sr, InverseRotaryRatchetEvent rr, int seed)
        {
            var pawl = rr.StatorPart.EquivalentBody.Clone();
            pawl.Hardness = MathEx.Clamp(pawl.Hardness * 0.78f, 0.35f, 0.74f);
            pawl.Size = MathEx.Clamp(rr.StatorPart.EquivalentBody.Size * 0.90f, 0.012f, 0.08f);
            var rotor = rr.RotorPart.EquivalentBody.Clone();
            rotor.Hardness = MathEx.Clamp(rotor.Hardness * 0.80f, 0.35f, 0.76f);
            rotor.IsStatic = true;
            float effSup = MathEx.Clamp(0.48f - 0.12f * pawl.Resonance, 0.28f, 0.58f);
            float jointDamp = 0.55f * rr.TorqueLoadRatio;
            float stiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05, rr.StatorPart.MaterialDef.YoungsModulusGpa)) + 1f) / 3.65f);
            float pitchScale = MathEx.Clamp(0.022f / Math.Max(0.014f, pawl.Size), 0.65f, 1.25f);
            float hostTrans = 0f;
            if (rr.HostEnclosure != null && rr.HostEnclosure.IsHollow && rr.HostEnclosure != rr.RotorPart && rr.HostEnclosure != rr.StatorPart)
            {
                float z1 = rr.StatorPart.DrivingPointImpedanceNsPerM;
                float z2 = rr.HostEnclosure.DrivingPointImpedanceNsPerM;
                hostTrans = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
            }
            for (int c = 0; c < rr.DetentTimesSec.Count; c++)
            {
                float tClick = rr.DetentTimesSec[c];
                float vClick = rr.DetentSpeedsMs[c];
                float vEff = MathEx.Clamp(vClick, 0.35f, 4.5f);
                ModalSynthesizer.SynthesizeImpactPair(target, sr, new ImpactEvent(tClick, rr.ContactPositionM, Vec3.UnitY, vEff, 0.3f,
                    0.42f * (0.65f + 0.55f * rr.TorqueLoadRatio)), pawl, rotor, seed + c * 97, effSup, jointDamp);
                MechanismSynthesizer.SynthesizeLatchMechanism(target, sr, tClick,
                    MathEx.Clamp(0.028f * (vEff / 2.2f) * (0.45f + 0.55f * stiff), 0.008f, 0.075f), pitchScale, effSup, seed + c * 151 + 19);
                if (hostTrans > 1e-4f)
                {
                    var clickEv = new InverseImpactContactEvent
                    {
                        TimeSec = tClick, Striker = rr.RotorPart, Receiver = rr.StatorPart, HostEnclosure = rr.HostEnclosure,
                        NormalSpeedMs = vClick, EffectiveMassKg = Math.Min(rr.StatorPart.MassKg, rr.RotorPart.MassKg) * 0.55f,
                        ImpulseNs = Math.Min(rr.StatorPart.MassKg, rr.RotorPart.MassKg) * 0.55f * vClick * 1.4f,
                        SealedRatioAtImpact = rr.SealedRatio, PreloadRatio = rr.TorqueLoadRatio,
                        IsElasticSnapRelease = true, ContactPositionM = rr.ContactPositionM
                    };
                    Synthesize3DHollowEnclosure(target, sr, clickEv, rr.HostEnclosure, ContactTime(clickEv), 1.15f * hostTrans, seed + c * 53 + 7);
                }
            }
        }

        private static void SynthesizeElasticRingEvent(float[] target, int sr, InverseElasticRingEvent er, int seed)
        {
            bool fastened = er.ElasticPart.Spec.Support.Kind == InverseSupportKind.FastenedToParent;
            float minD = Math.Min(er.ElasticPart.Spec.DimensionsM.X, Math.Min(er.ElasticPart.Spec.DimensionsM.Y, er.ElasticPart.Spec.DimensionsM.Z));
            float maxD = Math.Max(er.ElasticPart.Spec.DimensionsM.X, Math.Max(er.ElasticPart.Spec.DimensionsM.Y, er.ElasticPart.Spec.DimensionsM.Z));
            float slend = 1f - MathEx.Clamp01((minD / Math.Max(0.002f, maxD)) / 0.25f);
            float maxDecay = fastened ? MathEx.Lerp(26f, 88f, slend) : MathEx.Lerp(45f, 150f, slend);
            float decayMs = MathEx.Clamp(er.SupportDecayMs * 0.55f, 14f, maxDecay);
            float clipSec = MathEx.Clamp(decayMs * 0.0045f + 0.06f, 0.08f, 0.65f);
            float amp = MathEx.Clamp(0.15f * er.SpringMix * (float)Math.Pow(Math.Max(1e-4f, er.EnergyJ) / 0.04f, 0.30), 0.018f, 0.25f);
            int start = Start(er.TimeSec, sr, target.Length);
            var local = new float[Math.Min(target.Length, Math.Max(64, (int)Math.Ceiling(clipSec * sr)))];
            var recipe = new AtomicRecipe
            {
                DurationSec = clipSec, Channels = 1, SampleRate = sr, AutoNormalize = false, TrimSilence = false,
                ListenerDistanceM = 0f, ReverbMix = 0f, Seed = seed
            };
            recipe.Layers.Add(new AtomicLayer
            {
                Kind = AtomicPrimitiveKind.CoilSpring, MaterialA = er.ElasticPart.Spec.Material,
                SizeAMm = er.CoilSizeMm, FreqStartHz = er.NaturalFreqHz, NormalLoad = er.Tension,
                DecayMs = decayMs, Resonance = MathEx.Clamp(er.ElasticPart.EquivalentBody.Resonance * 0.65f, 0.08f, 0.45f),
                AttackMs = 1.0f, Gain = amp, DurationSec = clipSec
            });
            AtomicRecipeSynthesizer.Synthesize(local, 1, sr, recipe);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) target[start + i] += local[i];
        }

        private static void AddContactAndShell(float[] target, int sr, InverseImpactContactEvent ev, int seed)
        {
            var a = ev.Striker.EquivalentBody;
            var b = ev.Receiver.EquivalentBody;
            bool isDistributedRim = !ev.IsElasticSnapRelease && (ev.Striker.IsHollow || ev.Receiver.IsHollow)
                && Math.Min(a.Size, b.Size) >= 0.09f;
            bool isHollowSnapLip = ev.IsElasticSnapRelease && (ev.Striker.IsHollow || ev.Receiver.IsHollow) && Math.Min(a.Size, b.Size) >= 0.09f;
            float tauRim = 0f, pairStiff = 0f, pairLoss = 0f;
            if (isDistributedRim)
            {
                float tol = ev.Striker.Spec.GeometricToleranceM + ev.Receiver.Spec.GeometricToleranceM;
                float span = Math.Max(ev.Receiver.Spec.DimensionsM.X, ev.Receiver.Spec.DimensionsM.Z);
                tauRim = MathEx.Clamp((tol + 0.0016f * span) / Math.Max(0.20f, ev.NormalSpeedMs), 0.0009f, 0.0050f);
                double eA = Math.Max(0.05, ev.Striker.MaterialDef.YoungsModulusGpa);
                double eB = Math.Max(0.05, ev.Receiver.MaterialDef.YoungsModulusGpa);
                float eEq = (float)(2.0 * eA * eB / (eA + eB));
                pairStiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05, eEq)) + 1.0f) / 3.65f);
                pairLoss = MathEx.Clamp01(0.5f * ((ev.Striker.MaterialDef.BaseDamping + ev.Receiver.MaterialDef.BaseDamping)
                    / 58f * 0.72f + (ev.Striker.MaterialDef.ViscoelasticLoss + ev.Receiver.MaterialDef.ViscoelasticLoss) * 0.90f));
            }
            float localScaleM = ev.Striker.IsHollow && ev.Receiver.IsHollow
                ? Math.Min(ev.Striker.LocalRimContactScaleM, ev.Receiver.LocalRimContactScaleM)
                : ev.Striker.LocalRimContactScaleM;
            float clipSec = MathEx.Clamp(0.18f + Math.Max(0.05f, ev.Receiver.DerivedSupportDecayMs * 0.0010f), 0.22f, 1.10f);
            float massPart = (float)Math.Pow(MathEx.Clamp(ev.EffectiveMassKg / Math.Max(1e-5f, ev.Striker.MassKg), 0.04f, 1.2f), 0.42);
            float lowVelScale = ev.NormalSpeedMs < 0.30f ? ev.NormalSpeedMs / 0.30f : 1f;
            float radScale = MathEx.Clamp((float)Math.Pow(Math.Max(0.008f, localScaleM) / 0.028f, 0.45), 0.48f, 1.10f);
            var recipe = new AtomicRecipe { Seed = seed, DurationSec = clipSec, Channels = 1, SampleRate = sr,
                ListenerDistanceM = 0f, ReverbMix = 0f, AutoNormalize = false, TrimSilence = false };
            recipe.Layers.Add(new AtomicLayer
            {
                Kind = ev.IsElasticSnapRelease || ev.Striker.IsHollow || ev.Receiver.IsHollow || Math.Min(a.Size, b.Size) < 0.09f
                    ? AtomicPrimitiveKind.MechLatch : AtomicPrimitiveKind.MaterialImpact,
                TimeSec = 0f, DurationSec = 0.06f,
                MaterialA = ev.Striker.Spec.Material, MaterialB = ev.Receiver.Spec.Material,
                ShapeA = ev.Striker.Spec.Shape, ShapeB = ev.Receiver.Spec.Shape,
                SizeAMm = MathEx.Clamp(localScaleM * 1000f, 4f, 180f),
                SizeBMm = MathEx.Clamp(b.Size * 1000f, 6f, 2000f),
                WallThicknessAMm = ev.Striker.IsHollow ? ev.Striker.EffectiveWallM * 1000f : -1f,
                WallThicknessBMm = ev.Receiver.IsHollow ? ev.Receiver.EffectiveWallM * 1000f : -1f,
                SpeedMs = ev.IsElasticSnapRelease && !isHollowSnapLip
                    ? MathEx.Clamp(ev.NormalSpeedMs * 1.12f, 0.10f, 11.5f)
                    : MathEx.Clamp(ev.NormalSpeedMs * (ev.IsElasticSnapRelease ? 1.45f : 1.35f), 0.10f, 18f),
                NormalLoad = MathEx.Clamp01(ev.PreloadRatio), SupportDecayMs = ev.Receiver.DerivedSupportDecayMs,
                Hardness = b.Hardness, Resonance = b.Resonance, Roughness = b.Roughness,
                Unevenness = Math.Max(a.Unevenness, b.Unevenness),
                AttackMs = isDistributedRim ? MathEx.Clamp(tauRim * 1000f * MathEx.Lerp(0.95f, 0.45f, pairStiff), 0.55f, 3.2f)
                    : isHollowSnapLip ? MathEx.Clamp(ContactTime(ev) * 1000f * 0.65f, 0.30f, 1.5f) : -1f,
                Gain = isDistributedRim ? MathEx.Clamp(0.24f * massPart * lowVelScale, 0.004f, 0.42f)
                    : isHollowSnapLip ? MathEx.Clamp(0.36f * massPart * lowVelScale, 0.01f, 0.54f)
                    : ev.IsElasticSnapRelease ? MathEx.Clamp(0.16f * massPart * lowVelScale * radScale, 0.005f, 0.28f)
                    : MathEx.Clamp(0.46f * massPart * lowVelScale, 0.006f, 1.15f)
            });
            var local = new float[(int)Math.Ceiling(clipSec * sr)];
            AtomicRecipeSynthesizer.Synthesize(local, 1, sr, recipe);
            var d = ev.Receiver.Spec.DimensionsM;
            float maxDimB = Math.Max(d.X, Math.Max(d.Y, d.Z));
            if (ev.HostEnclosure != null && ev.Receiver.Spec.Support.Kind == InverseSupportKind.FastenedToParent)
            {
                float hostMax = Math.Max(ev.HostEnclosure.Spec.DimensionsM.X, Math.Max(ev.HostEnclosure.Spec.DimensionsM.Y, ev.HostEnclosure.Spec.DimensionsM.Z));
                maxDimB = Math.Max(maxDimB, Math.Min(hostMax, 0.26f) * 0.55f);
            }
            float fBaffle = MathEx.Clamp(343f / (2f * Pi * 1.15f * Math.Max(0.01f, maxDimB)), 82f, 1400f);
            // Finite-baffle radiation removes the local solid-body recoil; panels and support carry it.
            var hp = new SvfFilter(); hp.SetCoefficients(fBaffle, 0.707f, sr);
            float lpAlpha = isDistributedRim ? DspPrimitives.ComputeOnePoleAlpha(MathEx.Clamp(
                (1.85f / tauRim) * (0.42f + 1.25f * pairStiff * pairStiff) * (1f - 0.22f * pairLoss), 750f, 3800f), sr) : 0f;
            float lp = 0f;
            int start = Start(ev.TimeSec, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++)
            {
                float value = MathEx.Sanitize(hp.ProcessHighPass(MathEx.Sanitize(local[i])));
                if (isDistributedRim) { lp = MathEx.Sanitize(lp + lpAlpha * (value - lp)); value = lp; }
                target[start + i] = MathEx.Sanitize(target[start + i] + value);
            }
        }

        private static float ContactTime(InverseImpactContactEvent ev)
        {
            double mass = ev.EffectiveMassKg * ev.Receiver.MassKg / Math.Max(1e-7f, ev.EffectiveMassKg + ev.Receiver.MassKg);
            double ea = Math.Max(0.01, ev.Striker.MaterialDef.YoungsModulusGpa) * 1e9;
            double eb = Math.Max(0.01, ev.Receiver.MaterialDef.YoungsModulusGpa) * 1e9;
            double modulus = 1.0 / (0.91 / ea + 0.91 / eb);
            double radius = Math.Max(0.0001, Math.Min(ev.Striker.EquivalentBody.Size, ev.Receiver.EquivalentBody.Size) * 0.25);
            return MathEx.Clamp((float)(2.87 * Math.Pow(mass * mass / Math.Max(1e-12,
                radius * modulus * modulus * ev.NormalSpeedMs), 0.2)), 0.000018f, 0.018f);
        }

        private static void Synthesize3DHollowEnclosure(float[] dst, int sr, InverseImpactContactEvent ev,
            DerivedPartPhysics part, float tau, float gain, int seed)
        {
            var d = part.Spec.DimensionsM;
            float loss = MathEx.Clamp01(part.MaterialDef.BaseDamping / 58f * 0.72f + part.MaterialDef.ViscoelasticLoss * 0.90f);
            float support = ModalSynthesizer.ComputeSupportSigma(part.DerivedSupportDecayMs);
            float stiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05, part.MaterialDef.YoungsModulusGpa)) + 1f) / 3.65f);
            AddBroadbandHollowBody(dst, sr, ev, part, tau, gain, loss, stiff, support, seed);
            float maxDim = Math.Max(d.X, Math.Max(d.Y, d.Z));
            if (maxDim >= 0.22f && part.EffectiveWallM / maxDim < 0.014f && loss < 0.22f)
                AddDiffuseCloud(dst, sr, ev, part, gain, loss, support, seed);
        }

        private static void AddBroadbandHollowBody(float[] dst, int sr, InverseImpactContactEvent ev,
            DerivedPartPhysics part, float tau, float gain, float loss, float stiff, float support, int seed)
        {
            var d = part.Spec.DimensionsM;
            float dx = Math.Max(0.001f, d.X), dy = Math.Max(0.001f, d.Y), dz = Math.Max(0.001f, d.Z);
            bool isPointHostExc = ev.IsElasticSnapRelease && part == ev.HostEnclosure;
            float tauSeat = isPointHostExc ? MathEx.Clamp(tau * 1.6f, 0.00020f, 0.0014f)
                : MathEx.Clamp(tau + 0.0014f * Math.Max(dx, dz) / Math.Max(0.25f, ev.NormalSpeedMs), 0.0008f, 0.0055f);
            float excDur = tauSeat * 3.2f;
            float fExc = MathEx.Clamp((1.65f / tauSeat) * (0.42f + 0.88f * stiff) * (1f - 0.25f * loss), 520f, 3600f);
            float alpha = DspPrimitives.ComputeOnePoleAlpha(fExc, sr);
            var modes = new SvfFilter[10];
            // Fixed-size stack storage; no allocations in the sample loop.
            Span<float> weights = stackalloc float[10];
            weights.Clear();
            float minSigma = float.MaxValue;
            float wallSupMul = part.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 0.30f : 0.62f;
            var rng = new DeterministicRng(seed);
            for (int k = 0; k < 10; k++)
            {
                float f, q, weight;
                if (k < 6)
                {
                    int face = k / 2;
                    bool second = (k & 1) != 0;
                    float a = face == 2 ? dz : dx, b = face == 0 ? dz : dy;
                    float area = face == 0 ? part.PanelAreaXzM2 : face == 1 ? part.PanelAreaXyM2 : part.PanelAreaYzM2;
                    float plate = face == 0 ? part.PanelFreqXzHz : face == 1 ? part.PanelFreqXyHz : part.PanelFreqYzHz;
                    float f11 = (float)Math.Sqrt(plate * plate + ev.SealedRatioAtImpact
                        * part.EnclosedAirSpringFreqHz * part.EnclosedAirSpringFreqHz);
                    float f21 = plate * (4f / (a * a) + 1f / (b * b)) / (1f / (a * a) + 1f / (b * b));
                    f = second ? f21 : f11;
                    float eta = 0.016f + loss * 0.14f + ev.PreloadRatio * 0.032f + (second ? 0.012f : 0f);
                    float sigma = Pi * f * eta + support * wallSupMul * (second ? 0.95f : 0.72f);
                    q = MathEx.Clamp(Pi * f / Math.Max(6.5f, sigma), 1.8f, 12.5f);
                    float ka = Pi * f * (float)Math.Sqrt(Math.Max(0f, area)) / 343f;
                    float rad = second ? ka * ka / (0.48f + ka * ka) : ka * ka / (0.35f + ka * ka);
                    float hertz = 1f / (1f + f * f / (fExc * fExc));
                    float localArea = isPointHostExc ? Math.Min(area, 0.030f) : area;
                    float modalMass = Math.Max(1e-4f, part.SurfaceMassDensityKgM2 * localArea * 0.25f);
                    weight = (ev.ImpulseNs / modalMass) * area * rad * hertz * (second ? 0.52f : 1f)
                        * (rng.NextFloat() < 0.5f ? -1f : 1f);
                }
                else
                {
                    if (part.CavityVolumeM3 <= 1e-6f) continue;
                    float lx = Math.Max(0.02f, dx - 2f * part.EffectiveWallM);
                    float ly = Math.Max(0.02f, dy - part.EffectiveBottomWallM);
                    float lz = Math.Max(0.02f, dz - 2f * part.EffectiveWallM);
                    f = k == 6 ? 343f / (2f * lx) : k == 7 ? 343f / (2f * lz)
                        : k == 8 ? 343f / (2f * ly) : 171.5f * (float)Math.Sqrt(1f / (lx * lx) + 1f / (lz * lz));
                    f *= MathEx.Lerp(1f, 0.86f, ev.SealedRatioAtImpact);
                    q = MathEx.Clamp(MathEx.Lerp(8.5f, 2.6f, loss) * MathEx.Lerp(0.62f, 1.15f, ev.SealedRatioAtImpact), 1.8f, 10.5f);
                    float area = 2f * (dx * dz + dx * dy + dy * dz);
                    float ka = Pi * f * (float)Math.Sqrt(area) / 343f;
                    float effBodyMass = isPointHostExc ? Math.Min(part.MassKg, Math.Max(0.035f, part.SurfaceMassDensityKgM2 * 0.035f)) : part.MassKg;
                    weight = area * ev.ImpulseNs / Math.Max(0.04f, effBodyMass)
                        * ka * ka / (0.35f + ka * ka) * (0.30f + 0.70f * ev.SealedRatioAtImpact)
                        * (rng.NextFloat() < 0.5f ? -1f : 1f);
                }
                if (isPointHostExc && k >= 6) weight *= 2.2f;
                if (!MathEx.IsFinite(f) || f < 20f || f >= sr * 0.42f) continue;
                modes[k].SetCoefficients(f, q, sr);
                weights[k] = MathEx.Sanitize(weight);
                // Q clamping changes the realized decay, so use the realized mode time constant.
                minSigma = Math.Min(minSigma, Pi * f / q);
            }
            if (minSigma == float.MaxValue) minSigma = 4.5f;
            int start = Start(ev.TimeSec, sr, dst.Length);
            int count = Math.Min(dst.Length - start, (int)(sr * MathEx.Clamp(7.5f / minSigma, 0.14f, 1.25f)));
            float weightSum = 0f;
            for (int k = 0; k < 10; k++) weightSum += Math.Abs(weights[k]);
            // Calibrate normalized modal pressure while preserving mode ratios.
            float bodyAmp = PressureScale * 1.65f * gain * MathEx.Clamp((float)Math.Pow(Math.Max(0f, weightSum), 0.72), 0f, 2.2f);
            float invWeightSum = weightSum > 1e-7f ? 1f / weightSum : 0f;
            var scatterHp = new SvfFilter(); scatterHp.SetCoefficients(180f, 0.707f, sr);
            float drive = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)sr, force = 0f;
                if (t < excDur)
                {
                    float u = t / excDur, v = t / tauSeat;
                    // Smooth finite Hertz-like pulse derivative, with asymmetric unloading.
                    float sn = (float)Math.Sin(Pi * u), cs = (float)Math.Cos(Pi * u);
                    float envelope = (float)Math.Exp(-v / 1.35f);
                    float pulse = (1.5f * Pi / 3.2f * (float)Math.Sqrt(Math.Max(0f, sn)) * cs
                        - (float)Math.Pow(Math.Max(0f, sn), 1.5f) / 1.35f) * envelope;
                    force = pulse + rng.NextGaussian() * sn * envelope;
                }
                drive = MathEx.Sanitize(drive + alpha * (force - drive));
                float sum = 0f;
                for (int k = 0; k < 10; k++)
                    if (weights[k] != 0f) sum += MathEx.Sanitize(modes[k].ProcessBandPassNoiseNorm(drive)) * weights[k] * invWeightSum;
                sum += MathEx.Sanitize(scatterHp.ProcessHighPass(drive * 0.26f * (0.35f + 0.65f * loss)));
                dst[start + i] = MathEx.Sanitize(dst[start + i] + bodyAmp * MathEx.Sanitize(sum));
            }
        }

        private static void SynthesizeSupportSurfaceRecoil(float[] dst, int sr, InverseImpactContactEvent ev, float tau, float scale = 1f)
        {
            float impulse = ev.VerticalSupportImpulseNs * ev.Receiver.SupportMomentumTransferRatio;
            float f = ev.Receiver.SupportFundamentalHz;
            if (ev.Receiver.Spec.Support.Kind == InverseSupportKind.FastenedToParent && ev.HostEnclosure != null
                && ev.HostEnclosure.SupportMomentumTransferRatio > 1e-4f)
            {
                impulse = ev.VerticalSupportImpulseNs * ev.HostEnclosure.SupportMomentumTransferRatio * 0.40f;
                f = ev.HostEnclosure.SupportFundamentalHz;
            }
            if (impulse <= 1e-4f) return;
            var modes = new SvfFilter[3];
            modes[0].SetCoefficients(f, 4.6f, sr);
            modes[1].SetCoefficients(f * 1.48f, 3.4f, sr);
            modes[2].SetCoefficients(f * 2.15f, 2.4f, sr);
            float alpha = DspPrimitives.ComputeOnePoleAlpha(f * 2.1f, sr), lp = 0f;
            int start = Start(ev.TimeSec, sr, dst.Length);
            float width = Math.Max(0.001f, tau);
            for (int i = 0; i < Math.Min(dst.Length - start, (int)(0.4f * sr)); i++)
            {
                float u = i / (sr * width);
                // Dimensionless derivative of an asymmetric contact force pulse.
                float drive = u < 12f ? (1f - u) * (float)Math.Exp(-u) : 0f;
                float value = 0f;
                for (int k = 0; k < 3; k++) value += modes[k].ProcessBandPassNoiseNorm(drive) / (k + 1f);
                value *= (float)Math.Exp(-(i / (float)sr) / 0.135f);
                lp = MathEx.Sanitize(lp + alpha * (value - lp));
                dst[start + i] = MathEx.Sanitize(dst[start + i] + PressureScale * impulse * lp * 36.0f * scale);
            }
        }

        private static void AddDiffuseCloud(float[] dst, int sr, InverseImpactContactEvent ev,
            DerivedPartPhysics p, float gain, float loss, float support, int seed)
        {
            var rng = new DeterministicRng(seed);
            float span = Math.Max(p.Spec.DimensionsM.X, Math.Max(p.Spec.DimensionsM.Y, p.Spec.DimensionsM.Z));
            var lines = new float[4][];
            var pos = new int[4];
            var state = new float[4];
            var taps = new float[4];
            var feedback = new float[4];
            float sigma = Math.Max(6.2f, support * 0.32f + loss * 85f);
            for (int k = 0; k < 4; k++)
            {
                int len = Math.Max(7, (int)(sr * span / 343f * (2.1f + k * 0.73f)));
                lines[k] = new float[len];
                feedback[k] = (float)Math.Exp(-sigma * len / sr);
            }
            var hp = new SvfFilter(); hp.SetCoefficients(105f, 0.71f, sr);
            float alpha = DspPrimitives.ComputeOnePoleAlpha(3400f, sr);
            int start = Start(ev.TimeSec, sr, dst.Length);
            int count = Math.Min(dst.Length - start, (int)(sr * 10f / sigma));
            for (int i = 0; i < count; i++)
            {
                float sum = 0;
                for (int k = 0; k < 4; k++) { state[k] = MathEx.Sanitize(state[k] + alpha * (lines[k][pos[k]] - state[k])); taps[k] = state[k]; sum += taps[k]; }
                float input = i < sr * 0.004f ? (rng.NextFloat() * 2f - 1f) * (1f - i / (sr * 0.004f)) : 0f;
                for (int k = 0; k < 4; k++)
                {
                    // Orthogonal four-line Hadamard scattering.
                    float h = k == 0 ? sum : k == 1 ? taps[0] - taps[1] + taps[2] - taps[3]
                        : k == 2 ? taps[0] + taps[1] - taps[2] - taps[3] : taps[0] - taps[1] - taps[2] + taps[3];
                    lines[k][pos[k]] = MathEx.Sanitize(input * 0.25f + h * 0.5f * feedback[k]);
                    pos[k] = (pos[k] + 1) % lines[k].Length;
                }
                dst[start + i] = MathEx.Sanitize(dst[start + i] + hp.ProcessHighPass(sum)
                    * PressureScale * gain * Math.Min(2.4f, ev.ImpulseNs) * 0.088f);
            }
        }

        private static void AddSlideMotion(float[] dst, int sr, InverseContinuousSlideEvent sl, int seed)
        {
            var a = sl.MovingPart.EquivalentBody;
            var b = sl.GuidePart.EquivalentBody;
            var keys = new System.Collections.Generic.List<SliderKeyframe> { new SliderKeyframe(0f, 0f) };
            float integratedDist = 0f;
            for (int k = 1; k <= 12; k++)
            {
                integratedDist += (SlideSpeed(sl, (k - 1) / 12f) + SlideSpeed(sl, k / 12f))
                    * 0.5f * sl.DurationSec / 12f;
                keys.Add(new SliderKeyframe(sl.DurationSec * k / 12f, integratedDist));
            }
            float totalTravelM = Math.Max(0.005f, integratedDist);
            if (integratedDist > 0f)
                for (int k = 1; k < keys.Count; k++)
                    keys[k] = new SliderKeyframe(keys[k].TimeSec, k == 12 ? totalTravelM
                        : Math.Min(totalTravelM, keys[k].PositionM / integratedDist * totalTravelM));
            var motion = new MechanismMotionRecipe
            {
                MinPositionM = 0f, MaxPositionM = totalTravelM, Keyframes = keys, EndContact = null,
                Friction = new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.RailSlide,
                    MaterialA = sl.MovingPart.Spec.Material, MaterialB = sl.GuidePart.Spec.Material,
                    ShapeA = sl.MovingPart.Spec.Shape, ShapeB = sl.GuidePart.Spec.Shape,
                    SizeAMm = MathEx.Clamp(sl.MovingPart.LocalRimContactScaleM * 1800f, 18f, 110f),
                    SizeBMm = MathEx.Clamp(b.Size * 1000f, 24f, 1800f),
                    WallThicknessBMm = sl.GuidePart.IsHollow ? sl.GuidePart.EffectiveWallM * 1000f : -1f,
                    NormalLoad = MathEx.Clamp01(0.22f + 0.42f * (float)Math.Log10(1.0 + sl.NormalForceN * 0.18)),
                    Roughness = a.Roughness, Unevenness = Math.Max(a.Unevenness, b.Unevenness),
                    SupportDecayMs = sl.GuidePart.DerivedSupportDecayMs,
                    Gain = MathEx.Clamp(0.10f * (float)Math.Pow(Math.Max(0.1f, sl.NormalForceN) / 25.0, 0.48)
                        * (float)Math.Pow(Math.Max(0.025f, sl.PeakSpeedMs) / 0.60, 0.42), 0.012f, 0.28f)
                }
            };
            var recipe = new AtomicRecipe { Seed = seed, DurationSec = sl.DurationSec, Channels = 1,
                SampleRate = sr, ListenerDistanceM = 0f, ReverbMix = 0f, AutoNormalize = false,
                TrimSilence = false, SliderMotion = motion };
            var local = new float[(int)Math.Ceiling(sl.DurationSec * sr)];
            AtomicRecipeSynthesizer.Synthesize(local, 1, sr, recipe);
            int start = Start(sl.StartTimeSec, sr, dst.Length);
            for (int i = 0; i < local.Length && start + i < dst.Length; i++) dst[start + i] += local[i];
        }

        private static float SlideSpeed(InverseContinuousSlideEvent sl, float u)
        {
            float t = MathEx.Clamp01(u < 0.4f ? u / 0.4f : (u - 0.4f) / 0.6f);
            t = t * t * (3f - 2f * t);
            return Math.Max(0f, u < 0.4f ? MathEx.Lerp(sl.InitialSpeedMs, sl.PeakSpeedMs, t)
                : MathEx.Lerp(sl.PeakSpeedMs, sl.TerminalSpeedMs, t));
        }

        private static void AddSoundboard(float[] dst, int sr, InverseContinuousSlideEvent sl, int seed)
        {
            var rng = new DeterministicRng(seed);
            var pink = new PinkNoiseFilter();
            var modes = new SvfFilter[6];
            var p = sl.MovingPart.IsHollow ? sl.MovingPart : sl.GuidePart;
            for (int k = 0; k < modes.Length; k++)
            {
                float fundamental = k < 3 ? p.PanelFreqXzHz : sl.GuidePart.PanelFreqXyHz;
                modes[k].SetCoefficients(MathEx.Clamp(fundamental * (1.15f + (k % 3) * 0.95f), 190f, 1450f), 1.45f + k * 0.18f, sr);
            }
            int start = Start(sl.StartTimeSec, sr, dst.Length);
            int count = Math.Min(dst.Length - start, (int)(sl.DurationSec * sr));
            float travel = 0f, pulse = 0f;
            float meanSpeed = Math.Max(0.001f, 0.2f * sl.InitialSpeedMs + 0.5f * sl.PeakSpeedMs + 0.3f * sl.TerminalSpeedMs);
            for (int i = 0; i < count; i++)
            {
                float u = i / Math.Max(1f, sl.DurationSec * sr), speed = SlideSpeed(sl, u);
                travel += speed / sr;
                float uPos = MathEx.Clamp01(travel / (meanSpeed * sl.DurationSec));
                float rough = pink.Process(rng.NextFloat() * 2f - 1f);
                float rate = speed / Math.Max(0.0003f, sl.RailClearanceM + 0.0005f);
                pulse *= 0.82f;
                if (rng.NextFloat() < Math.Min(0.25f, rate / sr)) pulse += rng.NextFloat() * 2f - 1f;
                float force = (float)Math.Sqrt(Math.Max(0.1f, sl.NormalForceN) / 12.0f)
                    * (float)Math.Sqrt(speed) * (0.12f * rough + pulse);
                float sum = 0;
                for (int k = 0; k < modes.Length; k++)
                {
                    float phi = (float)Math.Sin(Pi * (k % 3 + 1) * (0.08f + 0.84f * uPos));
                    sum += modes[k].ProcessBandPassUnity(force * phi) * phi / (k + 1f);
                }
                float envelope = MathEx.Clamp01(i / (0.015f * sr)) * MathEx.Clamp01((count - 1 - i) / (0.02f * sr));
                dst[start + i] += PressureScale * sum * envelope * 0.012f;
            }
        }

        private static void AddAir(float[] dst, int sr, InverseAirDisplacementEvent ev, int seed)
        {
            if (ev.DurationSec <= 0f) return;
            var rng = new DeterministicRng(seed);
            float gapHz = Math.Max(85f, ev.GapCharacteristicHz);
            var bp = new SvfFilter(); bp.SetCoefficients(gapHz, 0.75f, sr);
            var lp = new SvfFilter(); lp.SetCoefficients(gapHz * 2f, 0.75f, sr);
            float onset = ev.PeakTimeSec - ev.DurationSec * 0.5f;
            int first = Math.Max(0, (int)(onset * sr));
            int end = Math.Min(dst.Length, (int)((onset + ev.DurationSec) * sr));
            for (int i = first; i < end; i++)
            {
                float phase = MathEx.Clamp01((i / (float)sr - onset) / ev.DurationSec);
                float env = (float)Math.Sin(Pi * phase); env *= env;
                float x = env * (1f + 0.25f * (rng.NextFloat() * 2f - 1f));
                dst[i] += PressureScale * 0.42f * ev.DisplacedFlowM3PerSec * lp.ProcessLowPass(bp.ProcessBandPassUnity(x));
            }
        }

        private static void ApplyDynamicCavity(float[] dst, int sr, DynamicCavityTrack track, int startSample = 0)
        {
            if (track == null || track.Keyframes == null || track.Keyframes.Count == 0) return;
            var keys = track.Keyframes;
            var line = new float[(int)Math.Ceiling(2f * CavityResonator.MaxActiveLengthM / 343f * sr) + 4];
            int write = 0, key = 0;
            float lp = 0f, dc = 0f, radLp = 0f;
            float smooth = DspPrimitives.ComputeOnePoleAlpha(120f, sr);
            float length = MathEx.Clamp(keys[0].EffectiveLengthM, 0.005f, 5f), open = MathEx.Clamp01(keys[0].OpenRatio);
            for (int i = startSample; i < dst.Length; i++)
            {
                float time = i / (float)sr;
                while (key + 1 < keys.Count && keys[key + 1].TimeSec <= time) key++;
                var a = keys[key]; var b = keys[Math.Min(key + 1, keys.Count - 1)];
                float t = MathEx.Clamp01((time - a.TimeSec) / Math.Max(1e-6f, b.TimeSec - a.TimeSec));
                open += smooth * (MathEx.Clamp01(MathEx.Lerp(a.OpenRatio, b.OpenRatio, t)) - open);
                length += smooth * (MathEx.Clamp(MathEx.Lerp(a.EffectiveLengthM, b.EffectiveLengthM, t), 0.005f, 5f) - length);
                float brightness = MathEx.Lerp(0.10f, 0.72f, open), damping = MathEx.Lerp(0.52f, 0.30f, open);
                float apertureRad = (float)Math.Sqrt(open) * MathEx.Lerp(1.0f, 0.48f, open);
                float wetMix = 0.14f * apertureRad;
                float read = write - Math.Max(1f, 2f * length / 343f * sr);
                if (read < 0f) read += line.Length;
                int index = (int)read; float fraction = read - index;
                float delayed = MathEx.Lerp(line[index], line[(index + 1) % line.Length], fraction);
                float lengthAtten = MathEx.Clamp((float)Math.Pow(0.25 / Math.Max(0.02, length), 0.16), 0.55f, 1.35f);
                float cutoff = MathEx.Clamp(MathEx.Lerp(12500f, 1100f, damping) * lengthAtten * MathEx.Lerp(0.85f, 1.25f, brightness), 120f, sr * 0.42f);
                float alpha = DspPrimitives.ComputeOnePoleAlpha(cutoff, sr);
                lp += alpha * (delayed - lp);
                dc += DspPrimitives.ComputeOnePoleAlpha(20f, sr) * (lp - dc);
                float x = MathEx.Sanitize(dst[i]);
                float feedback = MathEx.Clamp(MathEx.Lerp(0.54f, 0.20f, damping), 0.05f, 0.58f);
                float inputScale = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.08f, 1f - feedback * feedback)) * 0.86f, 0.24f, 0.88f);
                float value = x * inputScale - (lp - dc) * feedback;
                line[write] = MathEx.Sanitize(value); write = (write + 1) % line.Length;
                float apertureScale = MathEx.Clamp((float)Math.Pow(0.25 / Math.Max(0.025, length), 0.35), 0.65f, 1.85f);
                float radHz = MathEx.Clamp(MathEx.Lerp(160f, 1450f, brightness) * apertureScale, 40f, sr * 0.35f);
                radLp += DspPrimitives.ComputeOnePoleAlpha(radHz, sr) * (value - radLp);
                float wet = value * MathEx.Lerp(0.62f, 0.26f, brightness)
                    + (value - radLp) * MathEx.Lerp(0.38f, 0.74f, brightness);
                dst[i] = MathEx.Sanitize(x * (1f - wetMix) + wet * wetMix);
            }
        }

        private static int Start(float time, int sr, int length) => MathEx.Clamp((int)(time * sr), 0, length);
        private static void Sanitize(float[] samples, int startSample = 0)
        {
            for (int i = startSample; i < samples.Length; i++) samples[i] = MathEx.Sanitize(samples[i]);
        }
    }
}
