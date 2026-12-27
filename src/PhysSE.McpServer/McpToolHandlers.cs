using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using PhysSE.Core;

namespace PhysSE.McpServer
{
    public sealed class McpToolHandlers
    {
        public const int MaxVariationCount = 8;
        public const int MaxVelocityBatchFiles = 12;
        public const int MaxOperationsPerCall = 32;
        public const int MaxTimelineSources = 64;
        public const int MaxTimelineEvents = 512;
        public const int MaxScatterTracks = 16;
        public const int MaxScatterEventsPerTrack = 6000;
        public const int MaxAnalyzeSegments = 40;
        public const long MaxTotalInputPcmBytes = 256L * 1024L * 1024L; // 256 MiB across all sources in one MCP call

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly PresetLocator _presetLocator;
        private readonly string _defaultOutputDir;
        private readonly PathGuard _pathGuard;

        public McpToolHandlers(PresetLocator presetLocator, string? defaultOutputDir = null, string? allowedOutputRoot = null)
        {
            _presetLocator = presetLocator ?? throw new ArgumentNullException(nameof(presetLocator));
            _defaultOutputDir = !string.IsNullOrWhiteSpace(defaultOutputDir)
                ? Path.GetFullPath(defaultOutputDir)
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "PhysSoundEngine",
                    "Exports",
                    "MCP");
            _pathGuard = new PathGuard(_defaultOutputDir, allowedOutputRoot, defaultAllowOverwrite: false);
        }

        private static bool ReadOverwriteFlag(JsonElement args)
        {
            return JsonCodec.TryGetProp(args, "overwrite", out var ovEl) && ovEl.ValueKind == JsonValueKind.True;
        }

        private static bool ReadWritePhysseFlag(JsonElement args)
            => !JsonCodec.TryGetProp(args, "writePhysse", out var flag) || flag.ValueKind != JsonValueKind.False;

        private static string BuildCompanionPhyssePath(string wavPath)
            => Path.ChangeExtension(wavPath, ".physse");

        // McpResultOptions omits CLR nulls. Preserve an explicit JSON null on opt-out.
        private static object PhyssePathForResponse(string? path)
            => path is null ? JsonSerializer.SerializeToElement<string?>(null) : path;

        public object Dispatch(string toolName, JsonElement args)
        {
            return toolName switch
            {
                "inspect_capabilities" => HandleInspectCapabilities(args),
                "generate_material" => HandleGenerateMaterial(args),
                "process_audio" => HandleProcessAudio(args),
                "mix_timeline" => HandleMixTimeline(args),
                "expand_action_parts" => HandleExpandActionParts(args),
                "synthesize_recipe" => HandleSynthesizeRecipe(args),
                "synthesize_inverse" => HandleSynthesizeInverse(args),
                "analyze_audio" => HandleAnalyzeAudio(args),
                _ => throw new ArgumentException($"Unknown tool name: '{toolName}'")
            };
        }

        public object HandleInspectCapabilities(JsonElement args)
        {
            bool includePresets = !JsonCodec.TryGetProp(args, "includePresets", out var ipEl) || ipEl.ValueKind != JsonValueKind.False;
            bool includeMaterials = !JsonCodec.TryGetProp(args, "includeMaterials", out var imEl) || imEl.ValueKind != JsonValueKind.False;
            bool includeSchemas = !JsonCodec.TryGetProp(args, "includeSchemas", out var isEl) || isEl.ValueKind != JsonValueKind.False;
            bool includeActionParts = !JsonCodec.TryGetProp(args, "includeActionParts", out var iapEl) || iapEl.ValueKind != JsonValueKind.False;
            bool includeActionPartLayers = JsonCodec.TryGetProp(args, "includeActionPartLayers", out var iaplEl) && iaplEl.ValueKind == JsonValueKind.True;
            string? presetFilter = JsonCodec.TryGetProp(args, "presetFilter", out var pfEl) && pfEl.ValueKind == JsonValueKind.String
                ? pfEl.GetString()
                : null;
            string? actionPartFilter = JsonCodec.TryGetProp(args, "actionPartFilter", out var apfEl) && apfEl.ValueKind == JsonValueKind.String
                ? apfEl.GetString()
                : null;

            List<object>? materials = null;
            if (includeMaterials)
            {
                materials = new List<object>();
                foreach (var m in MaterialLibrary.All)
                {
                    materials.Add(new
                    {
                        id = m.Id.ToString(),
                        category = m.Category.ToString(),
                        displayNameJa = m.DisplayNameJa,
                        summaryJa = m.SummaryJa,
                        isLiquid = m.IsLiquid,
                        canBrittleFracture = m.CanBrittleFracture,
                        youngsModulusGpa = m.YoungsModulusGpa,
                        densityKgM3 = m.DensityKgM3,
                        baseFrequencyHz = m.BaseFrequencyHz,
                        baseDamping = m.BaseDamping,
                        brittleness = m.Brittleness,
                        restitution = m.Restitution,
                        defaults = new
                        {
                            hardness = m.DefaultHardness,
                            resonance = m.DefaultResonance,
                            roughness = m.DefaultRoughness,
                            unevenness = m.DefaultUnevenness
                        },
                        softPorousProperties = new
                        {
                            porosity = m.Porosity,
                            viscoelasticLoss = m.ViscoelasticLoss,
                            granularity = m.Granularity
                        }
                    });
                }
            }

