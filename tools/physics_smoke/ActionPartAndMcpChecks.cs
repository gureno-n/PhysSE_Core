using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PhysSE.Core;
using PhysSE.McpServer;

internal static class ActionPartAndMcpChecks
{
    public static void Run()
    {
        CheckCatalogIntegrityAndLabels();
        CheckAll17PartsRenderCleanly();
        CheckIndependentActionTiming();
        CheckZeroBiasAcrossCatalogAndMcpDefinitions();
        CheckMcpThreePatternsEndToEnd();
        CheckVegetableChopStemSync();
        Console.WriteLine("ActionPart & MCP hybrid checks passed.");
    }

    private static void CheckCatalogIntegrityAndLabels()
    {
        var all = ActionPartCatalog.All;
        Check(all.Count == 17, $"Expected 17 action parts, got {all.Count}.");
        Check(ActionPartCatalog.GetCategoryLabelJa(ActionPartCategory.LockSwitch) == "ロック・スイッチ",
            "LockSwitch Japanese category label must be 'ロック・スイッチ'.");
        Check(ActionPartCatalog.GetCategoryChipLabelJa(ActionPartCategory.LockSwitch) == "ロック・スイッチ",
            "LockSwitch Japanese chip label must be 'ロック・スイッチ'.");
        Check(ActionPartCatalog.TryParseCategory("lock_switch", out var c1) && c1 == ActionPartCategory.LockSwitch,
            "TryParseCategory must parse 'lock_switch'.");
        Check(ActionPartCatalog.TryParseCategory("ロック・スイッチ", out var c2) && c2 == ActionPartCategory.LockSwitch,
            "TryParseCategory must parse Japanese label 'ロック・スイッチ'.");
        Check(ActionPartCatalog.TryParseCategory("ClickLatch", out var c3) && c3 == ActionPartCategory.LockSwitch,
            "TryParseCategory must remain backwards compatible with 'ClickLatch'.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categoriesSeen = new HashSet<ActionPartCategory>();
        foreach (var def in all)
        {
            Check(ids.Add(def.Id), $"Duplicate action part id: {def.Id}");
            categoriesSeen.Add(def.Category);
            Check(!string.IsNullOrWhiteSpace(def.DisplayNameJa), $"Missing DisplayNameJa for {def.Id}");
            Check(!string.IsNullOrWhiteSpace(def.DisplayNameEn), $"Missing DisplayNameEn for {def.Id}");
            Check(!string.IsNullOrWhiteSpace(def.Summary), $"Missing Summary for {def.Id}");
            Check(!def.DisplayNameJa.Contains("ラッチ", StringComparison.Ordinal),
                $"UI display name must not contain 'ラッチ': {def.DisplayNameJa}");
            Check(!ActionPartCatalog.ContainsInternalPrimitiveName(def.DisplayNameJa),
                $"UI display name must not expose internal primitive token: {def.DisplayNameJa}");

            var layers = def.BuildLayers();
            Check(layers.Count >= 1, $"Action part '{def.Id}' produced zero layers.");
        }
        Check(categoriesSeen.Count == 5, $"Expected 5 categories, got {categoriesSeen.Count}.");

        // Material physics responsiveness
        var steelComposed = ActionPartCatalog.ComposeRecipe(
            new AtomicRecipe { SampleRate = 24000, Channels = 1, Seed = 1024 },
            new[] { new ActionPartPlacement { PartId = "slide_rail", MaterialA = MaterialId.Steel, MaterialB = MaterialId.Steel } });
        var woodComposed = ActionPartCatalog.ComposeRecipe(
            new AtomicRecipe { SampleRate = 24000, Channels = 1, Seed = 1024 },
            new[] { new ActionPartPlacement { PartId = "slide_rail", MaterialA = MaterialId.HardwoodOak, MaterialB = MaterialId.HardwoodOak } });
        var steelRender = PhysSEEngine.RenderRecipe(steelComposed.Recipe);
        var woodRender = PhysSEEngine.RenderRecipe(woodComposed.Recipe);
        Check(!steelRender.Samples.SequenceEqual(woodRender.Samples),
            "Material change must alter synthesized waveform for action parts.");
    }

    private static void CheckIndependentActionTiming()
    {
        foreach (var def in ActionPartCatalog.All)
        {
            var placement = new ActionPartPlacement { PartId = def.Id, DurationSec = 0.65f, ForceScale = 0.4f };
            var weak = ActionPartCatalog.ComposeRecipe(null, new[] { placement }).Recipe;
            placement.ForceScale = 1.8f;
            var strong = ActionPartCatalog.ComposeRecipe(null, new[] { placement }).Recipe;
            Check(!weak.TrimSilence && !strong.TrimSilence && weak.DurationSec == strong.DurationSec &&
                weak.Layers.Select(l => (l.TimeSec, l.DurationSec)).SequenceEqual(
                    strong.Layers.Select(l => (l.TimeSec, l.DurationSec))) &&
                Math.Abs(weak.Layers.Max(l => l.TimeSec + l.DurationSec) - 0.65f) < 0.00001f,
                $"{def.Id}: composition must preserve requested timing across forces.");
        }

        foreach (string id in new[] { "slide_rail", "gear_turn" })
        {
            var def = ActionPartCatalog.FindById(id);
            var state = ScenePresetLibrary.Presets[0].Factory();
            state.CompoundAction = new CompoundActionParams { TempoScale = 1f, ForceScale = 0.4f };
            var soft = PhysSEEngine.Render(def.BuildStandaloneSceneState(state));
            state.CompoundAction.ForceScale = 1.8f;
            var loud = PhysSEEngine.Render(def.BuildStandaloneSceneState(state));
            Check(soft.Samples.Length == loud.Samples.Length &&
                Math.Abs(soft.DurationSec - loud.DurationSec) <= 0.001f,
                $"{id}: force changed rendered length.");
            double delta = 0, energy = 0;
            for (int i = 0; i < soft.Samples.Length; i++)
            {
                double diff = loud.Samples[i] - soft.Samples[i];
                delta += diff * diff;
                energy += soft.Samples[i] * soft.Samples[i];
            }
            Check(energy > 0 && delta > energy * 0.0001, $"{id}: force must change waveform by over 1% RMS.");
            var shortRender = PhysSEEngine.Render(def.BuildStandaloneSceneState(state, durationSec: 0.20f));
            var longRender = PhysSEEngine.Render(def.BuildStandaloneSceneState(state, durationSec: 0.65f));
            Check(longRender.DurationSec > shortRender.DurationSec + 0.30f,
                $"{id}: independent duration did not extend rendered audio.");
        }
    }

    private static void CheckAll17PartsRenderCleanly()
    {
        foreach (var def in ActionPartCatalog.All)
        {
            var composed = ActionPartCatalog.ComposeRecipe(
                new AtomicRecipe { Name = def.Id, SampleRate = 48000, Channels = 2, Seed = 1024, TargetPeakDb = -1.5f },
                new[]
                {
                    new ActionPartPlacement
                    {
                        PartId = def.Id,
                        TimeSec = 0f,
                        MaterialA = MaterialId.Steel,
                        ShapeA = ShapeKind.Box,
                        MaterialB = MaterialId.Aluminum,
                        ShapeB = ShapeKind.Box,
                        TempoScale = 1.0f,
                        ForceScale = 1.25f,
                        Tightness = 0.65f
                    }
                });

            RenderResult rr = PhysSEEngine.RenderRecipe(composed.Recipe);
            AssertAudioHealthy(rr.Samples, rr.Channels, $"catalog:{def.Id}");
        }
    }

    private static void CheckZeroBiasAcrossCatalogAndMcpDefinitions()
    {
        string[] forbiddenSeTerms =
        {
            "gun", "rifle", "pistol", "shutter", "camera", "clock", "door", "sword", "footstep", "explosion",
            "銃", "シャッター", "時計", "ドア", "足音", "爆発", "ラッチ"
        };

        foreach (var def in ActionPartCatalog.All)
        {
            string combined = $"{def.DisplayNameJa} {def.DisplayNameEn} {def.Summary}";
            foreach (string term in forbiddenSeTerms)
            {
                Check(!combined.Contains(term, StringComparison.OrdinalIgnoreCase),
                    $"Zero-bias violation in action part '{def.Id}': found '{term}' in '{combined}'.");
            }
        }

        // Check MCP tool definitions for expand_action_parts, synthesize_recipe, analyze_audio
        string defsJson = JsonSerializer.Serialize(McpToolDefinitions.GetToolDefinitions());
        using var doc = JsonDocument.Parse(defsJson);
        var targetTools = new HashSet<string>(StringComparer.Ordinal) { "expand_action_parts", "synthesize_recipe", "analyze_audio" };
        foreach (var tool in doc.RootElement.EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString() ?? "";
            if (!targetTools.Contains(name)) continue;
            string text = tool.GetRawText();
            foreach (string term in forbiddenSeTerms)
            {
                Check(!text.Contains(term, StringComparison.OrdinalIgnoreCase),
                    $"Zero-bias violation in MCP tool '{name}': found '{term}'.");
            }
        }
    }

    private static void CheckMcpThreePatternsEndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "PhysSE_Phase7McpTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var locator = new PresetLocator(null);
            var handlers = new McpToolHandlers(locator, tempDir, tempDir);
            var server = new McpStdioServer(handlers);
            CheckRepeatTempoAndMcpIcons(server);
            Check(McpStdioServer.GetServerVersion() == "0.6.0", "Phase 8 requires MCP server version 0.6.0.");

            // 0. initialize & tools/list
            using (var initDoc = SendRpc(server, new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2024-11-05" } }))
            {
                string instructions = initDoc.RootElement.GetProperty("result").GetProperty("instructions").GetString() ?? "";
                Check(instructions.Contains("expand_action_parts", StringComparison.Ordinal),
                    "initialize instructions must mention expand_action_parts.");
            }

            using (var listDoc = SendRpc(server, new { jsonrpc = "2.0", id = 2, method = "tools/list" }))
            {
                var toolNames = listDoc.RootElement.GetProperty("result").GetProperty("tools")
                    .EnumerateArray()
                    .Select(t => t.GetProperty("name").GetString())
                    .ToHashSet(StringComparer.Ordinal);
                Check(toolNames.Contains("inspect_capabilities"), "Missing inspect_capabilities");
                Check(toolNames.Contains("expand_action_parts"), "Missing expand_action_parts");
                Check(toolNames.Contains("synthesize_recipe"), "Missing synthesize_recipe");
                Check(toolNames.Contains("generate_material"), "Missing generate_material");
                Check(toolNames.Contains("analyze_audio"), "Missing analyze_audio");
            }

            // Pattern A: inspect_capabilities (compact, non-truncated) + expand_action_parts reference lookup
            using (var capDoc = CallTool(server, 3, "inspect_capabilities", new { }))
            {
                Check(!capDoc.RootElement.TryGetProperty("truncated", out _),
                    "Default inspect_capabilities response must not be truncated by SoftMaxToolResponseChars.");
                var parts = capDoc.RootElement.GetProperty("actionParts");
                Check(parts.GetArrayLength() == 17, $"inspect_capabilities expected 17 actionParts, got {parts.GetArrayLength()}.");
                bool foundLockSwitch = false;
                foreach (var p in parts.EnumerateArray())
                {
                    if (p.GetProperty("category").GetString() == "lock_switch")
                    {
                        Check(p.GetProperty("categoryLabelJa").GetString() == "ロック・スイッチ",
                            "MCP lock_switch categoryLabelJa must be 'ロック・スイッチ'.");
                        foundLockSwitch = true;
                    }
                }
                Check(foundLockSwitch, "lock_switch category missing from inspect_capabilities.");
            }

            using (var refDoc = CallTool(server, 4, "expand_action_parts", new
            {
                partId = "latch_engage",
                materialA = "BrassBell",
                materialB = "Steel",
                forceScale = 1.2,
                tightness = 0.75
            }))
            {
                Check(refDoc.RootElement.GetProperty("mode").GetString() == "single_part", "Expected single_part mode.");
                var layers = refDoc.RootElement.GetProperty("recipe").GetProperty("layers");
                Check(layers.GetArrayLength() == 2, $"Expected 2 layers for latch_engage, got {layers.GetArrayLength()}.");
                Check(layers[0].GetProperty("materialA").GetString() == "BrassBell", "Expanded layer must reflect requested materialA.");
            }

            // Phase 8: action parts alone, with and without the companion document.
            var partsOnly = new { actionParts = new[] { new { partId = "latch_engage" } } };
            string partsWav = Path.Combine(tempDir, "parts_only.wav");
            using (var partsDoc = CallTool(server, 10, "synthesize_recipe", new { outputPath = partsWav, recipe = partsOnly }))
            {
                CheckCompanion(partsDoc.RootElement, partsWav, "AtomicRecipe", expectedTracks: 1);
            }
            string recipeWavOnly = Path.Combine(tempDir, "recipe_wav_only.wav");
            using (var wavOnly = CallTool(server, 11, "synthesize_recipe",
                new { outputPath = recipeWavOnly, recipe = partsOnly, writePhysse = false }))
            {
                CheckWavOnly(wavOnly.RootElement, recipeWavOnly);
            }

            // Pattern B1: Direct actionParts composition + layerOverrides + an independent layer
            string wavB1 = Path.Combine(tempDir, "pattern_b1_assembly.wav");
            using (var b1Doc = CallTool(server, 5, "synthesize_recipe", new
            {
                outputPath = wavB1,
                overwrite = true,
                returnExpandedRecipe = true,
                recipe = new
                {
                    name = "b1_hybrid_assembly",
                    sampleRate = 48000,
                    channels = 2,
                    seed = 2026,
                    actionParts = new object[]
                    {
                        new { partId = "slide_rail", timeSec = 0.0, materialA = "Steel", materialB = "Aluminum", tempoScale = 1.1, forceScale = 1.0, tightness = 0.5 },
                        new
                        {
                            partId = "latch_engage",
                            timeSec = 0.18,
                            materialA = "Steel",
                            materialB = "Aluminum",
                            forceScale = 1.65,
                            tightness = 0.85,
                            layerOverrides = new object[]
                            {
                                new { layerIndex = 0, decayMs = 16.0, gainScale = 0.9 }
                            }
                        },
                        new { partId = "spring_release", timeSec = 0.25, gain = 0.8, materialA = "Steel", materialB = "Steel" }
                    },
                    layers = new[]
                    {
                        new { kind = "ModalBody", timeSec = 0.30, durationSec = 0.15, gain = 0.2, freqStartHz = 880.0, decayMs = 60.0 }
                    }
                }
            }))
            {
                CheckCompanion(b1Doc.RootElement, wavB1, "AtomicRecipe", expectedTracks: 4);
                Check(!b1Doc.RootElement.GetProperty("isSilent").GetBoolean(), "Pattern B1 must not be silent.");
                Check(!b1Doc.RootElement.GetProperty("clipped").GetBoolean(), "Pattern B1 must not clip.");
                Check(b1Doc.RootElement.GetProperty("partRanges").GetArrayLength() == 3, "Pattern B1 expected 3 partRanges.");
                int expandedLayers = b1Doc.RootElement.GetProperty("expandedLayerCount").GetInt32();
                Check(expandedLayers == 7, $"Pattern B1 expected 7 expanded layers, got {expandedLayers}.");

                WavAudioData wav = WavDecoder.ReadWavFile(wavB1);
                AssertAudioHealthy(wav.Samples, wav.Channels, "MCP Pattern B1");
            }

            // Pattern B2: expand_action_parts -> decompose & fine-tune layers + extra primitive -> synthesize_recipe
            string wavB2 = Path.Combine(tempDir, "pattern_b2_decomposed_tuned.wav");
            List<Dictionary<string, object>> tunedLayers;
            using (var expDoc = CallTool(server, 6, "expand_action_parts", new
            {
                actionParts = new object[]
                {
                    new { partId = "pull_insert", timeSec = 0.0, materialA = "Steel", materialB = "HardPlastic" },
                    new { partId = "lock_toggle", timeSec = 0.20, materialA = "Steel", materialB = "Aluminum" }
                },
                layers = new object[]
                {
                    new { kind = "VortexTone", timeSec = 0.26, durationSec = 0.14, gain = 0.45, freqStartHz = 2100.0, freqEndHz = 950.0, q = 1.8, roughness = 0.7 }
                },
                recipeOptions = new { name = "b2_decomposed", sampleRate = 48000, channels = 2, seed = 77 }
            }))
            {
                Check(expDoc.RootElement.GetProperty("mode").GetString() == "expanded_assembly", "Expected expanded_assembly.");
                var recipeEl = expDoc.RootElement.GetProperty("recipe");
                var rawLayers = recipeEl.GetProperty("layers");
                Check(rawLayers.GetArrayLength() == 6, $"Expected 6 layers (3+2+1), got {rawLayers.GetArrayLength()}.");
                tunedLayers = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(rawLayers.GetRawText())!;
                // Fine-tune one decomposed layer directly
                tunedLayers[0]["roughness"] = 0.68;
                tunedLayers[3]["gain"] = 1.15;
            }

            using (var b2Doc = CallTool(server, 7, "synthesize_recipe", new
            {
                outputPath = wavB2,
                overwrite = true,
                recipe = new
                {
                    name = "b2_decomposed_tuned",
                    sampleRate = 48000,
                    channels = 2,
                    seed = 77,
                    layers = tunedLayers
                }
            }))
            {
                CheckCompanion(b2Doc.RootElement, wavB2, "AtomicRecipe");
                Check(!b2Doc.RootElement.GetProperty("isSilent").GetBoolean(), "Pattern B2 must not be silent.");
                Check(!b2Doc.RootElement.GetProperty("clipped").GetBoolean(), "Pattern B2 must not clip.");
                WavAudioData wav = WavDecoder.ReadWavFile(wavB2);
                AssertAudioHealthy(wav.Samples, wav.Channels, "MCP Pattern B2");
            }

            // Pattern C: From-scratch AtomicRecipe (no actionParts, full backwards compatibility)
            string wavC = Path.Combine(tempDir, "pattern_c_scratch.wav");
            using (var cDoc = CallTool(server, 8, "synthesize_recipe", new
            {
                outputPath = wavC,
                overwrite = true,
                recipe = new
                {
                    name = "c_from_scratch",
                    sampleRate = 48000,
                    channels = 2,
                    seed = 303,
                    layers = new object[]
                    {
                        new { kind = "BubbleChirp", timeSec = 0.0, durationSec = 0.12, gain = 0.75, freqStartHz = 520.0, freqEndHz = 1850.0, q = 6.0 },
                        new { kind = "ModalBody", timeSec = 0.03, durationSec = 0.35, gain = 0.65, freqStartHz = 880.0, decayMs = 110.0, inharmonicity = 0.72 }
                    }
                }
            }))
            {
                CheckCompanion(cDoc.RootElement, wavC, "AtomicRecipe");
                Check(!cDoc.RootElement.GetProperty("isSilent").GetBoolean(), "Pattern C must not be silent.");
                Check(!cDoc.RootElement.GetProperty("clipped").GetBoolean(), "Pattern C must not clip.");
                WavAudioData wav = WavDecoder.ReadWavFile(wavC);
                AssertAudioHealthy(wav.Samples, wav.Channels, "MCP Pattern C");
            }

            // Verify analyze_audio passive measurement works on Pattern B1 WAV
            using (var anDoc = CallTool(server, 9, "analyze_audio", new { inputPath = wavB1 }))
            {
                var safety = anDoc.RootElement.GetProperty("report").GetProperty("safety");
                Check(!safety.GetProperty("isSilent").GetBoolean(), "analyze_audio reported silent for Pattern B1.");
                Check(!safety.GetProperty("clipped").GetBoolean(), "analyze_audio reported clipped for Pattern B1.");
            }

            CheckMaterialCompanions(server, tempDir);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void CheckCompanion(JsonElement entry, string wavPath, string phenomenon,
        int expectedTracks = 0, int? expectedSeed = null)
    {
        string path = Path.ChangeExtension(wavPath, ".physse");
        Check(File.Exists(wavPath), $"Missing WAV: {wavPath}");
        Check(entry.GetProperty("physsePath").GetString() == path, $"Incorrect physsePath for {wavPath}.");
        Check(File.Exists(path), $"Missing companion: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        Check(root.GetProperty("Phenomenon").GetString() == phenomenon, $"Expected Phenomenon={phenomenon} in {path}.");
        bool hasTracks = root.TryGetProperty("actionPartTracks", out var tracks);
        Check(expectedTracks == 0 ? !hasTracks : hasTracks && tracks.GetArrayLength() == expectedTracks,
            $"Unexpected actionPartTracks in {path}, expected {expectedTracks} tracks.");
        if (expectedSeed.HasValue)
            Check(root.GetProperty("Simulation").GetProperty("Seed").GetInt32() == expectedSeed.Value,
                $"Incorrect per-file seed in {path}.");
    }

    private static void CheckWavOnly(JsonElement entry, string wavPath)
    {
        Check(File.Exists(wavPath), $"Missing WAV: {wavPath}");
        Check(entry.GetProperty("physsePath").ValueKind == JsonValueKind.Null, $"Expected null physsePath for {wavPath}.");
        Check(!File.Exists(Path.ChangeExtension(wavPath, ".physse")), $"Unexpected companion for {wavPath}.");
    }

    private static void CheckMaterialCompanions(McpStdioServer server, string outputDir)
    {
        var scene = new
        {
            simulation = new { seed = 100, durationSec = 1.0, enableAmbientScatter = false },
            export = new { sampleRate = 24000, batchVelocitySteps = 2, batchVariationsPerStep = 1 }
        };

        void CheckFiles(int id, object arguments, string mode, params int[] seeds)
        {
            using var doc = CallTool(server, id, "generate_material", arguments);
            var root = doc.RootElement;
            var files = root.GetProperty("files");
            Check(root.GetProperty("mode").GetString() == mode && files.GetArrayLength() == seeds.Length,
                $"Unexpected generate_material response for {mode}.");
            for (int i = 0; i < seeds.Length; i++)
            {
                var file = files[i];
                string wav = file.GetProperty("path").GetString()!;
                CheckCompanion(file, wav, "ContactFluid", expectedSeed: seeds[i]);
                if (seeds.Length == 1)
                    Check(root.GetProperty("physsePath").GetString() == Path.ChangeExtension(wav, ".physse"),
                        $"Incorrect top-level physsePath for {mode}.");
            }
        }

        CheckFiles(12, new { phenomenon = "contact_fluid", scene, outputPath = Path.Combine(outputDir, "single.wav") },
            "single", 100);
        CheckFiles(13, new
        {
            phenomenon = "contact_fluid", scene, outputPath = Path.Combine(outputDir, "ambient.wav"),
            ambientLayers = new[] { new { weight = 1.0 }, new { weight = 0.5 } }, includeDetails = true
        }, "ambient_multilayer", 100);
        CheckFiles(14, new
        {
            phenomenon = "contact_fluid", scene, outputDir, fileNamePrefix = "varied",
            variations = new { count = 2, seedStart = 200 }, writePhysse = true
        }, "variations", 200, 279);
        CheckFiles(15, new
        {
            phenomenon = "contact_fluid", scene, outputDir, fileNamePrefix = "batch",
            velocityBatch = true, includeDetails = true
        }, "velocity_batch", 100, 413);

        string outputPath = Path.Combine(outputDir, "material_wav_only.wav");
        using var wavOnly = CallTool(server, 16, "generate_material",
            new { phenomenon = "contact_fluid", scene, outputPath, writePhysse = false });
        CheckWavOnly(wavOnly.RootElement.GetProperty("files")[0], outputPath);
        Check(wavOnly.RootElement.GetProperty("physsePath").ValueKind == JsonValueKind.Null,
            "Expected null top-level physsePath when writePhysse is false.");
    }

    private static void CheckRepeatTempoAndMcpIcons(McpStdioServer server)
    {
        var state = new PhysSESceneState
        {
            Phenomenon = PhenomenonId.CompoundAction,
            Simulation = { DurationSec = 3.0f },
            ContinuousDurationSec = 3.0f,
            Export = { TrimSilence = false, SampleRate = 48000, UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry }
        };
        var action = state.CompoundAction;
        float Estimate(float tempo, int repeats)
        {
            action.TempoScale = tempo;
            action.RepeatCount = repeats;
            return CompoundActionSynthesizer.EstimateDurationSec(action);
        }

        float LastChopEnergy(float tempo)
        {
            var audio = PhysSEEngine.Render(state);
            int rate = audio.SampleRate * audio.Channels;
            float fourth = 0.02f + 3 * 0.34f / tempo;
            int last = Array.FindLastIndex(audio.Samples, s => Math.Abs(s) > 0.01f);
            Check(audio.Samples.Skip((int)((fourth - 0.04f) * rate)).Take((int)(0.12f * rate))
                .Any(s => Math.Abs(s) > 0.01f), $"Missing fourth chop at tempo {tempo}.");
            return (float)last / rate;
        }

        action.ActionType = CompoundActionKind.VegetableChop;
        float normal = Estimate(1f, 4);
        float normalEnd = LastChopEnergy(1f);
        float fast = Estimate(2f, 4);
        float fastEnd = LastChopEnergy(2f);
        Check(normal > 0 && Math.Abs(fast / normal - 0.5f) < 0.05f,
            $"VegetableChop tempo estimates: {normal}s vs {fast}s.");
        Check(normalEnd - fastEnd > 0.3f, $"VegetableChop last energy: {normalEnd}s vs {fastEnd}s.");

        float CheckChops(int count)
        {
            float duration = Estimate(1f, count);
            var audio = PhysSEEngine.Render(state);
            AssertAudioHealthy(audio.Samples, audio.Channels, $"VegetableChop x{count}");
            return duration;
        }
        float two = CheckChops(2);
        float six = CheckChops(6);
        Check(six > 2 * two, $"VegetableChop repeat estimates: {two}s vs {six}s.");

        action.ActionType = CompoundActionKind.PageFlip;
        float one = Estimate(1f, 1);
        float four = Estimate(1f, 4);
        float fastFour = Estimate(2f, 4);
        Check(one > 0 && four > 2 * one && Math.Abs(fastFour / four - 0.5f) < 0.05f,
            $"PageFlip estimates: one={one}s, four={four}s, fast four={fastFour}s.");

        using var init = SendRpc(server, new { jsonrpc = "2.0", id = 1001, method = "initialize",
            @params = new { protocolVersion = "2024-11-05" } });
        var icons = init.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("icons");
        Check(icons.ValueKind == JsonValueKind.Array && icons.GetArrayLength() > 0, "Missing MCP icons.");
        var icon = icons[0];
        const string prefix = "data:image/png;base64,";
        string src = icon.GetProperty("src").GetString() ?? "";
        Check(icon.GetProperty("mimeType").GetString() == "image/png" &&
            src.StartsWith(prefix, StringComparison.Ordinal) &&
            Convert.FromBase64String(src.Substring(prefix.Length)).Length > 0 &&
            icon.GetProperty("sizes").EnumerateArray().Any(size => size.GetString() == "64x64"),
            "Expected a base64 PNG MCP icon with size 64x64.");
    }

    private static void CheckVegetableChopStemSync()
    {
        var state = new PhysSESceneState
        {
            Phenomenon = PhenomenonId.CompoundAction,
            CompoundAction = { ActionType = CompoundActionKind.VegetableChop },
            ContinuousDurationSec = 3.0f,
            Export = { TrimSilence = false, SampleRate = 48000, UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry }
        };
        var single = PhysSEEngine.Render(state);
        var stems = PhysSEEngine.RenderStems(state);
        Check(stems.Count >= 2, "VegetableChop must expand into cut and board stems.");
        float stemsMaxEnd = stems.Max(s => s.StartOffsetSec + s.Render.DurationSec);
        Check(Math.Abs(single.DurationSec - 3.0f) <= 0.02f && Math.Abs(stemsMaxEnd - 3.0f) <= 0.02f
            && Math.Abs(stemsMaxEnd - single.DurationSec) <= 0.02f,
            $"VegetableChop duration mismatch: single={single.DurationSec:F4}s, stems={stemsMaxEnd:F4}s.");

        int rate = single.SampleRate;
        Check(single.Channels == 1 && stems.All(s => s.Render.Channels == 1 && s.Render.SampleRate == rate),
            "VegetableChop needs matching mono buffers.");
        int StartFrame(RenderedStem stem) => (int)Math.Round(stem.StartOffsetSec * rate);
        var mix = new float[stems.Max(s => StartFrame(s) + s.Render.Samples.Length)];
        foreach (var stem in stems)
        {
            int start = StartFrame(stem);
            for (int i = 0; i < stem.Render.Samples.Length; i++)
                mix[start + i] += stem.Render.Samples[i];
        }

        // The single render's soft limiter can give several oscillations the same peak magnitude.
        int rmsFrames = rate * 5 / 1000;
        int maxLag = rate * 20 / 1000;
        int RmsPeakFrame(float[] samples, int start, int end, int cut)
        {
            // Fixed-length windows have the same peak for RMS and sum of squares.
            double energy = 0, peakEnergy = 0;
            float maxAmplitude = 0;
            int peak = start;
            for (int i = start; i < end; i++)
            {
                maxAmplitude = Math.Max(maxAmplitude, Math.Abs(samples[i]));
                energy += (double)samples[i] * samples[i];
                if (i >= start + rmsFrames)
                    energy -= (double)samples[i - rmsFrames] * samples[i - rmsFrames];
                if (i >= start + rmsFrames - 1 && energy > peakEnergy)
                {
                    peakEnergy = energy;
                    peak = i + 1 - rmsFrames / 2;
                }
            }
            Check(maxAmplitude > 0.01f, $"Missing VegetableChop cut {cut + 1}.");
            return peak;
        }

        int CorrelationPeakLag(int start, int end)
        {
            double best = double.NegativeInfinity;
            int bestLag = 0;
            for (int lag = -maxLag; lag <= maxLag; lag++)
            {
                // Compare only the overlap inside this cut. Positive lag means the stems are late.
                int first = Math.Max(start, start - lag);
                int last = Math.Min(end, end - lag);
                double xy = 0, xx = 0, yy = 0;
                for (int i = first; i < last; i++)
                {
                    double x = single.Samples[i], y = mix[i + lag];
                    xy += x * y;
                    xx += x * x;
                    yy += y * y;
                }
                if (xx == 0 || yy == 0) continue;
                double correlation = xy / Math.Sqrt(xx * yy);
                if (correlation > best)
                {
                    best = correlation;
                    bestLag = lag;
                }
            }
            Check(double.IsFinite(best), "VegetableChop correlation is undefined.");
            return bestLag;
        }

        // Center each window on its nominal cut so jitter cannot split an event across windows.
        int interval = (int)Math.Round(Math.Min(0.34f, Math.Max(0.12f, single.DurationSec - 0.08f) / 4f) * rate);
        for (int cut = 0; cut < 4; cut++)
        {
            int center = (int)Math.Round(0.02f * rate) + cut * interval;
            int start = Math.Max(0, center - interval / 2);
            int end = Math.Min(Math.Min(single.Samples.Length, mix.Length), center + interval / 2);
            int original = RmsPeakFrame(single.Samples, start, end, cut);
            int expanded = RmsPeakFrame(mix, start, end, cut);
            int lag = CorrelationPeakLag(start, end);
            Check(Math.Abs(lag) * 1000 <= rate && Math.Abs(expanded - original) * 1000 <= rate,
                $"VegetableChop cut {cut + 1}: correlation lag={1000.0 * lag / rate:F3}ms, " +
                $"5ms RMS peaks: single={1000.0 * original / rate:F3}ms, stems={1000.0 * expanded / rate:F3}ms.");
        }
    }

    private static JsonDocument SendRpc(McpStdioServer server, object payload)
    {
        string req = JsonSerializer.Serialize(payload);
        string? resp = server.ProcessLine(req);
        Check(!string.IsNullOrWhiteSpace(resp), "MCP server returned empty response.");
        var doc = JsonDocument.Parse(resp!);
        Check(!doc.RootElement.TryGetProperty("error", out var err),
            $"MCP RPC error: {(doc.RootElement.TryGetProperty("error", out var e) ? e.GetRawText() : "")}");
        return doc;
    }

    private static JsonDocument CallTool(McpStdioServer server, int id, string toolName, object arguments)
    {
        using var rpcDoc = SendRpc(server, new
        {
            jsonrpc = "2.0",
            id,
            method = "tools/call",
            @params = new { name = toolName, arguments }
        });
        var result = rpcDoc.RootElement.GetProperty("result");
        bool isError = result.TryGetProperty("isError", out var ie) && ie.GetBoolean();
        string text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? "";
        Check(!isError, $"Tool '{toolName}' returned error: {text}");
        return JsonDocument.Parse(text);
    }

    private static void AssertAudioHealthy(float[] samples, int channels, string label)
    {
        Check(samples != null && samples.Length >= 64, $"{label}: buffer too short.");
        int ch = Math.Max(1, channels);
        float peak = 0f;
        float maxJump = 0f;
        int clipped = 0;
        int largeJumps = 0;
        float[] prev = new float[ch];
        for (int i = 0; i < samples!.Length; i++)
        {
            float s = samples[i];
            Check(float.IsFinite(s), $"{label}: non-finite sample at {i}.");
            float a = Math.Abs(s);
            if (a > peak) peak = a;
            if (a >= 0.999f) clipped++;
            int c = i % ch;
            float jump = Math.Abs(s - prev[c]);
            if (jump > maxJump) maxJump = jump;
            if (jump > 0.25f) largeJumps++;
            prev[c] = s;
        }
        Console.WriteLine($"  [{label}] peak={peak:F4} maxJump={maxJump:F4} jumps>0.25={largeJumps} clipped={clipped}");
        Check(peak > 0.01f, $"{label}: audio is silent (peak={peak:F6}).");
        Check(clipped == 0, $"{label}: clipped samples = {clipped} (peak={peak:F4}).");
        // Verify no full-scale discontinuous pop/inversion (|delta| >= 1.2)
        Check(maxJump < 1.20f, $"{label}: discontinuous sample jump detected (maxJump={maxJump:F4}).");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
