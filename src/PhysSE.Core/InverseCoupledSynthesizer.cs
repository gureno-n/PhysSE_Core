using System;
using System.Diagnostics;

namespace PhysSE.Core
{
    /// <summary>Couples contact synthesis to structural and acoustic energy paths.</summary>
    public static class InverseCoupledSynthesizer
    {
        private const float Pi = (float)Math.PI;

        public static RenderResult Render(InverseSceneSpec spec)
        {
            var sw = Stopwatch.StartNew();
            return RenderCore(InverseAcousticsCompiler.Compile(spec), null, sw);
        }

        public static RenderResult RenderPlan(CompiledInversePlan plan) => RenderPlan(plan, null);

        public static RenderResult RenderPlan(CompiledInversePlan plan, WavBitDepth? topLevelBitDepth)
        {
            var sw = Stopwatch.StartNew();
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (plan.Scene == null) throw new ArgumentException("A scene is required.", nameof(plan));
            plan.Scene.Validate();
            return RenderCore(plan, topLevelBitDepth, sw);
        }

        public static RenderResult RenderDocument(InverseSceneDocument document)
        {
            if (document == null || document.Spec == null) throw new ArgumentException("A document with a scene is required.", nameof(document));
            var plan = InverseAcousticsCompiler.Compile(document.Spec);
            return RenderPlan(plan, document.ResolvedConfig != null ? (WavBitDepth?)document.ResolvedConfig.BitDepth : null);
        }

        private static RenderResult RenderCore(CompiledInversePlan plan, WavBitDepth? topLevelBitDepth, Stopwatch sw)
        {
            var config = InverseResolvedConfig.Resolve(plan.Scene, plan.EstimatedDurationSec, topLevelBitDepth);
            var diagnostics = new InverseRenderDiagnostics { ResolvedConfig = config.Clone() };
            if (plan.DiagnosticNotes != null) diagnostics.Notes.AddRange(plan.DiagnosticNotes);
            var bus = new InverseSpatialBus(plan, config, diagnostics);
            SynthesizeEvents(plan, config, bus);
            float[] output = bus.Finish(out int channels);
            return FinishRender(output, channels, plan.Scene.Export, config, diagnostics, sw);
        }

