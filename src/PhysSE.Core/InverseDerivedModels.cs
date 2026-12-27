using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>Dimensionless coefficients distilled from offline NVIDIA Warp 1.20.1 calibration.</summary>
    public static class WarpDistilledPhysics
    {
        public const float SheetFlexFreqCoeff = 1.5613f;
        public const float SheetAirAddedMassCoeff = 0.3695f;
        public const float SheetSnapTauCoeff = 0.0967f;
        public const float SheetSnapAlphaOmega = -0.0990f;
        public const float SheetSnapAlphaThickness = 1.3540f;
        public const float CavityEndCorrectionCoeff = 0.0617f;
        public const float CavityNeckEndCoeff = 0.8297f;
        public const float CavityHybridPower = 2.3042f;
        public const float FluidWallAddedMassCoeff = 0.5560f;
        public const float FluidWallFillExponent = 1.6720f;
        public const float AirflowLockInGainCoeff = 0.4369f;
        public const float AirflowLockInSigma = 0.2948f;
        public const float AirflowPressureSpeedExp = 1.9958f;
        public const float CombustionTPlusCoeff = 0.4027f;
        public const float CombustionAlphaR = 0.7254f;
        public const float CombustionAlphaE = 0.0378f;
        public const float CombustionAlphaV = 0.5738f;
        public const float CombustionPeakEnergyExp = 0.6240f;

        public static float ComputeSheetFlexuralFreqHz(float lengthM, float thicknessM,
            float youngsModulusPa, float densityKgM3, float inPlaneTensionNPerM)
        {
            double length = Positive(lengthM, nameof(lengthM));
            double thickness = Positive(thicknessM, nameof(thicknessM));
            double modulus = Positive(youngsModulusPa, nameof(youngsModulusPa));
            double density = Positive(densityKgM3, nameof(densityKgM3));
            double rigidity = modulus * thickness * thickness * thickness / (12.0 * (1.0 - 0.3 * 0.3));
            double mass = density * thickness + SheetAirAddedMassCoeff * 1.225 * length;
            double bending = SheetFlexFreqCoeff / (length * length) * Math.Sqrt(rigidity / mass);
            double tension = Math.Sqrt(Math.Max(0.0, inPlaneTensionNPerM) / mass) / (2.0 * length);
            return Clamp(Math.Sqrt(bending * bending + tension * tension), 18f, 4500f);
        }

        public static float ComputeSheetSnapPulseWidthSec(float lengthM, float thicknessM,
            float youngsModulusPa, float densityKgM3, float angularSpeedRadSec)
        {
            double length = Positive(lengthM, nameof(lengthM));
            double thickness = Positive(thicknessM, nameof(thicknessM));
            double speed = Math.Sqrt(Positive(youngsModulusPa, nameof(youngsModulusPa))
                / Positive(densityKgM3, nameof(densityKgM3)));
            double tau = SheetSnapTauCoeff * (length / speed)
                * Math.Pow(Math.Max(0.1, angularSpeedRadSec * length / speed), -SheetSnapAlphaOmega)
                * Math.Pow(Math.Max(1e-4, thickness / length), -SheetSnapAlphaThickness);
            return Clamp(tau, 0.00045f, 0.045f);
        }

        public static float ComputeVariableCavityFreqHz(float airHeightM, float cavityRadiusM,
            float openRadiusM, float wallThicknessM)
        {
            double length = Positive(airHeightM, nameof(airHeightM));
            double radius = Positive(cavityRadiusM, nameof(cavityRadiusM));
            double opening = Positive(openRadiusM, nameof(openRadiusM));
            double wall = Math.Max(0.0, wallThicknessM);
            double quarter = 343.0 / (4.0 * (length + CavityEndCorrectionCoeff * opening));
            double area = Math.PI * opening * opening;
            double volume = Math.PI * radius * radius * length;
            double helmholtz = 343.0 / (2.0 * Math.PI)
                * Math.Sqrt(area / (volume * (wall + CavityNeckEndCoeff * opening)));
            double a = -CavityHybridPower * Math.Log(helmholtz);
            double b = -CavityHybridPower * Math.Log(quarter);
            double maximum = Math.Max(a, b);
            double logSum = maximum + Math.Log(Math.Exp(a - maximum) + Math.Exp(b - maximum));
            return Clamp(Math.Exp(-logSum / CavityHybridPower), 45f, 6500f);
        }

        public static float ComputeFluidLoadedWallFreqRatio(float fillRatio, float containerRadiusM,
            float wallThicknessM, float wallDensityKgM3, float fluidDensityKgM3 = 998f)
        {
            double radius = Positive(containerRadiusM, nameof(containerRadiusM));
            double wall = Positive(wallThicknessM, nameof(wallThicknessM));
            double density = Positive(wallDensityKgM3, nameof(wallDensityKgM3));
            double fill = Math.Max(0.0, Math.Min(1.0, fillRatio));
            double added = FluidWallAddedMassCoeff * Math.Max(0.0, fluidDensityKgM3) * radius
                / (density * wall) * Math.Pow(fill, FluidWallFillExponent);
            return Clamp(1.0 / Math.Sqrt(1.0 + added), 0.25f, 1f);
        }

        public static float ComputeAirflowCavityLockInGain(float strouhalFreqHz, float cavityFreqHz)
        {
            double delta = ((double)strouhalFreqHz - cavityFreqHz) / Math.Max(20.0, cavityFreqHz);
            double normalized = delta / AirflowLockInSigma;
            return (float)(1.0 + AirflowLockInGainCoeff * Math.Exp(-normalized * normalized));
        }

        public static float ComputeCombustionPositivePhaseSec(float initialRadiusM, float releaseEnergyJ,
            float expansionSpeedMs)
        {
            double radius = Positive(initialRadiusM, nameof(initialRadiusM));
            double energyRatio = Math.Max(1e-4, releaseEnergyJ / (101325.0 * radius * radius * radius));
            double phase = CombustionTPlusCoeff * Math.Pow(radius / 343.0, CombustionAlphaR)
                * Math.Pow(energyRatio, CombustionAlphaE)
                * Math.Pow(343.0 / Math.Max(1.0, expansionSpeedMs), CombustionAlphaV);
            return Clamp(phase, 0.00035f, 0.25f);
        }

        // Reject degenerate dimensions rather than introduce a material or sound-specific fallback.
        private static double Positive(float value, string name)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
                throw new ArgumentOutOfRangeException(name, "A finite positive physical value is required.");
            return value;
        }

        private static float Clamp(double value, float minimum, float maximum)
            => (float)Math.Max(minimum, Math.Min(maximum, value));
    }

    public sealed class DerivedPartPhysics
    {
        public InversePartSpec Spec;
        public MaterialDefinition MaterialDef;
        public bool IsHollow;
        public float EffectiveWallM;
        public float EffectiveBottomWallM;
        public float MassKg;
        public float ClosedWallAreaM2;
        public float OpenApertureAreaM2;
        public float SurfaceMassDensityKgM2;
        public float CavityVolumeM3;
        public float CavityCharacteristicLengthM;
        public float LongitudinalSoundSpeedMs;
        public float EffectivePlateWaveSpeedMs;
        public float PanelFreqXzHz, PanelFreqXyHz, PanelFreqYzHz;
        public float PanelAreaXzM2, PanelAreaXyM2, PanelAreaYzM2;
        public float EnclosedAirSpringFreqHz;
        public float DrivingPointImpedanceNsPerM;
        public float SupportPlateImpedanceNsPerM;
        public float SupportFundamentalHz;
        public float SupportModalMassKg;
        public float LocalRimContactScaleM;
        public float SupportMomentumTransferRatio;
        public float DerivedSupportDecayMs;
        public float ListenerDistanceM;
        public float StereoPan;
        public BodyParams EquivalentBody;

        public static DerivedPartPhysics DeriveFloor(RoomParams room, MicrophoneParams mic, Vec3 contactPositionM)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            var spec = new InversePartSpec
            {
                Id = "__scene_floor__", Material = room.FloorMaterial, Shape = ShapeKind.Plate,
                DimensionsM = new Vec3(Math.Max(1.5f, room.Dimensions.X), 0.16f, Math.Max(1.5f, room.Dimensions.Z)),
                WallThicknessM = 0f, OpenFaces = 0,
                PositionM = new Vec3(contactPositionM.X, 0f, contactPositionM.Z),
                SurfaceRoughness = room.FloorRoughness, MacroUnevenness = room.FloorUnevenness,
                Support = new InverseSupportSpec
                {
                    Kind = InverseSupportKind.Free, SupportMaterial = room.FloorMaterial,
                    SupportThicknessM = 0f, SupportSpanM = Math.Max(room.Dimensions.X, room.Dimensions.Z),
                    ContactAreaRatio = 1f
                }
            };
            var derived = Derive(spec, mic);
            derived.EquivalentBody.Hardness = room.FloorHardness;
            derived.EquivalentBody.Resonance = room.FloorResonance;
            derived.EquivalentBody.IsStatic = true;
            return derived;
        }

        public static DerivedPartPhysics Derive(InversePartSpec spec, MicrophoneParams mic)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (mic == null) throw new ArgumentNullException(nameof(mic));
            var p = new DerivedPartPhysics { Spec = spec, MaterialDef = MaterialLibrary.Get(spec.Material) };
            float x = spec.DimensionsM.X, y = spec.DimensionsM.Y, z = spec.DimensionsM.Z;
            float minDim = Math.Min(x, Math.Min(y, z)), maxDim = Math.Max(x, Math.Max(y, z));
            p.IsHollow = spec.WallThicknessM > 0f && spec.OpenFaces < 6 && !p.MaterialDef.IsLiquid;
            p.EffectiveWallM = spec.WallThicknessM > 0f ? MathEx.Clamp(spec.WallThicknessM, 0.0002f, 0.45f * minDim) : 0f;
            p.EffectiveBottomWallM = spec.BottomWallThicknessM > 0f
                ? MathEx.Clamp(spec.BottomWallThicknessM, 0.0002f, 0.45f * minDim) : p.EffectiveWallM;
            p.PanelAreaXzM2 = x * z;
            p.PanelAreaXyM2 = x * y;
            p.PanelAreaYzM2 = y * z;
            float density = p.MaterialDef.DensityKgM3;
            if (p.IsHollow)
            {
                float[] areas = { x * z, x * z, x * y, x * y, y * z, y * z };
                int[] faces = { 0, 1, 2, 3, 4, 5 };
                // Face 0 is the upper surface; face 1 is the bottom. Ties retain that order.
                Array.Sort(faces, (a, b) => areas[a] == areas[b] ? a.CompareTo(b) : areas[b].CompareTo(areas[a]));
                float wallVol = 0f;
                for (int i = 0; i < faces.Length; i++)
                {
                    int face = faces[i];
                    if (i < spec.OpenFaces) p.OpenApertureAreaM2 += areas[face];
                    else
                    {
                        p.ClosedWallAreaM2 += areas[face];
                        wallVol += areas[face] * (face == 1 ? p.EffectiveBottomWallM : p.EffectiveWallM);
                    }
                }
                p.MassKg = Math.Max(1e-5f, density * wallVol);
                p.SurfaceMassDensityKgM2 = p.MassKg / Math.Max(1e-4f, p.ClosedWallAreaM2);
                p.CavityVolumeM3 = Math.Max(0f, Math.Max(0f, x - 2f * p.EffectiveWallM)
                    * Math.Max(0f, y - (spec.OpenFaces >= 1 ? p.EffectiveBottomWallM : 2f * p.EffectiveWallM))
                    * Math.Max(0f, z - 2f * p.EffectiveWallM));
                p.CavityCharacteristicLengthM = p.CavityVolumeM3 > 1e-7f
                    ? MathEx.Clamp(maxDim - 2f * p.EffectiveWallM, 0.01f, 4f) : 0f;
            }
            else
            {
                p.ClosedWallAreaM2 = 2f * (x * z + x * y + y * z);
                p.MassKg = Math.Max(1e-5f, density * x * y * z * ModalSynthesizer.ComputeShapeVolumeFactor(spec.Shape));
                p.SurfaceMassDensityKgM2 = p.MassKg / Math.Max(1e-4f, p.ClosedWallAreaM2);
            }

            float cL = SoundSpeed(p.MaterialDef);
            float cPlate = PlateSpeed(p.MaterialDef, cL);
            p.LongitudinalSoundSpeedMs = cL;
            p.EffectivePlateWaveSpeedMs = cPlate;
            var support = spec.Support;
            float betaXz = support.Kind == InverseSupportKind.HingedJoint ? 0.92f : 1.05f;
            float betaSide = spec.OpenFaces >= 1 ? 0.92f : 1.08f;
            p.PanelFreqXzHz = ComputeKirchhoffFreq(x, z, p.IsHollow ? p.EffectiveBottomWallM : y, cPlate, betaXz);
            p.PanelFreqXyHz = ComputeKirchhoffFreq(x, y, p.IsHollow ? p.EffectiveWallM : z, cPlate, betaSide);
            p.PanelFreqYzHz = ComputeKirchhoffFreq(z, y, p.IsHollow ? p.EffectiveWallM : x, cPlate, betaSide);
            p.EnclosedAirSpringFreqHz = p.IsHollow && p.CavityVolumeM3 > 1e-6f
                ? MathEx.Clamp(54.59f * (float)Math.Sqrt((1.20 * p.ClosedWallAreaM2)
                    / Math.Max(1e-7, p.SurfaceMassDensityKgM2 * p.CavityVolumeM3)), 0f, 1200f) : 0f;
            p.DrivingPointImpedanceNsPerM = p.IsHollow || spec.Shape == ShapeKind.Plate
                ? PlateImpedance(p.MaterialDef, p.IsHollow ? p.EffectiveWallM : minDim)
                : 0.15f * density * cL * minDim * minDim;
            if (support.SupportThicknessM > 0f)
            {
                var supMat = MaterialLibrary.Get(support.SupportMaterial);
                float span = Math.Max(0.02f, support.SupportSpanM);
                p.SupportPlateImpedanceNsPerM = PlateImpedance(supMat, support.SupportThicknessM);
                p.SupportModalMassKg = Math.Max(0.05f, 0.25f * supMat.DensityKgM3
                    * support.SupportThicknessM * span * (span * 0.72f));
                float fFree = ComputeKirchhoffFreq(span, span * 0.72f, support.SupportThicknessM,
                    PlateSpeed(supMat, SoundSpeed(supMat)), 0.56f);
                float addedMass = support.Kind == InverseSupportKind.RestingOnSurface
                    ? p.MassKg * support.ContactAreaRatio : 0f;
                p.SupportFundamentalHz = MathEx.Clamp(fFree
                    / (float)Math.Sqrt(1.0 + 0.45 * addedMass / p.SupportModalMassKg), 38f, 185f);
            }
            else
            {
                p.SupportPlateImpedanceNsPerM = 1e6f;
                p.SupportModalMassKg = 6.0f;
                p.SupportFundamentalHz = 72f;
            }
            float zp = p.DrivingPointImpedanceNsPerM, zs = p.SupportPlateImpedanceNsPerM;
            if (support.Kind == InverseSupportKind.RestingOnSurface || support.Kind == InverseSupportKind.GuidedRail)
            {
                float massCouple = p.MassKg / (p.MassKg + Math.Max(0.15f, p.SupportModalMassKg));
                p.SupportMomentumTransferRatio = (zp / Math.Max(1e-4f, zp + zs))
                    * massCouple * support.ContactAreaRatio;
            }
            else
                p.SupportMomentumTransferRatio = support.Kind == InverseSupportKind.FastenedToParent
                    ? 0.18f * support.ContactAreaRatio : 0f;
            p.DerivedSupportDecayMs = -1f;
            if (support.Kind != InverseSupportKind.Free)
            {
                float trans = 4f * zp * zs / Math.Max(1f, (zp + zs) * (zp + zs));
                float preloadFactor = (float)Math.Log10(1.0 + support.JointPreloadN * 0.35);
                float hollowIsolation = p.IsHollow ? 0.50f : 1.0f;
                // Boundary transmission only; synthesizers account for internal material loss.
                float sigmaSup = 0f;
                switch (support.Kind)
                {
                    case InverseSupportKind.RestingOnSurface:
                        sigmaSup = (9f + 26f * trans) * support.ContactAreaRatio * hollowIsolation;
                        break;
                    case InverseSupportKind.GuidedRail:
                        sigmaSup = (18f + 38f * trans) * support.ContactAreaRatio * (p.IsHollow ? 0.62f : 1.0f);
                        break;
                    case InverseSupportKind.HingedJoint:
                        sigmaSup = (16f + 30f * trans + 26f * preloadFactor) * support.ContactAreaRatio;
                        break;
                    case InverseSupportKind.FastenedToParent:
                        sigmaSup = (130f + 85f * trans + 75f * preloadFactor) * support.ContactAreaRatio;
                        break;
                }
                p.DerivedSupportDecayMs = MathEx.Clamp(6907.755f / Math.Max(1.5f, sigmaSup), 16f, 1200f);
            }
            Vec3 offset = spec.PositionM - mic.Position;
            p.ListenerDistanceM = Math.Max(0.01f, offset.Length);
            double yaw = mic.YawDeg * Math.PI / 180.0;
            p.StereoPan = MathEx.Clamp((float)(offset.X * Math.Cos(yaw) - offset.Z * Math.Sin(yaw))
                / p.ListenerDistanceM * mic.StereoWidth, -1f, 1f);
            p.EquivalentBody = new BodyParams
            {
                Label = spec.Id, Material = spec.Material, Shape = spec.Shape, Position = spec.PositionM,
                SizeX = x, SizeY = y, SizeZ = z, Size = (float)Math.Pow(x * y * z, 1.0 / 3.0),
                WallThicknessM = p.EffectiveWallM, SupportDecayMs = p.DerivedSupportDecayMs,
                Hardness = p.MaterialDef.DefaultHardness, Resonance = p.MaterialDef.DefaultResonance,
                Roughness = spec.SurfaceRoughness >= 0f ? spec.SurfaceRoughness : p.MaterialDef.DefaultRoughness,
                Unevenness = spec.MacroUnevenness >= 0f ? spec.MacroUnevenness : p.MaterialDef.DefaultUnevenness
            };
            p.LocalRimContactScaleM = p.IsHollow
                ? MathEx.Clamp(0.58f * (float)Math.Sqrt(p.EffectiveWallM * Math.Max(0.01f,
                    p.EquivalentBody != null ? p.EquivalentBody.Size : (float)Math.Pow(x * y * z, 1.0 / 3.0))), 0.008f, 0.055f)
                : MathEx.Clamp(Math.Min((float)Math.Pow(x * y * z, 1.0 / 3.0),
                    Math.Max(0.004f, minDim * 1.45f)), 0.004f, 0.085f);
            return p;
        }

        private static float SoundSpeed(MaterialDefinition m) => MathEx.Clamp((float)Math.Sqrt(
            Math.Max(0.05, m.YoungsModulusGpa) * 1e9 / Math.Max(50.0, m.DensityKgM3)), 180f, 6500f);

        private static float PlateSpeed(MaterialDefinition m, float cL) => m.Category == MaterialCategory.Wood ? 0.38f * cL : cL;

        private static float PlateImpedance(MaterialDefinition m, float h)
        {
            double d = m.YoungsModulusGpa * 1e9 * h * h * h / 10.92;
            return 8f * (float)Math.Sqrt(d * m.DensityKgM3 * h);
        }

        private static float ComputeKirchhoffFreq(float a, float b, float h, float cP, float beta)
        {
            float kappa = cP * h / 3.3045f;
            float shear = 1f / (float)Math.Sqrt(1.0 + 3.4 * Math.Pow(h / Math.Max(0.002f, Math.Min(a, b)), 2.0));
            return MathEx.Clamp(beta * 1.5707963f * kappa * shear * (1f / (a * a) + 1f / (b * b)), 28f, 14000f);
        }
    }

    public sealed class InverseImpactContactEvent
    {
        public float TimeSec;
        public DerivedPartPhysics Striker, Receiver, HostEnclosure;
        public float NormalSpeedMs, EffectiveMassKg, ImpulseNs, VerticalSupportImpulseNs;
        public float SealedRatioAtImpact, PreloadRatio;
        public Vec3 ContactPositionM;
        public bool IsElasticSnapRelease;
        public bool IsFreeImpact;
        public bool IsDetentImpact;
        public float TangentialSpeedMs;
        public float FractureDampingStriker;
        public float FractureDampingReceiver;
        public float DetentResonanceSuppression;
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
        public float RateStartHz, RateEndHz, PawlImpactSpeedMs, TorqueLoadRatio, SpringMix, CoilSizeMm, Tension, Regularity, SealedRatio;
        public Vec3 ContactPositionM;
        public List<float> DetentTimesSec = new List<float>();
        public List<float> DetentSpeedsMs = new List<float>();
    }

    public sealed class InverseElasticRingEvent
    {
        public float TimeSec;
        public DerivedPartPhysics ElasticPart, HostEnclosure;
        public float NaturalFreqHz, SpringMix, Tension, CoilSizeMm, SupportDecayMs, EnergyJ;
        public Vec3 PositionM;
    }

    public sealed class InverseContinuousSlideEvent
    {
        public float StartTimeSec, DurationSec;
        public DerivedPartPhysics MovingPart, GuidePart;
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

        // Static companion representation; aperture keyframes remain in this compiled plan.
        public AtomicRecipe BuildCompanionAtomicRecipe()
        {
            var recipe = new AtomicRecipe
            {
                Name = Scene.Name, Seed = Scene.Seed, DurationSec = Scene.DurationSec > 0f ? Scene.DurationSec : EstimatedDurationSec,
                SampleRate = Scene.Export.SampleRate, AutoNormalize = Scene.Export.AutoNormalize,
                TargetPeakDb = Scene.Export.TargetPeakDb, TrimSilence = Scene.Export.TrimSilence
            };
            foreach (var e in Impacts)
            {
                var layer = ContactLayer(e.Striker, e.Receiver);
                layer.Kind = AtomicPrimitiveKind.MaterialImpact;
                layer.TimeSec = e.TimeSec;
                layer.SpeedMs = e.NormalSpeedMs;
                layer.DurationSec = Math.Max(0.02f, e.Receiver.DerivedSupportDecayMs * 0.001f);
                recipe.Layers.Add(layer);
            }
            foreach (var e in Slides)
            {
                var layer = ContactLayer(e.MovingPart, e.GuidePart);
                layer.Kind = AtomicPrimitiveKind.MaterialFriction;
                layer.TimeSec = e.StartTimeSec;
                layer.DurationSec = e.DurationSec;
                layer.SpeedMs = e.PeakSpeedMs;
                layer.SpeedEndMs = e.TerminalSpeedMs;
                layer.NormalLoad = e.NormalForceN;
                recipe.Layers.Add(layer);
            }
            foreach (var e in Rolls)
            {
                var layer = ContactLayer(e.MovingPart, e.SurfacePart);
                layer.Kind = AtomicPrimitiveKind.MaterialFriction;
                layer.TimeSec = e.StartTimeSec;
                layer.DurationSec = e.DurationSec;
                layer.SpeedMs = e.InitialSpeedMs;
                layer.SpeedEndMs = e.EndSpeedMs;
                layer.NormalLoad = e.NormalForceN;
                recipe.Layers.Add(layer);
            }
            foreach (var e in RotaryRatchets)
            {
                var layer = ContactLayer(e.RotorPart, e.StatorPart);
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
            foreach (var e in ElasticRings)
            {
                var layer = ContactLayer(e.ElasticPart, e.HostEnclosure ?? e.ElasticPart);
                layer.Kind = AtomicPrimitiveKind.CoilSpring;
                layer.TimeSec = e.TimeSec;
                layer.DurationSec = Math.Max(0.02f, e.SupportDecayMs * 0.001f);
                layer.FreqStartHz = e.NaturalFreqHz;
                layer.SizeAMm = e.CoilSizeMm;
                layer.NormalLoad = e.Tension;
                layer.SupportDecayMs = e.SupportDecayMs;
                layer.DecayMs = e.SupportDecayMs;
                recipe.Layers.Add(layer);
            }
            foreach (var e in AirEvents)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.VortexTone,
                    TimeSec = Math.Max(0f, e.PeakTimeSec - e.DurationSec * 0.5f), DurationSec = e.DurationSec,
                    FreqStartHz = e.GapCharacteristicHz, Gain = MathEx.Clamp01(e.DisplacedFlowM3PerSec)
                });
            foreach (var e in SheetDeformations)
            {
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
            foreach (var e in FluidPours)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.BubbleChirp,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    FreqStartHz = e.StartCavityFreqHz, FreqEndHz = e.EndCavityFreqHz,
                    SpeedMs = e.JetSpeedMs, SizeAMm = e.JetDiameterM * 1000f,
                    Pan = e.ContainerPart?.StereoPan ?? e.FluidPart?.StereoPan ?? 0f
                });
            foreach (var e in FluidImpacts)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.BubbleChirp,
                    TimeSec = e.TimeSec, DurationSec = e.EstimatedTailSec,
                    FreqStartHz = e.CavityFreqHz, SpeedMs = e.ImpactSpeedMs,
                    Gain = MathEx.Clamp01(e.SplashAmount),
                    Pan = e.ContainerPart?.StereoPan ?? e.FluidPart?.StereoPan ?? 0f
                });
            foreach (var e in Airflows)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = AtomicPrimitiveKind.VortexTone,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    FreqStartHz = e.CavityFreqHz,
                    SpeedMs = e.FlowSpeedStartMs, SpeedEndMs = e.FlowSpeedEndMs,
                    SizeAMm = e.ApertureDiameterM * 1000f,
                    Pan = e.ObstaclePart?.StereoPan ?? e.CavityPart?.StereoPan ?? 0f
                });
            foreach (var e in Combustions)
                recipe.Layers.Add(new AtomicLayer
                {
                    Kind = e.IsPressureBurst || e.IsSingleShot
                        ? AtomicPrimitiveKind.ShockPulse : AtomicPrimitiveKind.GrainBurst,
                    TimeSec = e.StartTimeSec, DurationSec = e.DurationSec,
                    SpeedMs = e.ExpansionSpeedMs,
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
            SupportDecayMs = b.DerivedSupportDecayMs, Pan = b.StereoPan,
            Hardness = b.EquivalentBody.Hardness, Resonance = b.EquivalentBody.Resonance,
            Roughness = b.EquivalentBody.Roughness, Unevenness = b.EquivalentBody.Unevenness
        };
    }
}
