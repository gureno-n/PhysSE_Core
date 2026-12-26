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
            repPos = plan.Impacts.Count > 0 ? plan.Impacts[0].ContactPositionM
                : count > 0 ? first : plan.Scene.Parts[0].PositionM;
            return count >= 2 && (max - min).Length > 0.10f;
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
