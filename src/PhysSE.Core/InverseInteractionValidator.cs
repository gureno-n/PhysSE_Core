using System.Collections.Generic;
using static PhysSE.Core.InverseSceneValidator;

namespace PhysSE.Core
{
    internal static class InverseInteractionValidator
    {
        internal static void ValidateMechanisms(InverseSceneSpec spec, HashSet<string> ids)
        {
            RequireObject(spec.LinearSlides, nameof(spec.LinearSlides));
            foreach (var slide in spec.LinearSlides) {
                RequireObject(slide, nameof(spec.LinearSlides));
                CheckReference(ids, slide.MovingPartId, false, nameof(slide.MovingPartId));
                CheckReference(ids, slide.GuidePartId, false, nameof(slide.GuidePartId));
                CheckReference(ids, slide.StopTargetPartId, true, nameof(slide.StopTargetPartId));
                CheckNonnegative(slide.StartTimeSec, nameof(slide.StartTimeSec));
                CheckNonnegative(slide.StrokeLengthM, nameof(slide.StrokeLengthM));
                CheckFinite(slide.TravelDistanceM, nameof(slide.TravelDistanceM));
                CheckFinite(slide.SlideDurationSec, nameof(slide.SlideDurationSec));
                CheckNonnegative(slide.InitialSpeedMs, nameof(slide.InitialSpeedMs));
                CheckNonnegative(slide.PeakSpeedMs, nameof(slide.PeakSpeedMs));
                CheckNonnegative(slide.TerminalSpeedMs, nameof(slide.TerminalSpeedMs));
                CheckNonnegative(slide.ExternalNormalLoadN, nameof(slide.ExternalNormalLoadN));
                CheckNonnegative(slide.RailClearanceM, nameof(slide.RailClearanceM));
                CheckRatio(slide.CavityOpenStartRatio, nameof(slide.CavityOpenStartRatio));
                CheckRatio(slide.CavityOpenEndRatio, nameof(slide.CavityOpenEndRatio));
            }
            RequireObject(spec.HingedClosures, nameof(spec.HingedClosures));
            foreach (var hinge in spec.HingedClosures) {
                RequireObject(hinge, nameof(spec.HingedClosures));
                CheckReference(ids, hinge.MovingPartId, false, nameof(hinge.MovingPartId));
                CheckReference(ids, hinge.BasePartId, false, nameof(hinge.BasePartId));
                CheckNonnegative(hinge.StartTimeSec, nameof(hinge.StartTimeSec));
                CheckFinite(hinge.HingeRadiusM, nameof(hinge.HingeRadiusM));
                CheckRange(hinge.InitialAngleRad, 0f, 3.14f, nameof(hinge.InitialAngleRad));
                CheckNonnegative(hinge.InitialAngularSpeedRadSec, nameof(hinge.InitialAngularSpeedRadSec));
                CheckNonnegative(hinge.AppliedClosingTorqueNm, nameof(hinge.AppliedClosingTorqueNm));
                CheckRange(hinge.GravityMps2, 0f, 50f, nameof(hinge.GravityMps2));
                CheckNonnegative(hinge.HingePinRadiusM, nameof(hinge.HingePinRadiusM));
                CheckNonnegative(hinge.HingeFrictionPreloadN, nameof(hinge.HingeFrictionPreloadN));
                CheckNonnegative(hinge.RimInterferenceDepthM, nameof(hinge.RimInterferenceDepthM));
                CheckNonnegative(hinge.RimInterferenceHeightM, nameof(hinge.RimInterferenceHeightM));
                CheckRatio(hinge.FinalOpenApertureRatio, nameof(hinge.FinalOpenApertureRatio));
            }
            RequireObject(spec.CamSnaps, nameof(spec.CamSnaps));
            foreach (var cam in spec.CamSnaps) {
                RequireObject(cam, nameof(spec.CamSnaps));
                CheckReference(ids, cam.ActuatorPartId, false, nameof(cam.ActuatorPartId));
                CheckReference(ids, cam.CatchPartId, false, nameof(cam.CatchPartId));
                CheckReference(ids, cam.HostEnclosurePartId, true, nameof(cam.HostEnclosurePartId));
                CheckNonnegative(cam.StartTimeSec, nameof(cam.StartTimeSec));
                CheckNonnegative(cam.CamTravelM, nameof(cam.CamTravelM));
                CheckNonnegative(cam.InterferenceHeightM, nameof(cam.InterferenceHeightM));
                CheckFinite(cam.SpringStiffnessNPerM, nameof(cam.SpringStiffnessNPerM));
                CheckNonnegative(cam.ActuationSpeedMs, nameof(cam.ActuationSpeedMs));
                CheckNonnegative(cam.PreloadForceN, nameof(cam.PreloadForceN));
            }
            RequireObject(spec.FreeImpacts, nameof(spec.FreeImpacts));
            foreach (var primitive in spec.FreeImpacts) {
                RequireObject(primitive, nameof(spec.FreeImpacts));
                CheckReference(ids, primitive.MovingPartId, false, nameof(primitive.MovingPartId));
                CheckReference(ids, primitive.TargetPartId, true, nameof(primitive.TargetPartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckNonnegative(primitive.DropHeightM, nameof(primitive.DropHeightM));
                CheckVector(primitive.InitialVelocityMs, nameof(primitive.InitialVelocityMs), -float.MaxValue, float.MaxValue);
                CheckRange(primitive.GravityMps2, 0f, 50f, nameof(primitive.GravityMps2));
                CheckNonnegative(primitive.AngularSpeedRadSec, nameof(primitive.AngularSpeedRadSec));
                CheckRatio(primitive.FractureFragmentScale, nameof(primitive.FractureFragmentScale));
                CheckRange(primitive.MaxBounces, 0f, 24f, nameof(primitive.MaxBounces));
            }
            RequireObject(spec.Rolling, nameof(spec.Rolling));
            foreach (var primitive in spec.Rolling) {
                RequireObject(primitive, nameof(spec.Rolling));
                CheckReference(ids, primitive.MovingPartId, false, nameof(primitive.MovingPartId));
                CheckReference(ids, primitive.SurfacePartId, true, nameof(primitive.SurfacePartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckNonnegative(primitive.InitialSpeedMs, nameof(primitive.InitialSpeedMs));
                CheckVector(primitive.TravelDirection, nameof(primitive.TravelDirection), -float.MaxValue, float.MaxValue);
                CheckRange(primitive.GravityMps2, 0f, 50f, nameof(primitive.GravityMps2));
                CheckRange(primitive.SurfaceSlopeDeg, -30f, 30f, nameof(primitive.SurfaceSlopeDeg));
                CheckRange(primitive.MaxDurationSec, 0.05f, 15f, nameof(primitive.MaxDurationSec));
                CheckRange(primitive.SpinTiltRad, 0f, 1.5708f, nameof(primitive.SpinTiltRad));
            }
            RequireObject(spec.RotaryRatchets, nameof(spec.RotaryRatchets));
            foreach (var primitive in spec.RotaryRatchets) {
                RequireObject(primitive, nameof(spec.RotaryRatchets));
                CheckReference(ids, primitive.RotorPartId, false, nameof(primitive.RotorPartId));
                CheckReference(ids, primitive.PawlOrStatorPartId, false, nameof(primitive.PawlOrStatorPartId));
                CheckReference(ids, primitive.HostEnclosurePartId, true, nameof(primitive.HostEnclosurePartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckRange(primitive.DetentCountPerRev, 1f, 360f, nameof(primitive.DetentCountPerRev));
                CheckNonnegative(primitive.TotalRotationRad, nameof(primitive.TotalRotationRad));
                CheckNonnegative(primitive.InitialAngularSpeedRadSec, nameof(primitive.InitialAngularSpeedRadSec));
                CheckNonnegative(primitive.EndAngularSpeedRadSec, nameof(primitive.EndAngularSpeedRadSec));
                CheckNonnegative(primitive.DriveTorqueNm, nameof(primitive.DriveTorqueNm));
                CheckFinite(primitive.PawlSpringStiffnessNPerM, nameof(primitive.PawlSpringStiffnessNPerM));
                CheckNonnegative(primitive.DetentDepthM, nameof(primitive.DetentDepthM));
                CheckNonnegative(primitive.ShaftFrictionPreloadN, nameof(primitive.ShaftFrictionPreloadN));
                CheckRatio(primitive.Regularity, nameof(primitive.Regularity));
            }
            RequireObject(spec.ThreadedRotations, nameof(spec.ThreadedRotations));
            foreach (var primitive in spec.ThreadedRotations) {
                RequireObject(primitive, nameof(spec.ThreadedRotations));
                CheckReference(ids, primitive.RotatingPartId, false, nameof(primitive.RotatingPartId));
                CheckReference(ids, primitive.MatingPartId, false, nameof(primitive.MatingPartId));
                CheckReference(ids, primitive.HostEnclosurePartId, true, nameof(primitive.HostEnclosurePartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckRange(primitive.ThreadPitchM, 0.0001f, 0.05f, nameof(primitive.ThreadPitchM));
                CheckNonnegative(primitive.TotalRotationRad, nameof(primitive.TotalRotationRad));
                CheckNonnegative(primitive.MeanAngularSpeedRadSec, nameof(primitive.MeanAngularSpeedRadSec));
                CheckRange(primitive.TurnStrokes, 1f, 16f, nameof(primitive.TurnStrokes));
                CheckNonnegative(primitive.AxialPreloadStartN, nameof(primitive.AxialPreloadStartN));
                CheckNonnegative(primitive.AxialPreloadEndN, nameof(primitive.AxialPreloadEndN));
                CheckNonnegative(primitive.ThreadClearanceM, nameof(primitive.ThreadClearanceM));
            }
            RequireObject(spec.ElasticReleases, nameof(spec.ElasticReleases));
            foreach (var primitive in spec.ElasticReleases) {
                RequireObject(primitive, nameof(spec.ElasticReleases));
                CheckReference(ids, primitive.ElasticPartId, false, nameof(primitive.ElasticPartId));
                CheckReference(ids, primitive.StopPartId, false, nameof(primitive.StopPartId));
                CheckReference(ids, primitive.HostEnclosurePartId, true, nameof(primitive.HostEnclosurePartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckNonnegative(primitive.DeflectionM, nameof(primitive.DeflectionM));
                CheckFinite(primitive.StiffnessNPerM, nameof(primitive.StiffnessNPerM));
                CheckNonnegative(primitive.PreloadForceN, nameof(primitive.PreloadForceN));
                CheckNonnegative(primitive.LoadDurationSec, nameof(primitive.LoadDurationSec));
                CheckMaterialRatio(primitive.SpringRingRatio, nameof(primitive.SpringRingRatio));
                CheckRange(primitive.ReboundCount, 0f, 6f, nameof(primitive.ReboundCount));
            }
        }
        internal static void ValidateContinuum(InverseSceneSpec spec, HashSet<string> ids)
        {
            RequireObject(spec.SheetDeformations, nameof(spec.SheetDeformations));
            foreach (var primitive in spec.SheetDeformations) {
                RequireObject(primitive, nameof(spec.SheetDeformations));
                CheckReference(ids, primitive.SheetPartId, false, nameof(primitive.SheetPartId));
                CheckReference(ids, primitive.ContactPartId, true, nameof(primitive.ContactPartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckRange(primitive.DurationSec, 0.02f, 15f, nameof(primitive.DurationSec));
                CheckFinite(primitive.ThicknessM, nameof(primitive.ThicknessM));
                if (primitive.ThicknessM > 0f)
                    CheckRange(primitive.ThicknessM, 0.00001f, 0.05f, nameof(primitive.ThicknessM));
                CheckFinite(primitive.BendingModulusGpa, nameof(primitive.BendingModulusGpa));
                if (primitive.BendingModulusGpa > 0f)
                    CheckRange(primitive.BendingModulusGpa, 0.001f, 300f, nameof(primitive.BendingModulusGpa));
                CheckRange(primitive.InPlaneTensionNPerM, 0f, 50000f, nameof(primitive.InPlaneTensionNPerM));
                CheckRange(primitive.BendAngleRad, 0f, 6.2832f, nameof(primitive.BendAngleRad));
                CheckRange(primitive.BendingAngularSpeedRadSec, 0f, 80f, nameof(primitive.BendingAngularSpeedRadSec));
                CheckRange(primitive.CurvatureChangePerM, 0f, 500f, nameof(primitive.CurvatureChangePerM));
                CheckRange(primitive.BucklingSnapCount, 0f, 32f, nameof(primitive.BucklingSnapCount));
                CheckRange(primitive.SlidingSpeedMs, 0f, 20f, nameof(primitive.SlidingSpeedMs));
                CheckRange(primitive.NormalContactForceN, 0f, 500f, nameof(primitive.NormalContactForceN));
                CheckRange(primitive.TearingSpeedMs, 0f, 20f, nameof(primitive.TearingSpeedMs));
                CheckRange(primitive.TensileStressMpa, 0f, 5000f, nameof(primitive.TensileStressMpa));
                CheckRange(primitive.TearStrengthMpa, 0f, 5000f, nameof(primitive.TearStrengthMpa));
                CheckRange(primitive.CycleCount, 1f, 16f, nameof(primitive.CycleCount));
                CheckVector(primitive.TravelDirection, nameof(primitive.TravelDirection), -float.MaxValue, float.MaxValue);
            }
            RequireObject(spec.FluidInteractions, nameof(spec.FluidInteractions));
            foreach (var primitive in spec.FluidInteractions) {
                RequireObject(primitive, nameof(spec.FluidInteractions));
                CheckReference(ids, primitive.FluidPartId, true, nameof(primitive.FluidPartId));
                CheckReference(ids, primitive.ContainerPartId, true, nameof(primitive.ContainerPartId));
                CheckReference(ids, primitive.ImpactorPartId, true, nameof(primitive.ImpactorPartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckRange(primitive.DurationSec, 0f, 20f, nameof(primitive.DurationSec));
                CheckRange(primitive.VolumeFlowRateM3PerSec, 0f, 0.5f, nameof(primitive.VolumeFlowRateM3PerSec));
                CheckRange(primitive.JetDiameterM, 0.0005f, 0.5f, nameof(primitive.JetDiameterM));
                CheckRange(primitive.JetDropHeightM, 0f, 10f, nameof(primitive.JetDropHeightM));
                CheckRatio(primitive.InitialFillRatio, nameof(primitive.InitialFillRatio));
                CheckRange(primitive.FluidDepthM, 0f, 5f, nameof(primitive.FluidDepthM));
                CheckRange(primitive.DropHeightM, 0f, 20f, nameof(primitive.DropHeightM));
                CheckRange(primitive.ImpactSpeedMs, 0f, 50f, nameof(primitive.ImpactSpeedMs));
                if (primitive.DropHeightM > 1e-5f || primitive.ImpactSpeedMs > 1e-4f)
                    CheckReference(ids, primitive.ImpactorPartId, false, nameof(primitive.ImpactorPartId));
                CheckRange(primitive.GravityMps2, 0f, 50f, nameof(primitive.GravityMps2));
                CheckRange(primitive.ChannelSlopeDeg, 0f, 45f, nameof(primitive.ChannelSlopeDeg));
                CheckRange(primitive.BedRoughnessM, 0f, 0.5f, nameof(primitive.BedRoughnessM));
                CheckMaterialRatio(primitive.AerationRatio, nameof(primitive.AerationRatio));
                CheckMaterialRatio(primitive.SurfaceBreakupRatio, nameof(primitive.SurfaceBreakupRatio));
                if (primitive.EntryPositionM.HasValue) CheckVector(primitive.EntryPositionM.Value, nameof(primitive.EntryPositionM), -float.MaxValue, float.MaxValue);
            }
            RequireObject(spec.Airflows, nameof(spec.Airflows));
            foreach (var primitive in spec.Airflows) {
                RequireObject(primitive, nameof(spec.Airflows));
                CheckReference(ids, primitive.ObstaclePartId, true, nameof(primitive.ObstaclePartId));
                CheckReference(ids, primitive.CavityPartId, true, nameof(primitive.CavityPartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckRange(primitive.DurationSec, 0.05f, 20f, nameof(primitive.DurationSec));
                CheckRange(primitive.FlowSpeedStartMs, 0f, 120f, nameof(primitive.FlowSpeedStartMs));
                CheckRange(primitive.FlowSpeedEndMs, 0f, 120f, nameof(primitive.FlowSpeedEndMs));
                CheckRange(primitive.ApertureDiameterM, 0f, 5f, nameof(primitive.ApertureDiameterM));
                CheckRatio(primitive.TurbulenceIntensity, nameof(primitive.TurbulenceIntensity));
                CheckRatio(primitive.GustIntensity, nameof(primitive.GustIntensity));
                CheckRatio(primitive.PorousElementDensity, nameof(primitive.PorousElementDensity));
                CheckRange(primitive.PorousElementSizeM, 0.005f, 0.5f, nameof(primitive.PorousElementSizeM));
                CheckVector(primitive.FlowDirection, nameof(primitive.FlowDirection), -float.MaxValue, float.MaxValue);
                if (primitive.StartPositionM.HasValue) CheckVector(primitive.StartPositionM.Value, nameof(primitive.StartPositionM), -float.MaxValue, float.MaxValue);
                if (primitive.EndPositionM.HasValue) CheckVector(primitive.EndPositionM.Value, nameof(primitive.EndPositionM), -float.MaxValue, float.MaxValue);
            }
            RequireObject(spec.Combustion, nameof(spec.Combustion));
            foreach (var primitive in spec.Combustion) {
                RequireObject(primitive, nameof(spec.Combustion));
                CheckReference(ids, primitive.SourcePartId, true, nameof(primitive.SourcePartId));
                CheckReference(ids, primitive.EnclosurePartId, true, nameof(primitive.EnclosurePartId));
                CheckNonnegative(primitive.StartTimeSec, nameof(primitive.StartTimeSec));
                CheckRange(primitive.DurationSec, 0f, 20f, nameof(primitive.DurationSec));
                CheckRange(primitive.HeatReleaseRateW, 0f, 5000000f, nameof(primitive.HeatReleaseRateW));
                CheckRange(primitive.ReleaseEnergyJ, 0f, 1000000f, nameof(primitive.ReleaseEnergyJ));
                CheckRange(primitive.OverpressurePa, 0f, 2000000f, nameof(primitive.OverpressurePa));
                CheckRange(primitive.ExpansionSpeedMs, 0f, 1500f, nameof(primitive.ExpansionSpeedMs));
                CheckRange(primitive.PulseRateStartHz, 0f, 300f, nameof(primitive.PulseRateStartHz));
                CheckRange(primitive.PulseRateEndHz, 0f, 300f, nameof(primitive.PulseRateEndHz));
                CheckRatio(primitive.Regularity, nameof(primitive.Regularity));
                CheckRatio(primitive.TurbulenceIntensity, nameof(primitive.TurbulenceIntensity));
                if (primitive.PositionM.HasValue) CheckVector(primitive.PositionM.Value, nameof(primitive.PositionM), -float.MaxValue, float.MaxValue);
            }
        }
    }
}
