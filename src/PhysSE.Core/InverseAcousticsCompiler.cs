using System;

namespace PhysSE.Core
{
    public static class InverseAcousticsCompiler
    {
        public static CompiledInversePlan Compile(InverseSceneSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            spec.Validate();
            var plan = new CompiledInversePlan { Scene = spec };
            foreach (var part in spec.Parts)
                plan.PartsById[part.Id] = DerivedPartPhysics.Derive(part, spec.Microphone);
            var seedTracker = new InverseEventSeedTracker();

            InverseMechanismCompiler.CompileHingedClosures(spec, plan);
            InverseMechanismCompiler.CompileLinearSlides(spec, plan, seedTracker);
            InverseMechanismCompiler.CompileCamSnaps(spec, plan);
            InverseImpactCompiler.CompileFreeImpacts(spec, plan, seedTracker);
            InverseImpactCompiler.CompileRolling(spec, plan);
            InverseMechanismTimingCompiler.CompileRotaryRatchets(spec, plan, seedTracker);
            InverseMechanismTimingCompiler.CompileThreadedRotations(spec, plan, seedTracker);
            InverseMechanismTimingCompiler.CompileElasticReleases(spec, plan);
            InverseSheetFluidCompiler.CompileSheetDeformations(spec, plan, seedTracker);
            InverseSheetFluidCompiler.CompileFluidInteractions(spec, plan);
            InverseAirCombustionCompiler.CompileAirflows(spec, plan);
            InverseAirCombustionCompiler.CompileCombustion(spec, plan);

            SortEvents(plan);
            plan.EstimatedDurationSec = ComputeEstimatedDurationSec(spec, plan);
            return plan;
        }

        private static void SortEvents(CompiledInversePlan plan)
        {
            plan.SheetDeformations.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.FluidPours.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.FluidImpacts.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.Airflows.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.Combustions.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.Fractures.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.Rolls.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.RotaryRatchets.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.ElasticRings.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.AirEvents.Sort((a, b) => a.PeakTimeSec.CompareTo(b.PeakTimeSec));
            plan.Impacts.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.Slides.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            foreach (var e in plan.Fractures)
            {
                e.DebrisDrops.Sort((a, b) => a.FloorHitTimeSec.CompareTo(b.FloorHitTimeSec));
                e.DebrisRolls.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            }
        }

        private static float ComputeEstimatedDurationSec(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            float maxEventEnd = 0f;
            foreach (var e in plan.Impacts) maxEventEnd = Math.Max(maxEventEnd, e.TimeSec);
            foreach (var e in plan.Slides) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.AirEvents) maxEventEnd = Math.Max(maxEventEnd, e.PeakTimeSec + e.DurationSec * 0.5f);
            foreach (var track in plan.DynamicCavities)
                foreach (var frame in track.Keyframes) maxEventEnd = Math.Max(maxEventEnd, frame.TimeSec);
            foreach (var e in plan.Fractures)
            {
                maxEventEnd = Math.Max(maxEventEnd, e.TimeSec + DebrisSynthesizer.FractureWindowSec(
                    (e.FracturedIsStriker ? e.Striker : e.Receiver).Spec.Material));
                foreach (var drop in e.DebrisDrops) maxEventEnd = Math.Max(maxEventEnd, drop.FloorHitTimeSec + 0.22f);
                foreach (var roll in e.DebrisRolls) maxEventEnd = Math.Max(maxEventEnd, roll.StartTimeSec + roll.DurationSec);
            }
            foreach (var e in plan.Rolls) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.RotaryRatchets) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.ElasticRings) maxEventEnd = Math.Max(maxEventEnd, e.TimeSec + e.SupportDecayMs * 0.001f);
            foreach (var e in plan.SheetDeformations)
            {
                maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
                foreach (float time in e.BucklingSnapTimesSec)
                    maxEventEnd = Math.Max(maxEventEnd, time + e.SnapPulseWidthSec);
            }
            foreach (var e in plan.FluidPours) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.FluidImpacts) maxEventEnd = Math.Max(maxEventEnd, e.TimeSec + e.EstimatedTailSec);
            foreach (var e in plan.Airflows) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.Combustions) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            return spec.DurationSec > 0f ? MathEx.Clamp(spec.DurationSec, InversePhysicsContract.MinDurationSec, InversePhysicsContract.MaxDurationSec)
                : MathEx.Clamp(maxEventEnd + 0.55f, 0.35f, InversePhysicsContract.MaxDurationSec);
        }
    }
}
