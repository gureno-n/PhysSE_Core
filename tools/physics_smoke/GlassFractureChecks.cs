using PhysSE.Core;

internal static class GlassFractureChecks
{
    public static void Run()
    {
        var s = ScenePresetLibrary.Presets[0].Factory();
        s.BodyA.Material = MaterialId.Glass;
        s.BodyA.Shape = ShapeKind.Box;
        s.BodyA.Position = new Vec3(0, 0.16f, 0);
        s.BodyA.Velocity = new Vec3(0.4f, -6.8f, 0.13f);
        s.BodyA.SizeX = 0.294f;
        s.BodyA.SizeY = 0.006f;
        s.BodyA.SizeZ = 0.216f;
        s.BodyA.Hardness = 0.98f;
        s.BodyA.Resonance = 0.85f;
        s.BodyB.Material = MaterialId.Granite;
        s.BodyB.Shape = ShapeKind.Plate;
        s.BodyB.Position = new Vec3(0, -0.032f, 0);
        s.BodyB.SizeX = 2.28f;
        s.BodyB.SizeY = 0.064f;
        s.BodyB.SizeZ = 2.13f;
        s.BodyB.IsStatic = true;
        s.Simulation.Seed = 4681;
        s.Simulation.Mode = InteractionMode.Impact;
        s.Simulation.EnableImpact = false; // no intact-body resonances, direct fracture and debris only
        s.Simulation.EnableFriction = false;
        s.Simulation.EnableDebrisOrSplash = true;
        s.Simulation.DebrisAmount = 0.92f;
        s.Simulation.DurationSec = 2.64f;
        s.Room.EnableFloor = true;
        s.Room.EnableReverb = false;
        s.Export.SampleRate = 48_000;
        s.Export.AutoNormalize = false;
        s.Export.TrimSilence = false;
        s.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry;
        s.Microphone.Position = new Vec3(0, 0.61f, -0.8f);

        var render = PhysSEEngine.Render(s);
        var timeline = render.Timeline;
        if (timeline.FracturedBodyIndex != 0 || timeline.PhysicalFractureSeverity < 0.3f ||
            timeline.Impacts.Count != 0 || timeline.DebrisDrops.Count == 0)
            throw new InvalidOperationException("expected glass fragments independently of intact-body audio");

        var lastFragment = timeline.DebrisDrops.MaxBy(drop => drop.FloorHitTimeSec);
        int start = (int)(lastFragment.FloorHitTimeSec * render.SampleRate);
        int end = Math.Min(render.Samples.Length, start + render.SampleRate / 100);
        if (!render.Samples.AsSpan(start, end - start).ToArray().Any(v => Math.Abs(v) > 1e-6f))
            throw new InvalidOperationException("fragment landing window must retain audible audio");

        Console.WriteLine($"Glass fracture severity {timeline.PhysicalFractureSeverity:F3}, " +
                          $"{timeline.DebrisDrops.Count} fragments/landings, last at {lastFragment.FloorHitTimeSec:F3}s.");
    }
}
