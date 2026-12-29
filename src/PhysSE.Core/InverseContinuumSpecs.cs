using System;

namespace PhysSE.Core
{
    [Serializable]
    public sealed class InverseSheetDeformationSpec
    {
        public string SheetPartId = "";
        public string ContactPartId = "";
        public float StartTimeSec = 0f;
        public float DurationSec = 0.65f;
        // Nonpositive thickness derives geometry from the sheet part.
        public float ThicknessM = 0f;
        // Nonpositive modulus uses the sheet material parameters.
        public float BendingModulusGpa = 0f;
        public float InPlaneTensionNPerM = 0f;
        public float BendAngleRad = 0f;
        public float BendingAngularSpeedRadSec = 0f;
        public float CurvatureChangePerM = 0f;
        // Zero derives the count from the deformation.
        public int BucklingSnapCount = 0;
        public float SlidingSpeedMs = 0f;
        public float NormalContactForceN = 0f;
        public float TearingSpeedMs = 0f;
        public float TensileStressMpa = 0f;
        // Zero derives strength from the sheet material.
        public float TearStrengthMpa = 0f;
        public int CycleCount = 1;
        public Vec3 TravelDirection = new Vec3(1f, 0f, 0f);

        public InverseSheetDeformationSpec Clone()
        {
            return (InverseSheetDeformationSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseFluidInteractionSpec
    {
        public string FluidPartId = "";
        public string ContainerPartId = "";
        public string ImpactorPartId = "";
        public float StartTimeSec = 0f;
        // Zero derives the duration from the interaction.
        public float DurationSec = 0f;
        public float VolumeFlowRateM3PerSec = 0f;
        public float JetDiameterM = 0.008f;
        public float JetDropHeightM = 0.18f;
        public float InitialFillRatio = 0.05f;
        // Zero derives depth from the fluid part.
        public float FluidDepthM = 0f;
        public float DropHeightM = 0f;
        public float ImpactSpeedMs = 0f;
        public float GravityMps2 = 9.81f;
        public float ChannelSlopeDeg = 0f;
        public float BedRoughnessM = 0.015f;
        // Negative values derive aeration from the interaction.
        public float AerationRatio = -1f;
        // Negative values derive the ratio from the interaction.
        public float SurfaceBreakupRatio = -1f;
        public Vec3? EntryPositionM = null;

        public InverseFluidInteractionSpec Clone()
        {
            return (InverseFluidInteractionSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseAirflowSpec
    {
        public string ObstaclePartId = "";
        public string CavityPartId = "";
        public float StartTimeSec = 0f;
        public float DurationSec = 2.0f;
        public float FlowSpeedStartMs = 0f;
        public float FlowSpeedEndMs = 0f;
        // Zero derives the aperture from the geometry.
        public float ApertureDiameterM = 0f;
        public float TurbulenceIntensity = 0.45f;
        public float GustIntensity = 0.60f;
        public float PorousElementDensity = 0f;
        public float PorousElementSizeM = 0.065f;
        public Vec3 FlowDirection = new Vec3(1f, 0f, 0f);
        public Vec3? StartPositionM = null;
        public Vec3? EndPositionM = null;

        public InverseAirflowSpec Clone()
        {
            return (InverseAirflowSpec)MemberwiseClone();
        }
    }

    [Serializable]
    public sealed class InverseCombustionSpec
    {
        public string SourcePartId = "";
        public string EnclosurePartId = "";
        public float StartTimeSec = 0f;
        // Zero derives the duration from the interaction.
        public float DurationSec = 0f;
        public float HeatReleaseRateW = 0f;
        public float ReleaseEnergyJ = 0f;
        public float OverpressurePa = 0f;
        public float ExpansionSpeedMs = 0f;
        public float PulseRateStartHz = 0f;
        public float PulseRateEndHz = 0f;
        public float Regularity = 0f;
        public float TurbulenceIntensity = 0.50f;
        public Vec3? PositionM = null;

        public InverseCombustionSpec Clone()
        {
            return (InverseCombustionSpec)MemberwiseClone();
        }
    }
}
