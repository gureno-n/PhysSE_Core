using System.Text.Json.Nodes;
using static PhysSE.McpServer.InverseToolSchema;

namespace PhysSE.McpServer;

internal static class InverseInteractionSchemas
{
    internal static void AddAll(JsonObject sceneProps)
    {
        sceneProps["linearSlides"] = Arr(Obj(new JsonObject
        {
            ["movingPartId"] = Str(1), ["guidePartId"] = Str(1), ["stopTargetPartId"] = Str(),
            ["startTimeSec"] = Num(0), ["strokeLengthM"] = Num(0),
            ["travelDistanceM"] = Num(), ["slideDurationSec"] = Num(),
            ["initialSpeedMs"] = Num(0), ["peakSpeedMs"] = Num(0),
            ["terminalSpeedMs"] = Num(0), ["externalNormalLoadN"] = Num(0),
            ["railClearanceM"] = Num(0), ["cavityOpenStartRatio"] = Num(0, 1),
            ["cavityOpenEndRatio"] = Num(0, 1)
        }, "movingPartId", "guidePartId"));

        sceneProps["hingedClosures"] = Arr(Obj(new JsonObject
        {
            ["movingPartId"] = Str(1), ["basePartId"] = Str(1),
            ["startTimeSec"] = Num(0), ["hingeRadiusM"] = Num(),
            ["initialAngleRad"] = Num(0, 3.14), ["initialAngularSpeedRadSec"] = Num(0),
            ["appliedClosingTorqueNm"] = Num(0), ["gravityMps2"] = Num(0, 50),
            ["hingePinRadiusM"] = Num(0), ["hingeFrictionPreloadN"] = Num(0),
            ["rimInterferenceDepthM"] = Num(0), ["rimInterferenceHeightM"] = Num(0),
            ["finalOpenApertureRatio"] = Num(0, 1)
        }, "movingPartId", "basePartId"));

        sceneProps["camSnaps"] = Arr(Obj(new JsonObject
        {
            ["actuatorPartId"] = Str(1), ["catchPartId"] = Str(1), ["hostEnclosurePartId"] = Str(),
            ["startTimeSec"] = Num(0), ["camTravelM"] = Num(0), ["interferenceHeightM"] = Num(0),
            ["springStiffnessNPerM"] = Num(), ["actuationSpeedMs"] = Num(0), ["preloadForceN"] = Num(0)
        }, "actuatorPartId", "catchPartId"));

        sceneProps["freeImpacts"] = Arr(Obj(new JsonObject
        {
            ["movingPartId"] = Str(1), ["targetPartId"] = Str(),
            ["startTimeSec"] = Num(0), ["dropHeightM"] = Num(0), ["initialVelocityMs"] = Vec3(),
            ["gravityMps2"] = Num(0, 50), ["angularSpeedRadSec"] = Num(0),
            ["allowBrittleFracture"] = Bool(), ["fractureFragmentScale"] = Num(0, 1),
            ["transitionToRolling"] = Bool(), ["maxBounces"] = Int(0, 24)
        }, "movingPartId"));

        sceneProps["rolling"] = Arr(Obj(new JsonObject
        {
            ["movingPartId"] = Str(1), ["surfacePartId"] = Str(),
            ["startTimeSec"] = Num(0), ["initialSpeedMs"] = Num(0), ["travelDirection"] = Vec3(),
            ["gravityMps2"] = Num(0, 50), ["surfaceSlopeDeg"] = Num(-30, 30),
            ["maxDurationSec"] = Num(0.05, 15), ["spinTiltRad"] = Num(0, 1.5708)
        }, "movingPartId"));

        sceneProps["rotaryRatchets"] = Arr(Obj(new JsonObject
        {
            ["rotorPartId"] = Str(1), ["pawlOrStatorPartId"] = Str(1), ["hostEnclosurePartId"] = Str(),
            ["startTimeSec"] = Num(0), ["detentCountPerRev"] = Int(1, 360),
            ["totalRotationRad"] = Num(0), ["initialAngularSpeedRadSec"] = Num(0),
            ["endAngularSpeedRadSec"] = Num(0), ["driveTorqueNm"] = Num(0),
            ["pawlSpringStiffnessNPerM"] = Num(), ["detentDepthM"] = Num(0),
            ["shaftFrictionPreloadN"] = Num(0), ["regularity"] = Num(0, 1)
        }, "rotorPartId", "pawlOrStatorPartId"));

        sceneProps["threadedRotations"] = Arr(Obj(new JsonObject
        {
            ["rotatingPartId"] = Str(1), ["matingPartId"] = Str(1), ["hostEnclosurePartId"] = Str(),
            ["startTimeSec"] = Num(0), ["threadPitchM"] = Num(0.0001, 0.05),
            ["totalRotationRad"] = Num(0), ["meanAngularSpeedRadSec"] = Num(0),
            ["turnStrokes"] = Int(1, 16), ["axialPreloadStartN"] = Num(0),
            ["axialPreloadEndN"] = Num(0), ["threadClearanceM"] = Num(0), ["seatAtEnd"] = Bool()
        }, "rotatingPartId", "matingPartId"));

        sceneProps["elasticReleases"] = Arr(Obj(new JsonObject
        {
            ["elasticPartId"] = Str(1), ["stopPartId"] = Str(1), ["hostEnclosurePartId"] = Str(),
            ["startTimeSec"] = Num(0), ["deflectionM"] = Num(0), ["stiffnessNPerM"] = Num(),
            ["preloadForceN"] = Num(0), ["loadDurationSec"] = Num(0),
            ["springRingRatio"] = Num(max: 1), ["reboundCount"] = Int(0, 6)
        }, "elasticPartId", "stopPartId"));

        sceneProps["sheetDeformations"] = Arr(Obj(new JsonObject
        {
            ["sheetPartId"] = Str(1), ["contactPartId"] = Str(),
            ["startTimeSec"] = Num(0), ["durationSec"] = Num(0.02, 15),
            ["thicknessM"] = Num(max: 0.05), ["bendingModulusGpa"] = Num(max: 300),
            ["inPlaneTensionNPerM"] = Num(0, 50000), ["bendAngleRad"] = Num(0, 6.2832),
            ["bendingAngularSpeedRadSec"] = Num(0, 80), ["curvatureChangePerM"] = Num(0, 500),
            ["bucklingSnapCount"] = Int(0, 32), ["slidingSpeedMs"] = Num(0, 20),
            ["normalContactForceN"] = Num(0, 500), ["tearingSpeedMs"] = Num(0, 20),
            ["tensileStressMpa"] = Num(0, 5000), ["tearStrengthMpa"] = Num(0, 5000),
            ["cycleCount"] = Int(1, 16), ["travelDirection"] = Vec3()
        }, "sheetPartId"));

        sceneProps["fluidInteractions"] = Arr(Obj(new JsonObject
        {
            ["fluidPartId"] = Str(), ["containerPartId"] = Str(), ["impactorPartId"] = Str(),
            ["startTimeSec"] = Num(0), ["durationSec"] = Num(0, 20),
            ["volumeFlowRateM3PerSec"] = Num(0, 0.5), ["jetDiameterM"] = Num(0.0005, 0.5),
            ["jetDropHeightM"] = Num(0, 10), ["initialFillRatio"] = Num(0, 1),
            ["fluidDepthM"] = Num(0, 5), ["dropHeightM"] = Num(0, 20),
            ["impactSpeedMs"] = Num(0, 50), ["gravityMps2"] = Num(0, 50),
            ["channelSlopeDeg"] = Num(0, 45), ["bedRoughnessM"] = Num(0, 0.5),
            ["aerationRatio"] = Num(max: 1), ["surfaceBreakupRatio"] = Num(max: 1),
            ["entryPositionM"] = Vec3(nullable: true)
        }));

        sceneProps["airflows"] = Arr(Obj(new JsonObject
        {
            ["obstaclePartId"] = Str(), ["cavityPartId"] = Str(),
            ["startTimeSec"] = Num(0), ["durationSec"] = Num(0.05, 20),
            ["flowSpeedStartMs"] = Num(0, 120), ["flowSpeedEndMs"] = Num(0, 120),
            ["apertureDiameterM"] = Num(0, 5), ["turbulenceIntensity"] = Num(0, 1),
            ["gustIntensity"] = Num(0, 1), ["porousElementDensity"] = Num(0, 1),
            ["porousElementSizeM"] = Num(0.005, 0.5), ["flowDirection"] = Vec3(),
            ["startPositionM"] = Vec3(nullable: true), ["endPositionM"] = Vec3(nullable: true)
        }));

        sceneProps["combustion"] = Arr(Obj(new JsonObject
        {
            ["sourcePartId"] = Str(), ["enclosurePartId"] = Str(),
            ["startTimeSec"] = Num(0), ["durationSec"] = Num(0, 20),
            ["heatReleaseRateW"] = Num(0, 5000000), ["releaseEnergyJ"] = Num(0, 1000000),
            ["overpressurePa"] = Num(0, 2000000), ["expansionSpeedMs"] = Num(0, 1500),
            ["pulseRateStartHz"] = Num(0, 300), ["pulseRateEndHz"] = Num(0, 300),
            ["regularity"] = Num(0, 1), ["turbulenceIntensity"] = Num(0, 1),
            ["positionM"] = Vec3(nullable: true)
        }));
    }
}