            List<object>? presets = null;
            if (includePresets)
            {
                presets = new List<object>();
                foreach (var p in _presetLocator.LoadAllPresets())
                {
                    if (!string.IsNullOrWhiteSpace(presetFilter)
                        && !p.Name.Contains(presetFilter, StringComparison.OrdinalIgnoreCase)
                        && !p.FileName.Contains(presetFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    presets.Add(new
                    {
                        id = p.Index,
                        index = p.Index,
                        fileName = p.FileName,
                        name = p.Name,
                        descriptionJa = p.DescriptionJa,
                        summary = new
                        {
                            bodyAMaterial = p.State.BodyA.Material.ToString(),
                            bodyAShape = p.State.BodyA.Shape.ToString(),
                            bodyASizeM = p.State.BodyA.Size,
                            bodyBMaterial = p.State.BodyB.Material.ToString(),
                            bodyBShape = p.State.BodyB.Shape.ToString(),
                            bodyBSizeM = p.State.BodyB.Size,
                            enableImpact = p.State.Simulation.EnableImpact,
                            enableFriction = p.State.Simulation.EnableFriction,
                            enableDebrisOrSplash = p.State.Simulation.EnableDebrisOrSplash,
                            enableFloor = p.State.Room.EnableFloor,
                            floorMaterial = p.State.Room.FloorMaterial.ToString(),
                            enableReverb = p.State.Room.EnableReverb
                        }
                    });
                }
            }

            object? schemasInfo = includeSchemas
                ? new
                {
                    sizeRangeM = new { min = 0.001f, max = 3.0f, note = "1mm (0.001m)〜3.0m まで連続指定可能。body.sizeMm や 3軸個別サイズ (sizeX/sizeY/sizeZ, sizeXMm/sizeYMm/sizeZMm, sizeMm3, sizeM3) も利用可能" },
                    speedRangeMs = new { min = 0.0f, max = 450.0f },
                    waterDepthRangeM = new { min = 0.001f, max = 3.0f, note = "1mm〜25mm (0.001〜0.025m) は薄い水膜・極浅水たまり（飛沫シート＋微細破砕主体）、0.03m+ は深い水たまり・池" },
                    continuousDurationRangeSec = new { min = 0.05f, max = 120.0f, unit = "s" },
                    cavityRanges = new
                    {
                        lengthM = new { min = 0.0f, max = 5.0f, bypassThresholdM = 0.002f, unit = "m" },
                        damping = new { min = 0.0f, max = 1.0f },
                        apertureBrightness = new { min = 0.0f, max = 1.0f },
                        wetMix = new { min = 0.0f, max = 1.0f }
                    },
                    combustionRanges = new
                    {
                        releaseEnergyJ = new { min = 0.1f, max = 1000000.0f, unit = "J" },
                        pulseRateStartHz = new { min = 0.0f, max = 300.0f, unit = "Hz" },
                        pulseRateEndHz = new { min = 0.0f, max = 300.0f, unit = "Hz" },
                        regularity = new { min = 0.0f, max = 1.0f },
                        expansionMs = new { min = 0.5f, max = 500.0f, unit = "ms" },
                        turbulenceMix = new { min = 0.0f, max = 1.0f }
                    },
                    airWindRanges = new
                    {
                        windSpeedStartMs = new { min = 0.5f, max = 100.0f, unit = "m/s" },
                        windSpeedEndMs = new { min = 0.5f, max = 100.0f, unit = "m/s" },
                        obstacleSizeMm = new { min = 1.0f, max = 5000.0f, unit = "mm" },
                        turbulence = new { min = 0.0f, max = 1.0f },
                        leafRustleMix = new { min = 0.0f, max = 1.0f, defaultValue = 0f },
                        leafSizeMm = new { min = 8.0f, max = 250.0f, defaultValue = 65f, unit = "mm" },
                        leafDensity = new { min = 0.0f, max = 1.0f, defaultValue = 0.55f }
                    },
                    flowingWaterRanges = new
                    {
                        flowSpeedMs = new { min = 0f, max = 8f, defaultValue = 0.85f, unit = "m/s" },
                        waterDepthM = new { min = 0.002f, max = 3f, defaultValue = 0.12f, unit = "m" },
                        slopeDeg = new { min = 0f, max = 45f, defaultValue = 4f, unit = "degrees" },
                        bedRoughnessM = new { min = 0f, max = 0.5f, defaultValue = 0.025f, unit = "m" },
                        aeration = new { min = 0f, max = 1f, defaultValue = 0.35f }
                    },
                    processAudioOperations = Enum.GetNames(typeof(AudioOpType)),
                    scatterModes = new[] { "Poisson", "GranularLoop" },
                    supportedBitDepths = new[] { 16, 24, 32 },
                    supportedSampleRates = new { min = 22050, max = 96000, defaultRate = 48000 },
                    parameterSpecs = new
                    {
                        presetSuppressionLock = "resonanceSuppression および bubbleToneSuppression は各プリセット／素材組み合わせ固有の調整値で自動固定されます。",
                        ambientScatter = "連続環境音（雨・砂利など）は generate_material の simulation.enableAmbientScatter=true（単一素材）または ambientLayers（複数プリセット／素材合成）を使用します（DenseBed は内部バランスで自動適用）。",
                        sizeAndAxis = "sizeMm/sizeM は均等サイズ、sizeMm3/sizeXMm/sizeYMm/sizeZMm は 3 軸個別サイズ。",
                        waterDepth = "waterDepth [m] は Water / WaterPool 用の水深（0.001-0.025m で浅水膜・浅水たまり、0.03m+ で深水）。",
                        floorSurface = "room.enableFloor=true のとき y=0 に room.floorMaterial（既定: Concrete）の物理床を配置。",
                        collisionAim = "scene.aimAtBodyB=true を指定すると bodyA の速度ベクトルを bodyB 方向へ向ける。",
                        strictContacts = "simulation.strictContacts=true は形状に基づく最初の接触のみを計算します。aimAtBodyB は併用できません。",
                        spatializeEmissions = "simulation.spatializeEmissions=true は接触音イベントの位置を立体音響処理に使用します。",
                        plateResonance = "bodyA/bodyB.plateResonance は薄い長方形板の共鳴モデルです。shape=Plate、非液体素材、X/Y/Z 寸法の明示が必要です。",
                        usagePreset = "export.usagePreset=VRChatSpatialMonoDry は room.enableReverb=false / microphone.stereoWidth=0 を適用。ステレオ・リバーブ付き出力は StandaloneStereoWet または Custom。"
                    },
                    mcpLimits = new
                    {
                        maxVariationCount = MaxVariationCount,
                        maxVelocityBatchFiles = MaxVelocityBatchFiles,
                        maxOperationsPerCall = MaxOperationsPerCall,
                        maxTimelineSources = MaxTimelineSources,
                        maxTimelineEvents = MaxTimelineEvents,
                        maxScatterTracks = MaxScatterTracks,
                        maxScatterEventsPerTrack = MaxScatterEventsPerTrack,
                        maxAnalyzeSegments = MaxAnalyzeSegments
                    },
                    mixTimeline = new
                    {
                        eventKeys = AllowedEventKeysList,
                        scatterTrackKeys = AllowedScatterTrackKeysList,
                        spatialReverbKeys = AllowedSpatialReverbKeysList,
                        operationKeys = AllowedOperationKeysList,
                        gainAndDistanceNote = "scatterTracks support discrete Poisson and GranularLoop modes. Use 'gainDbRange' [min, max]; 'distanceRangeM' applies physical attenuation and distance air LPF automatically. For continuous DenseBed ambient textures, use generate_material with enableAmbientScatter:true or ambientLayers."
                    },
                    actionParts = new
                    {
                        categories = new[]
                        {
                            new { id = ActionPartCatalog.GetCategoryId(ActionPartCategory.SlideFriction), labelJa = ActionPartCatalog.GetCategoryLabelJa(ActionPartCategory.SlideFriction), labelEn = ActionPartCatalog.GetCategoryLabelEn(ActionPartCategory.SlideFriction) },
                            new { id = ActionPartCatalog.GetCategoryId(ActionPartCategory.LockSwitch), labelJa = ActionPartCatalog.GetCategoryLabelJa(ActionPartCategory.LockSwitch), labelEn = ActionPartCatalog.GetCategoryLabelEn(ActionPartCategory.LockSwitch) },
                            new { id = ActionPartCatalog.GetCategoryId(ActionPartCategory.RotateGear), labelJa = ActionPartCatalog.GetCategoryLabelJa(ActionPartCategory.RotateGear), labelEn = ActionPartCatalog.GetCategoryLabelEn(ActionPartCategory.RotateGear) },
                            new { id = ActionPartCatalog.GetCategoryId(ActionPartCategory.SpringImpact), labelJa = ActionPartCatalog.GetCategoryLabelJa(ActionPartCategory.SpringImpact), labelEn = ActionPartCatalog.GetCategoryLabelEn(ActionPartCategory.SpringImpact) },
                            new { id = ActionPartCatalog.GetCategoryId(ActionPartCategory.AirDrive), labelJa = ActionPartCatalog.GetCategoryLabelJa(ActionPartCategory.AirDrive), labelEn = ActionPartCatalog.GetCategoryLabelEn(ActionPartCategory.AirDrive) }
                        },
                        parameterRanges = new
                        {
                            timeSec = new { min = 0f, max = 30f, unit = "s" },
                            gain = new { min = 0f, max = 3f },
                            pan = new { min = -1f, max = 1f },
                            tempoScale = new { min = 0.25f, max = 4.0f },
                            forceScale = new { min = 0.2f, max = 2.5f },
                            tightness = new { min = 0f, max = 1f }
                        },
                        workflowNote = "Use expand_action_parts to inspect default primitive layers or decompose actionParts into editable AtomicRecipe layers, and synthesize_recipe to render from actionParts, atomic layers, sliderMotion, or any combination."
                    }
                }
                : null;

            List<object>? actionPartsList = null;
            if (includeActionParts)
            {
                actionPartsList = BuildActionPartsCatalogView(
                    categoryFilter: null,
                    substringFilter: actionPartFilter,
                    includeLayers: includeActionPartLayers,
                    compact: !includeActionPartLayers,
                    matA: MaterialId.Steel,
                    shapeA: ShapeKind.Box,
                    matB: MaterialId.Aluminum,
                    shapeB: ShapeKind.Box,
                    tempoScale: 1.0f,
                    forceScale: 1.0f,
                    tightness: 0.5f);
            }

            var phenomenaList = new List<object>(PhysSEEngine.PhenomenaCatalog.Count);
            for (int i = 0; i < PhysSEEngine.PhenomenaCatalog.Count; i++)
            {
                var d = PhysSEEngine.PhenomenaCatalog[i];
                phenomenaList.Add(new
                {
                    id = d.SnakeCaseId,
                    status = d.Status,
                    supportsGenerateMaterial = d.SupportsGenerateMaterial,
                    description = d.Description
                });
            }

            return new
            {
                server = "PhysSE.McpServer",
                version = McpStdioServer.GetServerVersion(),
                coreEngine = "PhysSE.Core (Pure C#, no Unity dependency)",
                presetsSource = string.IsNullOrEmpty(_presetLocator.ActivePresetsDirectory) ? "builtin" : "external",
                shapes = Enum.GetNames(typeof(ShapeKind)),
                interactionModes = Enum.GetNames(typeof(InteractionMode)),
                usagePresets = Enum.GetNames(typeof(ExportUsagePreset)),
                phenomena = phenomenaList,
                futurePhenomena = phenomenaList,
                materials,
                presets,
                actionParts = actionPartsList,
                schemas = schemasInfo
            };
        }

        public object HandleGenerateMaterial(JsonElement args)
        {
            PhenomenonId? topLevelPhenomenon = null;
            if (JsonCodec.TryGetProp(args, "phenomenon", out var phEl) && phEl.ValueKind != JsonValueKind.Null)
            {
                if (!JsonCodec.TryParsePhenomenonId(phEl, out PhenomenonId parsedTop))
                {
                    throw new ArgumentException($"未対応の phenomenon です: '{phEl}'.");
                }
                topLevelPhenomenon = parsedTop;
            }

            string? basePreset = JsonCodec.TryGetProp(args, "basePreset", out var bpEl) && bpEl.ValueKind == JsonValueKind.String
                ? bpEl.GetString()
                : null;

            bool hadBasePreset = !string.IsNullOrWhiteSpace(basePreset);
            PhysSESceneState state = _presetLocator.ResolveBaseState(basePreset);
            if (topLevelPhenomenon.HasValue)
            {
                state.Phenomenon = topLevelPhenomenon.Value;
            }
            MaterialId origMatA = state.BodyA.Material;
            MaterialId origMatB = state.BodyB.Material;
            var warnings = new List<string>();

            if (JsonCodec.TryGetProp(args, "scene", out var scenePatch) && scenePatch.ValueKind == JsonValueKind.Object)
            {
                warnings.AddRange(JsonCodec.ApplyScenePatch(state, scenePatch));
            }

            ValidateSupportedPhenomenon(state.Phenomenon);

            if (state.Phenomenon == PhenomenonId.ContactFluid)
            {
                _presetLocator.ApplyPresetSuppressionForMaterialPair(state, hadBasePreset, origMatA, origMatB);
            }
            else
            {
                state.Simulation.EnableAmbientScatter = false;
            }

            string? prefix = JsonCodec.TryGetProp(args, "fileNamePrefix", out var fpEl) && fpEl.ValueKind == JsonValueKind.String
                ? fpEl.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(prefix))
                state.Export.FileNamePrefix = prefix!;

            string? saveSceneJsonPathRaw = JsonCodec.TryGetProp(args, "saveSceneJsonPath", out var saveJsonEl) && saveJsonEl.ValueKind == JsonValueKind.String
                ? saveJsonEl.GetString()
                : null;
            bool allowOverwrite = ReadOverwriteFlag(args);
            bool writePhysse = ReadWritePhysseFlag(args);

            (string Wav, string? Physse) PlanMaterialOutput(PathGuard.WritePlan plan, string role, string rawPath)
            {
                string wav = plan.AddOutput(role, rawPath, OutputFileKind.Wav);
                string? physse = writePhysse
                    ? plan.AddOutput($"{role}.physsePath", BuildCompanionPhyssePath(wav), OutputFileKind.Physse)
                    : null;
                return (wav, physse);
            }

            string? outputPath = JsonCodec.TryGetProp(args, "outputPath", out var opEl) && opEl.ValueKind == JsonValueKind.String
                ? opEl.GetString()
                : null;
            string? outputDir = JsonCodec.TryGetProp(args, "outputDir", out var odEl) && odEl.ValueKind == JsonValueKind.String
                ? odEl.GetString()
                : null;

            bool includeDetails = JsonCodec.TryGetProp(args, "includeDetails", out var idEl) && idEl.ValueKind == JsonValueKind.True;

            if (JsonCodec.TryGetProp(args, "ambientLayers", out var alEl) && alEl.ValueKind == JsonValueKind.Array && alEl.GetArrayLength() > 0)
            {
                if (state.Phenomenon != PhenomenonId.ContactFluid)
                {
                    throw new ArgumentException($"ambientLayers cannot be combined with phenomenon '{JsonCodec.ToPhenomenonSnakeCase(state.Phenomenon)}'.");
                }
                int layerCount = alEl.GetArrayLength();
                if (layerCount > 8)
                    throw new ArgumentException($"ambientLayers count ({layerCount}) exceeds maximum (8).");

                var layers = new List<AmbientScatterLayer>(layerCount);
                int lIdx = 0;
                foreach (var item in alEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException($"ambientLayers[{lIdx}] must be an object.");

                    string? layerBp = JsonCodec.TryGetProp(item, "basePreset", out var lbpEl) && lbpEl.ValueKind == JsonValueKind.String
                        ? lbpEl.GetString()
                        : null;
                    bool layerHadBp = !string.IsNullOrWhiteSpace(layerBp);
                    PhysSESceneState layerState = layerHadBp
                        ? _presetLocator.ResolveBaseState(layerBp)
                        : state.Clone();
                    MaterialId lOrigA = layerState.BodyA.Material;
                    MaterialId lOrigB = layerState.BodyB.Material;

                    if (JsonCodec.TryGetProp(item, "scene", out var lscEl) && lscEl.ValueKind == JsonValueKind.Object)
                    {
                        warnings.AddRange(JsonCodec.ApplyScenePatch(layerState, lscEl));
                    }
                    _presetLocator.ApplyPresetSuppressionForMaterialPair(layerState, layerHadBp || hadBasePreset, lOrigA, lOrigB);

                    var layer = new AmbientScatterLayer
                    {
                        State = layerState,
                        Weight = JsonCodec.TryGetProp(item, "weight", out var wEl) && JsonCodec.TryGetFloat(wEl, out float wVal) ? MathEx.Clamp(wVal, 0.01f, 100f) : 1.0f,
                        MinDistanceM = JsonCodec.TryGetProp(item, "minDistanceM", out var minDEl) && JsonCodec.TryGetFloat(minDEl, out float minD) ? minD : (float?)null,
                        MaxDistanceM = JsonCodec.TryGetProp(item, "maxDistanceM", out var maxDEl) && JsonCodec.TryGetFloat(maxDEl, out float maxD) ? maxD : (float?)null,
                        MinElevationDeg = JsonCodec.TryGetProp(item, "minElevationDeg", out var minEEl) && JsonCodec.TryGetFloat(minEEl, out float minE) ? minE : (float?)null,
                        MaxElevationDeg = JsonCodec.TryGetProp(item, "maxElevationDeg", out var maxEEl) && JsonCodec.TryGetFloat(maxEEl, out float maxE) ? maxE : (float?)null
                    };
                    layers.Add(layer);
                    lIdx++;
                }

                string ambientRawPath;
                if (!string.IsNullOrWhiteSpace(outputPath))
                {
                    ambientRawPath = outputPath!;
                }
                else
                {
                    string dir = _pathGuard.ResolveOutputDirectory(outputDir);
                    string safePrefix = SanitizeFileName(string.IsNullOrWhiteSpace(state.Export.FileNamePrefix) ? "PhysSE_Ambient" : state.Export.FileNamePrefix);
                    ambientRawPath = Path.Combine(dir, $"{safePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{state.Simulation.Seed}.wav");
                }

                var ambPlan = _pathGuard.CreatePlan();
                var (ambientPath, ambPhyssePath) = PlanMaterialOutput(ambPlan, "outputPath", ambientRawPath);
                string? ambSaveJson = !string.IsNullOrWhiteSpace(saveSceneJsonPathRaw)
                    ? ambPlan.AddOutput("saveSceneJsonPath", saveSceneJsonPathRaw!, OutputFileKind.Json)
                    : null;
                ambPlan.Validate(allowOverwrite);

                if (ambSaveJson != null)
                    JsonCodec.SaveSceneToFile(ambSaveJson, state);

                RenderResult ambRes = PhysSEEngine.RenderAmbientScatterMultiLayer(state, layers);
                WriteMaterialFiles(state, ambRes, ambientPath, ambPhyssePath);
                ComputeSignalHealth(ambRes.Samples, out bool ambSilent, out bool ambClipped);
                int ambImpactCount = ComputeImpactCount(state, ambRes);

                object ambEntry = !includeDetails
                    ? new
                    {
                        path = ambientPath,
                        physsePath = PhyssePathForResponse(ambPhyssePath),
                        durationSec = ambRes.DurationSec,
                        impactCount = ambImpactCount,
                        isSilent = ambSilent,
                        clipped = ambClipped
                    }
                    : new
                    {
                        path = ambientPath,
                        physsePath = PhyssePathForResponse(ambPhyssePath),
                        durationSec = ambRes.DurationSec,
                        impactCount = ambImpactCount,
                        isSilent = ambSilent,
                        clipped = ambClipped,
                        wasSoftLimited = ambRes.WasSoftLimited
                    };

                return new
                {
                    mode = "ambient_multilayer",
                    physsePath = PhyssePathForResponse(ambPhyssePath),
                    generatedCount = 1,
                    warnings = warnings.Count > 0 ? warnings : null,
                    files = new[] { ambEntry }
                };
            }

            bool velocityBatch = JsonCodec.TryGetProp(args, "velocityBatch", out var vbEl) && vbEl.ValueKind == JsonValueKind.True;
            if (velocityBatch)
            {
                if (state.Phenomenon != PhenomenonId.ContactFluid)
                {
                    throw new ArgumentException($"velocityBatch cannot be combined with phenomenon '{JsonCodec.ToPhenomenonSnakeCase(state.Phenomenon)}'.");
                }
                int steps = MathEx.Clamp(state.Export.BatchVelocitySteps, 1, 5);
                int varsPerStep = MathEx.Clamp(state.Export.BatchVariationsPerStep, 1, 8);
                if (steps * varsPerStep > MaxVelocityBatchFiles)
                {
                    varsPerStep = Math.Max(1, MaxVelocityBatchFiles / steps);
                    if (steps * varsPerStep > MaxVelocityBatchFiles)
                        steps = Math.Max(1, MaxVelocityBatchFiles / varsPerStep);
                    state.Export.BatchVelocitySteps = steps;
                    state.Export.BatchVariationsPerStep = varsPerStep;
                    warnings.Add($"velocityBatch file count exceeded maximum ({MaxVelocityBatchFiles}); clamped to {steps}x{varsPerStep}={steps * varsPerStep}.");
                }

                string batchDir = _pathGuard.ResolveOutputDirectory(outputDir);
                var batchPlan = _pathGuard.CreatePlan();
                string? batchSaveJson = !string.IsNullOrWhiteSpace(saveSceneJsonPathRaw)
                    ? batchPlan.AddOutput("saveSceneJsonPath", saveSceneJsonPathRaw!, OutputFileKind.Json)
                    : null;
                string batchPrefix = SanitizeFileName(string.IsNullOrWhiteSpace(state.Export.FileNamePrefix) ? "PhysSE" : state.Export.FileNamePrefix);
                var batchOutputs = new List<(string Wav, string? Physse)>(steps * varsPerStep);
                for (int step = 0; step < steps; step++)
                {
                    string tag = steps == 3 ? (step switch { 0 => "weak", 1 => "mid", _ => "strong" }) : $"v{step + 1}";
                    for (int variation = 0; variation < varsPerStep; variation++)
                    {
                        string rawPath = Path.Combine(batchDir, $"{batchPrefix}_{tag}_{variation + 1:00}.wav");
                        batchOutputs.Add(PlanMaterialOutput(batchPlan, $"velocityBatch[{batchOutputs.Count}]", rawPath));
                    }
                }
                batchPlan.Validate(allowOverwrite);
                if (batchSaveJson != null)
                    JsonCodec.SaveSceneToFile(batchSaveJson, state);

                var batchFiles = new List<object>(batchOutputs.Count);
                for (int i = 0; i < batchOutputs.Count; i++)
                {
                    var (wavPath, physsePath) = batchOutputs[i];
                    var variant = CreateVelocityBatchState(state, steps, i / varsPerStep, i % varsPerStep);
                    var result = PhysSEEngine.Render(variant);
                    int impactCount = ComputeImpactCount(variant, result);
                    WriteMaterialFiles(variant, result, wavPath, physsePath);
                    WavAudioData wav = WavDecoder.ReadWavFile(wavPath);
                    ComputeSignalHealth(wav.Samples, out bool isSilent, out bool clipped);
                    float onsetSec = 0f, peakTimeSec = 0f;
                    if (includeDetails)
                        AudioProcessor.MeasureTiming(wav.Samples, wav.Channels, wav.SampleRate, out onsetSec, out peakTimeSec);
                    batchFiles.Add(BuildVelocityBatchEntry(wav, impactCount, isSilent, clipped, onsetSec, peakTimeSec,
                        wavPath, physsePath, includeDetails));
                }
                return new
                {
                    mode = "velocity_batch",
                    outputDirectory = batchDir,
                    generatedCount = batchFiles.Count,
                    sharedSceneSummary = includeDetails ? BuildSharedSceneSummary(state) : null,
                    warnings = warnings.Count > 0 ? warnings : null,
                    files = batchFiles
                };
            }

            if (JsonCodec.TryGetProp(args, "variations", out var varEl) && varEl.ValueKind == JsonValueKind.Object)
            {
                int requestedCount = JsonCodec.TryGetProp(varEl, "count", out var cntEl) && cntEl.TryGetInt32(out int cVal)
                    ? cVal
                    : 1;
                int count = MathEx.Clamp(requestedCount, 1, MaxVariationCount);
                if (requestedCount > MaxVariationCount || requestedCount < 1)
                {
                    warnings.Add($"variations.count={requestedCount} clamped to allowed range [1..{MaxVariationCount}] -> {count}.");
                }
                int seedStart = JsonCodec.TryGetProp(varEl, "seedStart", out var ssEl) && ssEl.TryGetInt32(out int sVal)
                    ? sVal
                    : state.Simulation.Seed;

                var rng = new DeterministicRng(seedStart);
                var generated = new List<object>(count);
                string resolvedDir = ResolveTargetDirectory(outputPath, outputDir);
                string baseStem = !string.IsNullOrWhiteSpace(outputPath)
                    ? Path.GetFileNameWithoutExtension(outputPath)
                    : SanitizeFileName(string.IsNullOrWhiteSpace(state.Export.FileNamePrefix) ? "PhysSE" : state.Export.FileNamePrefix);

                var varPlan = _pathGuard.CreatePlan();
                var plannedOutFiles = new List<(string Wav, string? Physse)>(count);
                for (int i = 0; i < count; i++)
                {
                    string rawOutFile = (count == 1 && !string.IsNullOrWhiteSpace(outputPath))
                        ? outputPath!
                        : Path.Combine(resolvedDir, $"{baseStem}_{i + 1:00}.wav");
                    plannedOutFiles.Add(PlanMaterialOutput(varPlan, $"variations[{i}]", rawOutFile));
                }
                string? varSaveJson = !string.IsNullOrWhiteSpace(saveSceneJsonPathRaw)
                    ? varPlan.AddOutput("saveSceneJsonPath", saveSceneJsonPathRaw!, OutputFileKind.Json)
                    : null;
                varPlan.Validate(allowOverwrite);
                if (varSaveJson != null)
                    JsonCodec.SaveSceneToFile(varSaveJson, state);

                for (int i = 0; i < count; i++)
                {
                    PhysSESceneState st = state.Clone();
                    st.Simulation.Seed = seedStart + i * 79;

                    float? variedSizeA = null, variedSizeB = null, variedDepth = null, variedSpd = null;
                    float? variedHardA = null, variedResA = null, variedResB = null, variedDebris = null;

                    if (TryReadRange(varEl, "sizeARangeMm", out float minMmA, out float maxMmA))
                    {
                        float target = MathEx.Clamp(rng.Range(minMmA, maxMmA) * 0.001f, 0.001f, 3.0f);
                        st.BodyA.ScaleUniformlyTo(target);
                        variedSizeA = st.BodyA.GetEquivalentSize();
                    }
                    else if (TryReadRange(varEl, "sizeARangeM", out float minMA, out float maxMA))
                    {
                        float target = MathEx.Clamp(rng.Range(minMA, maxMA), 0.001f, 3.0f);
                        st.BodyA.ScaleUniformlyTo(target);
                        variedSizeA = st.BodyA.GetEquivalentSize();
                    }

                    if (TryReadRange(varEl, "sizeBRangeMm", out float minMmB, out float maxMmB))
                    {
                        float target = MathEx.Clamp(rng.Range(minMmB, maxMmB) * 0.001f, 0.001f, 3.0f);
                        st.BodyB.ScaleUniformlyTo(target);
                        variedSizeB = st.BodyB.GetEquivalentSize();
                    }
                    else if (TryReadRange(varEl, "sizeBRangeM", out float minMB, out float maxMB))
                    {
                        float target = MathEx.Clamp(rng.Range(minMB, maxMB), 0.001f, 3.0f);
                        st.BodyB.ScaleUniformlyTo(target);
                        variedSizeB = st.BodyB.GetEquivalentSize();
                    }

                    if (TryReadRange(varEl, "speedRangeMs", out float minSpd, out float maxSpd))
                    {
                        float spd = MathEx.Clamp(rng.Range(minSpd, maxSpd), 0.05f, 450f);
                        Vec3 dir = st.BodyA.Velocity.Length > 0.01f ? st.BodyA.Velocity.Normalized : Vec3.UnitX;
                        st.BodyA.Velocity = dir * spd;
                        variedSpd = spd;
                    }
                    if (TryReadRange(varEl, "hardnessARange", out float minH, out float maxH))
                        variedHardA = st.BodyA.Hardness = MathEx.Clamp01(rng.Range(minH, maxH));
                    if (TryReadRange(varEl, "resonanceARange", out float minRA, out float maxRA))
                        variedResA = st.BodyA.Resonance = MathEx.Clamp01(rng.Range(minRA, maxRA));
                    if (TryReadRange(varEl, "resonanceBRange", out float minRB, out float maxRB))
                        variedResB = st.BodyB.Resonance = MathEx.Clamp01(rng.Range(minRB, maxRB));
                    if (TryReadRange(varEl, "waterDepthRangeM", out float minWd, out float maxWd))
                        variedDepth = st.BodyB.WaterDepth = MathEx.Clamp(rng.Range(minWd, maxWd), 0.001f, 5.0f);
                    if (TryReadRange(varEl, "debrisAmountRange", out float minDb, out float maxDb))
                        variedDebris = st.Simulation.DebrisAmount = MathEx.Clamp01(rng.Range(minDb, maxDb));

                    var (outFile, physsePath) = plannedOutFiles[i];
                    generated.Add(RenderAndWriteFile(st, outFile, physsePath, compact: !includeDetails,
                        variedParams: includeDetails ? null : new
                        {
                            bodyASizeM = variedSizeA,
                            bodyBSizeM = variedSizeB,
                            bodyBWaterDepthM = variedDepth,
                            speedMs = variedSpd,
                            hardnessA = variedHardA,
                            resonanceA = variedResA,
                            resonanceB = variedResB,
                            debrisAmount = variedDebris
                        }, warnings: warnings));
                }

                return new
                {
                    mode = "variations",
                    outputDirectory = resolvedDir,
                    generatedCount = generated.Count,
                    sharedSceneSummary = includeDetails ? null : BuildSharedSceneSummary(state),
                    warnings = warnings.Count > 0 ? warnings : null,
                    files = generated
                };
            }

            string singleRawPath;
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                singleRawPath = outputPath!;
            }
            else
            {
                string dir = _pathGuard.ResolveOutputDirectory(outputDir);
                string safePrefix = SanitizeFileName(string.IsNullOrWhiteSpace(state.Export.FileNamePrefix) ? "PhysSE" : state.Export.FileNamePrefix);
                singleRawPath = Path.Combine(dir, $"{safePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{state.Simulation.Seed}.wav");
            }

