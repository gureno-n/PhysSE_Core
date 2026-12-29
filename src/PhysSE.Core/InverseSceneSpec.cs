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
        public List<InverseSheetDeformationSpec> SheetDeformations = new List<InverseSheetDeformationSpec>();
        public List<InverseFluidInteractionSpec> FluidInteractions = new List<InverseFluidInteractionSpec>();
        public List<InverseAirflowSpec> Airflows = new List<InverseAirflowSpec>();
        public List<InverseCombustionSpec> Combustion = new List<InverseCombustionSpec>();
        public MicrophoneParams Microphone = InverseSceneDefaults.CreateMicrophone();
        public RoomParams Room = InverseSceneDefaults.CreateRoom();
        public ExportSettings Export = InverseSceneDefaults.CreateExport();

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
            copy.SheetDeformations = SheetDeformations == null ? null : SheetDeformations.ConvertAll(p => p == null ? null : p.Clone());
            copy.FluidInteractions = FluidInteractions == null ? null : FluidInteractions.ConvertAll(p => p == null ? null : p.Clone());
            copy.Airflows = Airflows == null ? null : Airflows.ConvertAll(p => p == null ? null : p.Clone());
            copy.Combustion = Combustion == null ? null : Combustion.ConvertAll(p => p == null ? null : p.Clone());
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

        public void Validate() => InverseSceneValidator.Validate(this);
    }
}
