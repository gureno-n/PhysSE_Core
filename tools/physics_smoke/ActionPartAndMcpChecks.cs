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
        CheckZeroBiasAcrossCatalogAndMcpDefinitions();
        CheckMcpThreePatternsEndToEnd();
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

            // Pattern B1: Direct actionParts composition + layerOverrides + returnExpandedRecipe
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
                    }
                }
            }))
            {
                Check(File.Exists(wavB1), "Pattern B1 WAV file was not written.");
                Check(!b1Doc.RootElement.GetProperty("isSilent").GetBoolean(), "Pattern B1 must not be silent.");
                Check(!b1Doc.RootElement.GetProperty("clipped").GetBoolean(), "Pattern B1 must not clip.");
                Check(b1Doc.RootElement.GetProperty("partRanges").GetArrayLength() == 3, "Pattern B1 expected 3 partRanges.");
                int expandedLayers = b1Doc.RootElement.GetProperty("expandedLayerCount").GetInt32();
                Check(expandedLayers == 6, $"Pattern B1 expected 6 expanded layers, got {expandedLayers}.");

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
                Check(File.Exists(wavB2), "Pattern B2 WAV file was not written.");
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
                Check(File.Exists(wavC), "Pattern C WAV file was not written.");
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
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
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
