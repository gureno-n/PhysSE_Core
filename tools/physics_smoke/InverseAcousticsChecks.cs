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
            "足音", "爆発", "ラッチ", "引き出し", "スーツケース",
            "bottle", "mug", "cup", "ceramic", "coin", "marble", "dice", "ball", "dial", "knob",
            "key", "watch", "screw", "bolt", "toggle", "switch", "clip", "trigger",
            "ボトル", "カップ", "皿", "陶器", "コイン", "硬貨", "ビー玉", "球", "ダイヤル", "ノブ",
            "鍵", "ネジ", "ボルト", "スイッチ", "クリップ", "トリガー", "掛け金" };
        forbidden = forbidden.Concat(new[] { "paper", "cloth", "fabric", "vinyl", "page", "water", "pour",
            "splash", "wind", "whistle", "fire", "campfire", "flame", "balloon", "burst",
            "紙", "布", "水", "注水", "風", "焚き火", "炎", "風船", "破裂" }).ToArray();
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


        CheckPhase2StationarySilence();
        var glassShatter = BuildGlassVesselDropShatter();
        var glassMarble = BuildGlassMarbleDropBounce();
        var dial = BuildMetalDetentDialTurn();
        var bolt = BuildSteelBoltThreadedFastening();
        var toggle = BuildMetalToggleElasticRelease();
        var clip = BuildSlenderClipElasticRelease();
        var suitcase = BuildMetalSuitcaseCloseDoubleLock();
        InverseSceneSpec[] phase2Scenes = { glassShatter, glassMarble, BuildBrassDiscSpinRoll(),
            BuildSteelBallRollingWoodTable(), dial, bolt, toggle, clip, suitcase };
        var phase2Renders = phase2Scenes.Select(PhysSEEngine.RenderInverse).ToArray();
        var phase2Reports = phase2Renders.Select(r => Healthy(r.Samples, r.Channels, r.SampleRate)).ToArray();
        string? phase2Output = Environment.GetEnvironmentVariable("PHYSSE_INVERSE_PHASE2_DEMO_OUT_DIR");
        if (!string.IsNullOrWhiteSpace(phase2Output))
        {
            Directory.CreateDirectory(phase2Output);
            string[] names = { "ガラス容器_落下破砕_Inverse.wav", "ガラス球_机落下バウンドと転がり_Inverse.wav",
                "真鍮円盤_転がりと回転収束_Inverse.wav", "鋼球_木製机上の転がり減速_Inverse.wav", "金属ダイヤルラチェット_クリック回転_Inverse.wav",
                "金属ボルト_ねじ込み締付け_Inverse.wav", "金属トグルスイッチ_弾性解放_Inverse.wav", "金属板バネクリップ_弾性解放_Inverse.wav",
                "金属スーツケース_蓋閉鎖とダブルロック_Inverse.wav" };
            var summary = new StringBuilder();
            for (int i = 0; i < phase2Scenes.Length; i++)
            {
                WavEncoder.WriteWavFile(Path.Combine(phase2Output, names[i]), phase2Renders[i], phase2Scenes[i].Export.BitDepth);
                var r = phase2Reports[i];
                var bands = r.BandEnergyRatios;
                summary.AppendLine(FormattableString.Invariant($"{names[i]}: massKg={Mass(phase2Scenes[i]):F4}, durationSec={r.DurationSec:F3}, peakDb={r.PeakDb:F2}, rmsDb={r.RmsDb:F2}, centroidHz={r.CentroidHz:F1}, below250Hz={Low(r):F5}, lowT20Ms={r.BandDecay.SubLowLt300HzT20Ms:F2}, silent={r.IsSilent}, clipped={r.Clipped}, clippedSamples={r.ClippedSamples}"));
                summary.AppendLine(FormattableString.Invariant($"  sub80={bands.SubLt80Hz:F5}, low80_250={bands.Low80To250Hz:F5}, lowMid250_800={bands.LowMid250To800Hz:F5}, mid800_2500={bands.Mid800To2500Hz:F5}, highMid2500_6k={bands.HighMid2500To6000Hz:F5}, high6k_12k={bands.High6000To12000Hz:F5}, air12k={bands.AirGt12000Hz:F5}"));
                summary.AppendLine(FormattableString.Invariant($"  rolloff85Hz={r.Rolloff85Hz:F1}, flatness={r.MeanSpectralFlatness:F5}, peakToTail35MsDb={r.PhaseTransientProfile.PeakToTail35MsDb:F2}, peakToTail150MsDb={r.PhaseTransientProfile.PeakToTail150MsDb:F2}, midT20Ms={r.BandDecay.Mid300To2kHzT20Ms:F2}, highMidT20Ms={r.BandDecay.HighMid2kTo6kHzT20Ms:F2}, onsetCount={r.DiscreteOnsets.Count}"));
                foreach (var segment in r.Segments)
                    summary.AppendLine(FormattableString.Invariant($"  segment[{segment.StartSec:F2}-{segment.EndSec:F2}s]: rmsDb={segment.RmsDb:F2}, centroidHz={segment.CentroidHz:F1}"));
            }
            File.WriteAllText(Path.Combine(phase2Output, "metrics_summary.txt"), summary.ToString(), new UTF8Encoding(false));
        }
        for (int i = 0; i < phase2Scenes.Length; i++)
            Check(phase2Renders[i].Samples.SequenceEqual(PhysSEEngine.RenderInverse(phase2Scenes[i]).Samples),
                $"{phase2Scenes[i].Name}: render is not deterministic.");
        var shatterPlan = PhysSEEngine.CompileInverse(glassShatter);
        Check(shatterPlan.Fractures.Count == 1 && shatterPlan.Fractures[0].DebrisDrops.Count >= 4,
            "Glass vessel must fracture into at least four debris drops.");
        var marblePlan = PhysSEEngine.CompileInverse(glassMarble);
        Check(marblePlan.Fractures.Count == 0 && marblePlan.Impacts.Count >= 3 && marblePlan.Rolls.Count >= 1,
            "Glass sphere must bounce and roll without fracturing.");
        var dialPlan = PhysSEEngine.CompileInverse(dial);
        Check(dialPlan.RotaryRatchets.Count >= 1 && dialPlan.RotaryRatchets[0].DetentTimesSec.Count >= 8,
            "Rotary motion must generate at least eight detents.");
        Check(PhysSEEngine.CompileInverse(bolt).Slides.Count >= 3,
            "Threaded fastening must generate at least three slide strokes.");
        var clipPlan = PhysSEEngine.CompileInverse(clip);
        var togglePlan = PhysSEEngine.CompileInverse(toggle);
        Check(clipPlan.ElasticRings.Count >= 1 && togglePlan.ElasticRings.Count >= 1 &&
            clipPlan.ElasticRings[0].NaturalFreqHz < togglePlan.ElasticRings[0].NaturalFreqHz,
            "Slender leaf must ring below the shorter lever.");
        var suitcasePlan = PhysSEEngine.CompileInverse(suitcase);
        Check(suitcasePlan.Impacts.Any(e => e.Striker.Spec.Id == "cover" && e.TimeSec < 0.6f &&
                e.SealedRatioAtImpact > 0.90f) &&
            suitcasePlan.Impacts.Any(e => e.Striker.Spec.Id == "actuator_left" && e.TimeSec > 1.0f &&
                e.TimeSec < 1.8f && e.SealedRatioAtImpact > 0.90f) &&
            suitcasePlan.Impacts.Any(e => e.Striker.Spec.Id == "actuator_right" && e.TimeSec > 1.8f &&
                e.SealedRatioAtImpact > 0.90f),
            "Composite must couple the lid and both distinct snap impacts to the sealed enclosure.");
        var suitcaseAudio = phase2Renders[8];
        foreach (var window in new[] { (Start: 0.25f, End: 0.50f), (Start: 1.20f, End: 1.50f),
            (Start: 2.00f, End: 2.30f) })
        {
            int start = (int)(window.Start * suitcaseAudio.SampleRate) * suitcaseAudio.Channels;
            int end = (int)(window.End * suitcaseAudio.SampleRate) * suitcaseAudio.Channels;
            Check(end <= suitcaseAudio.Samples.Length, "Composite action window must be present.");
            double energy = 0;
            for (int i = start; i < end; i++)
                energy += (double)suitcaseAudio.Samples[i] * suitcaseAudio.Samples[i];
            double rmsDb = 10.0 * Math.Log10(energy / (end - start));
            Check(rmsDb > -45.0, $"Composite action window {window.Start:F2}-{window.End:F2}s must exceed -45 dBFS (rmsDb={rmsDb:F2}).");
        }
        CheckMcp(BuildGlassVesselDropShatter());
        CheckMcp(BuildMetalDetentDialTurn());
        CheckMcp(BuildMetalToggleElasticRelease());
        CheckMcp(BuildMetalSuitcaseCloseDoubleLock());

        CheckPhase3();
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


    private static void CheckPhase3StationarySilence()
    {
        var sheet = BuildSheetPageTurn();
        var deformation = sheet.SheetDeformations[0];
        deformation.BendAngleRad = 0f;
        deformation.BendingAngularSpeedRadSec = 0f;
        deformation.CurvatureChangePerM = 0f;
        deformation.BucklingSnapCount = 0;
        deformation.SlidingSpeedMs = 0f;
        deformation.TearingSpeedMs = 0f;
        var pour = BuildGlassCupWaterPour();
        pour.FluidInteractions[0].VolumeFlowRateM3PerSec = 0f;
        pour.FluidInteractions[0].DropHeightM = 0f;
        pour.FluidInteractions[0].ImpactSpeedMs = 0f;
        var airflow = BuildApertureWindCavity();
        airflow.Airflows[0].FlowSpeedStartMs = 0f;
        airflow.Airflows[0].FlowSpeedEndMs = 0f;
        var combustion = BuildWoodCombustionFire();
        combustion.Combustion[0].HeatReleaseRateW = 0f;
        combustion.Combustion[0].ReleaseEnergyJ = 0f;
        combustion.Combustion[0].OverpressurePa = 0f;
        foreach (var scene in new[] { sheet, pour, airflow, combustion })
        {
            var audio = PhysSEEngine.RenderInverse(scene);
            Check(audio.Samples.Length > 0 && audio.Samples.All(s => s == 0f),
                $"{scene.Name}: stationary primitive must be exactly silent.");
        }
    }

    private static void CheckPhase3()
    {
        CheckPhase3StationarySilence();
        InverseSceneSpec[] phase3Scenes = { BuildSheetPageTurn(), BuildClothFabricRub(),
            BuildSheetPaperTear(), BuildThinPolymerBuckle(), BuildGlassCupWaterPour(),
            BuildPebbleWaterSplash(), BuildMetalBallContainerSplash(), BuildApertureWindCavity(),
            BuildWoodCombustionFire(), BuildPressurizedMembraneBurst(), BuildCompositeWindowWindSheetPour() };
        var phase3Renders = phase3Scenes.Select(PhysSEEngine.RenderInverse).ToArray();
        var phase3Reports = phase3Renders.Select(r => Healthy(r.Samples, r.Channels, r.SampleRate)).ToArray();
        for (int i = 0; i < phase3Scenes.Length; i++)
            Check(phase3Renders[i].Samples.SequenceEqual(PhysSEEngine.RenderInverse(phase3Scenes[i]).Samples),
                $"{phase3Scenes[i].Name}: render is not deterministic.");

        float Mass(InverseSceneSpec s) => PhysSEEngine.CompileInverse(s).PartsById.Values.Sum(p => p.MassKg);
        string? phase3Output = Environment.GetEnvironmentVariable("PHYSSE_INVERSE_PHASE3_DEMO_OUT_DIR");
        if (!string.IsNullOrWhiteSpace(phase3Output))
        {
            Directory.CreateDirectory(phase3Output);
            string[] names = { "紙_ページめくり_Inverse.wav", "布_衣擦れ摺動_Inverse.wav",
                "紙_引き裂き破断_Inverse.wav", "ビニールシート_折り曲げ座屈_Inverse.wav",
                "ガラスコップ_注水と水位上昇_Inverse.wav", "小石_水面落下と飛沫_Inverse.wav",
                "金属球_容器内水面落下_Inverse.wav", "隙間開口_風切りと空洞共鳴_Inverse.wav",
                "薪火_着火と連続燃焼_Inverse.wav", "加圧膜_急激破裂_Inverse.wav",
                "複合シーン_窓際強風と紙めくり注水_Inverse.wav" };
            var summary = new StringBuilder();
            for (int i = 0; i < phase3Scenes.Length; i++)
            {
                WavEncoder.WriteWavFile(Path.Combine(phase3Output, names[i]), phase3Renders[i], phase3Scenes[i].Export.BitDepth);
                var r = phase3Reports[i];
                var bands = r.BandEnergyRatios;
                summary.AppendLine(FormattableString.Invariant($"{names[i]}: massKg={Mass(phase3Scenes[i]):F4}, durationSec={r.DurationSec:F3}, peakDb={r.PeakDb:F2}, rmsDb={r.RmsDb:F2}, centroidHz={r.CentroidHz:F1}, below250Hz={Low(r):F5}, lowT20Ms={r.BandDecay.SubLowLt300HzT20Ms:F2}, silent={r.IsSilent}, clipped={r.Clipped}, clippedSamples={r.ClippedSamples}"));
                summary.AppendLine(FormattableString.Invariant($"  sub80={bands.SubLt80Hz:F5}, low80_250={bands.Low80To250Hz:F5}, lowMid250_800={bands.LowMid250To800Hz:F5}, mid800_2500={bands.Mid800To2500Hz:F5}, highMid2500_6k={bands.HighMid2500To6000Hz:F5}, high6k_12k={bands.High6000To12000Hz:F5}, air12k={bands.AirGt12000Hz:F5}"));
                summary.AppendLine(FormattableString.Invariant($"  rolloff85Hz={r.Rolloff85Hz:F1}, flatness={r.MeanSpectralFlatness:F5}, peakToTail35MsDb={r.PhaseTransientProfile.PeakToTail35MsDb:F2}, peakToTail150MsDb={r.PhaseTransientProfile.PeakToTail150MsDb:F2}, midT20Ms={r.BandDecay.Mid300To2kHzT20Ms:F2}, highMidT20Ms={r.BandDecay.HighMid2kTo6kHzT20Ms:F2}, onsetCount={r.DiscreteOnsets.Count}"));
                foreach (var segment in r.Segments)
                    summary.AppendLine(FormattableString.Invariant($"  segment[{segment.StartSec:F2}-{segment.EndSec:F2}s]: rmsDb={segment.RmsDb:F2}, centroidHz={segment.CentroidHz:F1}"));
            }
            File.WriteAllText(Path.Combine(phase3Output, "metrics_summary.txt"), summary.ToString(), new UTF8Encoding(false));
        }
        var pourPlan = PhysSEEngine.CompileInverse(BuildGlassCupWaterPour());
        Check(pourPlan.FluidPours.Count == 1, "Pour must generate exactly one fluid pour.");
        Check(pourPlan.FluidPours[0].EndCavityFreqHz > pourPlan.FluidPours[0].StartCavityFreqHz * 1.4f,
            "Rising fill must increase cavity frequency by more than 40%.");
        Check(pourPlan.FluidPours[0].WallFreqRatioEnd < pourPlan.FluidPours[0].WallFreqRatioStart,
            "Rising fill must lower the fluid-loaded wall frequency ratio.");
        Check(PhysSEEngine.CompileInverse(BuildPebbleWaterSplash()).FluidImpacts.Count == 1,
            "Pebble splash must generate exactly one fluid impact.");
        Check(PhysSEEngine.CompileInverse(BuildMetalBallContainerSplash()).FluidImpacts.Count == 1,
            "Container splash must generate exactly one fluid impact.");
        var airflowPlan = PhysSEEngine.CompileInverse(BuildApertureWindCavity());
        Check(airflowPlan.Airflows.Count == 1 && airflowPlan.Airflows[0].CavityLengthM > 0.01f,
            "Aperture airflow must couple to a cavity longer than 0.01 m.");
        var burstPlan = PhysSEEngine.CompileInverse(BuildPressurizedMembraneBurst());
        Check(burstPlan.Combustions.Count == 1 && burstPlan.Combustions[0].IsPressureBurst,
            "Pressurized membrane must generate exactly one pressure burst.");
        var compositePlan = PhysSEEngine.CompileInverse(BuildCompositeWindowWindSheetPour());
        Check(compositePlan.SheetDeformations.Count >= 1 && compositePlan.FluidPours.Count >= 1 &&
            compositePlan.Airflows.Count >= 1, "Composite must contain sheet deformation, fluid pour and airflow.");
        CheckMcp(BuildSheetPageTurn());
        CheckMcp(BuildGlassCupWaterPour());
        CheckMcp(BuildApertureWindCavity());
        CheckMcp(BuildPressurizedMembraneBurst());
        CheckMcp(BuildCompositeWindowWindSheetPour());
    }

    private static void CheckPhase2StationarySilence()
    {
        var free = BuildGlassVesselDropShatter();
        free.FreeImpacts[0].DropHeightM = 0f;
        free.FreeImpacts[0].InitialVelocityMs = Vec3.Zero;
        free.FreeImpacts[0].AngularSpeedRadSec = 0f;
        var roll = BuildBrassDiscSpinRoll();
        roll.Rolling[0].InitialSpeedMs = 0f;
        roll.Rolling[0].SpinTiltRad = 0f;
        var rotary = BuildMetalDetentDialTurn();
        rotary.RotaryRatchets[0].TotalRotationRad = 0f;
        var threaded = BuildSteelBoltThreadedFastening();
        threaded.ThreadedRotations[0].TotalRotationRad = 0f;
        var elastic = BuildMetalToggleElasticRelease();
        elastic.ElasticReleases[0].DeflectionM = 0f;
        elastic.ElasticReleases[0].PreloadForceN = 0f;
        foreach (var scene in new[] { free, roll, rotary, threaded, elastic })
        {
            var audio = PhysSEEngine.RenderInverse(scene);
            Check(audio.Samples.Length > 0 && audio.Samples.All(s => s == 0f),
                $"{scene.Name}: stationary primitive must be exactly silent.");
        }
    }

    private static InverseSupportSpec Free() => new InverseSupportSpec { Kind = InverseSupportKind.Free };

    private static InverseSupportSpec Fastened(string parent) => new InverseSupportSpec
    { Kind = InverseSupportKind.FastenedToParent, ParentPartId = parent,
        SupportMaterial = MaterialId.Steel, JointPreloadN = 22f, ContactAreaRatio = 0.65f };

    private static InversePartSpec RoundPart(string id, MaterialId material, ShapeKind shape,
        Vec3 dimensions, Vec3 position, InverseSupportSpec support, float wall = 0f, int openings = 0)
    {
        var part = Box(id, material, dimensions, wall, openings, position, support);
        part.Shape = shape;
        return part;
    }

    internal static InverseSceneSpec BuildGlassVesselDropShatter()
    {
        var s = new InverseSceneSpec { Name = "GlassVesselDropShatter", DurationSec = 2.4f };
        s.Room.FloorMaterial = MaterialId.Concrete;
        s.Parts.Add(RoundPart("vessel", MaterialId.Glass, ShapeKind.Cylinder,
            new Vec3(0.08f, 0.14f, 0.08f), new Vec3(0f, 1.05f, 0f), Free(), 0.0024f, 1));
        s.FreeImpacts.Add(new InverseFreeImpactSpec { MovingPartId = "vessel", DropHeightM = 1.05f,
            AllowBrittleFracture = true, FractureFragmentScale = 0.80f });
        return s;
    }

    internal static InverseSceneSpec BuildGlassMarbleDropBounce()
    {
        var s = new InverseSceneSpec { Name = "GlassMarbleDropBounce", DurationSec = 2.4f };
        s.Parts.Add(Box("table", MaterialId.HardwoodOak, new Vec3(0.90f, 0.028f, 0.65f),
            0f, 0, new Vec3(0f, 0.76f, 0f), Surface(0.90f, 0.65f)));
        s.Parts.Add(RoundPart("sphere", MaterialId.Glass, ShapeKind.Sphere,
            new Vec3(0.022f, 0.022f, 0.022f), new Vec3(-0.22f, 1.10f, 0f), Free()));
        s.FreeImpacts.Add(new InverseFreeImpactSpec { MovingPartId = "sphere", TargetPartId = "table",
            DropHeightM = 0.32f, InitialVelocityMs = new Vec3(0.42f, 0f, 0.06f),
            AllowBrittleFracture = true, TransitionToRolling = true });
        return s;
    }

    internal static InverseSceneSpec BuildBrassDiscSpinRoll()
    {
        var s = new InverseSceneSpec { Name = "BrassDiscSpinRoll", DurationSec = 2.4f };
        s.Parts.Add(Box("table", MaterialId.HardwoodOak, new Vec3(0.90f, 0.028f, 0.65f),
            0f, 0, new Vec3(0f, 0.76f, 0f), Surface(0.90f, 0.65f)));
        s.Parts.Add(RoundPart("disc", MaterialId.BrassBell, ShapeKind.Cylinder,
            new Vec3(0.026f, 0.0022f, 0.026f), new Vec3(-0.20f, 0.78f, 0f), Free()));
        s.Rolling.Add(new InverseRollingSpec { MovingPartId = "disc", SurfacePartId = "table",
            InitialSpeedMs = 0.55f, TravelDirection = new Vec3(1f, 0f, 0f),
            SpinTiltRad = 0.34f, MaxDurationSec = 1.8f });
        return s;
    }

    internal static InverseSceneSpec BuildSteelBallRollingWoodTable()
    {
        var s = new InverseSceneSpec { Name = "SteelBallRollingWoodTable", DurationSec = 2.6f };
        s.Parts.Add(Box("table", MaterialId.HardwoodOak, new Vec3(0.95f, 0.055f, 0.55f),
            0.012f, 1, new Vec3(0f, 0.75f, 0f), Surface(0.95f, 0.65f)));
        s.Parts.Add(RoundPart("sphere", MaterialId.Steel, ShapeKind.Sphere,
            new Vec3(0.028f, 0.028f, 0.028f), new Vec3(-0.36f, 0.79f, 0f), Free()));
        s.Rolling.Add(new InverseRollingSpec { MovingPartId = "sphere", SurfacePartId = "table",
            InitialSpeedMs = 0.95f, TravelDirection = new Vec3(1f, 0f, 0f), MaxDurationSec = 2.2f });
        return s;
    }

    internal static InverseSceneSpec BuildMetalDetentDialTurn()
    {
        var s = new InverseSceneSpec { Name = "MetalDetentDialTurn", DurationSec = 1.8f };
        s.Parts.Add(Box("housing", MaterialId.Aluminum, new Vec3(0.18f, 0.09f, 0.14f),
            0.0016f, 0, new Vec3(0f, 0.80f, 0f), Surface(0.85f, 0.65f)));
        s.Parts.Add(RoundPart("rotor", MaterialId.Steel, ShapeKind.Cylinder,
            new Vec3(0.044f, 0.018f, 0.044f), new Vec3(0f, 0.85f, -0.07f), Fastened("housing")));
        s.Parts.Add(Box("stator", MaterialId.Steel, new Vec3(0.014f, 0.005f, 0.008f),
            0f, 0, new Vec3(0.018f, 0.85f, -0.07f), Fastened("housing")));
        s.RotaryRatchets.Add(new InverseRotaryRatchetSpec { RotorPartId = "rotor", PawlOrStatorPartId = "stator",
            HostEnclosurePartId = "housing", StartTimeSec = 0.15f, DetentCountPerRev = 24,
            TotalRotationRad = 3.14f, InitialAngularSpeedRadSec = 4.8f, EndAngularSpeedRadSec = 2.0f,
            DriveTorqueNm = 0.14f, DetentDepthM = 0.0014f, ShaftFrictionPreloadN = 1.4f, Regularity = 0.92f });
        return s;
    }

    internal static InverseSceneSpec BuildSteelBoltThreadedFastening()
    {
        var s = new InverseSceneSpec { Name = "SteelBoltThreadedFastening", DurationSec = 2.4f };
        s.Parts.Add(Box("housing", MaterialId.Steel, new Vec3(0.22f, 0.08f, 0.18f),
            0.0020f, 0, new Vec3(0f, 0.78f, 0f), Surface(0.85f, 0.65f)));
        s.Parts.Add(RoundPart("nut", MaterialId.Steel, ShapeKind.Cylinder,
            new Vec3(0.022f, 0.016f, 0.022f), new Vec3(0f, 0.825f, 0f), Fastened("housing")));
        s.Parts.Add(RoundPart("shaft", MaterialId.Steel, ShapeKind.Cylinder,
            new Vec3(0.012f, 0.052f, 0.012f), new Vec3(0f, 0.85f, 0f), Fastened("housing")));
        s.ThreadedRotations.Add(new InverseThreadedRotationSpec { RotatingPartId = "shaft", MatingPartId = "nut",
            HostEnclosurePartId = "housing", StartTimeSec = 0.15f, ThreadPitchM = 0.0015f,
            TotalRotationRad = 18.85f, MeanAngularSpeedRadSec = 13.0f, TurnStrokes = 3,
            AxialPreloadStartN = 1.5f, AxialPreloadEndN = 18.0f, ThreadClearanceM = 0.00018f, SeatAtEnd = true });
        return s;
    }

    internal static InverseSceneSpec BuildMetalToggleElasticRelease()
    {
        var s = new InverseSceneSpec { Name = "MetalToggleElasticRelease", DurationSec = 1.2f };
        s.Parts.Add(Box("housing", MaterialId.Aluminum, new Vec3(0.14f, 0.07f, 0.10f),
            0.0015f, 0, new Vec3(0f, 0.80f, 0f), Surface(0.85f, 0.60f)));
        s.Parts.Add(Box("stop", MaterialId.Steel, new Vec3(0.014f, 0.008f, 0.010f),
            0f, 0, new Vec3(0f, 0.84f, -0.05f), Fastened("housing")));
        s.Parts.Add(Box("lever", MaterialId.Steel, new Vec3(0.024f, 0.003f, 0.008f),
            0f, 0, new Vec3(0f, 0.84f, -0.052f), Fastened("housing")));
        s.ElasticReleases.Add(new InverseElasticReleaseSpec { ElasticPartId = "lever", StopPartId = "stop",
            HostEnclosurePartId = "housing", StartTimeSec = 0.20f, DeflectionM = 0.0035f,
            PreloadForceN = 4.5f, LoadDurationSec = 0.038f, ReboundCount = 2 });
        return s;
    }

    internal static InverseSceneSpec BuildSlenderClipElasticRelease()
    {
        var s = new InverseSceneSpec { Name = "SlenderClipElasticRelease", DurationSec = 1.5f };
        s.Parts.Add(Box("housing", MaterialId.Steel, new Vec3(0.24f, 0.10f, 0.16f),
            0.0014f, 0, new Vec3(0f, 0.79f, 0f), Surface(0.85f, 0.65f)));
        s.Parts.Add(Box("stop", MaterialId.Steel, new Vec3(0.020f, 0.010f, 0.008f),
            0f, 0, new Vec3(0f, 0.84f, -0.08f), Fastened("housing")));
        s.Parts.Add(Box("leaf", MaterialId.Steel, new Vec3(0.075f, 0.0012f, 0.014f),
            0f, 0, new Vec3(0f, 0.84f, -0.082f), Fastened("housing")));
        s.ElasticReleases.Add(new InverseElasticReleaseSpec { ElasticPartId = "leaf", StopPartId = "stop",
            HostEnclosurePartId = "housing", StartTimeSec = 0.20f, DeflectionM = 0.0085f,
            PreloadForceN = 3.2f, LoadDurationSec = 0.025f, ReboundCount = 2 });
        return s;
    }

    internal static InverseSceneSpec BuildMetalSuitcaseCloseDoubleLock()
    {
        var s = HingedBox("MetalSuitcaseCloseDoubleLock", MaterialId.Steel,
            new Vec3(0.48f, 0.16f, 0.34f), new Vec3(0.48f, 0.042f, 0.34f),
            0.0011f, 0.0011f, 0.90f, 0.0009f, 0.95f, 0.72f, MaterialId.Steel, 0.18f);
        s.DurationSec = 2.85f;
        s.HingedClosures.Add(new InverseHingedClosureSpec { MovingPartId = "cover", BasePartId = "base",
            StartTimeSec = 0.14f, HingeRadiusM = 0.34f, InitialAngleRad = 0.42f,
            AppliedClosingTorqueNm = 0.04f, GravityMps2 = 9.81f, HingePinRadiusM = 0.003f,
            HingeFrictionPreloadN = 2.2f, FinalOpenApertureRatio = 0.015f });
        foreach (bool left in new[] { true, false })
        {
            string side = left ? "left" : "right";
            var position = new Vec3(left ? -0.17f : 0.17f, 0.85f, -0.17f);
            s.Parts.Add(Box("catch_" + side, MaterialId.Steel, new Vec3(0.036f, 0.014f, 0.007f),
                0f, 0, position, Fastened("base")));
            s.Parts.Add(Box("actuator_" + side, MaterialId.Steel, new Vec3(0.048f, 0.016f, 0.009f),
                0.0020f, 2, position, Fastened("base")));
            s.CamSnaps.Add(new InverseCamSnapSpec { ActuatorPartId = "actuator_" + side,
                CatchPartId = "catch_" + side, HostEnclosurePartId = "base",
                StartTimeSec = left ? 1.18f : 1.98f, CamTravelM = 0.014f, InterferenceHeightM = 0.0028f,
                ActuationSpeedMs = left ? 0.14f : 0.15f, PreloadForceN = left ? 9.5f : 10.2f });
        }
        return s;
    }

    internal static InverseSceneSpec BuildSheetPageTurn()
    {
        var s = new InverseSceneSpec { Name = "SheetPageTurn", DurationSec = 1.8f };
        s.Parts.Add(Box("book", MaterialId.HardwoodOak, new Vec3(0.22f, 0.035f, 0.31f),
            0f, 0, new Vec3(0f, 0.80f, 0f), Surface(0.9f, 0.65f)));
        s.Parts.Add(Box("sheet", MaterialId.SoftwoodCedar, new Vec3(0.21f, 0.001f, 0.297f),
            0f, 0, new Vec3(0f, 0.818f, 0f), Free()));
        s.SheetDeformations.Add(new InverseSheetDeformationSpec { SheetPartId = "sheet", ContactPartId = "book",
            ThicknessM = 0.00011f, BendingModulusGpa = 3.5f, BendAngleRad = 2.85f,
            BendingAngularSpeedRadSec = 4.5f, DurationSec = 1.25f, CycleCount = 2 });
        return s;
    }

    internal static InverseSceneSpec BuildClothFabricRub()
    {
        var s = BuildSheetPageTurn(); s.Name = "ClothFabricRub"; s.DurationSec = 1.8f;
        foreach (var p in s.Parts) { p.Material = MaterialId.ClothFabric; p.DimensionsM = new Vec3(0.28f, 0.001f, 0.32f); }
        s.Parts[0].PositionM = new Vec3(0f, 0.80f, 0f);
        s.Parts[1].PositionM = new Vec3(0f, 0.80045f, 0f);
        s.SheetDeformations.Clear();
        s.SheetDeformations.Add(new InverseSheetDeformationSpec { SheetPartId = "sheet", ContactPartId = "book",
            ThicknessM = 0.00045f, BendingModulusGpa = 0.022f, SlidingSpeedMs = 0.55f,
            NormalContactForceN = 2.2f, DurationSec = 1.25f });
        return s;
    }

    internal static InverseSceneSpec BuildSheetPaperTear()
    {
        var s = BuildSheetPageTurn(); s.Name = "SheetPaperTear";
        s.SheetDeformations.Clear();
        s.SheetDeformations.Add(new InverseSheetDeformationSpec { SheetPartId = "sheet",
            ThicknessM = 0.00010f, BendingModulusGpa = 3.2f, TearingSpeedMs = 0.85f, DurationSec = 0.65f });
        return s;
    }

    internal static InverseSceneSpec BuildThinPolymerBuckle()
    {
        var s = BuildSheetPageTurn(); s.Name = "ThinPolymerBuckle"; s.DurationSec = 1.8f;
        s.Parts.Single(p => p.Id == "sheet").Material = MaterialId.HardPlastic;
        s.SheetDeformations.Clear();
        s.SheetDeformations.Add(new InverseSheetDeformationSpec { SheetPartId = "sheet", ThicknessM = 0.00007f,
            BendingModulusGpa = 0.45f, CurvatureChangePerM = 55f, BendAngleRad = 1.8f,
            BendingAngularSpeedRadSec = 6.5f, BucklingSnapCount = 9, DurationSec = 1.1f });
        return s;
    }

    internal static InverseSceneSpec BuildGlassCupWaterPour()
    {
        var s = new InverseSceneSpec { Name = "GlassCupWaterPour", DurationSec = 3.6f };
        var cup = RoundPart("cup", MaterialId.Glass, ShapeKind.Cylinder, new Vec3(0.076f, 0.135f, 0.076f),
            new Vec3(0f, 0.85f, 0f), Surface(0.9f, 0.65f));
        cup.WallThicknessM = 0.003f; cup.OpenFaces = 1; s.Parts.Add(cup);
        s.FluidInteractions.Add(new InverseFluidInteractionSpec { ContainerPartId = "cup",
            VolumeFlowRateM3PerSec = 0.00014f, JetDiameterM = 0.007f, JetDropHeightM = 0.22f,
            InitialFillRatio = 0.06f, DurationSec = 3.2f });
        return s;
    }

    internal static InverseSceneSpec BuildPebbleWaterSplash()
    {
        var s = new InverseSceneSpec { Name = "PebbleWaterSplash", DurationSec = 3f };
        s.Parts.Add(RoundPart("pool", MaterialId.Water, ShapeKind.WaterPool,
            new Vec3(1.4f, 0.35f, 1.4f), new Vec3(0f, 0.175f, 0f), Surface(1.4f, 1f)));
        s.Parts.Add(RoundPart("pebble", MaterialId.Pebble, ShapeKind.Sphere,
            new Vec3(0.045f, 0.045f, 0.045f), new Vec3(0f, 1.2225f, 0f), Free()));
        s.FluidInteractions.Add(new InverseFluidInteractionSpec { FluidPartId = "pool", ImpactorPartId = "pebble",
            DropHeightM = 0.85f, EntryPositionM = new Vec3(0f, 0.35f, 0f) });
        return s;
    }

    internal static InverseSceneSpec BuildMetalBallContainerSplash()
    {
        var s = BuildGlassCupWaterPour(); s.Name = "MetalBallContainerSplash";
        s.Parts[0].DimensionsM = new Vec3(0.11f, 0.16f, 0.11f);
        s.Parts.Add(RoundPart("sphere", MaterialId.Steel, ShapeKind.Sphere,
            new Vec3(0.024f, 0.024f, 0.024f), new Vec3(0f, 1.32135f, 0f), Free()));
        s.FluidInteractions.Clear();
        s.FluidInteractions.Add(new InverseFluidInteractionSpec { ContainerPartId = "cup", ImpactorPartId = "sphere",
            InitialFillRatio = 0.55f, DropHeightM = 0.45f, EntryPositionM = new Vec3(0f, 0.85935f, 0f) });
        return s;
    }

    internal static InverseSceneSpec BuildApertureWindCavity()
    {
        var s = new InverseSceneSpec { Name = "ApertureWindCavity", DurationSec = 3.6f };
        s.Parts.Add(Box("duct", MaterialId.HollowWoodBox, new Vec3(0.30f, 0.28f, 0.22f),
            0.015f, 1, new Vec3(-0.35f, 1.1f, 0f), Surface(0.9f, 0.65f)));
        s.Airflows.Add(new InverseAirflowSpec { ObstaclePartId = "duct", CavityPartId = "duct",
            ApertureDiameterM = 0.016f, FlowSpeedStartMs = 9f, FlowSpeedEndMs = 22f,
            TurbulenceIntensity = 0.55f, GustIntensity = 0.72f, PorousElementDensity = 0.42f, DurationSec = 3f });
        return s;
    }

    internal static InverseSceneSpec BuildWoodCombustionFire()
    {
        var s = new InverseSceneSpec { Name = "WoodCombustionFire", DurationSec = 3.6f };
        s.Parts.Add(Box("fuel", MaterialId.SoftwoodCedar, new Vec3(0.24f, 0.12f, 0.18f),
            0f, 0, new Vec3(0f, 0.12f, 0f), Surface(0.9f, 0.65f)));
        s.Combustion.Add(new InverseCombustionSpec { SourcePartId = "fuel", HeatReleaseRateW = 6500f,
            Regularity = 0.04f, TurbulenceIntensity = 0.60f, DurationSec = 3f });
        return s;
    }

    internal static InverseSceneSpec BuildPressurizedMembraneBurst()
    {
        var s = new InverseSceneSpec { Name = "PressurizedMembraneBurst", DurationSec = 1.5f };
        var membrane = RoundPart("membrane", MaterialId.Rubber, ShapeKind.Sphere,
            new Vec3(0.24f, 0.24f, 0.24f), new Vec3(0f, 1f, 0f), Free());
        membrane.WallThicknessM = 0.0005f; membrane.OpenFaces = 0; s.Parts.Add(membrane);
        s.Combustion.Add(new InverseCombustionSpec { SourcePartId = "membrane", EnclosurePartId = "membrane",
            OverpressurePa = 18000f, ExpansionSpeedMs = 140f });
        return s;
    }

    internal static InverseSceneSpec BuildCompositeWindowWindSheetPour()
    {
        var s = BuildApertureWindCavity(); s.Name = "CompositeWindowWindSheetPour"; s.DurationSec = 3.6f;
        var page = BuildSheetPageTurn(); page.SheetDeformations[0].StartTimeSec = 0.45f;
        s.Parts.AddRange(page.Parts); s.SheetDeformations.AddRange(page.SheetDeformations);
        var pour = BuildGlassCupWaterPour(); pour.Parts[0].PositionM = new Vec3(0.32f, 0.85f, 0f);
        pour.FluidInteractions[0].StartTimeSec = 0.85f; pour.FluidInteractions[0].DurationSec = 2.75f;
        s.Parts.AddRange(pour.Parts); s.FluidInteractions.AddRange(pour.FluidInteractions);
        return s;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
