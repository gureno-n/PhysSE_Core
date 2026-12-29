using System.Text.Json;
using PhysSE.Core;
using PhysSE.McpServer;
using static InverseAuditFixtures;

internal static class InverseStep4UnitChecks
{
    public static void Run()
    {
        var failures = new List<Exception>();
        foreach (var check in new Action[] { Seeds, Defaults, Rolling })
        {
            try { check(); }
            catch (Exception e) { failures.Add(new InvalidOperationException(check.Method.Name, e)); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }

    private static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static DerivedPartPhysics Part(string id) => new() { Spec = new() { Id = id } };

    private static void Seeds()
    {
        // Each factory varies a hashed time and, where applicable, a hashed part ID.
        var keys = new (string Name, Func<int, string, float, ulong> Hash)[]
        {
            ("LinearSlide", (s, p, t) => InverseEventSeed.ForLinearSlideSpec(s,
                new() { MovingPartId = p, StartTimeSec = t })),
            ("FreeImpact", (s, p, t) => InverseEventSeed.ForFreeImpactSpec(s,
                new() { MovingPartId = p, StartTimeSec = t })),
            ("RotaryRatchetSpec", (s, p, t) => InverseEventSeed.ForRotaryRatchetSpec(s,
                new() { RotorPartId = p, StartTimeSec = t })),
            ("ThreadedRotation", (s, p, t) => InverseEventSeed.ForThreadedRotationSpec(s,
                new() { RotatingPartId = p, StartTimeSec = t })),
            ("SheetSpec", (s, p, t) => InverseEventSeed.ForSheetDeformationSpec(s,
                new() { SheetPartId = p, StartTimeSec = t })),
            ("Impact", (s, p, t) => InverseEventSeed.ForImpactEvent(s,
                new() { Striker = Part(p), TimeSec = t })),
            ("Fracture", (s, p, t) => InverseEventSeed.ForFractureEvent(s,
                new() { Striker = Part(p), TimeSec = t })),
            ("Rolling", (s, p, t) => InverseEventSeed.ForRollingEvent(s,
                new() { MovingPart = Part(p), StartTimeSec = t })),
            ("RotaryRatchetEvent", (s, p, t) => InverseEventSeed.ForRotaryRatchetEvent(s,
                new() { RotorPart = Part(p), StartTimeSec = t })),
            ("ElasticRing", (s, p, t) => InverseEventSeed.ForElasticRingEvent(s,
                new() { ElasticPart = Part(p), TimeSec = t })),
            ("Slide", (s, p, t) => InverseEventSeed.ForSlideEvent(s,
                new() { MovingPart = Part(p), StartTimeSec = t })),
            // Air displacement has no part ID in its public model.
            ("Air", (s, p, t) => InverseEventSeed.ForAirEvent(s, new() { PeakTimeSec = t })),
            ("SheetEvent", (s, p, t) => InverseEventSeed.ForSheetDeformationEvent(s,
                new() { SheetPart = Part(p), StartTimeSec = t })),
            ("FluidPour", (s, p, t) => InverseEventSeed.ForFluidPourEvent(s,
                new() { FluidPart = Part(p), StartTimeSec = t })),
            ("FluidImpact", (s, p, t) => InverseEventSeed.ForFluidImpactEvent(s,
                new() { ImpactorPart = Part(p), TimeSec = t })),
            ("Airflow", (s, p, t) => InverseEventSeed.ForAirflowEvent(s,
                new() { ObstaclePart = Part(p), StartTimeSec = t })),
            ("Combustion", (s, p, t) => InverseEventSeed.ForCombustionEvent(s,
                new() { SourcePart = Part(p), StartTimeSec = t }))
        };
        foreach (var (name, hash) in keys)
        {
            ulong key = hash(2026, "PartA", 0.25f);
            Require(key == hash(2026, "PartA", 0.25f), name + "/repeat");
            Require(key != hash(2027, "PartA", 0.25f), name + "/scene seed");
            Require(key == hash(2026, "parta", 0.25f), name + "/case");
            ulong zero = hash(2026, "PartA", +0.0f);
            Require(zero == hash(2026, "PartA", -0.0f), name + "/signed zero");
            foreach (float value in new[] { float.NaN, float.PositiveInfinity })
            {
                ulong sanitized = hash(2026, "PartA", value);
                Require(double.IsFinite((double)sanitized) && sanitized == zero, name + "/non-finite");
            }
            var tracker = new InverseEventSeedTracker();
            int first = tracker.NextSeed(key);
            Require(new[] { first, tracker.NextSeed(key), tracker.NextSeed(key) }.Distinct().Count() == 3,
                name + "/occurrence uniqueness");
            foreach (int count in new[] { 1, 3, 10 })
            {
                var reordered = new InverseEventSeedTracker();
                for (int i = 0; i < count; i++) reordered.NextSeed(key ^ 1UL);
                Require(first == reordered.NextSeed(key), name + "/unrelated order " + count);
            }
        }
    }

    private static HashSet<string> DefaultPaths(string json)
    {
        using var doc = JsonDocument.Parse(json);
        InverseSceneJsonCodec.ParseInverseScene(doc.RootElement, out var defaults);
        return defaults.Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
    }

    private static void Defaults()
    {
        Require(InverseToolSchema.BuildInputSchema().GetRawText() ==
            InverseToolSchema.BuildInputSchema().GetRawText(), "M08/schema repeat");
        var minimal = DefaultPaths("""{"parts":[{"id":"p1"}]}""");
        foreach (string path in new[] { "parts[0].material", "parts[0].shape", "parts[0].dimensionsM",
            "parts[0].positionM", "parts[0].support", "microphone", "room", "export" })
            Require(minimal.Contains(path), "L01/missing default " + path);
        var partial = DefaultPaths("""{"parts":[{"id":"p1"}],"microphone":{"yawDeg":15}}""");
        Require(!partial.Contains("microphone.yawDeg"), "L01/explicit yaw");
        foreach (string field in new[] { "position", "pitchDeg", "stereoWidth" })
            Require(partial.Contains("microphone." + field), "L01/partial microphone " + field);
        var explicitPaths = DefaultPaths("""
            {"parts":[{"id":"p1","material":"Steel","shape":"Sphere",
              "dimensionsM":[0.02,0.02,0.02],"positionM":[0,0.8,0],"support":{"kind":"Free"}}],
             "microphone":{"position":[0,1,-0.6],"yawDeg":15,"pitchDeg":0,"stereoWidth":0.8},
             "room":{"dimensions":[4,3,4],"absorption":0.4,"enableReverb":false,
               "enableFloor":false,"floorMaterial":"HardwoodOak"},
             "export":{"sampleRate":48000,"bitDepth":"Pcm16","usagePreset":"StandaloneStereoWet",
               "autoNormalize":false,"targetPeakDb":-3,"outputGainDb":0,"trimSilence":false}}
            """);
        Require(explicitPaths.Count == 0, "L01/explicit fields recorded as defaults");
    }

    private static void Rolling()
    {
        for (int seed = 1000; seed <= 1009; seed++)
        {
            var scene = CreateBaseScene("step4_roll", 1.2f); scene.Seed = seed;
            scene.Rolling.Add(new InverseRollingSpec { MovingPartId = "a", SurfacePartId = "b",
                InitialSpeedMs = 0.04f, SurfaceSlopeDeg = 0f, MaxDurationSec = 1.2f });
            var samples = PhysSEEngine.RenderInverse(scene).Samples;
            double db = ComputeTotalRmsDb(samples);
            Require(samples.Length > 0 && samples.All(float.IsFinite) && double.IsFinite(db) && db > -140.0,
                "H13/low speed finite audible seed " + seed);
            Require(samples.Count(x => Math.Abs(x) >= 1f) == 0, "H13/clips seed " + seed);
        }
        var body = new BodyParams { Material = MaterialId.Steel, Shape = ShapeKind.Sphere, Size = 0.02f };
        var floor = new BodyParams { Material = MaterialId.HardwoodOak, Shape = ShapeKind.Plate, Size = 0.4f };
        var ev = new RollingEvent(0f, 1f, Vec3.Zero, new Vec3(0.4f, 0f, 0f), 0.8f,
            0.01f, 0.02f, false, true, 2026);
        var a = new float[48000]; var b = new float[48000];
        FrictionSynthesizer.SynthesizeRolling(a, 48000, ev, body, floor, 2026, 0f, endSpeedMs: -1f);
        FrictionSynthesizer.SynthesizeRolling(b, 48000, ev, body, floor, 2026, 0f, endSpeedMs: -1f);
        Require(a.All(float.IsFinite) && b.All(float.IsFinite) && a.Any(x => x != 0f),
            "H13/legacy finite non-silent");
        Require(a.Select(BitConverter.SingleToInt32Bits).SequenceEqual(b.Select(BitConverter.SingleToInt32Bits)),
            "H13/legacy bit-exact repeat");
    }
}
