using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PhysSE.Core;
using PhysSE.McpServer;

internal static class InverseAcousticsChecks
{
    public static void Run()
    {
        var definition = McpToolDefinitions.GetToolDefinitions()
            .Select(d => JsonSerializer.SerializeToElement(d))
            .Single(d => d.GetProperty("name").GetString() == "synthesize_inverse");
        string json = definition.ToString();
        string[] forbidden = { "gun", "rifle", "pistol", "shutter", "camera", "clock", "door", "sword",
            "footstep", "explosion", "latch", "suitcase", "drawer", "銃", "シャッター", "時計", "ドア",
            "足音", "爆発", "ラッチ", "引き出し", "スーツケース" };
        // Decode JSON strings too: escaped Japanese must not bypass the check.
        string decoded = string.Join("\n", JsonStrings(definition));
        foreach (string word in forbidden)
            Check(!json.Contains(word, StringComparison.OrdinalIgnoreCase) &&
                !decoded.Contains(word, StringComparison.OrdinalIgnoreCase), $"Inverse schema contains '{word}'.");

        var still = BuildSteelHingedBoxClose();
        still.HingedClosures[0].InitialAngleRad = 0f;
        still.HingedClosures[0].InitialAngularSpeedRadSec = 0f;
        Check(PhysSEEngine.RenderInverse(still).Samples.All(s => s == 0f), "Stationary hinge must be exactly silent.");
        CheckPartialSlide();

        InverseSceneSpec[] scenes = { BuildWoodGuidedBoxSlideClose(), BuildSteelHingedBoxClose(),
            BuildOakHingedBoxClose(), BuildPlasticSnapBoxClose(), BuildMetalCamFastenerSnap(), BuildGlassCoverWoodCaseClose() };
        var renders = scenes.Select(PhysSEEngine.RenderInverse).ToArray();
        var reports = renders.Select(r => Healthy(r.Samples, r.Channels, r.SampleRate)).ToArray();
        for (int i = 0; i < scenes.Length; i++)
            Check(renders[i].Samples.SequenceEqual(PhysSEEngine.RenderInverse(scenes[i]).Samples),
                $"{scenes[i].Name}: render is not deterministic.");

        float Mass(InverseSceneSpec s) => PhysSEEngine.CompileInverse(s).PartsById.Values.Sum(p => p.MassKg);
        string? output = Environment.GetEnvironmentVariable("PHYSSE_INVERSE_DEMO_OUT_DIR");
        if (!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(output);
            string[] names = { "木製引き出し_摺動と閉鎖_Inverse.wav", "鋼製収納箱_蓋閉鎖_Inverse.wav",
                "木製収納箱_オーク蓋閉鎖_Inverse.wav", "プラスチック箱_蓋閉鎖_Inverse.wav", "金属掛け金_施錠_Inverse.wav", "ガラス蓋木箱_閉鎖_Inverse.wav" };
            var summary = new StringBuilder();
            for (int i = 0; i < scenes.Length; i++)
            {
                WavEncoder.WriteWavFile(Path.Combine(output, names[i]), renders[i], scenes[i].Export.BitDepth);
                var r = reports[i];
                var bands = r.BandEnergyRatios;
                summary.AppendLine(FormattableString.Invariant($"{names[i]}: massKg={Mass(scenes[i]):F4}, durationSec={r.DurationSec:F3}, peakDb={r.PeakDb:F2}, rmsDb={r.RmsDb:F2}, centroidHz={r.CentroidHz:F1}, below250Hz={Low(r):F5}, lowT20Ms={r.BandDecay.SubLowLt300HzT20Ms:F2}, silent={r.IsSilent}, clipped={r.Clipped}, clippedSamples={r.ClippedSamples}"));
                summary.AppendLine(FormattableString.Invariant($"  sub80={bands.SubLt80Hz:F5}, low80_250={bands.Low80To250Hz:F5}, lowMid250_800={bands.LowMid250To800Hz:F5}, mid800_2500={bands.Mid800To2500Hz:F5}, highMid2500_6k={bands.HighMid2500To6000Hz:F5}, high6k_12k={bands.High6000To12000Hz:F5}, air12k={bands.AirGt12000Hz:F5}"));
                summary.AppendLine(FormattableString.Invariant($"  rolloff85Hz={r.Rolloff85Hz:F1}, flatness={r.MeanSpectralFlatness:F5}, peakToTail35MsDb={r.PhaseTransientProfile.PeakToTail35MsDb:F2}, peakToTail150MsDb={r.PhaseTransientProfile.PeakToTail150MsDb:F2}, midT20Ms={r.BandDecay.Mid300To2kHzT20Ms:F2}, highMidT20Ms={r.BandDecay.HighMid2kTo6kHzT20Ms:F2}, onsetCount={r.DiscreteOnsets.Count}"));
                foreach (var segment in r.Segments)
                    summary.AppendLine(FormattableString.Invariant($"  segment[{segment.StartSec:F2}-{segment.EndSec:F2}s]: rmsDb={segment.RmsDb:F2}, centroidHz={segment.CentroidHz:F1}"));
            }
            File.WriteAllText(Path.Combine(output, "metrics_summary.txt"), summary.ToString(), new UTF8Encoding(false));
        }

        Check(Mass(scenes[1]) > Mass(scenes[3]), "Steel box must outweigh plastic box.");
        Check(Low(reports[1]) > Low(reports[3]), "Steel box must have more energy below 250 Hz than plastic box.");
        Check(reports[1].BandDecay.SubLowLt300HzT20Ms > reports[3].BandDecay.SubLowLt300HzT20Ms,
            "Steel box must have longer low-band T20 decay than plastic box.");
        foreach (int i in new[] { 1, 2, 3 })
            Check(reports[4].CentroidHz > 1.25f * reports[i].CentroidHz,
                $"Cam fastener centroid must exceed {scenes[i].Name} by at least 25%.");
        Check(reports[5].CentroidHz > reports[2].CentroidHz,
            "Glass cover centroid must exceed oak cover centroid.");
        CheckMcp(scenes[4]);

        Console.WriteLine("Inverse acoustics checks passed.");
    }

