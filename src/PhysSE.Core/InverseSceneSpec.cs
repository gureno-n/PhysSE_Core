using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public enum InverseSupportKind
    {
        Free = 0,
        RestingOnSurface = 1,
        GuidedRail = 2,
        HingedJoint = 3,
        FastenedToParent = 4
    }

    [Serializable]
    public sealed class InverseSupportSpec
    {
        public InverseSupportKind Kind = InverseSupportKind.RestingOnSurface;
        public MaterialId SupportMaterial = MaterialId.HardwoodOak;
        // Nonpositive thickness represents a semi-infinite rigid surface.
        public float SupportThicknessM = 0.028f;
        public float SupportSpanM = 0.90f;
        public string ParentPartId = "";
        public float JointPreloadN = 0f;
        public float ContactAreaRatio = 0.65f;

        public InverseSupportSpec Clone()
        {
            return (InverseSupportSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InversePartSpec
    {
        public string Id = "part_0";
        public MaterialId Material = MaterialId.Steel;
        public ShapeKind Shape = ShapeKind.Box;
        // External dimensions along X, Y and Z, in metres.
        public Vec3 DimensionsM = new Vec3(0.30f, 0.20f, 0.24f);
        // Nonpositive thickness represents a solid volume.
        public float WallThicknessM = 0f;
        // Nonpositive thickness inherits WallThicknessM.
        public float BottomWallThicknessM = 0f;
        public int OpenFaces = 0;
        public Vec3 PositionM = new Vec3(0f, 0.80f, 0f);
        // Negative values use the material parameters.
        public float SurfaceRoughness = -1f;
        public float MacroUnevenness = -1f;
        public float GeometricToleranceM = 0.0006f;
        public InverseSupportSpec Support = new InverseSupportSpec();

        public InversePartSpec Clone()
        {
            var copy = (InversePartSpec)MemberwiseClone();
            copy.Support = Support == null ? null : Support.Clone();
            return copy;
        }
    }

    [Serializable]
    public sealed class InverseLinearSlideSpec
    {
        public string MovingPartId = "";
        public string GuidePartId = "";
        // An empty reference omits the terminal contact.
        public string StopTargetPartId = "";
        public float StartTimeSec = 0f;
        public float StrokeLengthM = 0.30f;
        // Negative values or distances at least equal to the stroke reach its end.
        public float TravelDistanceM = -1f;
        // Nonpositive duration derives timing from PeakSpeedMs.
        public float SlideDurationSec = 0.55f;
        public float InitialSpeedMs = 0.08f;
        public float PeakSpeedMs = 0.72f;
        public float TerminalSpeedMs = 0.62f;
        public float ExternalNormalLoadN = 0f;
        public float RailClearanceM = 0.0010f;
        public float CavityOpenStartRatio = 0.85f;
        public float CavityOpenEndRatio = 0.04f;

        public InverseLinearSlideSpec Clone()
        {
            return (InverseLinearSlideSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseHingedClosureSpec
    {
        public string MovingPartId = "";
        public string BasePartId = "";
        public float StartTimeSec = 0f;
        // Nonpositive radius derives geometry from the moving part.
        public float HingeRadiusM = 0f;
        public float InitialAngleRad = 0.42f;
        public float InitialAngularSpeedRadSec = 0f;
        public float AppliedClosingTorqueNm = 0f;
        public float GravityMps2 = 9.81f;
        public float HingePinRadiusM = 0.003f;
        public float HingeFrictionPreloadN = 2.0f;
        public float RimInterferenceDepthM = 0f;
        public float RimInterferenceHeightM = 0.006f;
        public float FinalOpenApertureRatio = 0.02f;

        public InverseHingedClosureSpec Clone()
        {
            return (InverseHingedClosureSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseCamSnapSpec
    {
        public string ActuatorPartId = "";
        public string CatchPartId = "";
        public string HostEnclosurePartId = "";
        public float StartTimeSec = 0f;
        public float CamTravelM = 0.012f;
        public float InterferenceHeightM = 0.0022f;
        // Nonpositive stiffness derives elasticity from the actuator geometry.
        public float SpringStiffnessNPerM = 0f;
        public float ActuationSpeedMs = 0.16f;
        public float PreloadForceN = 4.0f;

        public InverseCamSnapSpec Clone()
        {
            return (InverseCamSnapSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseFreeImpactSpec
    {
        public string MovingPartId = "";
        public string TargetPartId = "";
        public float StartTimeSec = 0f;
        public float DropHeightM = 0f;
        public Vec3 InitialVelocityMs = Vec3.Zero;
        public float GravityMps2 = 9.81f;
        public float AngularSpeedRadSec = 0f;
        public bool AllowBrittleFracture = true;
        public float FractureFragmentScale = 0.75f;
        public bool TransitionToRolling = true;
        public int MaxBounces = 10;

        public InverseFreeImpactSpec Clone()
        {
            return (InverseFreeImpactSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseRollingSpec
    {
        public string MovingPartId = "";
        public string SurfacePartId = "";
        public float StartTimeSec = 0f;
        public float InitialSpeedMs = 0.8f;
        public Vec3 TravelDirection = new Vec3(1f, 0f, 0f);
        public float GravityMps2 = 9.81f;
        public float SurfaceSlopeDeg = 0f;
        public float MaxDurationSec = 4.0f;
        public float SpinTiltRad = 0f;

        public InverseRollingSpec Clone()
        {
            return (InverseRollingSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseRotaryRatchetSpec
    {
        public string RotorPartId = "";
        public string PawlOrStatorPartId = "";
        public string HostEnclosurePartId = "";
        public float StartTimeSec = 0f;
        public int DetentCountPerRev = 24;
        public float TotalRotationRad = 1.5708f;
        public float InitialAngularSpeedRadSec = 3.5f;
        public float EndAngularSpeedRadSec = 3.5f;
        public float DriveTorqueNm = 0.08f;
        public float PawlSpringStiffnessNPerM = 0f;
        public float DetentDepthM = 0.0012f;
        public float ShaftFrictionPreloadN = 1.2f;
        public float Regularity = 0.90f;

        public InverseRotaryRatchetSpec Clone()
        {
            return (InverseRotaryRatchetSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseThreadedRotationSpec
    {
        public string RotatingPartId = "";
        public string MatingPartId = "";
        public string HostEnclosurePartId = "";
        public float StartTimeSec = 0f;
        public float ThreadPitchM = 0.00125f;
        public float TotalRotationRad = 12.5664f;
        public float MeanAngularSpeedRadSec = 10.0f;
        public int TurnStrokes = 2;
        public float AxialPreloadStartN = 1.5f;
        public float AxialPreloadEndN = 12.0f;
        public float ThreadClearanceM = 0.00015f;
        public bool SeatAtEnd = true;

        public InverseThreadedRotationSpec Clone()
        {
            return (InverseThreadedRotationSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseElasticReleaseSpec
    {
        public string ElasticPartId = "";
        public string StopPartId = "";
        public string HostEnclosurePartId = "";
        public float StartTimeSec = 0f;
        public float DeflectionM = 0.005f;
        public float StiffnessNPerM = 0f;
        public float PreloadForceN = 2.0f;
        public float LoadDurationSec = 0.045f;
        public float SpringRingRatio = -1f;
        public int ReboundCount = 2;

        public InverseElasticReleaseSpec Clone()
        {
            return (InverseElasticReleaseSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseSceneSpec
    {
        public string Name = "InverseScene";
        // Nonpositive duration derives the interval from events and decay.
        public float DurationSec = 0f;
        public int Seed = 1024;
        public List<InversePartSpec> Parts = new List<InversePartSpec>();
        public List<InverseLinearSlideSpec> LinearSlides = new List<InverseLinearSlideSpec>();
        public List<InverseHingedClosureSpec> HingedClosures = new List<InverseHingedClosureSpec>();
        public List<InverseCamSnapSpec> CamSnaps = new List<InverseCamSnapSpec>();
        public List<InverseFreeImpactSpec> FreeImpacts = new List<InverseFreeImpactSpec>();
        public List<InverseRollingSpec> Rolling = new List<InverseRollingSpec>();
        public List<InverseRotaryRatchetSpec> RotaryRatchets = new List<InverseRotaryRatchetSpec>();
        public List<InverseThreadedRotationSpec> ThreadedRotations = new List<InverseThreadedRotationSpec>();
        public List<InverseElasticReleaseSpec> ElasticReleases = new List<InverseElasticReleaseSpec>();
        public MicrophoneParams Microphone = new MicrophoneParams
        {
            Position = new Vec3(0f, 1.05f, -0.55f), YawDeg = 0f,
            PitchDeg = -18f, StereoWidth = 0.75f
        };
        public RoomParams Room = new RoomParams
        {
            Dimensions = new Vec3(4.2f, 2.7f, 4.5f), Absorption = 0.38f,
            EnableReverb = true, EnableFloor = false
        };
        public ExportSettings Export = new ExportSettings
        {
            SampleRate = 48000, BitDepth = WavBitDepth.Pcm16,
            UsagePreset = ExportUsagePreset.StandaloneStereoWet, AutoNormalize = true,
            TargetPeakDb = -3.0f, TrimSilence = false
        };

        public InverseSceneSpec Clone()
        {
            var copy = (InverseSceneSpec)MemberwiseClone();
            copy.Parts = Parts == null ? null : Parts.ConvertAll(p => p == null ? null : p.Clone());
            copy.LinearSlides = LinearSlides == null ? null : LinearSlides.ConvertAll(p => p == null ? null : p.Clone());
            copy.HingedClosures = HingedClosures == null ? null : HingedClosures.ConvertAll(p => p == null ? null : p.Clone());
            copy.CamSnaps = CamSnaps == null ? null : CamSnaps.ConvertAll(p => p == null ? null : p.Clone());
            copy.FreeImpacts = FreeImpacts == null ? null : FreeImpacts.ConvertAll(p => p == null ? null : p.Clone());
            copy.Rolling = Rolling == null ? null : Rolling.ConvertAll(p => p == null ? null : p.Clone());
            copy.RotaryRatchets = RotaryRatchets == null ? null : RotaryRatchets.ConvertAll(p => p == null ? null : p.Clone());
            copy.ThreadedRotations = ThreadedRotations == null ? null : ThreadedRotations.ConvertAll(p => p == null ? null : p.Clone());
            copy.ElasticReleases = ElasticReleases == null ? null : ElasticReleases.ConvertAll(p => p == null ? null : p.Clone());
            copy.Microphone = Microphone == null ? null : Microphone.Clone();
            copy.Room = Room == null ? null : Room.Clone();
            copy.Export = Export == null ? null : Export.Clone();
            return copy;
        }

        public InversePartSpec FindPart(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || Parts == null) return null;
            foreach (var part in Parts)
                if (part != null && string.Equals(part.Id, id, StringComparison.OrdinalIgnoreCase))
                    return part;
            return null;
        }

        public void Validate()
        {
            if (Parts == null || Parts.Count < 1 || Parts.Count > 32)
                throw new ArgumentException("Parts must contain between 1 and 32 entries.", nameof(Parts));
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in Parts)
            {
                RequireObject(part, nameof(Parts));
                if (string.IsNullOrWhiteSpace(part.Id) || !ids.Add(part.Id))
                    throw new ArgumentException("Part identifiers must be nonempty and unique.", nameof(Parts));
                CheckEnum(part.Material, nameof(part.Material));
                CheckEnum(part.Shape, nameof(part.Shape));
                CheckVector(part.DimensionsM, nameof(part.DimensionsM), 0.001f, 5f);
                CheckVector(part.PositionM, nameof(part.PositionM), -float.MaxValue, float.MaxValue);
                CheckFinite(part.WallThicknessM, nameof(part.WallThicknessM));
                CheckFinite(part.BottomWallThicknessM, nameof(part.BottomWallThicknessM));
                if (part.OpenFaces != MathEx.Clamp(part.OpenFaces, 0, 6))
                    throw new ArgumentException("OpenFaces must be between 0 and 6.", nameof(part.OpenFaces));
                CheckMaterialRatio(part.SurfaceRoughness, nameof(part.SurfaceRoughness));
                CheckMaterialRatio(part.MacroUnevenness, nameof(part.MacroUnevenness));
                CheckNonnegative(part.GeometricToleranceM, nameof(part.GeometricToleranceM));
                RequireObject(part.Support, nameof(part.Support));
                var support = part.Support;
                CheckEnum(support.Kind, nameof(support.Kind));
                CheckEnum(support.SupportMaterial, nameof(support.SupportMaterial));
                CheckFinite(support.SupportThicknessM, nameof(support.SupportThicknessM));
                CheckNonnegative(support.SupportSpanM, nameof(support.SupportSpanM));
                CheckNonnegative(support.JointPreloadN, nameof(support.JointPreloadN));
                CheckRange(support.ContactAreaRatio, 0.01f, 1f, nameof(support.ContactAreaRatio));
            }
            foreach (var part in Parts)
                CheckReference(ids, part.Support.ParentPartId, true, nameof(InverseSupportSpec.ParentPartId));

            RequireObject(LinearSlides, nameof(LinearSlides));
            foreach (var slide in LinearSlides)
            {
                RequireObject(slide, nameof(LinearSlides));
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
            RequireObject(HingedClosures, nameof(HingedClosures));
            foreach (var hinge in HingedClosures)
            {
                RequireObject(hinge, nameof(HingedClosures));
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
            RequireObject(CamSnaps, nameof(CamSnaps));
            foreach (var cam in CamSnaps)
            {
                RequireObject(cam, nameof(CamSnaps));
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
            RequireObject(FreeImpacts, nameof(FreeImpacts));
            foreach (var primitive in FreeImpacts)
            {
                RequireObject(primitive, nameof(FreeImpacts));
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
            RequireObject(Rolling, nameof(Rolling));
            foreach (var primitive in Rolling)
            {
                RequireObject(primitive, nameof(Rolling));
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
            RequireObject(RotaryRatchets, nameof(RotaryRatchets));
            foreach (var primitive in RotaryRatchets)
            {
                RequireObject(primitive, nameof(RotaryRatchets));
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
            RequireObject(ThreadedRotations, nameof(ThreadedRotations));
            foreach (var primitive in ThreadedRotations)
            {
                RequireObject(primitive, nameof(ThreadedRotations));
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
            RequireObject(ElasticReleases, nameof(ElasticReleases));
            foreach (var primitive in ElasticReleases)
            {
                RequireObject(primitive, nameof(ElasticReleases));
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
            CheckFinite(DurationSec, nameof(DurationSec));
            RequireObject(Microphone, nameof(Microphone));
            CheckVector(Microphone.Position, nameof(Microphone.Position), -float.MaxValue, float.MaxValue);
            CheckFinite(Microphone.YawDeg, nameof(Microphone.YawDeg));
            CheckFinite(Microphone.PitchDeg, nameof(Microphone.PitchDeg));
            CheckRatio(Microphone.StereoWidth, nameof(Microphone.StereoWidth));
            RequireObject(Room, nameof(Room));
            CheckVector(Room.Dimensions, nameof(Room.Dimensions), float.Epsilon, float.MaxValue);
            CheckRatio(Room.Absorption, nameof(Room.Absorption));
            CheckEnum(Room.FloorMaterial, nameof(Room.FloorMaterial));
            CheckRatio(Room.FloorHardness, nameof(Room.FloorHardness));
            CheckRatio(Room.FloorResonance, nameof(Room.FloorResonance));
            CheckRatio(Room.FloorRoughness, nameof(Room.FloorRoughness));
            CheckRatio(Room.FloorUnevenness, nameof(Room.FloorUnevenness));
            RequireObject(Export, nameof(Export));
            if (Export.SampleRate <= 0 || Export.BatchVelocitySteps <= 0 || Export.BatchVariationsPerStep <= 0)
                throw new ArgumentException("Export counts and sample rate must be positive.", nameof(Export));
            CheckEnum(Export.BitDepth, nameof(Export.BitDepth));
            CheckEnum(Export.UsagePreset, nameof(Export.UsagePreset));
            CheckFinite(Export.TargetPeakDb, nameof(Export.TargetPeakDb));
            CheckFinite(Export.OutputGainDb, nameof(Export.OutputGainDb));
        }

        private static void RequireObject(object value, string name)
        {
            if (value == null) throw new ArgumentException("A value is required.", name);
        }

        private static void CheckReference(HashSet<string> ids, string id, bool optional, string name)
        {
            if (optional && string.IsNullOrEmpty(id)) return;
            if (string.IsNullOrWhiteSpace(id) || !ids.Contains(id))
                throw new ArgumentException("The part reference must identify an existing part.", name);
        }

        private static void CheckEnum<T>(T value, string name) where T : struct, Enum
        {
            if (!Enum.IsDefined(typeof(T), value))
                throw new ArgumentException("The enum value is undefined.", name);
        }

        private static void CheckFinite(float value, string name)
        {
            if (!MathEx.IsFinite(value)) throw new ArgumentException("The value must be finite.", name);
        }

        private static void CheckRange(float value, float min, float max, string name)
        {
            CheckFinite(value, name);
            if (value != MathEx.Clamp(MathEx.Sanitize(value), min, max))
                throw new ArgumentException("The value is outside the permitted range.", name);
        }

        private static void CheckNonnegative(float value, string name)
        {
            CheckRange(value, 0f, float.MaxValue, name);
        }

        private static void CheckRatio(float value, string name)
        {
            CheckFinite(value, name);
            if (value != MathEx.Clamp01(value))
                throw new ArgumentException("The ratio must be between 0 and 1.", name);
        }

        private static void CheckMaterialRatio(float value, string name)
        {
            CheckFinite(value, name);
            if (value >= 0f) CheckRatio(value, name);
        }

        private static void CheckVector(Vec3 value, string name, float min, float max)
        {
            CheckRange(value.X, min, max, name);
            CheckRange(value.Y, min, max, name);
            CheckRange(value.Z, min, max, name);
        }
    }
}