            var singlePlan = _pathGuard.CreatePlan();
            var (singlePath, singlePhyssePath) = PlanMaterialOutput(singlePlan, "outputPath", singleRawPath);
            string? singleSaveJson = !string.IsNullOrWhiteSpace(saveSceneJsonPathRaw)
                ? singlePlan.AddOutput("saveSceneJsonPath", saveSceneJsonPathRaw!, OutputFileKind.Json)
                : null;
            singlePlan.Validate(allowOverwrite);
            if (singleSaveJson != null)
                JsonCodec.SaveSceneToFile(singleSaveJson, state);

            object rendered = RenderAndWriteFile(state, singlePath, singlePhyssePath, compact: !includeDetails, warnings: warnings);
            return new
            {
                mode = "single",
                physsePath = PhyssePathForResponse(singlePhyssePath),
                generatedCount = 1,
                warnings = warnings.Count > 0 ? warnings : null,
                files = new[] { rendered }
            };
        }

        public object HandleProcessAudio(JsonElement args)
        {
            string rawInputPath = GetRequiredString(args, "inputPath");
            string rawOutputPath = GetRequiredString(args, "outputPath");
            bool allowOverwrite = ReadOverwriteFlag(args);

            var plan = _pathGuard.CreatePlan();
            string inputPath = plan.AddInput("inputPath", rawInputPath);
            string outputPath = plan.AddOutput("outputPath", rawOutputPath, OutputFileKind.Wav);
            plan.Validate(allowOverwrite);

            WavAudioData wav = WavDecoder.ReadWavFile(inputPath, MaxTotalInputPcmBytes);
            WavBitDepth bitDepth = wav.BitDepth;
            if (JsonCodec.TryGetProp(args, "bitDepth", out var bdEl) && bdEl.TryGetInt32(out int bdVal) && Enum.IsDefined(typeof(WavBitDepth), bdVal))
                bitDepth = (WavBitDepth)bdVal;

            var ops = new List<AudioProcessingOperation>();
            var warnings = new List<string>();
            if (JsonCodec.TryGetProp(args, "operations", out var opsEl) && opsEl.ValueKind == JsonValueKind.Array)
            {
                int opCount = opsEl.GetArrayLength();
                if (opCount > MaxOperationsPerCall)
                    throw new ArgumentException($"operations count ({opCount}) exceeds maximum ({MaxOperationsPerCall}).");
                int idx = 0;
                foreach (var item in opsEl.EnumerateArray())
                {
                    ops.Add(ParseOperation(item, $"operations[{idx}]", warnings));
                    idx++;
                }
            }