    private static System.Collections.Generic.IEnumerable<string> JsonStrings(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String) yield return e.GetString()!;
        else if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
            {
                yield return p.Name;
                foreach (string s in JsonStrings(p.Value)) yield return s;
            }
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var item in e.EnumerateArray())
                foreach (string s in JsonStrings(item)) yield return s;
    }

    private static void CheckPartialSlide()
    {
        var partial = BuildWoodGuidedBoxSlideClose();
        partial.Export.AutoNormalize = false;
        partial.LinearSlides[0].TravelDistanceM = 0.20f;
        var plan = PhysSEEngine.CompileInverse(partial);
        var slide = plan.Slides.Single();
        Check(slide.DurationSec > 0f && plan.Impacts.Any(e =>
            e.TimeSec >= slide.StartTimeSec && e.TimeSec < slide.StartTimeSec + slide.DurationSec - 1e-4f),
            "Partial travel with rail clearance must generate lateral contacts during motion.");
        Check(!plan.Impacts.Any(e => e.TimeSec >= slide.StartTimeSec + slide.DurationSec - 1e-5f),
            "Partial travel must not generate terminal seating impacts.");
        var noClearance = partial.Clone();
        noClearance.LinearSlides[0].RailClearanceM = 0f;
        Check(PhysSEEngine.CompileInverse(noClearance).Impacts.Count == 0,
            "Partial travel without rail clearance must generate no impacts.");
        var quiet = PhysSEEngine.RenderInverse(partial);
        int start = (int)(slide.StartTimeSec * quiet.SampleRate) * quiet.Channels;
        int end = (int)((slide.StartTimeSec + slide.DurationSec) * quiet.SampleRate) * quiet.Channels;
        // Allow sample-boundary rounding by room acoustics and audio post-processing.
        int preEnd = Math.Max(0, (int)((slide.StartTimeSec - 0.01f) * quiet.SampleRate) * quiet.Channels);
        Check(quiet.Samples.Take(preEnd).All(s => Math.Abs(s) < 1e-6f) &&
            quiet.Samples.Skip(start).Take(end - start).Any(s => s != 0f), "Partial slide must sound during motion, with no early sound.");
        // Room and body decay may continue beyond motion; the compiled events define excitation timing.
        var full = partial.Clone();
        full.LinearSlides[0].TravelDistanceM = 0.34f;
        var complete = PhysSEEngine.CompileInverse(full);
        Check(complete.Impacts.Any(e => e.Striker.Spec.Id == "slider" && e.Receiver.Spec.Id == "cabinet" &&
            e.TimeSec >= slide.StartTimeSec + slide.DurationSec - 1e-5f), "Full travel must generate terminal seating impacts.");
        var loud = PhysSEEngine.RenderInverse(full);
        Check(loud.Samples.Max(s => Math.Abs(s)) > quiet.Samples.Max(s => Math.Abs(s)),
            "Terminal seating must increase the unnormalized peak.");
    }

    private static AudioAnalysisReport Healthy(float[] samples, int channels, int rate)
    {
        Check(samples.Length > 0 && samples.All(float.IsFinite), "Audio must contain finite samples.");
        var r = AudioAnalyzer.Analyze(samples, channels, rate, new AudioAnalysisOptions { ComputeSpectrogramGrid = false, SegmentSec = 0.25f });
        Check(!r.IsSilent && !r.Clipped && r.ClippedSamples == 0, "Audio must be audible and unclipped.");
        return r;
    }

    private static float Low(AudioAnalysisReport r) => r.BandEnergyRatios.SubLt80Hz + r.BandEnergyRatios.Low80To250Hz;

    private static void CheckMcp(InverseSceneSpec scene)
    {
        // Use unique files in an existing directory, without creating a temporary folder.
        string root = Path.GetTempPath();
        string wav = Path.Combine(root, "PhysSE_inverse_" + Guid.NewGuid().ToString("N") + ".wav");
        string companion = Path.ChangeExtension(wav, ".physse");
        try
        {
            var server = new McpStdioServer(new McpToolHandlers(new PresetLocator(null), root, root));
            string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call",
                @params = new { name = "synthesize_inverse", arguments = new { inverseScene = scene,
                    outputPath = wav, writePhysse = true, overwrite = false } } }, JsonCodec.SceneJsonOptions);
            using var rpc = JsonDocument.Parse(server.ProcessLine(request) ?? throw new InvalidOperationException("Empty MCP response."));
            Check(!rpc.RootElement.TryGetProperty("error", out _), "MCP RPC failed: " + rpc.RootElement);
            var result = rpc.RootElement.GetProperty("result");
            Check(!result.TryGetProperty("isError", out var error) || !error.GetBoolean(), "MCP tool failed: " + result);
            using var response = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
            var r = response.RootElement;
            Check(!r.GetProperty("isSilent").GetBoolean() && !r.GetProperty("clipped").GetBoolean(), "MCP output is unhealthy.");
            Check(File.Exists(wav) && File.Exists(companion) && r.GetProperty("physsePath").GetString() == companion,
                "MCP must write both WAV and companion.");
            using var document = JsonDocument.Parse(File.ReadAllText(companion));
            var audio = WavDecoder.ReadWavFile(wav);
            Healthy(audio.Samples, audio.Channels, audio.SampleRate);
        }
        finally
        {
            if (File.Exists(wav)) File.Delete(wav);
            if (File.Exists(companion)) File.Delete(companion);
        }
    }

    private static InverseSupportSpec Surface(float span, float area) => new InverseSupportSpec
    { Kind = InverseSupportKind.RestingOnSurface, SupportMaterial = MaterialId.HardwoodOak,
        SupportThicknessM = 0.028f, SupportSpanM = span, ContactAreaRatio = area };

    private static InversePartSpec Box(string id, MaterialId material, Vec3 dimensions, float wall,
        int openings, Vec3 position, InverseSupportSpec support, float tolerance = 0.0006f) => new InversePartSpec
    { Id = id, Material = material, Shape = ShapeKind.Box, DimensionsM = dimensions, WallThicknessM = wall,
        OpenFaces = openings, PositionM = position, Support = support, GeometricToleranceM = tolerance };

    internal static InverseSceneSpec BuildWoodGuidedBoxSlideClose()
    {
        var s = new InverseSceneSpec { Name = "WoodGuidedBoxSlideClose", DurationSec = 2f };
        s.Parts.Add(Box("cabinet", MaterialId.HardwoodOak, new Vec3(0.46f, 0.52f, 0.54f), 0.018f, 1,
            new Vec3(0f, 0.74f, 0f), Surface(0.95f, 0.75f)));
        var slider = Box("slider", MaterialId.HardwoodOak, new Vec3(0.38f, 0.14f, 0.44f), 0.012f, 1,
            new Vec3(0f, 0.76f, -0.15f), new InverseSupportSpec { Kind = InverseSupportKind.GuidedRail,
                SupportMaterial = MaterialId.HardwoodOak, SupportThicknessM = 0.018f, SupportSpanM = 0.46f,
                ContactAreaRatio = 0.35f }, 0.0008f);
        slider.BottomWallThicknessM = 0.006f;
        s.Parts.Add(slider);
        s.LinearSlides.Add(new InverseLinearSlideSpec { MovingPartId = "slider", GuidePartId = "cabinet",
            StopTargetPartId = "cabinet", StartTimeSec = 0.22f, StrokeLengthM = 0.34f, SlideDurationSec = 0.62f,
            InitialSpeedMs = 0.10f, PeakSpeedMs = 0.68f, TerminalSpeedMs = 0.58f, RailClearanceM = 0.0011f,
            CavityOpenStartRatio = 0.82f, CavityOpenEndRatio = 0.04f });
        return s;
    }

    internal static InverseSceneSpec BuildSteelHingedBoxClose()
    {
        var s = HingedBox("SteelHingedBoxClose", MaterialId.Steel, new Vec3(0.40f, 0.22f, 0.28f),
            new Vec3(0.40f, 0.026f, 0.28f), 0.0015f, 0.0015f, 0.90f, 0.0009f, 0.92f, 0.72f, MaterialId.Steel, 0.18f);
        s.HingedClosures.Add(new InverseHingedClosureSpec { MovingPartId = "cover", BasePartId = "base",
            StartTimeSec = 0.16f, HingeRadiusM = 0.28f, InitialAngleRad = 0.42f, GravityMps2 = 9.81f,
            HingePinRadiusM = 0.003f, HingeFrictionPreloadN = 2.2f, RimInterferenceDepthM = 0f, FinalOpenApertureRatio = 0.015f });
        return s;
    }

    internal static InverseSceneSpec BuildOakHingedBoxClose()
    {
        var s = HingedBox("OakHingedBoxClose", MaterialId.HardwoodOak, new Vec3(0.34f, 0.18f, 0.24f),
            new Vec3(0.34f, 0.016f, 0.24f), 0.012f, 0.012f, 0.88f, 0.0006f, 0.90f, 0.70f, MaterialId.Steel, 0.16f);
        s.HingedClosures.Add(new InverseHingedClosureSpec { MovingPartId = "cover", BasePartId = "base",
            StartTimeSec = 0.16f, HingeRadiusM = 0.24f, InitialAngleRad = 0.40f, GravityMps2 = 9.81f,
            HingePinRadiusM = 0.0025f, HingeFrictionPreloadN = 1.6f, RimInterferenceDepthM = 0f, FinalOpenApertureRatio = 0.02f });
        return s;
    }

    internal static InverseSceneSpec BuildGlassCoverWoodCaseClose()
    {
        var s = HingedBox("GlassCoverWoodCaseClose", MaterialId.HardwoodOak, new Vec3(0.32f, 0.14f, 0.22f),
            new Vec3(0.32f, 0.006f, 0.22f), 0.014f, 0.005f, 0.85f, 0.0006f, 0.90f, 0.70f, MaterialId.Steel, 0.16f);
        s.Parts[1].Material = MaterialId.TemperedGlass;
        s.HingedClosures.Add(new InverseHingedClosureSpec { MovingPartId = "cover", BasePartId = "base",
            StartTimeSec = 0.16f, HingeRadiusM = 0.22f, InitialAngleRad = 0.40f, GravityMps2 = 9.81f,
            HingePinRadiusM = 0.0025f, HingeFrictionPreloadN = 1.6f, RimInterferenceDepthM = 0f, FinalOpenApertureRatio = 0.02f });
        return s;
    }

    internal static InverseSceneSpec BuildPlasticSnapBoxClose()
    {
        var s = HingedBox("PlasticSnapBoxClose", MaterialId.HardPlastic, new Vec3(0.32f, 0.18f, 0.22f),
            new Vec3(0.32f, 0.018f, 0.22f), 0.0021f, 0.0020f, 0.88f, 0.0005f, 0.90f, 0.55f, MaterialId.HardPlastic, 0.22f);
        s.HingedClosures.Add(new InverseHingedClosureSpec { MovingPartId = "cover", BasePartId = "base",
            StartTimeSec = 0.14f, HingeRadiusM = 0.22f, InitialAngleRad = 0.36f, AppliedClosingTorqueNm = 0.065f,
            GravityMps2 = 9.81f, HingeFrictionPreloadN = 0.8f, RimInterferenceDepthM = 0.0012f,
            RimInterferenceHeightM = 0.036f, FinalOpenApertureRatio = 0.01f });
        return s;
    }

    private static InverseSceneSpec HingedBox(string name, MaterialId material, Vec3 body, Vec3 cover,
        float bodyWall, float coverWall, float coverY, float tolerance, float span, float area, MaterialId joint, float jointArea)
    {
        var s = new InverseSceneSpec { Name = name, DurationSec = 2f };
        s.Parts.Add(Box("base", material, body, bodyWall, 1, new Vec3(0f, 0.78f, 0f), Surface(span, area), tolerance));
        s.Parts.Add(Box("cover", material, cover, coverWall, 1, new Vec3(0f, coverY, 0f),
            new InverseSupportSpec { Kind = InverseSupportKind.HingedJoint, SupportMaterial = joint,
                ContactAreaRatio = jointArea }, tolerance));
        return s;
    }

    internal static InverseSceneSpec BuildMetalCamFastenerSnap()
    {
        var s = new InverseSceneSpec { Name = "MetalCamFastenerSnap", DurationSec = 1.8f };
        s.Parts.Add(Box("enclosure", MaterialId.Steel, new Vec3(0.36f, 0.14f, 0.26f), 0.0012f, 0,
            new Vec3(0f, 0.78f, 0f), Surface(0.90f, 0.68f)));
        s.Parts.Add(Box("catch_plate", MaterialId.Steel, new Vec3(0.028f, 0.012f, 0.006f), 0f, 0,
            new Vec3(0f, 0.84f, -0.13f), new InverseSupportSpec { Kind = InverseSupportKind.FastenedToParent,
                ParentPartId = "enclosure", JointPreloadN = 35f, ContactAreaRatio = 0.85f }));
        s.Parts.Add(Box("actuator", MaterialId.Steel, new Vec3(0.042f, 0.014f, 0.008f), 0.0020f, 2,
            new Vec3(0f, 0.84f, -0.132f), new InverseSupportSpec { Kind = InverseSupportKind.FastenedToParent,
                ParentPartId = "enclosure", JointPreloadN = 22f, ContactAreaRatio = 0.65f }));
        s.CamSnaps.Add(new InverseCamSnapSpec { ActuatorPartId = "actuator", CatchPartId = "catch_plate",
            HostEnclosurePartId = "enclosure", StartTimeSec = 0.24f, CamTravelM = 0.012f,
            InterferenceHeightM = 0.0024f, ActuationSpeedMs = 0.15f, PreloadForceN = 8.5f });
        return s;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
