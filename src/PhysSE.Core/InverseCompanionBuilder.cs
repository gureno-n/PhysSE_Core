using System;

namespace PhysSE.Core
{
    internal static class InverseCompanionBuilder
    {
        public static AtomicRecipe Build(CompiledInversePlan plan)
        {
            var recipe = new AtomicRecipe
            {
                Name = plan.Scene.Name, Seed = plan.Scene.Seed, DurationSec = plan.Scene.DurationSec > 0f ? plan.Scene.DurationSec : plan.EstimatedDurationSec,
                SampleRate = plan.Scene.Export.SampleRate, AutoNormalize = plan.Scene.Export.AutoNormalize,
                TargetPeakDb = plan.Scene.Export.TargetPeakDb, TrimSilence = plan.Scene.Export.TrimSilence
            };
            foreach (var e in plan.Impacts)
            {
                var layer = ContactLayer(e.Striker, e.Receiver);
                layer.Kind = AtomicPrimitiveKind.MaterialImpact;
                layer.TimeSec = e.TimeSec;
                layer.SpeedMs = e.NormalSpeedMs;
                layer.DurationSec = Math.Max(0.02f, e.Receiver.DerivedSupportDecayMs * 0.001f);
                recipe.Layers.Add(layer);
            }
            foreach (var e in plan.Slides)
            {
                var layer = ContactLayer(e.MovingPart, e.GuidePart);
                layer.Kind = AtomicPrimitiveKind.MaterialFriction;
                layer.TimeSec = e.StartTimeSec;
                layer.DurationSec = e.DurationSec;
                layer.SpeedMs = e.PeakSpeedMs;
                layer.SpeedEndMs = e.TerminalSpeedMs;
                layer.NormalLoad = InverseEnergyGain.NormalizeFrictionLoadRatio(e.NormalForceN);
                recipe.Layers.Add(layer);
            }
            foreach (var e in plan.Rolls)
            {
                var layer = ContactLayer(e.MovingPart, e.SurfacePart);
                layer.Kind = AtomicPrimitiveKind.MaterialFriction;
                layer.TimeSec = e.StartTimeSec;
                layer.DurationSec = e.DurationSec;
                layer.SpeedMs = e.InitialSpeedMs;
                layer.SpeedEndMs = e.EndSpeedMs;
                layer.NormalLoad = InverseEnergyGain.NormalizeFrictionLoadRatio(e.NormalForceN);
                recipe.Layers.Add(layer);
            }
            foreach (var e in plan.RotaryRatchets)
            {
                if (e.DetentTimesSec.Count == 0) continue;
                var layer = ContactLayer(e.StatorPart, e.RotorPart);
                layer.Kind = AtomicPrimitiveKind.RatchetTrain;
                layer.TimeSec = e.StartTimeSec;
                layer.DurationSec = e.DurationSec;
                layer.RateStartHz = e.RateStartHz;
                layer.RateEndHz = e.RateEndHz;
                layer.SpeedMs = e.PawlImpactSpeedMs;
                layer.NormalLoad = e.TorqueLoadRatio;
                layer.Regularity = e.Regularity;
                recipe.Layers.Add(layer);
            }
            foreach (var e in plan.ElasticRings)
            {
                var layer = ContactLayer(e.ElasticPart, e.HostEnclosure ?? e.ElasticPart);
                layer.Kind = AtomicPrimitiveKind.CoilSpring;
                layer.TimeSec = e.TimeSec;
                layer.DurationSec = Math.Max(0.02f, e.SupportDecayMs * 0.001f);
                layer.FreqStartHz = e.NaturalFreqHz;
                layer.SpeedMs = e.ReleaseSpeedMs > 0f ? e.ReleaseSpeedMs : MathEx.Clamp((float)Math.Sqrt(
                    2.0 * Math.Max(0f, e.EnergyJ) / Math.Max(1e-5f, 0.33f * e.ElasticPart.MassKg)), 0.05f, 20f);
                layer.Gain = InverseEnergyGain.ComputeElasticRingAmplitude(e.SpringMix, e.EnergyJ);
                layer.SizeAMm = e.CoilSizeMm;
                layer.NormalLoad = e.Tension;
                layer.SupportDecayMs = e.SupportDecayMs;
                layer.DecayMs = e.SupportDecayMs;
                recipe.Layers.Add(layer);
            }
            foreach (var e in plan.AirEvents)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.VortexTone,
                    TimeSec = Math.Max(0f, e.PeakTimeSec - e.DurationSec * 0.5f), DurationSec = e.DurationSec,
                    FreqStartHz = e.GapCharacteristicHz, Gain = MathEx.Clamp01(e.DisplacedFlowM3PerSec)
                });
            foreach (var e in plan.SheetDeformations)
            {
                if (e.SlidingSpeedMs > 1e-4f || (e.DerivedPaperParams != null
                    && (e.DerivedPaperParams.FrictionMix > 1e-4f || e.DerivedPaperParams.SnapMix > 1e-4f
                        || e.DerivedPaperParams.FlutterMix > 1e-4f)))
                    recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.FrictionSlide,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    FreqStartHz = e.FlexFreqHz, SpeedMs = e.SlidingSpeedMs,
                    NormalLoad = e.NormalContactForceN, Roughness = e.Roughness,
                    Pan = e.SheetPart?.StereoPan ?? 0f
                });
                // Snap times are absolute plan times; unmatched entries cannot define an energy pulse.
                int snapCount = Math.Min(e.BucklingSnapTimesSec.Count, e.BucklingSnapEnergiesJ.Count);
                for (int i = 0; i < snapCount; i++)
                    recipe.Layers.Add(new AtomicLayer
                    {
                        Kind = AtomicPrimitiveKind.ShockPulse,
                        TimeSec = e.BucklingSnapTimesSec[i], DurationSec = e.SnapPulseWidthSec,
                        AttackMs = e.SnapPulseWidthSec * 1000f,
                        FreqStartHz = e.FlexFreqHz,
                        Gain = MathEx.Clamp01((float)Math.Sqrt(Math.Max(0f, e.BucklingSnapEnergiesJ[i]))),
                        Pan = e.SheetPart?.StereoPan ?? 0f
                    });
                if (e.TearSeverity > 0f && e.TearingSpeedMs > 0f)
                    recipe.Layers.Add(new AtomicLayer
                    {
                        Kind = AtomicPrimitiveKind.GrainBurst,
                        TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                        FreqStartHz = e.FlexFreqHz, SpeedMs = e.TearingSpeedMs,
                        Gain = MathEx.Clamp01(e.TearSeverity), Roughness = e.Roughness,
                        Pan = e.SheetPart?.StereoPan ?? 0f
                    });
            }
            foreach (var e in plan.FluidPours)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.BubbleChirp,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    FreqStartHz = e.StartCavityFreqHz, FreqEndHz = e.EndCavityFreqHz,
                    Gain = MathEx.Clamp(InverseEnergyGain.ComputeFluidPourGain(InverseEnergyGain.ComputeFluidJetPowerW(
                        e.VolumeFlowRateM3PerSec, e.JetSpeedMs)) * 2.2f, 0.02f, 0.95f),
                    SpeedMs = e.JetSpeedMs, SizeAMm = e.JetDiameterM * 1000f,
                    Pan = e.ContainerPart?.StereoPan ?? e.FluidPart?.StereoPan ?? 0f
                });
            foreach (var e in plan.FluidImpacts)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.BubbleChirp,
                    TimeSec = e.TimeSec, DurationSec = e.EstimatedTailSec,
                    FreqStartHz = e.CavityFreqHz, SpeedMs = e.ImpactSpeedMs,
                    Gain = MathEx.Clamp((0.28f + 0.58f * MathEx.Clamp01(e.SplashAmount))
                        * MathEx.Clamp(e.ImpactSpeedMs / 1.8f, 0.04f, 1.2f), 0.03f, 0.95f),
                    Pan = e.ContainerPart?.StereoPan ?? e.FluidPart?.StereoPan ?? 0f
                });
            foreach (var e in plan.Airflows)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.VortexTone,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    FreqStartHz = e.CavityFreqHz,
                    SpeedMs = e.FlowSpeedStartMs, SpeedEndMs = e.FlowSpeedEndMs,
                    SizeAMm = e.ApertureDiameterM * 1000f,
                    Gain = InverseEnergyGain.ComputeAirflowGain(0.5f * (e.FlowSpeedStartMs + e.FlowSpeedEndMs)),
                    Pan = e.ObstaclePart?.StereoPan ?? e.CavityPart?.StereoPan ?? 0f
                });
            foreach (var e in plan.Combustions)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = e.IsPressureBurst || e.IsSingleShot
                        ? AtomicPrimitiveKind.ShockPulse : AtomicPrimitiveKind.GrainBurst,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    SpeedMs = e.ExpansionSpeedMs,
                    Gain = InverseEnergyGain.ComputeCombustionGain(e.IsSingleShot, e.ReleaseEnergyJ, e.HeatReleaseRateW),
                    FreqStartHz = e.CavityLengthM > 0f ? 343f / (4f * e.CavityLengthM) : -1f,
                    Pan = e.SourcePart?.StereoPan ?? e.EnclosurePart?.StereoPan ?? 0f
                });
            return recipe;
        }

        private static AtomicLayer ContactLayer(DerivedPartPhysics a, DerivedPartPhysics b) => new AtomicLayer
        {
            MaterialA = a.Spec.Material, MaterialB = b.Spec.Material, ShapeA = a.Spec.Shape, ShapeB = b.Spec.Shape,
            SizeAMm = Math.Min(a.EquivalentBody.Size, a.LocalRimContactScaleM) * 1000f, SizeBMm = b.EquivalentBody.Size * 1000f,
            WallThicknessAMm = a.EffectiveWallM * 1000f, WallThicknessBMm = b.EffectiveWallM * 1000f,
            SupportDecayMs = a.DerivedSupportDecayMs, SupportDecayBMs = b.DerivedSupportDecayMs, Pan = b.StereoPan,
            Hardness = a.EquivalentBody.Hardness, Resonance = a.EquivalentBody.Resonance,
            HardnessB = b.EquivalentBody.Hardness, ResonanceB = b.EquivalentBody.Resonance,
            Roughness = a.EquivalentBody.Roughness, Unevenness = a.EquivalentBody.Unevenness,
            RoughnessB = b.EquivalentBody.Roughness, UnevennessB = b.EquivalentBody.Unevenness
        };
    }
}