            AudioProcessingResult res = AudioProcessor.Process(wav.Samples, wav.Channels, wav.SampleRate, ops);
            EnsureParentDirectory(outputPath);
            byte[] bytes = WavEncoder.EncodeToBytes(res.Samples, res.Channels, res.SampleRate, bitDepth);
            File.WriteAllBytes(outputPath, bytes);
            ComputeSignalHealth(res.Samples, out bool isSilent, out bool clipped);

            return new
            {
                outputPath,
                durationSec = res.DurationSec,
                isSilent,
                clipped,
                clippedSamples = res.ClippedSamples,
                warnings = warnings.Count > 0 ? warnings : null
            };
        }

        public object HandleMixTimeline(JsonElement args)
        {
            string rawOutputPath = GetRequiredString(args, "outputPath");
            bool writeSidecar = !JsonCodec.TryGetProp(args, "writeEventsSidecar", out var wsEl) || wsEl.ValueKind != JsonValueKind.False;
            bool allowOverwrite = ReadOverwriteFlag(args);

            var plan = _pathGuard.CreatePlan();
            string outputPath = plan.AddOutput("outputPath", rawOutputPath, OutputFileKind.Wav);
            string? sidecarPath = null;
            if (writeSidecar)
            {
                string rawSidecar = JsonCodec.TryGetProp(args, "eventsSidecarPath", out var spEl) && spEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(spEl.GetString())
                    ? spEl.GetString()!
                    : outputPath + ".events.json";
                sidecarPath = plan.AddOutput("eventsSidecarPath", rawSidecar, OutputFileKind.Json);
            }

