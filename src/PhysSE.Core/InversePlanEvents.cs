using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public sealed class InverseImpactContactEvent
    {
        public float TimeSec;
        public DerivedPartPhysics Striker, Receiver, HostEnclosure;
        public float NormalSpeedMs, EffectiveMassKg, ImpulseNs, VerticalSupportImpulseNs;
        public float SealedRatioAtImpact, PreloadRatio;
        public Vec3 ContactPositionM;
        public bool IsElasticSnapRelease;
        public bool IsFreeImpact;
        public float TangentialSpeedMs;
        public float FractureDampingStriker;
        public float FractureDampingReceiver;
    }

    public sealed class InverseFractureEvent
    {
        public float TimeSec;
        public DerivedPartPhysics Striker, Receiver, HostEnclosure;
        public bool FracturedIsStriker;
        public float NormalSpeedMs, Severity, FragmentScale;
        public Vec3 ContactPositionM;
        public List<DebrisDropEvent> DebrisDrops = new List<DebrisDropEvent>();
        public List<RollingEvent> DebrisRolls = new List<RollingEvent>();
    }

    public sealed class InverseRollingEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics MovingPart, SurfacePart;
        public float InitialSpeedMs, EndSpeedMs, BodyRadiusM, NormalForceN, SpinTiltRad;
        public bool IsRollableShape;
        public Vec3 StartPositionM, EndPositionM;
    }

    public sealed class InverseRotaryRatchetEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics RotorPart, StatorPart, HostEnclosure;
        public float RateStartHz, RateEndHz, PawlImpactSpeedMs, TorqueLoadRatio, Regularity, SealedRatio;
        public Vec3 ContactPositionM;
        public List<float> DetentTimesSec = new List<float>();
        public List<float> DetentSpeedsMs = new List<float>();
    }

    public sealed class InverseElasticRingEvent
    {
        public float TimeSec;
        public DerivedPartPhysics ElasticPart, HostEnclosure;
        public float ReleaseSpeedMs;
        public float NaturalFreqHz, SpringMix, Tension, CoilSizeMm, SupportDecayMs, EnergyJ;
        public Vec3 PositionM;
    }

    public sealed class InverseContinuousSlideEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics MovingPart, GuidePart;
        public float TravelDistanceM;
        public DerivedPartPhysics HostEnclosure;
        public float InitialSpeedMs, PeakSpeedMs, TerminalSpeedMs, NormalForceN, RailClearanceM;
        public float OpenRatioStart, OpenRatioEnd;
        public Vec3 StartPositionM, EndPositionM;
    }

    public sealed class InverseAirDisplacementEvent
    {
        public float PeakTimeSec, DurationSec, DisplacedFlowM3PerSec, GapCharacteristicHz;
        public Vec3 PositionM;
    }

    public sealed class CavityApertureKeyframe
    {
        public float TimeSec;
        public float OpenRatio;
        public float EffectiveLengthM;
    }

    public sealed class DynamicCavityTrack
    {
        public DerivedPartPhysics EnclosurePart;
        public List<CavityApertureKeyframe> Keyframes = new List<CavityApertureKeyframe>();
    }

    public sealed class InverseSheetDeformationEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics SheetPart, ContactPart;
        public Vec3 StartPositionM, EndPositionM;
        public float ThicknessM, BendingModulusGpa, InPlaneTensionNPerM, AreaM2, LengthM;
        public float FlexFreqHz, SnapPulseWidthSec, Porosity, ViscoelasticLoss, Stiffness01, Roughness;
        public float BendAngleRad, BendingAngularSpeedRadSec, CurvatureChangePerM, SlidingSpeedMs;
        public float NormalContactForceN, TearingSpeedMs, TearSeverity, CycleCount;
        public PaperSheetParams DerivedPaperParams;
        public List<float> BucklingSnapTimesSec = new List<float>();
        public List<float> BucklingSnapEnergiesJ = new List<float>();
    }

    public sealed class InverseFluidPourEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics FluidPart, ContainerPart;
        public Vec3 EntryPositionM;
        public float VolumeFlowRateM3PerSec, JetSpeedMs, JetDiameterM, JetDropHeightM;
        public float InitialFillRatio, FinalFillRatio, ContainerInnerRadiusM, ContainerInnerHeightM;
        public float ContainerOpenRadiusM, ContainerWallThicknessM;
        public float StartCavityFreqHz, EndCavityFreqHz, WallFreqRatioStart, WallFreqRatioEnd, WallCouplingGain;
        public float FillEndTimeSec, OverflowVolumeM3;
        public FlowingWaterParams DerivedFlowParams;
    }

    public sealed class InverseFluidImpactEvent
    {
        public float TimeSec;
        public DerivedPartPhysics ImpactorPart, FluidPart, ContainerPart;
        public Vec3 EntryPositionM;
        public float ImpactSpeedMs, WaterDepthM, SplashAmount, EstimatedTailSec;
        public float FillRatio, CavityFreqHz, CavityLengthM, WallFreqRatio, WallCouplingGain;
    }

    public sealed class InverseAirflowEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics ObstaclePart, CavityPart;
        public Vec3 StartPositionM, EndPositionM;
        public float FlowSpeedStartMs, FlowSpeedEndMs, ApertureDiameterM;
        public float CavityFreqHz, CavityLengthM, CavityLockInGain, CavityWetMix;
        public Vec3 FlowDirection;
        public float EffectiveIncidenceFactor = 1f;
        public AirWindParams DerivedAirWindParams;
    }

    public sealed class InverseCombustionEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics SourcePart, EnclosurePart;
        public Vec3 PositionM;
        public bool IsPressureBurst, IsSingleShot;
        public float ReleaseEnergyJ, HeatReleaseRateW, OverpressurePa, ExpansionSpeedMs;
        public float CavityLengthM, EnclosureCouplingGain;
        public CombustionParams DerivedCombustionParams;
    }

    public sealed class CompiledInversePlan
    {
        public InverseSceneSpec Scene;
        public Dictionary<string, DerivedPartPhysics> PartsById = new Dictionary<string, DerivedPartPhysics>(StringComparer.OrdinalIgnoreCase);
        public List<InverseImpactContactEvent> Impacts = new List<InverseImpactContactEvent>();
        public List<InverseContinuousSlideEvent> Slides = new List<InverseContinuousSlideEvent>();
        public List<InverseAirDisplacementEvent> AirEvents = new List<InverseAirDisplacementEvent>();
        public List<DynamicCavityTrack> DynamicCavities = new List<DynamicCavityTrack>();
        public List<InverseFractureEvent> Fractures = new List<InverseFractureEvent>();
        public List<InverseRollingEvent> Rolls = new List<InverseRollingEvent>();
        public List<InverseRotaryRatchetEvent> RotaryRatchets = new List<InverseRotaryRatchetEvent>();
        public List<InverseElasticRingEvent> ElasticRings = new List<InverseElasticRingEvent>();
        public List<InverseSheetDeformationEvent> SheetDeformations = new List<InverseSheetDeformationEvent>();
        public List<InverseFluidPourEvent> FluidPours = new List<InverseFluidPourEvent>();
        public List<InverseFluidImpactEvent> FluidImpacts = new List<InverseFluidImpactEvent>();
        public List<InverseAirflowEvent> Airflows = new List<InverseAirflowEvent>();
        public List<InverseCombustionEvent> Combustions = new List<InverseCombustionEvent>();
        public float EstimatedDurationSec;

        public List<string> DiagnosticNotes = new List<string>();

        public AtomicRecipe BuildCompanionAtomicRecipe() => InverseCompanionBuilder.Build(this);
    }
}