        private static void SynthesizeEvents(CompiledInversePlan plan, InverseResolvedConfig config, InverseSpatialBus bus)
        {
            var seedTracker = new InverseEventSeedTracker();
            var spec = plan.Scene;
            int sr = config.SampleRate;
            float durationSec = config.DurationSec;
            var scratch = bus.Scratch;
            for (int idx = 0; idx < plan.Impacts.Count; idx++)
            {
                var ev = plan.Impacts[idx];
                if (ev.TimeSec >= durationSec) continue;
                InverseImpactSynthesizer.SynthesizeImpactEvent(scratch, sr, ev, seedTracker.NextSeed(InverseEventSeed.ForImpactEvent(spec.Seed, ev)));
                bus.SubmitStatic("Impacts", ev.TimeSec, durationSec, ev.ContactPositionM, ev.Receiver, ev.HostEnclosure, InverseEnergyGain.ComputeContactDissipatedWorkJ(ev.EffectiveMassKg, ev.NormalSpeedMs));
            }
            for (int idx = 0; idx < plan.Fractures.Count; idx++)
            {
                var frac = plan.Fractures[idx];
                if (frac.TimeSec >= durationSec) continue;
                int seed = seedTracker.NextSeed(InverseEventSeed.ForFractureEvent(spec.Seed, frac));
                InverseImpactSynthesizer.SynthesizeFractureEvent(scratch, sr, frac, durationSec, seed, bus);
            }
            for (int idx = 0; idx < plan.Rolls.Count; idx++)
            {
                var rl = plan.Rolls[idx];
                if (rl.StartTimeSec >= durationSec || rl.DurationSec <= 0f) continue;
                int seed = seedTracker.NextSeed(InverseEventSeed.ForRollingEvent(spec.Seed, rl));
                InverseImpactSynthesizer.SynthesizeRollingEvent(scratch, sr, rl, durationSec, seed);
                bus.SubmitMoving("Rolls", rl.StartTimeSec, rl.DurationSec, rl.StartPositionM, rl.EndPositionM,
                    rl.SurfacePart, null, InverseEnergyGain.ComputeFrictionPowerW(rl.NormalForceN, rl.InitialSpeedMs) * rl.DurationSec);
            }
            for (int idx = 0; idx < plan.RotaryRatchets.Count; idx++)
            {
                var rr = plan.RotaryRatchets[idx];
                if (rr.StartTimeSec >= durationSec) continue;
                InverseMechanismSynthesizer.SynthesizeRotaryRatchetEvent(scratch, sr, rr, seedTracker.NextSeed(InverseEventSeed.ForRotaryRatchetEvent(spec.Seed, rr)));
                bus.SubmitStatic("RotaryRatchets", rr.StartTimeSec, rr.StartTimeSec + rr.DurationSec, rr.ContactPositionM, rr.StatorPart, rr.HostEnclosure, InverseMechanismSynthesizer.RatchetWork(rr));
            }
            for (int idx = 0; idx < plan.ElasticRings.Count; idx++)
            {
                var er = plan.ElasticRings[idx];
                if (er.TimeSec >= durationSec) continue;
                InverseMechanismSynthesizer.SynthesizeElasticRingEvent(scratch, sr, er, durationSec, seedTracker.NextSeed(InverseEventSeed.ForElasticRingEvent(spec.Seed, er)));
                bus.SubmitStatic("ElasticRings", er.TimeSec, durationSec, er.PositionM, er.ElasticPart, er.HostEnclosure, er.EnergyJ);
            }
            for (int idx = 0; idx < plan.Slides.Count; idx++)
            {
                var sl = plan.Slides[idx];
                if (sl.StartTimeSec >= durationSec || sl.DurationSec <= 0f) continue;
                InverseMechanismSynthesizer.SynthesizeSlideEvent(scratch, sr, sl, durationSec, seedTracker.NextSeed(InverseEventSeed.ForSlideEvent(spec.Seed, sl)));
                bus.SubmitMoving("Slides", sl.StartTimeSec, sl.DurationSec, sl.StartPositionM, sl.EndPositionM, sl.GuidePart, sl.HostEnclosure ?? sl.MovingPart, InverseEnergyGain.ComputeFrictionPowerW(sl.NormalForceN, sl.PeakSpeedMs) * sl.DurationSec);
            }
            for (int idx = 0; idx < plan.AirEvents.Count; idx++)
            {
                var ae = plan.AirEvents[idx];
                InverseMechanismSynthesizer.AddAir(scratch, sr, ae, seedTracker.NextSeed(InverseEventSeed.ForAirEvent(spec.Seed, ae)));
                bus.SubmitStatic("AirEvents", Math.Max(0f, ae.PeakTimeSec - ae.DurationSec * 0.5f), ae.PeakTimeSec + ae.DurationSec * 0.5f, ae.PositionM, null, null, InverseMechanismSynthesizer.AirDisplacementWork(ae));
            }
            for (int idx = 0; idx < plan.SheetDeformations.Count; idx++)
            {
                var ev = plan.SheetDeformations[idx];
                if (ev.StartTimeSec >= durationSec) continue;
                InverseSheetSynthesizer.SynthesizeSheetDeformationEvent(scratch, sr, ev, durationSec, seedTracker.NextSeed(InverseEventSeed.ForSheetDeformationEvent(spec.Seed, ev)));
                bus.SubmitMoving("SheetDeformations", ev.StartTimeSec, ev.DurationSec, ev.StartPositionM, ev.EndPositionM, ev.SheetPart, ev.ContactPart, InverseEnergyGain.ComputeFrictionPowerW(ev.NormalContactForceN, ev.SlidingSpeedMs) * ev.DurationSec + InverseAirCombustionSynthesizer.SumEnergy(ev.BucklingSnapEnergiesJ));
            }
            for (int idx = 0; idx < plan.FluidPours.Count; idx++)
            {
                var ev = plan.FluidPours[idx];
                if (ev.StartTimeSec >= durationSec) continue;
                InverseFluidSynthesizer.SynthesizeFluidPourEvent(scratch, sr, ev, durationSec, seedTracker.NextSeed(InverseEventSeed.ForFluidPourEvent(spec.Seed, ev)));
                bus.SubmitStatic("FluidPours", ev.StartTimeSec, ev.StartTimeSec + ev.DurationSec, ev.EntryPositionM, ev.ContainerPart, ev.FluidPart, InverseEnergyGain.ComputeFluidJetPowerW(ev.VolumeFlowRateM3PerSec, ev.JetSpeedMs) * ev.DurationSec);
            }
            for (int idx = 0; idx < plan.FluidImpacts.Count; idx++)
            {
                var ev = plan.FluidImpacts[idx];
                if (ev.TimeSec >= durationSec) continue;
                InverseFluidSynthesizer.SynthesizeFluidImpactEvent(scratch, sr, ev, durationSec, seedTracker.NextSeed(InverseEventSeed.ForFluidImpactEvent(spec.Seed, ev)));
                bus.SubmitStatic("FluidImpacts", ev.TimeSec, durationSec, ev.EntryPositionM, ev.ContainerPart, ev.FluidPart, InverseEnergyGain.ComputeContactDissipatedWorkJ(ev.ImpactorPart.MassKg, ev.ImpactSpeedMs));
            }
            for (int idx = 0; idx < plan.Airflows.Count; idx++)
            {
                var ev = plan.Airflows[idx];
                if (ev.StartTimeSec >= durationSec) continue;
                InverseAirCombustionSynthesizer.SynthesizeAirflowEvent(scratch, sr, ev, durationSec, seedTracker.NextSeed(InverseEventSeed.ForAirflowEvent(spec.Seed, ev)));
                bus.SubmitMoving("Airflows", ev.StartTimeSec, ev.DurationSec, ev.StartPositionM, ev.EndPositionM, ev.ObstaclePart, ev.CavityPart, InverseEnergyGain.ComputeFluidJetPowerW(0.25f * Pi * ev.ApertureDiameterM * ev.ApertureDiameterM * InverseAirCombustionSynthesizer.MeanAirSpeed(ev), InverseAirCombustionSynthesizer.MeanAirSpeed(ev), 1.225f) * ev.DurationSec);
            }
            for (int idx = 0; idx < plan.Combustions.Count; idx++)
            {
                var ev = plan.Combustions[idx];
                if (ev.StartTimeSec >= durationSec) continue;
                InverseAirCombustionSynthesizer.SynthesizeCombustionEvent(scratch, sr, ev, durationSec, seedTracker.NextSeed(InverseEventSeed.ForCombustionEvent(spec.Seed, ev)));
                bus.SubmitStatic("Combustions", ev.StartTimeSec, ev.StartTimeSec + ev.DurationSec, ev.PositionM, ev.SourcePart, ev.EnclosurePart, ev.IsSingleShot ? ev.ReleaseEnergyJ : ev.HeatReleaseRateW * ev.DurationSec);
            }
        }