            // 入力 WAV パスを事前にすべて登録し、出力・サイドカー・入力間の衝突を最初の読み込み・書き込み前に拒否する
            if (JsonCodec.TryGetProp(args, "sources", out var preSrcEl) && preSrcEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in preSrcEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                        plan.AddInput($"sources.{prop.Name}", prop.Value.GetString()!);
                    else if (prop.Value.ValueKind == JsonValueKind.Object
                        && JsonCodec.TryGetProp(prop.Value, "path", out var pEl)
                        && pEl.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(pEl.GetString()))
                        plan.AddInput($"sources.{prop.Name}.path", pEl.GetString()!);
                }
            }
            if (JsonCodec.TryGetProp(args, "events", out var preEvEl) && preEvEl.ValueKind == JsonValueKind.Array)
            {
                int peIdx = 0;
                foreach (var item in preEvEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && JsonCodec.TryGetProp(item, "source", out var sEl)
                        && sEl.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(sEl.GetString())
                        && File.Exists(sEl.GetString()!))
                    {
                        plan.AddInput($"events[{peIdx}].source", sEl.GetString()!);
                    }
                    peIdx++;
                }
            }
            plan.Validate(allowOverwrite);

            var spec = new TimelineMixSpec();
            if (JsonCodec.TryGetProp(args, "sampleRate", out var srEl) && srEl.TryGetInt32(out int srVal))
                spec.SampleRate = MathEx.Clamp(srVal, 8000, 192000);
            if (JsonCodec.TryGetProp(args, "channels", out var chEl) && chEl.TryGetInt32(out int chVal))
                spec.Channels = MathEx.Clamp(chVal, 1, 2);
            if (JsonCodec.TryGetProp(args, "bitDepth", out var bdEl) && bdEl.TryGetInt32(out int bdVal) && Enum.IsDefined(typeof(WavBitDepth), bdVal))
                spec.BitDepth = (WavBitDepth)bdVal;
            var warnings = new List<string>();
            if (JsonCodec.TryGetProp(args, "durationSec", out var durEl) && JsonCodec.TryGetFloat(durEl, out float durVal) && durVal > 0f)
            {
                float clampedDur = MathEx.Clamp(durVal, 0.05f, 120.0f);
                if (Math.Abs(clampedDur - durVal) > 1e-4f)
                    warnings.Add($"durationSec={durVal} clamped to allowed range [0.05..120.0] -> {clampedDur}.");
                spec.DurationSec = clampedDur;
            }
            if (JsonCodec.TryGetProp(args, "seed", out var seedEl) && seedEl.TryGetInt32(out int seedVal))
                spec.Seed = seedVal;

            // 1. ソース解決（WAV パスまたはインライン PhysSE 生成）— 呼び出し全体のデコード済み PCM 合計予算を厳格管理
            long remainingInputPcmBudget = MaxTotalInputPcmBytes;
            if (JsonCodec.TryGetProp(args, "sources", out var srcMapEl) && srcMapEl.ValueKind == JsonValueKind.Object)
            {
                int sourceCount = 0;
                foreach (var prop in srcMapEl.EnumerateObject())
                {
                    sourceCount++;
                    if (sourceCount > MaxTimelineSources)
                        throw new ArgumentException($"sources count exceeds maximum ({MaxTimelineSources}).");
                    string srcId = prop.Name;
                    JsonElement defEl = prop.Value;
                    if (defEl.ValueKind == JsonValueKind.String)
                    {
                        string? p = defEl.GetString();
                        if (!string.IsNullOrWhiteSpace(p))
                        {
                            WavHeaderInfo hdr = WavDecoder.InspectWavFileHeader(p!);
                            if (hdr.DecodedPcmBytes > remainingInputPcmBudget)
                                throw new InvalidOperationException($"sources.{srcId}: デコード済み PCM 合計サイズがこの MCP 呼び出しの上限 ({MaxTotalInputPcmBytes / (1024 * 1024)} MiB) を超過するため読み込みを拒否しました。");
                            spec.Sources[srcId] = TimelineMixer.LoadWavSource(srcId, p!, remainingInputPcmBudget);
                            remainingInputPcmBudget -= hdr.DecodedPcmBytes;
                        }
                    }
                    else if (defEl.ValueKind == JsonValueKind.Object)
                    {
                        CollectUnknownKeys(defEl, AllowedSourceKeys, $"sources.{srcId}", warnings);
                        if (JsonCodec.TryGetProp(defEl, "path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pathEl.GetString()))
                        {
                            string wavPath = pathEl.GetString()!;
                            WavHeaderInfo hdr = WavDecoder.InspectWavFileHeader(wavPath);
                            if (hdr.DecodedPcmBytes > remainingInputPcmBudget)
                                throw new InvalidOperationException($"sources.{srcId}: デコード済み PCM 合計サイズがこの MCP 呼び出しの上限 ({MaxTotalInputPcmBytes / (1024 * 1024)} MiB) を超過するため読み込みを拒否しました。");
                            spec.Sources[srcId] = TimelineMixer.LoadWavSource(srcId, wavPath, remainingInputPcmBudget);
                            remainingInputPcmBudget -= hdr.DecodedPcmBytes;
                        }
                        else
                        {
                            string? bp = JsonCodec.TryGetProp(defEl, "basePreset", out var bpEl) && bpEl.ValueKind == JsonValueKind.String ? bpEl.GetString() : null;
                            bool inlineHadBp = !string.IsNullOrWhiteSpace(bp);
                            PhysSESceneState st = _presetLocator.ResolveBaseState(bp);
                            if (JsonCodec.TryGetProp(defEl, "phenomenon", out var srcPhEl) && srcPhEl.ValueKind != JsonValueKind.Null)
                            {
                                if (!JsonCodec.TryParsePhenomenonId(srcPhEl, out PhenomenonId parsedSrcPh))
                                    throw new ArgumentException($"sources.{srcId}: 未対応の phenomenon です: '{srcPhEl}'.");
                                st.Phenomenon = parsedSrcPh;
                            }
                            MaterialId iOrigA = st.BodyA.Material;
                            MaterialId iOrigB = st.BodyB.Material;
                            if (JsonCodec.TryGetProp(defEl, "scene", out var scEl) && scEl.ValueKind == JsonValueKind.Object)
                                warnings.AddRange(JsonCodec.ApplyScenePatch(st, scEl));
                            ValidateSupportedPhenomenon(st.Phenomenon);
                            if (st.Phenomenon == PhenomenonId.ContactFluid)
                                _presetLocator.ApplyPresetSuppressionForMaterialPair(st, inlineHadBp, iOrigA, iOrigB);
                            else
                                st.Simulation.EnableAmbientScatter = false;
                            RenderResult rr = PhysSEEngine.Render(st);
                            long inlineBytes = checked((long)rr.Samples.Length * sizeof(float));
                            if (inlineBytes > remainingInputPcmBudget)
                                throw new InvalidOperationException($"sources.{srcId}: インライン生成 PCM を含めた合計サイズがこの MCP 呼び出しの上限 ({MaxTotalInputPcmBytes / (1024 * 1024)} MiB) を超過しました。");
                            remainingInputPcmBudget -= inlineBytes;
                            spec.Sources[srcId] = new TimelineSourceData(srcId, $"inline:{srcId}", rr.Samples, rr.Channels, rr.SampleRate);
                        }
                    }
                }
            }

            // 2. 明示イベント
            if (JsonCodec.TryGetProp(args, "events", out var evArr) && evArr.ValueKind == JsonValueKind.Array)
            {
                int evCount = evArr.GetArrayLength();
                if (evCount > MaxTimelineEvents)
                    throw new ArgumentException($"events count ({evCount}) exceeds maximum ({MaxTimelineEvents}). Use scatterTracks for dense clouds.");
                int evIdx = 0;
                foreach (var item in evArr.EnumerateArray())
                {
                    spec.Events.Add(ParseTimelineEvent(item, evIdx, warnings));
                    evIdx++;
                }
            }

            // 3. 散布トラック
            if (JsonCodec.TryGetProp(args, "scatterTracks", out var scArr) && scArr.ValueKind == JsonValueKind.Array)
            {
                int trCount = scArr.GetArrayLength();
                if (trCount > MaxScatterTracks)
                    throw new ArgumentException($"scatterTracks count ({trCount}) exceeds maximum ({MaxScatterTracks}).");
                int trIdx = 0;
                foreach (var item in scArr.EnumerateArray())
                {
                    spec.ScatterTracks.Add(ParseScatterTrack(item, trIdx, warnings));
                    trIdx++;
                }
            }

            // 3b. 共有 3D 拡散リバーブバス設定
            if (JsonCodec.TryGetProp(args, "spatialReverb", out var srBusEl) && srBusEl.ValueKind == JsonValueKind.Object)
            {
                spec.SpatialReverb = ParseSpatialReverb(srBusEl, warnings);
            }

            // 4. マスター加工
            if (JsonCodec.TryGetProp(args, "masterOperations", out var moArr) && moArr.ValueKind == JsonValueKind.Array)
            {
                int opCount = moArr.GetArrayLength();
                if (opCount > MaxOperationsPerCall)
                    throw new ArgumentException($"masterOperations count ({opCount}) exceeds maximum ({MaxOperationsPerCall}).");
                int opIdx = 0;
                foreach (var item in moArr.EnumerateArray())
                {
                    spec.MasterOperations.Add(ParseOperation(item, $"masterOperations[{opIdx}]", warnings));
                    opIdx++;
                }
            }

            TimelineMixResult mixRes = TimelineMixer.Mix(spec);
            EnsureParentDirectory(outputPath);
            byte[] wavBytes = WavEncoder.EncodeToBytes(mixRes.Samples, mixRes.Channels, mixRes.SampleRate, spec.BitDepth);
            File.WriteAllBytes(outputPath, wavBytes);

            if (writeSidecar && sidecarPath != null)
            {
                EnsureParentDirectory(sidecarPath);
                string sidecarJson = JsonSerializer.Serialize(mixRes.PlacedEvents, JsonCodec.McpResultOptions);
                File.WriteAllText(sidecarPath, sidecarJson, Utf8NoBom);
            }

            ComputeSignalHealth(mixRes.Samples, out bool isSilent, out bool clipped);

            return new
            {
                outputPath,
                eventsSidecarPath = writeSidecar ? sidecarPath : null,
                durationSec = mixRes.DurationSec,
                totalPlacedEvents = mixRes.PlacedEvents.Count,
                isSilent,
                clipped,
                clippedSamples = mixRes.ClippedSamples,
                warnings = warnings.Count > 0 ? warnings : null
            };
        }

        public object HandleAnalyzeAudio(JsonElement args)
        {
            string rawInputPath = GetRequiredString(args, "inputPath");
            bool allowOverwrite = ReadOverwriteFlag(args);

            var plan = _pathGuard.CreatePlan();
            string inputPath = plan.AddInput("inputPath", rawInputPath);
            string? spectrogramPath = null;
            if (JsonCodec.TryGetProp(args, "spectrogramPath", out var sgEl) && sgEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sgEl.GetString()))
                spectrogramPath = plan.AddOutput("spectrogramPath", sgEl.GetString()!, OutputFileKind.Png);
            plan.Validate(allowOverwrite);

            WavAudioData wav = WavDecoder.ReadWavFile(inputPath, MaxTotalInputPcmBytes);

            var warnings = new List<string>();
            var options = new AudioAnalysisOptions();
            if (JsonCodec.TryGetProp(args, "topSpectralPeaks", out var ttpEl) && ttpEl.TryGetInt32(out int ttp))
            {
                int clampedPeaks = MathEx.Clamp(ttp, 1, 20);
                if (clampedPeaks != ttp) warnings.Add($"topSpectralPeaks={ttp} clamped to [1..20] -> {clampedPeaks}.");
                options.TopSpectralPeaks = clampedPeaks;
            }
            if (JsonCodec.TryGetProp(args, "segmentSec", out var segEl) && JsonCodec.TryGetFloat(segEl, out float seg))
            {
                float clampedSeg = MathEx.Clamp(seg, 0.2f, 5.0f);
                if (Math.Abs(clampedSeg - seg) > 1e-4f) warnings.Add($"segmentSec={seg} clamped to [0.2..5.0] -> {clampedSeg}.");
                options.SegmentSec = clampedSeg;
            }
            if (wav.DurationSec > 0.01f && Math.Ceiling(wav.DurationSec / options.SegmentSec) > MaxAnalyzeSegments)
            {
                float widened = MathEx.Clamp((float)Math.Ceiling((wav.DurationSec / MaxAnalyzeSegments) * 20f) / 20f, 0.2f, 5.0f);
                if (widened > options.SegmentSec)
                {
                    warnings.Add($"segmentSec={options.SegmentSec} auto-widened to {widened}s so segments remain <= {MaxAnalyzeSegments} for {wav.DurationSec:F2}s audio.");
                    options.SegmentSec = widened;
                }
            }
            if (spectrogramPath != null)
                options.SpectrogramPath = spectrogramPath;
            if (JsonCodec.TryGetProp(args, "imageWidth", out var iwEl) && iwEl.TryGetInt32(out int iw))
            {
                int clampedW = MathEx.Clamp(iw, 480, 2400);
                if (clampedW != iw) warnings.Add($"imageWidth={iw} clamped to [480..2400] -> {clampedW}.");
                options.ImageWidth = clampedW;
            }
            if (JsonCodec.TryGetProp(args, "imageHeight", out var ihEl) && ihEl.TryGetInt32(out int ih))
            {
                int clampedH = MathEx.Clamp(ih, 480, 2000);
                if (clampedH != ih) warnings.Add($"imageHeight={ih} clamped to [480..2000] -> {clampedH}.");
                options.ImageHeight = clampedH;
            }

            AudioAnalysisReport report = AudioAnalyzer.Analyze(wav.Samples, wav.Channels, wav.SampleRate, options);
            if (report.Segments.Count > MaxAnalyzeSegments)
            {
                int stride = (int)Math.Ceiling((double)report.Segments.Count / MaxAnalyzeSegments);
                var sampled = new List<AudioSegmentStats>(MaxAnalyzeSegments);
                for (int i = 0; i < report.Segments.Count; i += stride)
                    sampled.Add(report.Segments[i]);
                report.Segments = sampled;
                warnings.Add($"segments downsampled by stride {stride} to <= {MaxAnalyzeSegments} entries for compact MCP output.");
            }
            return new
            {
                inputPath,
                warnings = warnings.Count > 0 ? warnings : null,
                report = BuildPerceptualReport(report)
            };
        }

        private static object BuildSharedSceneSummary(PhysSESceneState state)
        {
            return new
            {
                bodyAMaterial = state.BodyA.Material.ToString(),
                bodyASizeM = state.BodyA.Size,
                bodyASizeAxesM = new { x = state.BodyA.GetAxisSizeX(), y = state.BodyA.GetAxisSizeY(), z = state.BodyA.GetAxisSizeZ() },
                bodyBMaterial = state.BodyB.Material.ToString(),
                bodyBSizeM = state.BodyB.Size,
                bodyBSizeAxesM = new { x = state.BodyB.GetAxisSizeX(), y = state.BodyB.GetAxisSizeY(), z = state.BodyB.GetAxisSizeZ() },
                bodyBWaterDepthM = state.BodyB.WaterDepth,
                speedMs = state.BodyA.Velocity.Length,
                resonanceSuppression = state.Simulation.ResonanceSuppression,
                bubbleToneSuppression = state.Simulation.BubbleToneSuppression
            };
        }

        /// <summary>
        /// analyze_audio 応答を聴感上の寄与順（①周波数特性 ②ダイナミクス ③時間構成 ④ミクロ時間 ⑤空間）に整理する。
        /// 全区間平均 RMS・全区間クレスト・可聴下限以下の床値・重複値など、聴感差に対応しにくい量は返さない。
        /// </summary>
        private static object BuildPerceptualReport(AudioAnalysisReport r)
        {
            var ptp = r.PhaseTransientProfile;
            var peaks = new List<object>(r.SpectralPeaks.Count);
            foreach (var p in r.SpectralPeaks)
                peaks.Add(new { timeSec = p.TimeSec, freqHz = p.FreqHz, prominenceDb = p.ProminenceDb });
            var onsets = new List<object>(r.DiscreteOnsets.Count);
            foreach (var o in r.DiscreteOnsets)
                onsets.Add(new { timeSec = o.TimeSec, deltaFromPrevMs = o.DeltaFromPrevMs, peakDb = o.PeakDb, riseTimeMs = o.RiseTimeMs });
            var segments = new List<object>(r.Segments.Count);
            foreach (var s in r.Segments)
                segments.Add(new { startSec = s.StartSec, endSec = s.EndSec, peakDb = s.PeakDb, rmsDb = s.RmsDb, centroidHz = s.CentroidHz });

            return new
            {
                durationSec = r.DurationSec,
                safety = new
                {
                    isSilent = r.IsSilent,
                    clipped = r.Clipped,
                    clippedSamples = r.ClippedSamples,
                    dcOffsetSignificant = Math.Abs(r.DcOffset) > 0.005f
                },
                spectrum = new
                {
                    bandEnergyRatios = r.BandEnergyRatios,
                    centroidHz = r.CentroidHz,
                    rolloff85Hz = r.Rolloff85Hz,
                    meanSpectralFlatness = r.MeanSpectralFlatness,
                    spectralPeaks = peaks
                },
                dynamics = new
                {
                    peakDb = r.PeakDb,
                    activeCrestFactorDb = ptp.ActiveCrestFactorDb,
                    timeDomainKurtosis = ptp.TimeDomainKurtosis,
                    primaryAttackTimeSec = ptp.PrimaryAttackPeakTimeSec,
                    primaryAttackRiseTimeMs = ptp.PrimaryAttackRiseTimeMs,
                    peakToTail35MsDb = ptp.PeakToTail35MsDb,
                    peakToTail150MsDb = ptp.PeakToTail150MsDb,
                    bandDecayT20Ms = r.BandDecay
                },
                timeStructure = new
                {
                    onsets,
                    transientDensityPerSec = r.TextureProfile.TransientDensityPerSec,
                    segments
                },
                microTime = new
                {
                    temporalPhaseCoherence = ptp.TemporalPhaseCoherence,
                    spectralPhaseCoherence = ptp.SpectralPhaseCoherence,
                    primaryAttackAsymmetry = ptp.PrimaryAttackAsymmetry
                },
                spatial = new
                {
                    stereoCorrelation = r.StereoCorrelation,
                    stereoBalanceDb = r.StereoBalanceDb
                },
                spectrogramPath = r.SpectrogramPath
            };
        }

        // Match BatchExporter.ExportVelocityVariations while retaining the exact scene for each WAV.
        private static PhysSESceneState CreateVelocityBatchState(PhysSESceneState state, int steps, int step, int variation)
        {
            var variant = state.Clone();
            float speedScale = steps == 1 ? 1f : MathEx.Lerp(0.45f, 1.55f, (float)step / (steps - 1));
            var rng = new DeterministicRng(state.Simulation.Seed + step * 1009 + variation * 97 + 13);
            variant.BodyA.Velocity *= speedScale * rng.Range(0.95f, 1.05f);
            variant.BodyB.Velocity *= speedScale * rng.Range(0.95f, 1.05f);
            variant.BodyA.Hardness = MathEx.Clamp01(variant.BodyA.Hardness + rng.Range(-0.04f, 0.04f));
            variant.BodyA.ScaleUniformlyTo(variant.BodyA.GetEquivalentSize() * rng.Range(0.97f, 1.03f));
            variant.Simulation.Seed = state.Simulation.Seed + step * 313 + variation * 57;
            return variant;
        }

        private static object BuildVelocityBatchEntry(
            WavAudioData wav,
            int impactCount,
            bool isSilent,
            bool clipped,
            float onsetSec,
            float peakTimeSec,
            string path,
            string? physsePath,
            bool includeDetails)
        {
            if (!includeDetails)
            {
                return new
                {
                    path,
                    physsePath = PhyssePathForResponse(physsePath),
                    durationSec = wav.DurationSec,
                    impactCount,
                    isSilent,
                    clipped
                };
            }

            return new
            {
                path,
                physsePath = PhyssePathForResponse(physsePath),
                durationSec = wav.DurationSec,
                impactCount,
                isSilent,
                clipped,
                onsetSec,
                peakTimeSec
            };
        }

        private static void WriteMaterialFiles(PhysSESceneState state, RenderResult result, string wavPath, string? physsePath)
        {
            EnsureParentDirectory(wavPath);
            WavEncoder.WriteWavFile(wavPath, result, state.Export.BitDepth);
            if (physsePath != null)
                JsonCodec.SavePhysseDocumentForScene(physsePath, state);
        }

        private static object RenderAndWriteFile(PhysSESceneState state, string outFile, string? physsePath,
            bool compact, object? variedParams = null, List<string>? warnings = null)
        {
            RenderResult res = PhysSEEngine.Render(state);
            int impactCount = ComputeImpactCount(state, res);
            bool willCollideNaturally = res.Timeline != null && res.Timeline.WillCollideNaturally;
            if (warnings != null && state.Phenomenon == PhenomenonId.ContactFluid && !state.Simulation.EnableAmbientScatter && state.Simulation.EnableImpact && !willCollideNaturally)
            {
                warnings.Add($"{Path.GetFileName(outFile)}: impactCount={impactCount} (willCollideNaturally=false).");
            }
            WriteMaterialFiles(state, res, outFile, physsePath);
            ComputeSignalHealth(res.Samples, out bool isSilent, out bool clipped);

            if (compact)
            {
                return new
                {
                    path = outFile,
                    physsePath = PhyssePathForResponse(physsePath),
                    durationSec = res.DurationSec,
                    impactCount,
                    isSilent,
                    clipped,
                    seed = variedParams != null ? (int?)state.Simulation.Seed : null,
                    variedParams
                };
            }

            AudioProcessor.MeasureTiming(res.Samples, res.Channels, res.SampleRate, out float onsetSec, out float peakTimeSec);
            float predictedImpactTimeSec = res.Timeline != null ? res.Timeline.PredictedImpactTimeSec : 0f;
            float impactInWavSec = Math.Max(0f, predictedImpactTimeSec - res.TrimLeadOffsetSec);

            return new
            {
                path = outFile,
                physsePath = PhyssePathForResponse(physsePath),
                durationSec = res.DurationSec,
                impactCount,
                isSilent,
                clipped,
                onsetSec,
                peakTimeSec,
                impactInWavSec,
                trimLeadOffsetSec = res.TrimLeadOffsetSec,
                wasSoftLimited = res.WasSoftLimited,
                paramsSummary = new
                {
                    bodyAMaterial = state.BodyA.Material.ToString(),
                    bodyASizeM = state.BodyA.Size,
                    bodyASizeAxesM = new { x = state.BodyA.GetAxisSizeX(), y = state.BodyA.GetAxisSizeY(), z = state.BodyA.GetAxisSizeZ() },
                    bodyBMaterial = state.BodyB.Material.ToString(),
                    bodyBSizeM = state.BodyB.Size,
                    bodyBSizeAxesM = new { x = state.BodyB.GetAxisSizeX(), y = state.BodyB.GetAxisSizeY(), z = state.BodyB.GetAxisSizeZ() },
                    bodyBWaterDepthM = state.BodyB.WaterDepth,
                    speedMs = state.BodyA.Velocity.Length,
                    resonanceSuppression = state.Simulation.ResonanceSuppression,
                    bubbleToneSuppression = state.Simulation.BubbleToneSuppression,
                    seed = state.Simulation.Seed,
                    phenomenon = JsonCodec.ToPhenomenonSnakeCase(state.Phenomenon),
                    impactTimeSec = predictedImpactTimeSec,
                    willCollideNaturally
                }
            };
        }

        private static void ValidateSupportedPhenomenon(PhenomenonId phenomenon)
        {
            if (phenomenon == PhenomenonId.AtomicRecipe)
            {
                throw new ArgumentException(
                    "物理現象 'atomic_recipe' は generate_material ではなく専用ツール 'synthesize_recipe' を使用してください。");
            }
            PhysSEEngine.ValidateRenderablePhenomenon(phenomenon);
        }

        private static int ComputeImpactCount(PhysSESceneState state, RenderResult res)
        {
            if (res.Timeline == null) return 0;
            int count = res.Timeline.Impacts.Count;
            if (state.Room.EnableFloor)
                count += res.Timeline.FloorImpacts.Count;
            return count;
        }

        private static void ComputeSignalHealth(float[] samples, out bool isSilent, out bool clipped)
        {
            if (samples == null || samples.Length == 0)
            {
                isSilent = true;
                clipped = false;
                return;
            }

            float peak = 0f;
            bool hasClipOrInvalid = false;
            for (int i = 0; i < samples.Length; i++)
            {
                float s = samples[i];
                if (float.IsNaN(s) || float.IsInfinity(s))
                {
                    hasClipOrInvalid = true;
                    continue;
                }
                float a = Math.Abs(s);
                if (a > peak) peak = a;
                if (a > 0.9999f) hasClipOrInvalid = true;
            }

            isSilent = peak < 1e-4f;
            clipped = hasClipOrInvalid;
        }

        private static readonly string[] AllowedSourceKeysList = { "path", "basePreset", "phenomenon", "scene" };
        private static readonly HashSet<string> AllowedSourceKeys = new HashSet<string>(AllowedSourceKeysList, StringComparer.OrdinalIgnoreCase);

        private static readonly string[] AllowedEventKeysList =
        {
            "id", "source", "timeSec", "trimStartSec", "trimEndSec", "gainDb", "pitchScale",
            "pan", "itdMs", "distanceM", "position3D", "azimuthDeg", "elevationDeg", "reverbSend",
            "fadeInSec", "fadeOutSec"
        };
        private static readonly HashSet<string> AllowedEventKeys = new HashSet<string>(AllowedEventKeysList, StringComparer.OrdinalIgnoreCase);

        private static readonly string[] AllowedScatterTrackKeysList =
        {
            "id", "mode", "sources", "startSec", "endSec", "ratePerSec", "modulationHz", "modulationDepth",
            "grainIntervalSec", "jitterSec", "trimStartRangeSec", "trimDurationRangeSec",
            "gainDbRange", "pitchRange", "panRange", "distanceRangeM",
            "azimuthRangeDeg", "elevationRangeDeg", "areaWeightedDistance", "stereoWidth", "reverbSend",
            "fadeInSec", "fadeOutSec", "maxEvents"
        };
        private static readonly HashSet<string> AllowedScatterTrackKeys = new HashSet<string>(AllowedScatterTrackKeysList, StringComparer.OrdinalIgnoreCase)
        {
            "gainRangeDb"
        };

        private static readonly string[] AllowedSpatialReverbKeysList =
        {
            "enabled", "rt60Sec", "preDelayMs", "damping", "diffusion", "stereoWidth", "wetMix", "criticalDistanceM"
        };
        private static readonly HashSet<string> AllowedSpatialReverbKeys = new HashSet<string>(AllowedSpatialReverbKeysList, StringComparer.OrdinalIgnoreCase);

        private static readonly string[] AllowedOperationKeysList =
        {
            "type", "startSec", "endSec", "thresholdDb", "tailThresholdDb", "leadMarginMs", "tailMarginMs",
            "fadeInSec", "fadeOutSec", "curve", "gainDb", "rate", "semitones",
            "targetSampleRate", "targetChannels", "pan", "targetDb", "ceilingDb", "wetMix",
            "dryMix", "rt60Sec", "preDelayMs", "damping", "diffusion", "stereoWidth", "extendTail"
        };
        private static readonly HashSet<string> AllowedOperationKeys = new HashSet<string>(AllowedOperationKeysList, StringComparer.OrdinalIgnoreCase);

        private static void CollectUnknownKeys(JsonElement obj, HashSet<string> allowed, string contextPath, List<string> warnings)
        {
            if (obj.ValueKind != JsonValueKind.Object) return;
            foreach (var prop in obj.EnumerateObject())
            {
                if (!allowed.Contains(prop.Name))
                    warnings.Add($"{contextPath}: unknown property '{prop.Name}' ignored.");
            }
        }

        private static AudioProcessingOperation ParseOperation(JsonElement item, string contextPath, List<string> warnings)
        {
            CollectUnknownKeys(item, AllowedOperationKeys, contextPath, warnings);
            string typeRaw = GetRequiredString(item, "type");
            if (!TryParseAudioOpType(typeRaw, out AudioOpType opType))
                throw new ArgumentException($"未対応の audio operation type です: '{typeRaw}'");

            var op = new AudioProcessingOperation { Type = opType };
            if (JsonCodec.TryGetProp(item, "startSec", out var st) && JsonCodec.TryGetFloat(st, out float stv)) op.StartSec = stv;
            if (JsonCodec.TryGetProp(item, "endSec", out var en) && JsonCodec.TryGetFloat(en, out float env)) op.EndSec = env;
            if (JsonCodec.TryGetProp(item, "thresholdDb", out var th) && JsonCodec.TryGetFloat(th, out float thv)) op.ThresholdDb = thv;
            if (JsonCodec.TryGetProp(item, "tailThresholdDb", out var tth) && JsonCodec.TryGetFloat(tth, out float tthv)) op.TailThresholdDb = tthv;
            if (JsonCodec.TryGetProp(item, "leadMarginMs", out var lm) && JsonCodec.TryGetFloat(lm, out float lmv)) op.LeadMarginMs = lmv;
            if (JsonCodec.TryGetProp(item, "tailMarginMs", out var tm) && JsonCodec.TryGetFloat(tm, out float tmv)) op.TailMarginMs = tmv;
            if (JsonCodec.TryGetProp(item, "fadeInSec", out var fi) && JsonCodec.TryGetFloat(fi, out float fiv)) op.FadeInSec = fiv;
            if (JsonCodec.TryGetProp(item, "fadeOutSec", out var fo) && JsonCodec.TryGetFloat(fo, out float fov)) op.FadeOutSec = fov;
            if (JsonCodec.TryGetProp(item, "curve", out var cv) && JsonCodec.TryParseEnum(cv, out FadeCurveKind curve)) op.Curve = curve;
            if (JsonCodec.TryGetProp(item, "gainDb", out var gd) && JsonCodec.TryGetFloat(gd, out float gdv)) op.GainDb = gdv;
            if (JsonCodec.TryGetProp(item, "rate", out var rt) && JsonCodec.TryGetFloat(rt, out float rtv)) op.Rate = rtv;
            if (JsonCodec.TryGetProp(item, "semitones", out var sm) && JsonCodec.TryGetFloat(sm, out float smv)) op.Semitones = smv;
            if (JsonCodec.TryGetProp(item, "targetSampleRate", out var tsr) && tsr.TryGetInt32(out int tsrv)) op.TargetSampleRate = tsrv;
            if (JsonCodec.TryGetProp(item, "targetChannels", out var tch) && tch.TryGetInt32(out int tchv)) op.TargetChannels = tchv;
            if (JsonCodec.TryGetProp(item, "pan", out var pn) && JsonCodec.TryGetFloat(pn, out float pnv)) op.Pan = pnv;
            if (JsonCodec.TryGetProp(item, "targetDb", out var td) && JsonCodec.TryGetFloat(td, out float tdv)) op.TargetDb = tdv;
            if (JsonCodec.TryGetProp(item, "ceilingDb", out var cl) && JsonCodec.TryGetFloat(cl, out float clv)) op.CeilingDb = clv;
            if (JsonCodec.TryGetProp(item, "wetMix", out var wm) && JsonCodec.TryGetFloat(wm, out float wmv)) op.WetMix = wmv;
            if (JsonCodec.TryGetProp(item, "dryMix", out var dm) && JsonCodec.TryGetFloat(dm, out float dmv)) op.DryMix = dmv;
            if (JsonCodec.TryGetProp(item, "rt60Sec", out var rt60) && JsonCodec.TryGetFloat(rt60, out float rt60v)) op.Rt60Sec = rt60v;
            if (JsonCodec.TryGetProp(item, "preDelayMs", out var pd) && JsonCodec.TryGetFloat(pd, out float pdv)) op.PreDelayMs = pdv;
            if (JsonCodec.TryGetProp(item, "damping", out var dmp) && JsonCodec.TryGetFloat(dmp, out float dmpv)) op.Damping = dmpv;
            if (JsonCodec.TryGetProp(item, "diffusion", out var dif) && JsonCodec.TryGetFloat(dif, out float difv)) op.Diffusion = difv;
            if (JsonCodec.TryGetProp(item, "stereoWidth", out var sw) && JsonCodec.TryGetFloat(sw, out float swv)) op.StereoWidth = swv;
            if (JsonCodec.TryGetProp(item, "extendTail", out var et) && (et.ValueKind == JsonValueKind.True || et.ValueKind == JsonValueKind.False)) op.ExtendTail = et.GetBoolean();
            return op;
        }

        private static TimelineEventSpec ParseTimelineEvent(JsonElement item, int index, List<string> warnings)
        {
            CollectUnknownKeys(item, AllowedEventKeys, $"events[{index}]", warnings);
            var ev = new TimelineEventSpec
            {
                Source = GetRequiredString(item, "source"),
                TimeSec = JsonCodec.TryGetProp(item, "timeSec", out var tEl) && JsonCodec.TryGetFloat(tEl, out float tv) ? tv : 0f
            };
            if (JsonCodec.TryGetProp(item, "id", out var idEl) && idEl.ValueKind == JsonValueKind.String) ev.Id = idEl.GetString();
            if (JsonCodec.TryGetProp(item, "trimStartSec", out var ts) && JsonCodec.TryGetFloat(ts, out float tsv)) ev.TrimStartSec = tsv;
            if (JsonCodec.TryGetProp(item, "trimEndSec", out var te) && JsonCodec.TryGetFloat(te, out float tev)) ev.TrimEndSec = tev;
            if (JsonCodec.TryGetProp(item, "gainDb", out var gd) && JsonCodec.TryGetFloat(gd, out float gdv)) ev.GainDb = gdv;
            if (JsonCodec.TryGetProp(item, "pitchScale", out var ps) && JsonCodec.TryGetFloat(ps, out float psv)) ev.PitchScale = psv;
            if (JsonCodec.TryGetProp(item, "pan", out var pn) && JsonCodec.TryGetFloat(pn, out float pnv)) ev.Pan = pnv;
            if (JsonCodec.TryGetProp(item, "itdMs", out var itd) && JsonCodec.TryGetFloat(itd, out float itdv)) ev.ItdMs = itdv;
            if (JsonCodec.TryGetProp(item, "distanceM", out var dst) && JsonCodec.TryGetFloat(dst, out float dstv)) ev.DistanceM = dstv;
            if (JsonCodec.TryGetProp(item, "position3D", out var p3) && p3.ValueKind == JsonValueKind.Array) ev.Position3D = ReadFloatArray(p3);
            if (JsonCodec.TryGetProp(item, "azimuthDeg", out var az) && JsonCodec.TryGetFloat(az, out float azv)) ev.AzimuthDeg = azv;
            if (JsonCodec.TryGetProp(item, "elevationDeg", out var el) && JsonCodec.TryGetFloat(el, out float elv)) ev.ElevationDeg = elv;
            if (JsonCodec.TryGetProp(item, "reverbSend", out var rs) && JsonCodec.TryGetFloat(rs, out float rsv)) ev.ReverbSend = rsv;
            if (JsonCodec.TryGetProp(item, "fadeInSec", out var fi) && JsonCodec.TryGetFloat(fi, out float fiv)) ev.FadeInSec = fiv;
            if (JsonCodec.TryGetProp(item, "fadeOutSec", out var fo) && JsonCodec.TryGetFloat(fo, out float fov)) ev.FadeOutSec = fov;
            return ev;
        }

        private static TimelineScatterTrackSpec ParseScatterTrack(JsonElement item, int index, List<string> warnings)
        {
            CollectUnknownKeys(item, AllowedScatterTrackKeys, $"scatterTracks[{index}]", warnings);
            var tr = new TimelineScatterTrackSpec();
            if (JsonCodec.TryGetProp(item, "id", out var idEl) && idEl.ValueKind == JsonValueKind.String) tr.Id = idEl.GetString() ?? tr.Id;
            if (JsonCodec.TryGetProp(item, "mode", out var mdEl) && JsonCodec.TryParseEnum(mdEl, out TimelineScatterMode mode))
            {
                if (mode == TimelineScatterMode.DenseBed)
                    throw new ArgumentException($"scatterTracks[{index}].mode='DenseBed' is not allowed directly in mix_timeline. Use generate_material with simulation.enableAmbientScatter=true or ambientLayers for balanced continuous ambient soundscapes.");
                tr.Mode = mode;
            }
            if (JsonCodec.TryGetProp(item, "sources", out var srcArr) && srcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in srcArr.EnumerateArray())
                {
                    if (s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()))
                        tr.Sources.Add(s.GetString()!);
                }
            }
            if (JsonCodec.TryGetProp(item, "startSec", out var st) && JsonCodec.TryGetFloat(st, out float stv)) tr.StartSec = stv;
            if (JsonCodec.TryGetProp(item, "endSec", out var en) && JsonCodec.TryGetFloat(en, out float env)) tr.EndSec = env;
            if (JsonCodec.TryGetProp(item, "ratePerSec", out var rt) && JsonCodec.TryGetFloat(rt, out float rtv)) tr.RatePerSec = rtv;
            if (JsonCodec.TryGetProp(item, "modulationHz", out var mh) && JsonCodec.TryGetFloat(mh, out float mhv)) tr.ModulationHz = mhv;
            if (JsonCodec.TryGetProp(item, "modulationDepth", out var md) && JsonCodec.TryGetFloat(md, out float mdv)) tr.ModulationDepth = mdv;
            if (JsonCodec.TryGetProp(item, "grainIntervalSec", out var gi) && JsonCodec.TryGetFloat(gi, out float giv)) tr.GrainIntervalSec = giv;
            if (JsonCodec.TryGetProp(item, "jitterSec", out var jt) && JsonCodec.TryGetFloat(jt, out float jtv)) tr.JitterSec = jtv;
            if (JsonCodec.TryGetProp(item, "trimStartRangeSec", out var tsr) && tsr.ValueKind == JsonValueKind.Array) tr.TrimStartRangeSec = ReadFloatArray(tsr);
            if (JsonCodec.TryGetProp(item, "trimDurationRangeSec", out var tdr) && tdr.ValueKind == JsonValueKind.Array) tr.TrimDurationRangeSec = ReadFloatArray(tdr);
            if (JsonCodec.TryGetProp(item, "gainDbRange", out var gdr) && gdr.ValueKind == JsonValueKind.Array)
            {
                tr.GainDbRange = ReadFloatArray(gdr);
            }
            else if (JsonCodec.TryGetProp(item, "gainRangeDb", out var gdrAlias) && gdrAlias.ValueKind == JsonValueKind.Array)
            {
                tr.GainDbRange = ReadFloatArray(gdrAlias);
                warnings.Add($"scatterTracks[{index}]: 'gainRangeDb' is a deprecated alias; treated as 'gainDbRange'. Please prefer 'gainDbRange'.");
            }
            if (JsonCodec.TryGetProp(item, "pitchRange", out var pr) && pr.ValueKind == JsonValueKind.Array) tr.PitchRange = ReadFloatArray(pr);
            if (JsonCodec.TryGetProp(item, "panRange", out var pnr) && pnr.ValueKind == JsonValueKind.Array) tr.PanRange = ReadFloatArray(pnr);
            if (JsonCodec.TryGetProp(item, "distanceRangeM", out var dsr) && dsr.ValueKind == JsonValueKind.Array) tr.DistanceRangeM = ReadFloatArray(dsr);
            if (JsonCodec.TryGetProp(item, "azimuthRangeDeg", out var azr) && azr.ValueKind == JsonValueKind.Array) tr.AzimuthRangeDeg = ReadFloatArray(azr);
            if (JsonCodec.TryGetProp(item, "elevationRangeDeg", out var elr) && elr.ValueKind == JsonValueKind.Array) tr.ElevationRangeDeg = ReadFloatArray(elr);
            if (JsonCodec.TryGetProp(item, "areaWeightedDistance", out var awd) && (awd.ValueKind == JsonValueKind.True || awd.ValueKind == JsonValueKind.False)) tr.AreaWeightedDistance = awd.GetBoolean();
            if (JsonCodec.TryGetProp(item, "stereoWidth", out var sw) && JsonCodec.TryGetFloat(sw, out float swv)) tr.StereoWidth = swv;
            if (JsonCodec.TryGetProp(item, "reverbSend", out var rs) && JsonCodec.TryGetFloat(rs, out float rsv)) tr.ReverbSend = rsv;
            if (JsonCodec.TryGetProp(item, "fadeInSec", out var fi) && JsonCodec.TryGetFloat(fi, out float fiv)) tr.FadeInSec = fiv;
            if (JsonCodec.TryGetProp(item, "fadeOutSec", out var fo) && JsonCodec.TryGetFloat(fo, out float fov)) tr.FadeOutSec = fov;
            if (JsonCodec.TryGetProp(item, "maxEvents", out var me) && me.TryGetInt32(out int mev))
            {
                int clampedEv = MathEx.Clamp(mev, 1, MaxScatterEventsPerTrack);
                if (clampedEv != mev)
                    warnings.Add($"scatterTracks[{index}].maxEvents={mev} clamped to [1..{MaxScatterEventsPerTrack}] -> {clampedEv}.");
                tr.MaxEvents = clampedEv;
            }
            return tr;
        }

        private static TimelineSpatialReverbSpec ParseSpatialReverb(JsonElement item, List<string> warnings)
        {
            CollectUnknownKeys(item, AllowedSpatialReverbKeys, "spatialReverb", warnings);
            var rv = new TimelineSpatialReverbSpec();
            if (JsonCodec.TryGetProp(item, "enabled", out var en) && (en.ValueKind == JsonValueKind.True || en.ValueKind == JsonValueKind.False)) rv.Enabled = en.GetBoolean();
            if (JsonCodec.TryGetProp(item, "rt60Sec", out var rt) && JsonCodec.TryGetFloat(rt, out float rtv)) rv.Rt60Sec = rtv;
            if (JsonCodec.TryGetProp(item, "preDelayMs", out var pd) && JsonCodec.TryGetFloat(pd, out float pdv)) rv.PreDelayMs = pdv;
            if (JsonCodec.TryGetProp(item, "damping", out var dmp) && JsonCodec.TryGetFloat(dmp, out float dmpv)) rv.Damping = dmpv;
            if (JsonCodec.TryGetProp(item, "diffusion", out var dif) && JsonCodec.TryGetFloat(dif, out float difv)) rv.Diffusion = difv;
            if (JsonCodec.TryGetProp(item, "stereoWidth", out var sw) && JsonCodec.TryGetFloat(sw, out float swv)) rv.StereoWidth = swv;
            if (JsonCodec.TryGetProp(item, "wetMix", out var wm) && JsonCodec.TryGetFloat(wm, out float wmv)) rv.WetMix = wmv;
            if (JsonCodec.TryGetProp(item, "criticalDistanceM", out var cd) && JsonCodec.TryGetFloat(cd, out float cdv)) rv.CriticalDistanceM = cdv;
            return rv;
        }


        public object HandleExpandActionParts(JsonElement args)
        {
            MaterialId defaultMatA = MaterialId.Steel;
            ShapeKind defaultShapeA = ShapeKind.Box;
            MaterialId defaultMatB = MaterialId.Aluminum;
            ShapeKind defaultShapeB = ShapeKind.Box;
            float defaultTempo = 1.0f;
            float defaultForce = 1.0f;
            float defaultTightness = 0.5f;

            if (JsonCodec.TryGetProp(args, "materialA", out var mAEl) && mAEl.ValueKind != JsonValueKind.Null)
            {
                if (!JsonCodec.TryParseEnumStrict(mAEl, out defaultMatA))
                    throw new ArgumentException($"Invalid materialA: '{mAEl}'.");
            }
            if (JsonCodec.TryGetProp(args, "shapeA", out var sAEl) && sAEl.ValueKind != JsonValueKind.Null)
            {
                if (!JsonCodec.TryParseEnumStrict(sAEl, out defaultShapeA))
                    throw new ArgumentException($"Invalid shapeA: '{sAEl}'.");
            }
            if (JsonCodec.TryGetProp(args, "materialB", out var mBEl) && mBEl.ValueKind != JsonValueKind.Null)
            {
                if (!JsonCodec.TryParseEnumStrict(mBEl, out defaultMatB))
                    throw new ArgumentException($"Invalid materialB: '{mBEl}'.");
            }
            if (JsonCodec.TryGetProp(args, "shapeB", out var sBEl) && sBEl.ValueKind != JsonValueKind.Null)
            {
                if (!JsonCodec.TryParseEnumStrict(sBEl, out defaultShapeB))
                    throw new ArgumentException($"Invalid shapeB: '{sBEl}'.");
            }
            if (JsonCodec.TryGetProp(args, "tempoScale", out var tEl) && JsonCodec.TryGetFloat(tEl, out float tv))
                defaultTempo = MathEx.Clamp(tv, 0.25f, 4.0f);
            if (JsonCodec.TryGetProp(args, "forceScale", out var fEl) && JsonCodec.TryGetFloat(fEl, out float fv))
                defaultForce = MathEx.Clamp(fv, 0.2f, 2.5f);
            if (JsonCodec.TryGetProp(args, "tightness", out var tgEl) && JsonCodec.TryGetFloat(tgEl, out float tgv))
                defaultTightness = MathEx.Clamp01(tgv);

            AtomicRecipe baseOptions = new AtomicRecipe();
            if (JsonCodec.TryGetProp(args, "recipeOptions", out var optEl) && optEl.ValueKind != JsonValueKind.Null)
            {
                baseOptions = JsonCodec.ParseAtomicRecipeOptions(optEl);
            }

            // Case 1: 複数動作パーツの組み合わせ（＋任意追加 layers）を AtomicRecipe へ展開
            if (JsonCodec.TryGetProp(args, "actionParts", out var partsEl) && partsEl.ValueKind == JsonValueKind.Array && partsEl.GetArrayLength() > 0)
            {
                int partCount = partsEl.GetArrayLength();
                if (partCount > 32)
                    throw new ArgumentException($"actionParts count ({partCount}) exceeds maximum (32).");

                var placements = new List<ActionPartPlacement>(partCount);
                foreach (var item in partsEl.EnumerateArray())
                    placements.Add(JsonCodec.ParseActionPartPlacement(item, $"actionParts[{placements.Count}]"));

                List<AtomicLayer>? extraLayers = null;
                if (JsonCodec.TryGetProp(args, "layers", out var layersEl) && layersEl.ValueKind == JsonValueKind.Array && layersEl.GetArrayLength() > 0)
                {
                    if (layersEl.GetArrayLength() > AtomicRecipeSynthesizer.MaxLayers)
                        throw new ArgumentException($"layers count exceeds maximum ({AtomicRecipeSynthesizer.MaxLayers}).");
                    extraLayers = new List<AtomicLayer>(layersEl.GetArrayLength());
                    foreach (var lItem in layersEl.EnumerateArray())
                        extraLayers.Add(JsonCodec.ParseAtomicLayer(lItem, $"layers[{extraLayers.Count}]", baseOptions.TempoScale));
                }

                ActionPartComposeResult composed = ActionPartCatalog.ComposeRecipe(baseOptions, placements, extraLayers);
                return new
                {
                    mode = "expanded_assembly",
                    partCount = placements.Count,
                    layerCount = composed.Recipe.Layers.Count,
                    partRanges = SerializePartRanges(composed.PartRanges),
                    recipe = JsonCodec.SerializeAtomicRecipeForMcp(composed.Recipe)
                };
            }

            // Case 2: 単一 partId の展開定義（参考レシピ / 細部調整の出発点）
            if (JsonCodec.TryGetProp(args, "partId", out var pidEl) && pidEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(pidEl.GetString()))
            {
                string partId = pidEl.GetString()!.Trim();
                ActionPartDefinition? def = ActionPartCatalog.FindById(partId);
                if (def == null)
                    throw new ArgumentException($"Unknown partId: '{partId}'.");

                var placement = new ActionPartPlacement
                {
                    PartId = def.Id,
                    TimeSec = 0f,
                    Gain = 1.0f,
                    Pan = 0f,
                    MaterialA = defaultMatA,
                    ShapeA = defaultShapeA,
                    MaterialB = defaultMatB,
                    ShapeB = defaultShapeB,
                    TempoScale = defaultTempo,
                    ForceScale = defaultForce,
                    Tightness = defaultTightness
                };

                if (string.IsNullOrWhiteSpace(baseOptions.Name) || baseOptions.Name == "Untitled Atomic Recipe")
                    baseOptions.Name = def.Id;
                ActionPartComposeResult composed = ActionPartCatalog.ComposeRecipe(baseOptions, new[] { placement }, null);

                return new
                {
                    mode = "single_part",
                    part = BuildActionPartEntry(def, includeLayers: true, compact: false, defaultMatA, defaultShapeA, defaultMatB, defaultShapeB, defaultTempo, defaultForce, defaultTightness),
                    recipe = JsonCodec.SerializeAtomicRecipeForMcp(composed.Recipe)
                };
            }

            // Case 3: カタログ一覧（カテゴリ絞り込み・任意で展開 layers 添付）
            ActionPartCategory? catFilter = null;
            if (JsonCodec.TryGetProp(args, "category", out var catEl) && catEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(catEl.GetString()))
            {
                if (!ActionPartCatalog.TryParseCategory(catEl.GetString()!, out ActionPartCategory parsedCat))
                    throw new ArgumentException($"Unknown action part category: '{catEl.GetString()}'.");
                catFilter = parsedCat;
            }

            bool includeLayers = JsonCodec.TryGetProp(args, "includeLayers", out var ilEl)
                ? ilEl.ValueKind == JsonValueKind.True
                : catFilter.HasValue;

            List<object> entries = BuildActionPartsCatalogView(
                catFilter,
                substringFilter: null,
                includeLayers,
                compact: false,
                defaultMatA, defaultShapeA, defaultMatB, defaultShapeB,
                defaultTempo, defaultForce, defaultTightness);

            return new
            {
                mode = "catalog",
                count = entries.Count,
                category = catFilter.HasValue ? ActionPartCatalog.GetCategoryId(catFilter.Value) : null,
                parts = entries
            };
        }

        private static List<object> BuildActionPartsCatalogView(
            ActionPartCategory? categoryFilter,
            string? substringFilter,
            bool includeLayers,
            bool compact,
            MaterialId matA,
            ShapeKind shapeA,
            MaterialId matB,
            ShapeKind shapeB,
            float tempoScale,
            float forceScale,
            float tightness)
        {
            var list = new List<object>();
            for (int i = 0; i < ActionPartCatalog.All.Count; i++)
            {
                ActionPartDefinition def = ActionPartCatalog.All[i];
                if (categoryFilter.HasValue && def.Category != categoryFilter.Value)
                    continue;
                if (!string.IsNullOrWhiteSpace(substringFilter))
                {
                    string f = substringFilter.Trim();
                    bool matched = def.Id.Contains(f, StringComparison.OrdinalIgnoreCase)
                        || def.DisplayNameJa.Contains(f, StringComparison.OrdinalIgnoreCase)
                        || def.DisplayNameEn.Contains(f, StringComparison.OrdinalIgnoreCase)
                        || ActionPartCatalog.GetCategoryId(def.Category).Contains(f, StringComparison.OrdinalIgnoreCase)
                        || ActionPartCatalog.GetCategoryLabelJa(def.Category).Contains(f, StringComparison.OrdinalIgnoreCase)
                        || ActionPartCatalog.GetCategoryLabelEn(def.Category).Contains(f, StringComparison.OrdinalIgnoreCase);
                    if (!matched) continue;
                }
                list.Add(BuildActionPartEntry(def, includeLayers, compact, matA, shapeA, matB, shapeB, tempoScale, forceScale, tightness));
            }
            return list;
        }

        private static object BuildActionPartEntry(
            ActionPartDefinition def,
            bool includeLayers,
            bool compact,
            MaterialId matA,
            ShapeKind shapeA,
            MaterialId matB,
            ShapeKind shapeB,
            float tempoScale,
            float forceScale,
            float tightness)
        {
            List<AtomicLayer> layers = def.BuildLayers(matA, shapeA, matB, shapeB, tempoScale, forceScale, tightness);
            if (compact && !includeLayers)
            {
                return new
                {
                    id = def.Id,
                    category = ActionPartCatalog.GetCategoryId(def.Category),
                    categoryLabelJa = ActionPartCatalog.GetCategoryLabelJa(def.Category),
                    displayNameJa = def.DisplayNameJa,
                    displayNameEn = def.DisplayNameEn,
                    layerCount = layers.Count
                };
            }
            var kinds = new List<string>(layers.Count);
            for (int i = 0; i < layers.Count; i++)
                kinds.Add(layers[i].Kind.ToString());

            return new
            {
                id = def.Id,
                category = ActionPartCatalog.GetCategoryId(def.Category),
                categoryLabelJa = ActionPartCatalog.GetCategoryLabelJa(def.Category),
                categoryLabelEn = ActionPartCatalog.GetCategoryLabelEn(def.Category),
                displayNameJa = def.DisplayNameJa,
                displayNameEn = def.DisplayNameEn,
                summary = def.Summary,
                layerCount = layers.Count,
                primitiveKinds = kinds,
                defaultLayers = includeLayers ? layers.ConvertAll(JsonCodec.SerializeAtomicLayer) : null
            };
        }

        private static List<object> SerializePartRanges(IReadOnlyList<ActionPartExpandedRange> ranges)
        {
            var list = new List<object>(ranges.Count);
            for (int i = 0; i < ranges.Count; i++)
            {
                ActionPartExpandedRange r = ranges[i];
                list.Add(new
                {
                    partIndex = r.PartIndex,
                    partId = r.PartId,
                    displayNameJa = r.DisplayNameJa,
                    displayNameEn = r.DisplayNameEn,
                    timeSec = Math.Round(r.TimeSec, 4),
                    layerStartIndex = r.LayerStartIndex,
                    layerCount = r.LayerCount
                });
            }
            return list;
        }

        public object HandleSynthesizeInverse(JsonElement args)
        {
            if (!JsonCodec.TryGetProp(args, "inverseScene", out var invEl))
                throw new ArgumentException("Required parameter 'inverseScene' is missing.");
            InverseSceneSpec spec = JsonCodec.ParseInverseScene(invEl);
            bool writePhysse = ReadWritePhysseFlag(args);
            bool allowOverwrite = ReadOverwriteFlag(args);
            WavBitDepth bitDepth = WavBitDepth.Pcm16;
            if (JsonCodec.TryGetProp(args, "bitDepth", out var bdEl) && JsonCodec.TryGetInt(bdEl, out int bdv))
            {
                bitDepth = bdv switch
                {
                    24 => WavBitDepth.Pcm24,
                    32 => WavBitDepth.Float32,
                    _ => WavBitDepth.Pcm16
                };
                spec.Export.BitDepth = bitDepth;
            }

            string? rawOutputPath = JsonCodec.TryGetProp(args, "outputPath", out var opEl) && opEl.ValueKind == JsonValueKind.String
                ? opEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(rawOutputPath))
            {
                string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(spec.Name) ? "inverse_scene" : spec.Name);
                rawOutputPath = Path.Combine(_defaultOutputDir, $"{safeName}_{spec.Seed}.wav");
            }

            var plan = _pathGuard.CreatePlan();
            string outputPath = plan.AddOutput("outputPath", rawOutputPath!, OutputFileKind.Wav);
            string? physsePath = writePhysse
                ? plan.AddOutput("physsePath", BuildCompanionPhyssePath(outputPath), OutputFileKind.Physse)
                : null;
            plan.Validate(allowOverwrite);
            EnsureParentDirectory(outputPath);

            CompiledInversePlan compiled = PhysSEEngine.CompileInverse(spec);
            RenderResult result = InverseCoupledSynthesizer.RenderPlan(compiled);
            WavEncoder.WriteWavFile(outputPath, result, bitDepth);
            if (physsePath != null)
                JsonCodec.SavePhysseDocumentForRecipe(physsePath, compiled.BuildCompanionAtomicRecipe(), null, null, bitDepth);
            ComputeSignalHealth(result.Samples, out bool isSilent, out bool clipped);

            var response = new Dictionary<string, object>
            {
                ["name"] = spec.Name,
                ["outputPath"] = outputPath,
                ["physsePath"] = PhyssePathForResponse(physsePath),
                ["durationSec"] = Math.Round(result.DurationSec, 4),
                ["impactCount"] = compiled.Impacts.Count,
                ["slideCount"] = compiled.Slides.Count,
                ["fractureCount"] = compiled.Fractures.Count,
                ["rollingCount"] = compiled.Rolls.Count,
                ["rotaryRatchetCount"] = compiled.RotaryRatchets.Count,
                ["elasticRingCount"] = compiled.ElasticRings.Count,
                ["sheetDeformationCount"] = compiled.SheetDeformations.Count,
                ["fluidPourCount"] = compiled.FluidPours.Count,
                ["fluidImpactCount"] = compiled.FluidImpacts.Count,
                ["airflowCount"] = compiled.Airflows.Count,
                ["combustionCount"] = compiled.Combustions.Count,
                ["isSilent"] = isSilent,
                ["clipped"] = clipped,
                ["wasSoftLimited"] = result.WasSoftLimited
            };
            if (JsonCodec.TryGetProp(args, "includeDerivedSummary", out var summaryEl) && summaryEl.ValueKind == JsonValueKind.True)
            {
                var derivedParts = new List<object>(spec.Parts.Count);
                foreach (var part in spec.Parts)
                {
                    DerivedPartPhysics derived = compiled.PartsById[part.Id];
                    derivedParts.Add(new
                    {
                        massKg = derived.MassKg,
                        isHollow = derived.IsHollow,
                        panelFreqXzHz = derived.PanelFreqXzHz,
                        enclosedAirSpringFreqHz = derived.EnclosedAirSpringFreqHz,
                        derivedSupportDecayMs = derived.DerivedSupportDecayMs
                    });
                }
                response["derivedParts"] = derivedParts;
            }
            return response;
        }

        public object HandleSynthesizeRecipe(JsonElement args)
        {
            if (!JsonCodec.TryGetProp(args, "recipe", out var recipeEl) || recipeEl.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("必須パラメータ 'recipe' が指定されていません。");

            AtomicRecipe recipe = JsonCodec.ParseAtomicRecipeWithMeta(recipeEl,
                out List<ActionPartExpandedRange>? partRanges, out List<ActionPartPlacement>? placements);
            bool writePhysse = ReadWritePhysseFlag(args);
            bool returnExpandedRecipe = JsonCodec.TryGetProp(args, "returnExpandedRecipe", out var reEl) && reEl.ValueKind == JsonValueKind.True;

            WavBitDepth bitDepth = WavBitDepth.Pcm16;
            if (JsonCodec.TryGetProp(args, "bitDepth", out var bdEl) && JsonCodec.TryGetInt(bdEl, out int bdv))
            {
                bitDepth = bdv switch
                {
                    24 => WavBitDepth.Pcm24,
                    32 => WavBitDepth.Float32,
                    _ => WavBitDepth.Pcm16
                };
            }

            bool allowOverwrite = ReadOverwriteFlag(args);
            string? rawOutputPath = JsonCodec.TryGetProp(args, "outputPath", out var opEl) && opEl.ValueKind == JsonValueKind.String
                ? opEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(rawOutputPath))
            {
                string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(recipe.Name) ? "atomic_recipe" : recipe.Name);
                rawOutputPath = Path.Combine(_defaultOutputDir, $"{safeName}_{recipe.Seed}.wav");
            }

            var plan = _pathGuard.CreatePlan();
            string outputPath = plan.AddOutput("outputPath", rawOutputPath!, OutputFileKind.Wav);
            string? physsePath = writePhysse
                ? plan.AddOutput("physsePath", BuildCompanionPhyssePath(outputPath), OutputFileKind.Physse)
                : null;
            plan.Validate(allowOverwrite);
            EnsureParentDirectory(outputPath);

            RenderResult result = PhysSEEngine.RenderRecipe(recipe);
            WavEncoder.WriteWavFile(outputPath, result, bitDepth);
            if (physsePath != null)
                JsonCodec.SavePhysseDocumentForRecipe(physsePath, recipe, placements, partRanges, bitDepth);
            ComputeSignalHealth(result.Samples, out bool recipeSilent, out bool recipeClipped);

            return new
            {
                name = recipe.Name,
                outputPath,
                physsePath = PhyssePathForResponse(physsePath),
                durationSec = Math.Round(result.DurationSec, 4),
                isSilent = recipeSilent,
                clipped = recipeClipped,
                wasSoftLimited = result.WasSoftLimited,
                expandedLayerCount = partRanges != null ? (int?)recipe.Layers.Count : null,
                partRanges = returnExpandedRecipe && partRanges != null ? SerializePartRanges(partRanges) : null,
                expandedRecipe = returnExpandedRecipe ? JsonCodec.SerializeAtomicRecipeForMcp(recipe) : null
            };
        }

        private static bool TryParseAudioOpType(string raw, out AudioOpType type)
        {
            string norm = raw.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim();
            return Enum.TryParse(norm, ignoreCase: true, out type);
        }

        private static float[] ReadFloatArray(JsonElement arr)
        {
            var list = new List<float>();
            foreach (var el in arr.EnumerateArray())
            {
                if (JsonCodec.TryGetFloat(el, out float v)) list.Add(v);
            }
            return list.ToArray();
        }

        private static bool TryReadRange(JsonElement parent, string name, out float min, out float max)
        {
            min = 0f;
            max = 0f;
            if (!JsonCodec.TryGetProp(parent, name, out var arr) || arr.ValueKind != JsonValueKind.Array)
                return false;
            float[] vals = ReadFloatArray(arr);
            if (vals.Length < 2) return false;
            min = Math.Min(vals[0], vals[1]);
            max = Math.Max(vals[0], vals[1]);
            return true;
        }

        private static string GetRequiredString(JsonElement obj, string propName)
        {
            if (JsonCodec.TryGetProp(obj, propName, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                return el.GetString()!;
            throw new ArgumentException($"必須パラメータ '{propName}' が指定されていません。");
        }

        private string ResolveTargetDirectory(string? outputPath, string? outputDir)
        {
            if (!string.IsNullOrWhiteSpace(outputDir))
                return _pathGuard.ResolveOutputDirectory(outputDir);
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                string resolved = _pathGuard.ResolveOutputPath(outputPath!, out _);
                string? dir = Path.GetDirectoryName(resolved);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return _pathGuard.DefaultOutputDir;
        }

        private static void EnsureParentDirectory(string filePath)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }
    }
}
