using System;

namespace PhysSE.Core
{
    /// <summary>Dimensionless coefficients distilled from offline NVIDIA Warp 1.20.1 calibration.</summary>
    public static class WarpDistilledPhysics {
        public const float SheetFlexFreqCoeff = 1.5613f, SheetAirAddedMassCoeff = 0.3695f;
        public const float SheetSnapTauCoeff = 0.0967f, SheetSnapAlphaOmega = -0.0990f;
        public const float SheetSnapAlphaThickness = 1.3540f, CavityEndCorrectionCoeff = 0.0617f;
        public const float CavityNeckEndCoeff = 0.8297f, CavityHybridPower = 2.3042f;
        public const float FluidWallAddedMassCoeff = 0.5560f, FluidWallFillExponent = 1.6720f;
        public const float AirflowLockInGainCoeff = 0.4369f, AirflowLockInSigma = 0.2948f;
        public const float AirflowPressureSpeedExp = 1.9958f, CombustionTPlusCoeff = 0.4027f;
        public const float CombustionAlphaR = 0.7254f, CombustionAlphaE = 0.0378f;
        public const float CombustionAlphaV = 0.5738f, CombustionPeakEnergyExp = 0.6240f;
        public static float ComputeSheetFlexuralFreqHz(float lengthM, float thicknessM,
            float youngsModulusPa, float densityKgM3, float inPlaneTensionNPerM) {
            double length = Positive(lengthM, nameof(lengthM)), thickness = Positive(thicknessM, nameof(thicknessM));
            double modulus = Positive(youngsModulusPa, nameof(youngsModulusPa));
            double density = Positive(densityKgM3, nameof(densityKgM3));
            double rigidity = modulus * thickness * thickness * thickness / (12.0 * (1.0 - 0.3 * 0.3));
            double mass = density * thickness + SheetAirAddedMassCoeff * 1.225 * length;
            double bending = SheetFlexFreqCoeff / (length * length) * Math.Sqrt(rigidity / mass);
            double tension = Math.Sqrt(Math.Max(0.0, inPlaneTensionNPerM) / mass) / (2.0 * length);
            return Clamp(Math.Sqrt(bending * bending + tension * tension), 18f, 4500f);
        }
        public static float ComputeSheetSnapPulseWidthSec(float lengthM, float thicknessM,
            float youngsModulusPa, float densityKgM3, float angularSpeedRadSec) {
            double length = Positive(lengthM, nameof(lengthM)), thickness = Positive(thicknessM, nameof(thicknessM));
            double speed = Math.Sqrt(Positive(youngsModulusPa, nameof(youngsModulusPa))
                / Positive(densityKgM3, nameof(densityKgM3)));
            double omega = Positive(angularSpeedRadSec, nameof(angularSpeedRadSec));
            double tau = SheetSnapTauCoeff * (length / speed)
                * Math.Pow(Math.Max(0.01, omega * length / speed), -SheetSnapAlphaOmega)
                * Math.Pow(Math.Max(1e-4, thickness / length), -SheetSnapAlphaThickness);
            return Clamp(tau, 0.00045f, 0.045f);
        }
        public static float ComputeVariableCavityFreqHz(float airHeightM, float cavityRadiusM,
            float openRadiusM, float wallThicknessM) {
            double length = Positive(airHeightM, nameof(airHeightM));
            double radius = Positive(cavityRadiusM, nameof(cavityRadiusM));
            double opening = Positive(openRadiusM, nameof(openRadiusM));
            double wall = Math.Max(0.0, wallThicknessM);
            double quarter = 343.0 / (4.0 * (length + CavityEndCorrectionCoeff * opening));
            double area = Math.PI * opening * opening;
            double volume = Math.PI * radius * radius * length;
            double helmholtz = 343.0 / (2.0 * Math.PI)
                * Math.Sqrt(area / (volume * (wall + CavityNeckEndCoeff * opening)));
            double a = -CavityHybridPower * Math.Log(helmholtz), b = -CavityHybridPower * Math.Log(quarter);
            double maximum = Math.Max(a, b);
            double logSum = maximum + Math.Log(Math.Exp(a - maximum) + Math.Exp(b - maximum));
            return Clamp(Math.Exp(-logSum / CavityHybridPower), 45f, 6500f);
        }
        public static float ComputeFluidLoadedWallFreqRatio(float fillRatio, float containerRadiusM,
            float wallThicknessM, float wallDensityKgM3, float fluidDensityKgM3 = 998f) {
            double radius = Positive(containerRadiusM, nameof(containerRadiusM));
            double wall = Positive(wallThicknessM, nameof(wallThicknessM));
            double density = Positive(wallDensityKgM3, nameof(wallDensityKgM3));
            double fill = Math.Max(0.0, Math.Min(1.0, fillRatio));
            double added = FluidWallAddedMassCoeff * Math.Max(0.0, fluidDensityKgM3) * radius
                / (density * wall) * Math.Pow(fill, FluidWallFillExponent);
            return Clamp(1.0 / Math.Sqrt(1.0 + added), 0.25f, 1f);
        }
        public static float ComputeAirflowCavityLockInGain(float strouhalFreqHz, float cavityFreqHz) {
            double delta = ((double)strouhalFreqHz - cavityFreqHz) / Math.Max(20.0, cavityFreqHz);
            double normalized = delta / AirflowLockInSigma;
            return (float)(1.0 + AirflowLockInGainCoeff * Math.Exp(-normalized * normalized));
        }
        public static float ComputeCombustionPositivePhaseSec(float initialRadiusM, float releaseEnergyJ,
            float expansionSpeedMs) {
            double radius = Positive(initialRadiusM, nameof(initialRadiusM));
            double energyRatio = Math.Max(1e-4, releaseEnergyJ / (101325.0 * radius * radius * radius));
            double phase = CombustionTPlusCoeff * Math.Pow(radius / 343.0, CombustionAlphaR)
                * Math.Pow(energyRatio, CombustionAlphaE)
                * Math.Pow(343.0 / Math.Max(1.0, expansionSpeedMs), CombustionAlphaV);
            return Clamp(phase, 0.00035f, 0.25f);
        }
        // Reject degenerate dimensions rather than introduce a material or sound-specific fallback.
        private static double Positive(float value, string name) {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
                throw new ArgumentOutOfRangeException(name, "A finite positive physical value is required.");
            return value;
        }
        private static float Clamp(double value, float minimum, float maximum)
            => (float)Math.Max(minimum, Math.Min(maximum, value));
    }
    public sealed class DerivedPartPhysics {
        public InversePartSpec Spec;
        public MaterialDefinition MaterialDef;
        public bool IsHollow;
        public InverseThicknessRegime ThicknessRegime;
        public bool WasThicknessClamped;
        public float EffectiveWallM, EffectiveBottomWallM, MassKg;
        public float ClosedWallAreaM2, OpenApertureAreaM2, SurfaceMassDensityKgM2;
        public float CavityVolumeM3, CavityCharacteristicLengthM, LongitudinalSoundSpeedMs;
        public float EffectivePlateWaveSpeedMs;
        public float PanelFreqXzHz, PanelFreqXyHz, PanelFreqYzHz;
        public float PanelAreaXzM2, PanelAreaXyM2, PanelAreaYzM2;
        public float EnclosedAirSpringFreqHz, DrivingPointImpedanceNsPerM, SupportPlateImpedanceNsPerM;
        public float SupportFundamentalHz, SupportModalMassKg, LocalRimContactScaleM;
        public float SupportMomentumTransferRatio, DerivedSupportDecayMs, ListenerDistanceM;
        public float StereoPan;
        public BodyParams EquivalentBody;
        public static DerivedPartPhysics DeriveFloor(RoomParams room, MicrophoneParams mic, Vec3 contactPositionM) {
            if (room == null) throw new ArgumentNullException(nameof(room));
            var spec = new InversePartSpec {
                Id = "__scene_floor__", Material = room.FloorMaterial, Shape = ShapeKind.Plate,
                DimensionsM = new Vec3(Math.Max(1.5f, room.Dimensions.X), 0.16f, Math.Max(1.5f, room.Dimensions.Z)),
                WallThicknessM = 0f, OpenFaces = 0,
                PositionM = new Vec3(contactPositionM.X, 0f, contactPositionM.Z),
                SurfaceRoughness = room.FloorRoughness, MacroUnevenness = room.FloorUnevenness,
                Support = new InverseSupportSpec {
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
        public static DerivedPartPhysics Derive(InversePartSpec spec, MicrophoneParams mic) {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (mic == null) throw new ArgumentNullException(nameof(mic));
            var p = new DerivedPartPhysics { Spec = spec, MaterialDef = MaterialLibrary.Get(spec.Material) };
            float x = spec.DimensionsM.X, y = spec.DimensionsM.Y, z = spec.DimensionsM.Z;
            float minDim = Math.Min(x, Math.Min(y, z));
            var geometry = InversePartGeometry.Compute(spec, p.MaterialDef);
            p.IsHollow = geometry.IsHollow; p.EffectiveWallM = geometry.EffectiveWallM;
            p.EffectiveBottomWallM = geometry.EffectiveBottomWallM; p.MassKg = geometry.MassKg;
            p.ClosedWallAreaM2 = geometry.ClosedWallAreaM2; p.OpenApertureAreaM2 = geometry.OpenApertureAreaM2;
            p.SurfaceMassDensityKgM2 = geometry.SurfaceMassDensityKgM2; p.CavityVolumeM3 = geometry.CavityVolumeM3;
            p.CavityCharacteristicLengthM = geometry.CavityCharacteristicLengthM; p.WasThicknessClamped = geometry.WasThicknessClamped;
            p.ThicknessRegime = geometry.Regime;
            p.PanelAreaXzM2 = x * z; p.PanelAreaXyM2 = x * y; p.PanelAreaYzM2 = y * z;
            float density = p.MaterialDef.DensityKgM3;
            float cL = SoundSpeed(p.MaterialDef), cPlate = PlateSpeed(p.MaterialDef, cL);
            p.LongitudinalSoundSpeedMs = cL; p.EffectivePlateWaveSpeedMs = cPlate;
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
            if (support.SupportThicknessM > 0f) {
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
            else {
                p.SupportPlateImpedanceNsPerM = 1e6f; p.SupportModalMassKg = 6.0f; p.SupportFundamentalHz = 72f;
            }
            float zp = p.DrivingPointImpedanceNsPerM, zs = p.SupportPlateImpedanceNsPerM;
            if (support.Kind == InverseSupportKind.RestingOnSurface || support.Kind == InverseSupportKind.GuidedRail) {
                float massCouple = p.MassKg / (p.MassKg + Math.Max(0.15f, p.SupportModalMassKg));
                p.SupportMomentumTransferRatio = (zp / Math.Max(1e-4f, zp + zs))
                    * massCouple * support.ContactAreaRatio;
            }
            else
                p.SupportMomentumTransferRatio = support.Kind == InverseSupportKind.FastenedToParent
                    ? 0.18f * support.ContactAreaRatio : 0f;
            p.DerivedSupportDecayMs = -1f;
            if (support.Kind != InverseSupportKind.Free) {
                float trans = 4f * zp * zs / Math.Max(1f, (zp + zs) * (zp + zs));
                float preloadFactor = (float)Math.Log10(1.0 + support.JointPreloadN * 0.35);
                float hollowIsolation = p.IsHollow ? 0.50f : 1.0f;
                // Boundary transmission only; synthesizers account for internal material loss.
                float sigmaSup = 0f;
                switch (support.Kind) {
                    case InverseSupportKind.RestingOnSurface:
                        sigmaSup = (9f + 26f * trans) * support.ContactAreaRatio * hollowIsolation; break;
                    case InverseSupportKind.GuidedRail:
                        sigmaSup = (18f + 38f * trans) * support.ContactAreaRatio * (p.IsHollow ? 0.62f : 1.0f);
                        break;
                    case InverseSupportKind.HingedJoint:
                        sigmaSup = (16f + 30f * trans + 26f * preloadFactor) * support.ContactAreaRatio; break;
                    case InverseSupportKind.FastenedToParent:
                        sigmaSup = (130f + 85f * trans + 75f * preloadFactor) * support.ContactAreaRatio; break;
                }
                p.DerivedSupportDecayMs = MathEx.Clamp(6907.755f / Math.Max(1.5f, sigmaSup), 16f, 1200f);
            }
            Vec3 offset = spec.PositionM - mic.Position;
            p.ListenerDistanceM = Math.Max(0.01f, offset.Length);
            double yaw = mic.YawDeg * Math.PI / 180.0;
            p.StereoPan = MathEx.Clamp((float)(offset.X * Math.Cos(yaw) - offset.Z * Math.Sin(yaw))
                / p.ListenerDistanceM * mic.StereoWidth, -1f, 1f);
            p.EquivalentBody = new BodyParams {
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
        private static float PlateImpedance(MaterialDefinition m, float h) {
            double d = m.YoungsModulusGpa * 1e9 * h * h * h / 10.92;
            return 8f * (float)Math.Sqrt(d * m.DensityKgM3 * h);
        }
        private static float ComputeKirchhoffFreq(float a, float b, float h, float cP, float beta) {
            float kappa = cP * h / 3.3045f;
            float shear = 1f / (float)Math.Sqrt(1.0 + 3.4 * Math.Pow(h / Math.Max(0.002f, Math.Min(a, b)), 2.0));
            return MathEx.Clamp(beta * 1.5707963f * kappa * shear * (1f / (a * a) + 1f / (b * b)), 28f, 14000f);
        }
    }
}
