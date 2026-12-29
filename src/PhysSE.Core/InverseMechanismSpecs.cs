using System;

namespace PhysSE.Core
{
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
}
