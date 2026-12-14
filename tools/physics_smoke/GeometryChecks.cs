using System;
using System.Linq;
using PhysSE.Core;

internal static class GeometryChecks
{
    public static void Run()
    {
        CheckStrictContacts();
        CheckPlateModes();
    }

    private static void CheckStrictContacts()
    {
        var s = new PhysSESceneState
        {
            BodyA = new BodyParams { Shape = ShapeKind.Sphere, Size = 0.10f, Position = new Vec3(0f, 0.2f, 0f) },
            BodyB = new BodyParams { Shape = ShapeKind.Box, Size = 0.10f, IsStatic = true },
        };
        s.Simulation.DurationSec = 1f;
        s.Simulation.Mode = InteractionMode.Impact;
        s.Simulation.EnableImpact = true;
        s.Simulation.EnableDebrisOrSplash = true;
        s.Room.EnableFloor = true;
        s.Room.EnableReverb = false;
        s.Export.TrimSilence = false;
        s.Export.AutoNormalize = false;
        s.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry;

        var zero = PhysicsTrajectoryEvaluator.Evaluate(s, true);
        Require(!zero.WillCollideNaturally && zero.Impacts.Count == 0 && zero.PredictedImpactTimeSec == -1f,
            "strict stationary gap must stay silent");
        Require(zero.EffectiveVelocityA.Equals(Vec3.Zero) && !zero.FloorImpacts.Any() && !zero.DebrisDrops.Any(),
            "strict must not invent velocity or dependent events");
        Require(PhysicsTrajectoryEvaluator.Evaluate(s).Impacts.Count > 0, "legacy preview still auto-creates impact");
        s.Simulation.StrictContacts = true;
        Require(PhysSEEngine.Render(s).Samples.All(v => v == 0f), "strict no-contact engine render is silent");

        s.BodyA.Velocity = new Vec3(1, 0, 0);
        Require(PhysicsTrajectoryEvaluator.Evaluate(s, true).Impacts.Count == 0, "nearby parallel pass is not impact");

        s.BodyA.Position = new Vec3(0, 0.103f, 0);
        s.BodyA.Velocity = new Vec3(0, -0.01f, 0);
        var slow = PhysicsTrajectoryEvaluator.Evaluate(s, true).Impacts.Single();
        Near(slow.TimeSec, 0.3, 1e-5, "slow contact time");
        Near(slow.NormalSpeed, 0.01, 1e-7, "no normal-speed floor");
        Near(slow.Position.Y, 0.05, 1e-6, "sphere on box surface");
        s.BodyA.Velocity = new Vec3(0, 0.01f, 0);
        Require(!PhysicsTrajectoryEvaluator.Evaluate(s, true).WillCollideNaturally, "separating body must not impact");

        s.BodyA.Position = new Vec3(-0.5f, 0, 0);
        s.BodyA.Velocity = new Vec3(100, 0, 0);
        s.BodyB.Shape = ShapeKind.Sphere;
        var sweep = PhysicsTrajectoryEvaluator.Evaluate(s, true).Impacts.Single();
        Near(sweep.TimeSec, 0.004, 1e-7, "swept sphere contact");
        s.BodyA.Size = s.BodyB.Size = 0.25f;
        s.BodyA.Position = new Vec3(-0.5f, 0.25f, 0);
        Require(!PhysicsTrajectoryEvaluator.Evaluate(s, true).WillCollideNaturally, "high-speed exact tangent is not an impact");

        s.BodyA.Shape = ShapeKind.Box;
        s.BodyA.Size = 0.1f;
        s.BodyA.Position = new Vec3(0.025f, 0.2f, 0.03f);
        s.BodyA.Velocity = new Vec3(0, -1, 0);
        s.BodyB.Shape = ShapeKind.Plate;
        s.BodyB.SizeX = 0.3f;
        s.BodyB.SizeY = 0.002f;
        s.BodyB.SizeZ = 0.2f;
        var plateHit = PhysicsTrajectoryEvaluator.Evaluate(s, true).Impacts.Single();
        Near(plateHit.TimeSec, 0.149, 1e-6, "strict uses specified plate thickness");
        Near(plateHit.Normal.Y, 1, 1e-6, "box contact face normal");
        Near(plateHit.Position.X, 0.025, 1e-6, "box/plate contact point");
        s.BodyA.Position = Vec3.Zero;
        Throws<ArgumentException>(() => PhysicsTrajectoryEvaluator.Evaluate(s, true), "initial overlap is not an inferred impact");

        s.BodyA.Position = new Vec3(0.21f, 0.4f, 0);
        s.BodyA.Shape = ShapeKind.Sphere;
        s.BodyA.Velocity = new Vec3(0, -1, 0);
        Require(!PhysicsTrajectoryEvaluator.Evaluate(s, true).WillCollideNaturally, "sphere missing the plate edge");
        s.BodyB.Shape = ShapeKind.Cylinder;
        Throws<NotSupportedException>(() => PhysicsTrajectoryEvaluator.Evaluate(s, true), "strict rejects unsupported geometry");
    }