        private static RenderResult FinishRender(float[] output, int channels, ExportSettings export,
            InverseResolvedConfig config, InverseRenderDiagnostics diagnostics, Stopwatch sw)
        {
            for (int i = 0; i < output.Length; i++)
            {
                if (!MathEx.IsFinite(output[i])) { diagnostics.PrePostNonFiniteCount++; output[i] = 0f; }
                diagnostics.PrePostPeakLinear = Math.Max(diagnostics.PrePostPeakLinear, Math.Abs(output[i]));
            }
            var settings = export.Clone();
            settings.SampleRate = config.SampleRate;
            settings.BitDepth = config.BitDepth;
            settings.AutoNormalize = config.AutoNormalize;
            settings.TargetPeakDb = config.TargetPeakDb;
            settings.OutputGainDb = config.OutputGainDb;
            settings.TrimSilence = config.TrimSilence;
            float beforeLimit = diagnostics.PrePostPeakLinear;
            if (settings.AutoNormalize && beforeLimit > 1e-5f)
                beforeLimit = MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(settings.TargetPeakDb, -1f), -24f, -0.05f));
            beforeLimit *= MathEx.DbToLinear(MathEx.Clamp(MathEx.Sanitize(settings.OutputGainDb), -24f, 24f));
            output = AudioPostProcessor.Process(output, channels, config.SampleRate, settings,
                out float peak, out float rms, out bool limited, out float trim);
            float postLimitPeak = peak;
            InverseEnclosureSynthesizer.Sanitize(output);
            peak = 0f;
            for (int i = 0; i < output.Length; i++) peak = Math.Max(peak, Math.Abs(output[i]));
            float scale = peak > 0.999f ? 0.999f / peak : 1f;
            double energy = 0;
            for (int i = 0; i < output.Length; i++) { output[i] *= scale; energy += (double)output[i] * output[i]; }
            rms = (float)Math.Sqrt(energy / Math.Max(1, output.Length));
            diagnostics.FinalPeakLinear = peak * scale;
            diagnostics.FinalRmsLinear = rms;
            diagnostics.MaxLimiterAttenuationDb = (postLimitPeak > 0f && beforeLimit > postLimitPeak
                ? Math.Max(0f, 20f * (float)Math.Log10(beforeLimit / postLimitPeak)) : 0f)
                - 20f * (float)Math.Log10(scale);
            sw.Stop();
            return new RenderResult(output, channels, config.SampleRate, peak * scale, rms, limited || scale < 1f,
                null, sw.Elapsed.TotalMilliseconds, trim, diagnostics);
        }

    }
}
