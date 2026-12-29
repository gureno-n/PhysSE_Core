using System;
using static PhysSE.Core.InverseEnclosureSynthesizer;

namespace PhysSE.Core
{
    internal static class InverseImpactSynthesizer
    {
        internal static void SynthesizeImpactEvent(float[] target, int sr, InverseImpactContactEvent ev, int seed) {
            if (ev.NormalSpeedMs <= 1e-6f || ev.EffectiveMassKg <= 0f) return;
            var a = ev.Striker.EquivalentBody.Clone();
            var b = ev.Receiver.EquivalentBody.Clone();
            b.IsStatic = true;
            float massRatio = MathEx.Clamp(ev.EffectiveMassKg / Math.Max(1e-5f, ev.Striker.MassKg), 0.05f, 1.2f);
            float tau = ContactTime(ev);
            if (ev.IsFreeImpact) {
                float strikerIntact = ev.FractureDampingStriker > 0f ? 1f / (1f + ev.FractureDampingStriker * 0.12f) : 1f;
                float receiverIntact = ev.FractureDampingReceiver > 0f ? 1f / (1f + ev.FractureDampingReceiver * 0.12f) : 1f;
                float maxFracDamp = Math.Max(ev.FractureDampingStriker, ev.FractureDampingReceiver);
                float recoilIntact = maxFracDamp > 0f ? MathEx.Clamp(1f / (1f + maxFracDamp * 0.08f), 0.12f, 1f) : 1f;
                float freeScale = InverseEnergyGain.ComputeFreeImpactAmplitudeScale(ev.EffectiveMassKg, ev.Striker.MassKg, ev.NormalSpeedMs);
                if (maxFracDamp > 0f) freeScale *= MathEx.Lerp(1f, 0.68f, MathEx.Clamp01(maxFracDamp / 45f));
                if (freeScale <= 0f) return;
                var impactEv = new ImpactEvent(ev.TimeSec, ev.ContactPositionM, new Vec3(0f, 1f, 0f), ev.NormalSpeedMs, ev.TangentialSpeedMs, freeScale, true, null, null);
                ModalSynthesizer.SynthesizeImpactPair(target, sr, impactEv, a, b, seed, 0f, 0f, ev.FractureDampingStriker, ev.FractureDampingReceiver);
                // Micro-asperity collisions briefly radiate above the structural modes.
                var rng = new DeterministicRng(unchecked(seed + 59));
                float avgRough = 0.5f * (a.Roughness + b.Roughness);
                float amplitude = freeScale * (0.04f + 0.14f * avgRough) * (0.5f + 0.5f * a.Roughness);
                var hp = new SvfFilter(); hp.SetCoefficients(2200f, 0.707f, sr);
                int start = Start(ev.TimeSec, sr, target.Length), count = Math.Max(1, (int)(sr * 0.0025f));
                for (int i = 0; i < count && start + i < target.Length; i++) {
                    float u = i / (float)count;
                    float envelope = (float)Math.Sin(Math.PI * u) * (1f - u);
                    target[start + i] += amplitude * hp.ProcessHighPass(rng.NextFloat() * 2f - 1f) * envelope;
                }
                if (ev.Receiver.IsHollow && receiverIntact >= 0.12f) Synthesize3DHollowEnclosure(target, sr, ev, ev.Receiver, tau, 0.85f * receiverIntact, seed + 2);
                if (ev.Striker.IsHollow && strikerIntact >= 0.12f) Synthesize3DHollowEnclosure(target, sr, ev, ev.Striker, tau, 0.68f * strikerIntact, seed + 1);
                if (ev.HostEnclosure != null && ev.HostEnclosure.IsHollow && ev.HostEnclosure != ev.Receiver && ev.HostEnclosure != ev.Striker) {
                    float z1 = ev.Receiver.DrivingPointImpedanceNsPerM;
                    float z2 = ev.HostEnclosure.DrivingPointImpedanceNsPerM;
                    float transmission = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
                    Synthesize3DHollowEnclosure(target, sr, ev, ev.HostEnclosure, tau, 0.24f * transmission, seed + 3);
                }
                SynthesizeSupportSurfaceRecoil(target, sr, ev, tau, recoilIntact);
            }
            else {
                float impulseScale = (float)Math.Pow(massRatio, 0.45) * (ev.IsElasticSnapRelease ? 0.95f : 0.65f);
                if (ev.NormalSpeedMs < 0.25f) impulseScale *= ev.NormalSpeedMs / 0.25f;
                AddContactAndShell(target, sr, ev, seed);
                if (!ev.Striker.IsHollow && !ev.Receiver.IsHollow && Math.Min(a.Size, b.Size) >= 0.075f) {
                    var impactEv = new ImpactEvent(ev.TimeSec, ev.ContactPositionM, new Vec3(0f, 1f, 0f), ev.NormalSpeedMs, 0f, impulseScale * 0.35f);
                    ModalSynthesizer.SynthesizeImpactPair(target, sr, impactEv, a, b, seed, 0.12f, MathEx.Clamp01(0.45f * ev.PreloadRatio));
                }
                if (ev.Receiver.IsHollow) Synthesize3DHollowEnclosure(target, sr, ev, ev.Receiver, tau, 1f, seed);
                if (ev.Striker.IsHollow) Synthesize3DHollowEnclosure(target, sr, ev, ev.Striker, tau, 0.38f, seed + 1);
                if (ev.HostEnclosure != null && ev.HostEnclosure.IsHollow && ev.HostEnclosure != ev.Receiver && ev.HostEnclosure != ev.Striker) {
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
        internal static void SynthesizeFractureEvent(float[] scratch, int sr, InverseFractureEvent frac, float durationSec, int seed, InverseSpatialBus bus) {
            if (frac.TimeSec >= durationSec) return;
            var a = frac.Striker.EquivalentBody.Clone();
            var b = frac.Receiver.EquivalentBody.Clone();
            b.IsStatic = true;
            int fracIdx = frac.FracturedIsStriker ? 0 : 1;
            var debBody = frac.FracturedIsStriker ? a : b;
            var flrBody = frac.FracturedIsStriker ? b : a;
            float crackSpanSec = Math.Max(0.68f, DebrisSynthesizer.FractureWindowSec(debBody.Material) + 0.58f);
            int crackCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(frac.TimeSec, crackSpanSec, 0f, durationSec, sr);
            if (crackCount <= 0) return;
            var local = new float[crackCount];
            var impactEv = new ImpactEvent(0f, frac.ContactPositionM, Vec3.UnitY, frac.NormalSpeedMs, 0f, 1f);
            DebrisSynthesizer.SynthesizeFractureCrack(local, sr, impactEv, a, b, frac.FragmentScale, frac.Severity, fracIdx, seed + 701);
            DebrisSynthesizer.SynthesizeMicroDebrisCloud(local, sr, impactEv, a, b, frac.FragmentScale, frac.Severity, fracIdx, seed + 907);
            int start = Start(frac.TimeSec, sr, scratch.Length);
            for (int i = 0; i < local.Length && start + i < scratch.Length; i++) scratch[start + i] += local[i] * 0.68f;
            bus.SubmitStatic("Fractures", frac.TimeSec, durationSec, frac.ContactPositionM, frac.Receiver, frac.HostEnclosure, InverseEnergyGain.ComputeContactDissipatedWorkJ(debBody == a ? frac.Striker.MassKg : frac.Receiver.MassKg, frac.NormalSpeedMs));
            foreach (var drop in frac.DebrisDrops) {
                if (drop.FloorHitTimeSec >= durationSec) continue;
                int dropCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(drop.FloorHitTimeSec, 0.25f, 0f, durationSec, sr);
                if (dropCount <= 0) continue;
                local = new float[dropCount];
                var shifted = new DebrisDropEvent(Math.Max(0f, drop.LaunchTimeSec - drop.FloorHitTimeSec), 0f, drop.LaunchPos, drop.HitPos, drop.HitSpeed, drop.PieceSize, drop.IsWaterDrop, drop.BounceIndex, drop.ScaleTier, drop.Seed);
                DebrisSynthesizer.SynthesizeDebrisBounce(local, sr, shifted, debBody.Material, flrBody.Material, debBody.Hardness, flrBody.Hardness, debBody.Resonance, frac.Severity, 0f);
                start = Start(drop.FloorHitTimeSec, sr, scratch.Length);
                for (int i = 0; i < local.Length && start + i < scratch.Length; i++) scratch[start + i] += local[i] * 0.68f;
                bus.SubmitStatic("DebrisDrops", drop.FloorHitTimeSec, drop.FloorHitTimeSec + 0.25f, drop.HitPos, null, null, InverseEnergyGain.ComputeContactDissipatedWorkJ(DebrisMass(drop.PieceSize, frac.FracturedIsStriker ? frac.Striker : frac.Receiver), drop.HitSpeed));
            }
            foreach (var roll in frac.DebrisRolls) {
                if (roll.StartTimeSec >= durationSec) continue;
                int rollCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(roll.StartTimeSec, roll.DurationSec, 0.08f, durationSec, sr);
                if (rollCount <= 0) continue;
                local = new float[rollCount];
                var shifted = new RollingEvent(0f, roll.DurationSec, roll.StartPosition, roll.EndPosition, roll.InitialSpeed, roll.BodyRadius, roll.PieceSize, roll.IsDebris, roll.IsRollableShape, roll.Seed);
                DebrisSynthesizer.SynthesizeDebrisRoll(local, sr, shifted, debBody.Material, flrBody.Material, debBody.Hardness, debBody.Resonance, frac.Severity, 0f);
                start = Start(roll.StartTimeSec, sr, scratch.Length);
                for (int i = 0; i < local.Length && start + i < scratch.Length; i++) scratch[start + i] += local[i] * 0.68f;
                bus.SubmitStatic("DebrisRolls", roll.StartTimeSec, roll.StartTimeSec + roll.DurationSec, Vec3.Lerp(roll.StartPosition, roll.EndPosition, 0.5f), null, null, InverseEnergyGain.ComputeContactDissipatedWorkJ(DebrisMass(roll.PieceSize, frac.FracturedIsStriker ? frac.Striker : frac.Receiver), roll.InitialSpeed));
            }
        }
        internal static void SynthesizeRollingEvent(float[] target, int sr, InverseRollingEvent rl, float durationSec, int seed) {
            int localCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(rl.StartTimeSec, rl.DurationSec, 0.14f, durationSec, sr);
            if (localCount <= 0) return;
            var local = new float[localCount];
            var a = rl.MovingPart.EquivalentBody.Clone();
            var b = rl.SurfacePart.EquivalentBody.Clone();
            b.IsStatic = true;
            float resSup = (rl.SurfacePart.IsHollow || rl.SurfacePart.Spec.Shape == ShapeKind.Plate) ? 0.45f : 0.28f;
            var rollingEv = new RollingEvent(0f, rl.DurationSec, rl.StartPositionM, rl.EndPositionM, rl.InitialSpeedMs, rl.BodyRadiusM, a.Size, false, rl.IsRollableShape, seed);
            FrictionSynthesizer.SynthesizeRolling(local, sr, rollingEv, a, b, seed, resSup, rl.EndSpeedMs);
            for (int i = 0; i < local.Length; i++) local[i] *= 4.8f;
            if (rl.SurfacePart.IsHollow || rl.SurfacePart.Spec.Shape == ShapeKind.Plate || rl.SurfacePart.Spec.Support.Kind == InverseSupportKind.RestingOnSurface) {
                var modes = new SvfFilter[3];
                float[] ratios = { 0.85f, 1.48f, 2.25f };
                for (int k = 0; k < modes.Length; k++)
                    modes[k].SetCoefficients(MathEx.Clamp(rl.SurfacePart.PanelFreqXzHz * ratios[k], 95f, 720f), 1.05f, sr);
                float gain = 0.035f * MathEx.Clamp((float)Math.Sqrt(Math.Max(0.05f, rl.NormalForceN) / 3.0f), 0.2f, 0.85f);
                for (int i = 0; i < local.Length; i++) {
                    float rawDrive = local[i], coupled = 0f;
                    for (int k = 0; k < modes.Length; k++) coupled += modes[k].ProcessBandPassNoiseNorm(rawDrive) / (k + 1f);
                    local[i] += gain * coupled;
                }
            }
            int start = Start(rl.StartTimeSec, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) target[start + i] += local[i];
        }
        internal static float DebrisMass(float sizeM, DerivedPartPhysics part) {
            float size = Math.Max(0f, sizeM);
            return Math.Min(part.MassKg, part.MaterialDef.DensityKgM3 * size * size * size);
        }
    }
}