    private static void CheckPlateModes()
    {
        var plate = new BodyParams
        {
            Shape = ShapeKind.Plate,
            Material = MaterialId.Steel,
            SizeX = 0.3f, SizeY = 0.002f, SizeZ = 0.2f,
            IsStatic = true
        };
        var simplySupported = new PlateResonanceSettings(PlateSupport.SimplySupported);
        var clamped = new PlateResonanceSettings(PlateSupport.ClampedFundamental);
        var center = RectangularPlateResonator.GetModes(plate, simplySupported, Vec3.Zero);
        MaterialDefinition steel = MaterialLibrary.Get(plate.Material);
        double h = plate.SizeY;
        double rigidity = steel.YoungsModulusGpa * 1e9 * h * h * h / (12.0 * (1 - 0.3 * 0.3));
        double expected = Math.PI * 0.5 * Math.Sqrt(rigidity / (steel.DensityKgM3 * h)) *
            (1 / ((double)plate.SizeX * plate.SizeX) + 1 / ((double)plate.SizeZ * plate.SizeZ));
        Near(center[0].NaturalFrequencyHz, expected, 0.0001, "simply supported fundamental formula");
        Require(RectangularPlateResonator.GetModes(plate, clamped, Vec3.Zero).Single().NaturalFrequencyHz > expected,
            "clamped fundamental rises relative to the simply supported plate");
        var centerEven = center.Single(m => m.OrderX == 2 && m.OrderZ == 1);
        var quarterEven = RectangularPlateResonator.GetModes(plate, simplySupported, new Vec3(-plate.SizeX / 4, 0, 0))
            .Single(m => m.OrderX == 2 && m.OrderZ == 1);
        Near(centerEven.ContactWeight, 0, 1e-8, "center hits a node of the (2,1) mode");
        Near(quarterEven.ContactWeight, 1, 1e-8, "quarter position excites the (2,1) mode");
        Near(quarterEven.NaturalFrequencyHz, centerEven.NaturalFrequencyHz, 1e-9, "strike point does not retune the modes");
        var doubled = plate.Clone();
        doubled.SizeY *= 2;
        Near(RectangularPlateResonator.GetModes(doubled, simplySupported, Vec3.Zero)[0].NaturalFrequencyHz,
             2 * center[0].NaturalFrequencyHz, 0.0001, "fundamental is proportional to plate thickness");
        var heavilyDamped = new PlateResonanceSettings(PlateSupport.SimplySupported, dampingRatio: 0.03f);
        Near(RectangularPlateResonator.GetModes(plate, heavilyDamped, Vec3.Zero)[0].AmplitudeDecayPerSec,
            2 * center[0].AmplitudeDecayPerSec, 0.0001, "damping ratio controls amplitude decay");
        Require(RectangularPlateResonator.GetModes(plate, simplySupported, new Vec3(1, 0, 0)).Length == 0,
            "outside plate cannot excite modes");

        var scene = new PhysSESceneState
        {
            BodyA = new BodyParams { Shape = ShapeKind.Sphere, Size = 0.015f, Position = new Vec3(0f, 0.11f, 0f),
                Velocity = new Vec3(0, -1, 0) },
            BodyB = plate
        };
        scene.Room.EnableReverb = false;
        scene.Export.TrimSilence = false;
        scene.Export.AutoNormalize = false;
        scene.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry;
        scene.Simulation.EnableImpact = true;
        scene.Simulation.StrictContacts = true;
        var legacy = PhysSEEngine.Render(scene);
        scene.BodyB.PlateResonance = simplySupported;
        var supportedRender = PhysSEEngine.Render(scene);
        scene.BodyB.PlateResonance = clamped;
        var clampedRender = PhysSEEngine.Render(scene);
        Require(supportedRender.Samples.All(float.IsFinite) && supportedRender.Samples.Any(v => Math.Abs(v) > 1e-7f),
            "plate renderer produces finite nonzero data");
        Require(!legacy.Samples.SequenceEqual(supportedRender.Samples), "engine uses opt-in plate model");
        Require(!supportedRender.Samples.SequenceEqual(clampedRender.Samples), "support affects rendered output");
    }

    private static void Near(double value, double expected, double tolerance, string label)
    {
        Require(Math.Abs(value - expected) <= tolerance, $"{label}: expected {expected}, got {value}");
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }

    private static void Throws<T>(Action action, string label) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception(label);
    }
}
