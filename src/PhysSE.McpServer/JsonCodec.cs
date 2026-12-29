using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using PhysSE.Core;

namespace PhysSE.McpServer
{
    public static class JsonCodec
    {
        public const long MaxExternalJsonBytes = 2L * 1024L * 1024L; // 2 MiB
        public const int MaxCompoundActionSteps = 64;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static readonly JsonSerializerOptions SceneJsonOptions = CreateSceneJsonOptions(snakeCasePhenomenon: true);
        public static readonly JsonSerializerOptions PhysseDocumentJsonOptions = CreateSceneJsonOptions(snakeCasePhenomenon: false);
        public static readonly JsonSerializerOptions McpResultOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            IncludeFields = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new PhenomenonIdStjConverter(), new JsonStringEnumConverter() }
        };
        public static readonly JsonSerializerOptions WireLineOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static readonly JsonSerializerOptions ErrorLineOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static JsonSerializerOptions CreateSceneJsonOptions(bool snakeCasePhenomenon)
        {
            var resolver = new DefaultJsonTypeInfoResolver();
            resolver.Modifiers.Add(static typeInfo =>
            {
                if (typeInfo.Type != typeof(PhysSESceneState)) return;
                for (int i = 0; i < typeInfo.Properties.Count; i++)
                {
                    if (string.Equals(typeInfo.Properties[i].Name, nameof(PhysSESceneState.PresetName), StringComparison.OrdinalIgnoreCase))
                    {
                        typeInfo.Properties[i].ShouldSerialize = static (_, _) => false;
                    }
                }
            });

            var options = new JsonSerializerOptions
            {
                IncludeFields = true,
                PropertyNameCaseInsensitive = true,
                WriteIndented = true,
                TypeInfoResolver = resolver
            };
            // PhysSE_3D reads .physse documents using the original enum names.
            if (snakeCasePhenomenon)
                options.Converters.Add(new PhenomenonIdStjConverter());
            options.Converters.Add(new JsonStringEnumConverter());
            options.Converters.Add(new Vec3StjConverter());
            return options;
        }

        public static string ToPhenomenonSnakeCase(PhenomenonId id)
        {
            return PhysSEEngine.GetPhenomenonSnakeCase(id);
        }

        public static bool TryParsePhenomenonId(string? raw, out PhenomenonId id)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                id = PhenomenonId.ContactFluid;
                return false;
            }

            string normalized = raw.Trim().ToLowerInvariant().Replace("-", "_");
            switch (normalized)
            {
                case "contact_fluid":
                case "contactfluid":
                    id = PhenomenonId.ContactFluid;
                    return true;
                case "flowing_water":
                case "flowingwater":
                    id = PhenomenonId.FlowingWater;
                    return true;
                case "air_wind":
                case "airwind":
                    id = PhenomenonId.AirWind;
                    return true;
                case "balloon_burst":
                case "balloonburst":
                    id = PhenomenonId.BalloonBurst;
                    return true;
                case "flame_combustion":
                case "flamecombustion":
                    id = PhenomenonId.FlameCombustion;
                    return true;
                case "paper_sheet":
                case "papersheet":
                    id = PhenomenonId.PaperSheet;
                    return true;
                case "spring_ratchet":
                case "springratchet":
                    id = PhenomenonId.SpringRatchet;
                    return true;
                case "sizzle_cut":
                case "sizzlecut":
                    id = PhenomenonId.SizzleCut;
                    return true;
                case "compound_action":
                case "compoundaction":
                    id = PhenomenonId.CompoundAction;
                    return true;
                case "atomic_recipe":
                case "atomicrecipe":
                    id = PhenomenonId.AtomicRecipe;
                    return true;
                case "inverse_scene":
                case "inversescene":
                    id = PhenomenonId.InverseScene;
                    return true;
                default:
                    if (Enum.TryParse(raw.Trim(), ignoreCase: true, out id) && Enum.IsDefined(typeof(PhenomenonId), id))
                        return true;
                    id = PhenomenonId.ContactFluid;
                    return false;
            }
        }

        public static bool TryParsePhenomenonId(JsonElement el, out PhenomenonId id)
        {
            if (el.ValueKind == JsonValueKind.String)
                return TryParsePhenomenonId(el.GetString(), out id);
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int intVal) && Enum.IsDefined(typeof(PhenomenonId), intVal))
            {
                id = (PhenomenonId)intVal;
                return true;
            }
            id = PhenomenonId.ContactFluid;
            return false;
        }

        private sealed class PhenomenonIdStjConverter : JsonConverter<PhenomenonId>
        {
            public override PhenomenonId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    string? raw = reader.GetString();
                    if (TryParsePhenomenonId(raw, out PhenomenonId id))
                        return id;
                    throw new JsonException($"Invalid PhenomenonId value: '{raw}'");
                }
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int intVal) && Enum.IsDefined(typeof(PhenomenonId), intVal))
                {
                    return (PhenomenonId)intVal;
                }
                throw new JsonException($"PhenomenonId requires string or integer, got {reader.TokenType}");
            }

            public override void Write(Utf8JsonWriter writer, PhenomenonId value, JsonSerializerOptions options)
            {
                writer.WriteStringValue(ToPhenomenonSnakeCase(value));
            }
        }

        private sealed class Vec3StjConverter : JsonConverter<Vec3>
        {
            public override Vec3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.Null)
                    return Vec3.Zero;

                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    float[] arr = new float[3];
                    int i = 0;
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (i >= 3 || reader.TokenType != JsonTokenType.Number
                            || !reader.TryGetSingle(out float value) || !float.IsFinite(value))
                            throw new JsonException("Vec3 array must contain exactly 3 finite numbers.");
                        arr[i] = value;
                        i++;
                    }
                    if (i != 3 || reader.TokenType != JsonTokenType.EndArray)
                        throw new JsonException("Vec3 array must contain exactly 3 finite numbers.");
                    return new Vec3(arr[0], arr[1], arr[2]);
                }

                if (reader.TokenType != JsonTokenType.StartObject)
                    throw new JsonException($"Vec3 requires JSON object or [x,y,z] array, got {reader.TokenType}");

                float x = 0f, y = 0f, z = 0f;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject)
                        return new Vec3(x, y, z);
                    if (reader.TokenType != JsonTokenType.PropertyName) continue;

                    string? name = reader.GetString();
                    if (!reader.Read()) break;

                    if (string.Equals(name, "X", StringComparison.OrdinalIgnoreCase)) x = ReadFloat(ref reader);
                    else if (string.Equals(name, "Y", StringComparison.OrdinalIgnoreCase)) y = ReadFloat(ref reader);
                    else if (string.Equals(name, "Z", StringComparison.OrdinalIgnoreCase)) z = ReadFloat(ref reader);
                    else reader.Skip();
                }
                return new Vec3(x, y, z);
            }

            public override void Write(Utf8JsonWriter writer, Vec3 value, JsonSerializerOptions options)
            {
                writer.WriteStartObject();
                writer.WriteNumber("X", value.X);
                writer.WriteNumber("Y", value.Y);
                writer.WriteNumber("Z", value.Z);
                writer.WriteEndObject();
            }

            private static float ReadFloat(ref Utf8JsonReader reader)
            {
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetSingle(out float num) && float.IsFinite(num))
                    return num;
                if (reader.TokenType == JsonTokenType.String
                    && float.TryParse(reader.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
                    && float.IsFinite(v))
                    return v;
                return 0f;
            }
        }

        public static string SerializeScene(PhysSESceneState state)
        {
            return JsonSerializer.Serialize(state, SceneJsonOptions);
        }

        public static void SaveSceneToFile(string filePath, PhysSESceneState state)
            => WriteSceneJson(filePath, SerializeScene(state));

        private static void WriteSceneJson(string filePath, string json)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, json, Utf8NoBom);
        }

        public static string SerializePhysseDocumentForScene(PhysSESceneState state)
            => JsonSerializer.Serialize(state, PhysseDocumentJsonOptions);

        public static void SavePhysseDocumentForScene(string filePath, PhysSESceneState state)
            => WriteSceneJson(filePath, SerializePhysseDocumentForScene(state));

        public static void SavePhysseDocumentForRecipe(
            string filePath, AtomicRecipe recipe, IReadOnlyList<ActionPartPlacement>? placements,
            IReadOnlyList<ActionPartExpandedRange>? partRanges, WavBitDepth bitDepth = WavBitDepth.Pcm16)
            => WriteSceneJson(filePath, SerializePhysseDocumentForRecipe(recipe, placements, partRanges, bitDepth));

        public static string SerializePhysseDocumentForRecipe(
            AtomicRecipe recipe, IReadOnlyList<ActionPartPlacement>? placements,
            IReadOnlyList<ActionPartExpandedRange>? partRanges, WavBitDepth bitDepth = WavBitDepth.Pcm16)
        {
            var state = new PhysSESceneState
            {
                Phenomenon = PhenomenonId.AtomicRecipe,
                SynthesisMode = SynthesisMode.Compound,
                AtomicRecipe = recipe.Clone(),
                Simulation = { Seed = recipe.Seed },
                Export =
                {
                    SampleRate = recipe.SampleRate,
                    BitDepth = bitDepth,
                    AutoNormalize = recipe.AutoNormalize,
                    TargetPeakDb = recipe.TargetPeakDb,
                    TrimSilence = recipe.TrimSilence,
                    UsagePreset = recipe.Channels <= 1
                        ? ExportUsagePreset.VRChatSpatialMonoDry
                        : ExportUsagePreset.StandaloneStereoWet
                }
            };
            if (recipe.Cavity != null)
                state.Cavity = recipe.Cavity.Clone();

            string json = SerializePhysseDocumentForScene(state);
            if (placements is not { Count: > 0 } || partRanges is not { Count: > 0 })
                return json;
            if (placements.Count != partRanges.Count)
                throw new ArgumentException("Each action part placement requires one expanded range.", nameof(partRanges));

            var root = JsonNode.Parse(json)!.AsObject();
            root["actionPartTracks"] = BuildActionPartTracks(state.AtomicRecipe.Layers, placements, partRanges);
            return root.ToJsonString(PhysseDocumentJsonOptions);
        }

        private static JsonArray BuildActionPartTracks(
            IReadOnlyList<AtomicLayer> layers, IReadOnlyList<ActionPartPlacement> placements,
            IReadOnlyList<ActionPartExpandedRange> partRanges)
        {
            var tracks = new JsonArray();
            var covered = new bool[layers.Count];
            for (int i = 0; i < partRanges.Count; i++)
            {
                var range = partRanges[i];
                var placement = placements[i];
                var def = ActionPartCatalog.FindById(range.PartId)
                    ?? throw new ArgumentException($"Unknown action part '{range.PartId}'.", nameof(partRanges));
                var primitives = new List<object>(range.LayerCount);
                for (int j = 0; j < range.LayerCount; j++)
                {
                    int layerIdx = range.LayerStartIndex + j;
                    var layer = layers[layerIdx];
                    covered[layerIdx] = true;
                    primitives.Add(new
                    {
                        Name = layer.Kind.ToString(),
                        RelativeOffsetSec = Math.Max(0f, layer.TimeSec - placement.TimeSec),
                        layer.Pan,
                        GainDb = 0f,
                        SourceIndex = layerIdx,
                        RigKind = InferRigKind(layer.Kind),
                        Layer = layer.Clone()
                    });
                }

                float gainDb = placement.Gain > 1e-4f ? 20f * MathF.Log10(placement.Gain) : -60f;
                tracks.Add(JsonSerializer.SerializeToNode(new
                {
                    Name = def.DisplayNameJa,
                    ActionPartId = range.PartId,
                    ActionPartDisplayName = range.DisplayNameJa,
                    ActionPartGroupId = i + 1,
                    RigKind = def.VisualKind == ActionPartVisualKind.LockSwitch ? "LatchStriker" : def.VisualKind.ToString(),
                    placement.MaterialA,
                    placement.MaterialB,
                    placement.ShapeA,
                    placement.ShapeB,
                    placement.TempoScale,
                    placement.DurationSec,
                    placement.ForceScale,
                    placement.Tightness,
                    OffsetSec = Math.Max(0f, placement.TimeSec),
                    GainDb = Math.Clamp(gainDb, -24f, 12f),
                    placement.Pan,
                    PitchScale = 1f,
                    IsMuted = false,
                    IsSolo = false,
                    TrimStartSec = 0f,
                    TrimEndSec = (float?)null,
                    FadeInSec = 0f,
                    FadeOutSec = 0f,
                    IsExpandedStem = true,
                    IsDecomposedPrimitive = false,
                    StemSourceIndex = range.LayerStartIndex,
                    DecomposedLayer = (AtomicLayer?)null,
                    Primitives = primitives
                }, PhysseDocumentJsonOptions));
            }

            // Explicit layers in a hybrid recipe remain independently editable.
            int nextGroupId = partRanges.Count + 1;
            for (int layerIdx = 0; layerIdx < layers.Count; layerIdx++)
            {
                if (covered[layerIdx]) continue;
                var layer = layers[layerIdx];
                tracks.Add(JsonSerializer.SerializeToNode(new
                {
                    Name = layer.Kind.ToString(),
                    ActionPartGroupId = nextGroupId++,
                    RigKind = InferRigKind(layer.Kind),
                    OffsetSec = Math.Max(0f, layer.TimeSec),
                    layer.Pan,
                    IsExpandedStem = true,
                    IsDecomposedPrimitive = true,
                    StemSourceIndex = layerIdx,
                    DecomposedLayer = layer,
                    Primitives = Array.Empty<object>()
                }, PhysseDocumentJsonOptions));
            }
            return tracks;
        }

        private static string InferRigKind(AtomicPrimitiveKind kind) => kind switch
        {
            AtomicPrimitiveKind.RailSlide or AtomicPrimitiveKind.FrictionSlide or AtomicPrimitiveKind.MaterialFriction => "SlideRail",
            AtomicPrimitiveKind.CoilSpring => "CoilSpring",
            AtomicPrimitiveKind.RatchetTrain or AtomicPrimitiveKind.RotorHousing => "RatchetGear",
            AtomicPrimitiveKind.MechLatch or AtomicPrimitiveKind.HardClick or AtomicPrimitiveKind.MaterialImpact => "LatchStriker",
            _ => "ResonatorPulse"
        };

        public static PhysSESceneState DeserializeScene(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return ScenePresetLibrary.Presets[0].Factory();

            bool hadDeepWater = json.Contains("\"DeepWater\"", StringComparison.Ordinal);
            string migrated = json
                .Replace("\"WaterSurface\"", "\"Water\"", StringComparison.Ordinal)
                .Replace("\"WaterDrop\"", "\"Water\"", StringComparison.Ordinal)
                .Replace("\"DeepWater\"", "\"Water\"", StringComparison.Ordinal);

            PhysSESceneState? state = JsonSerializer.Deserialize<PhysSESceneState>(migrated, SceneJsonOptions);
            if (state == null)
                return ScenePresetLibrary.Presets[0].Factory();

            state.BodyA ??= new BodyParams { Label = "物体 A" };
            state.BodyB ??= new BodyParams { Label = "物体 B", IsStatic = true };
            state.Microphone ??= new MicrophoneParams();
            state.Room ??= new RoomParams();
            state.Simulation ??= new SimulationOptions();
            state.Export ??= new ExportSettings();
            state.Cavity ??= new CavityParams();
            state.Combustion ??= new CombustionParams();
            state.AirWind ??= new AirWindParams();
            state.FlowingWater ??= new FlowingWaterParams();
            state.PaperSheet ??= new PaperSheetParams();
            state.SpringRatchet ??= new SpringRatchetParams();
            state.SizzleCut ??= new SizzleCutParams();
            state.CompoundAction ??= new CompoundActionParams();
            if (!float.IsFinite(state.ContinuousDurationSec) || state.ContinuousDurationSec <= 0f)
                state.ContinuousDurationSec = 3.0f;

            if (hadDeepWater)
            {
                if (state.BodyB.Material == MaterialId.Water && state.BodyB.WaterDepth < 1.0f)
                    state.BodyB.WaterDepth = 1.80f;
                else if (state.BodyA.Material == MaterialId.Water && state.BodyA.WaterDepth < 1.0f)
                    state.BodyA.WaterDepth = 1.80f;
            }
            return state;
        }

        public static PhysSESceneState LoadSceneFromFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("シーン JSON ファイルパスが空です。", nameof(filePath));
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException($"シーン JSON ファイルが見つかりません: {filePath}", filePath);
            if (fi.Length > MaxExternalJsonBytes)
                throw new InvalidDataException($"外部プリセット JSON のサイズ ({fi.Length} bytes) が上限 ({MaxExternalJsonBytes} bytes) を超過しています。");
            string json = File.ReadAllText(filePath, Utf8NoBom);
            return DeserializeScene(json);
        }

        private static readonly HashSet<string> AllowedSceneKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "presetName", "synthesisMode", "phenomenon", "continuousDurationSec", "aimAtBodyB",
            "bodyA", "bodyB", "microphone", "room", "simulation", "export",
            "cavity", "combustion", "airWind", "flowingWater", "paperSheet", "springRatchet", "sizzleCut", "compoundAction"
        };

        private static readonly HashSet<string> AllowedCavityKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lengthM", "damping", "apertureBrightness", "wetMix"
        };

        private static readonly HashSet<string> AllowedCombustionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "releaseEnergyJ", "pulseRateStartHz", "pulseRateEndHz", "regularity", "expansionMs", "turbulenceMix", "pulseMix", "crackleMix"
        };

        private static readonly HashSet<string> AllowedAirWindKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windSpeedStartMs", "windSpeedEndMs", "obstacleSizeMm", "turbulence", "gustIntensity", "gustBodyMix", "vortexMix", "buffetingMix",
            "leafRustleMix", "leafSizeMm", "leafDensity"
        };

        private static readonly HashSet<string> AllowedFlowingWaterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "flowSpeedMs", "waterDepthM", "slopeDeg", "bedRoughnessM", "aeration"
        };

        private static readonly HashSet<string> AllowedPlateResonanceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "support", "poissonRatio", "dampingRatio"
        };

        private static readonly HashSet<string> AllowedPaperSheetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "thicknessMm", "stiffness", "gestureSpeed", "eventCount", "frictionMix", "snapMix", "flutterMix"
        };

        private static readonly HashSet<string> AllowedSpringRatchetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "coilSizeMm", "tension", "teethRateStartHz", "teethRateEndHz", "ratchetMix", "springMix", "frictionMix"
        };

        private static readonly HashSet<string> AllowedSizzleCutKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "intensity", "crispness", "popRateHz", "chopCount", "sizzleMix", "steamMix", "cutMix", "boardImpactMix"
        };

        private static readonly HashSet<string> AllowedCompoundActionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "actionType", "tempoScale", "forceScale", "tightness", "steps"
        };

        private static readonly HashSet<string> AllowedBodyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "label", "material", "shape", "position", "velocity", "speedMs",
            "sizeMm", "sizeM", "size", "sizeMm3", "sizeM3",
            "sizeXMm", "sizeYMm", "sizeZMm", "sizeX", "sizeY", "sizeZ",
            "hardness", "resonance", "supportDecayMs", "roughness", "unevenness",
            "waterDepth", "isStatic", "slopeDeg", "aimAtBodyB", "plateResonance"
        };

        private static readonly HashSet<string> AllowedMicrophoneKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "position", "yawDeg", "pitchDeg", "stereoWidth"
        };

        private static readonly HashSet<string> AllowedRoomKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dimensions", "absorption", "enableReverb", "enableFloor",
            "floorMaterial", "floorHardness", "floorResonance", "floorRoughness", "floorUnevenness"
        };

        private static readonly HashSet<string> AllowedSimulationKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mode", "enableImpact", "enableFriction", "enableDebrisOrSplash", "strictContacts", "spatializeEmissions",
            "debrisAmount", "slideDurationSec", "durationSec",
            "enableAmbientScatter", "denseBedMix", "scatterRatePerSec", "scatterDistanceMaxM",
            "spatialReverbMix", "spatialReverbRt60Sec", "seed"
        };

        private static readonly HashSet<string> AllowedExportKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "usagePreset", "sampleRate", "bitDepth", "autoNormalize",
            "targetPeakDb", "outputGainDb", "trimSilence",
            "batchVelocitySteps", "batchVariationsPerStep", "fileNamePrefix"
        };

        private static void CollectUnknownSceneKeys(JsonElement obj, HashSet<string> allowed, string contextPath, List<string> warnings)
        {
            if (obj.ValueKind != JsonValueKind.Object) return;
            foreach (var prop in obj.EnumerateObject())
            {
                if (!allowed.Contains(prop.Name))
                    warnings.Add($"{contextPath}: unknown property '{prop.Name}' ignored.");
            }
        }

        public static List<string> ApplyScenePatch(PhysSESceneState state, JsonElement patch)
        {
            var warnings = new List<string>();
            if (patch.ValueKind != JsonValueKind.Object) return warnings;

            CollectUnknownSceneKeys(patch, AllowedSceneKeys, "scene", warnings);

            if (TryGetProp(patch, "presetName", out var pName) && pName.ValueKind == JsonValueKind.String)
                state.PresetName = pName.GetString() ?? state.PresetName;

            if (TryGetProp(patch, "phenomenon", out var phenEl))
            {
                if (TryParsePhenomenonId(phenEl, out PhenomenonId parsedPhen))
                    state.Phenomenon = parsedPhen;
                else
                    warnings.Add("scene.phenomenon: invalid PhenomenonId ignored.");
            }

            bool hasExplicitContinuousDuration = false;
            if (TryGetProp(patch, "continuousDurationSec", out var cdEl) && TryGetFloat(cdEl, out float cdv))
            {
                state.ContinuousDurationSec = MathEx.Clamp(cdv, 0.05f, 120.0f);
                hasExplicitContinuousDuration = true;
            }

            if (TryGetProp(patch, "bodyA", out var bodyAEl) && bodyAEl.ValueKind == JsonValueKind.Object)
                ApplyBodyPatch(state.BodyA, bodyAEl, "bodyA", warnings);

            if (TryGetProp(patch, "bodyB", out var bodyBEl) && bodyBEl.ValueKind == JsonValueKind.Object)
                ApplyBodyPatch(state.BodyB, bodyBEl, "bodyB", warnings);

            if (TryGetProp(patch, "microphone", out var micEl) && micEl.ValueKind == JsonValueKind.Object)
                ApplyMicrophonePatch(state.Microphone, micEl, "scene.microphone", warnings);

            if (TryGetProp(patch, "room", out var roomEl) && roomEl.ValueKind == JsonValueKind.Object)
                ApplyRoomPatch(state.Room, roomEl, "scene.room", warnings);

            if (TryGetProp(patch, "simulation", out var simEl) && simEl.ValueKind == JsonValueKind.Object)
            {
                ApplySimulationPatch(state.Simulation, simEl, "scene.simulation", warnings);
                if (!hasExplicitContinuousDuration
                    && TryGetProp(simEl, "durationSec", out var simDurEl)
                    && TryGetFloat(simDurEl, out float simDurVal))
                {
                    state.ContinuousDurationSec = MathEx.Clamp(simDurVal, 0.05f, 120.0f);
                }
            }

            if (TryGetProp(patch, "cavity", out var cavEl) && cavEl.ValueKind == JsonValueKind.Object)
            {
                state.Cavity ??= new CavityParams();
                ApplyCavityPatch(state.Cavity, cavEl, "scene.cavity", warnings);
            }

            if (TryGetProp(patch, "combustion", out var combEl) && combEl.ValueKind == JsonValueKind.Object)
            {
                state.Combustion ??= new CombustionParams();
                ApplyCombustionPatch(state.Combustion, combEl, "scene.combustion", warnings);
            }

            if (TryGetProp(patch, "airWind", out var awEl) && awEl.ValueKind == JsonValueKind.Object)
            {
                state.AirWind ??= new AirWindParams();
                ApplyAirWindPatch(state.AirWind, awEl, "scene.airWind", warnings);
            }

            if (TryGetProp(patch, "flowingWater", out var fwEl))
            {
                state.FlowingWater ??= new FlowingWaterParams();
                ApplyFlowingWaterPatch(state.FlowingWater, fwEl, "scene.flowingWater");
            }

            if (TryGetProp(patch, "synthesisMode", out var smEl) && TryParseEnum(smEl, out SynthesisMode sm))
            {
                state.SynthesisMode = sm;
            }
            if (TryGetProp(patch, "paperSheet", out var psEl) && psEl.ValueKind == JsonValueKind.Object)
            {
                state.PaperSheet ??= new PaperSheetParams();
                ApplyPaperSheetPatch(state.PaperSheet, psEl, "scene.paperSheet", warnings);
            }
            if (TryGetProp(patch, "springRatchet", out var srEl) && srEl.ValueKind == JsonValueKind.Object)
            {
                state.SpringRatchet ??= new SpringRatchetParams();
                ApplySpringRatchetPatch(state.SpringRatchet, srEl, "scene.springRatchet", warnings);
            }
            if (TryGetProp(patch, "sizzleCut", out var scEl) && scEl.ValueKind == JsonValueKind.Object)
            {
                state.SizzleCut ??= new SizzleCutParams();
                ApplySizzleCutPatch(state.SizzleCut, scEl, "scene.sizzleCut", warnings);
            }
            if (TryGetProp(patch, "compoundAction", out var caEl) && caEl.ValueKind == JsonValueKind.Object)
            {
                state.CompoundAction ??= new CompoundActionParams();
                ApplyCompoundActionPatch(state.CompoundAction, caEl, "scene.compoundAction", warnings);
            }

            if (TryGetProp(patch, "export", out var expEl) && expEl.ValueKind == JsonValueKind.Object)
            {
                if (TryGetProp(expEl, "usagePreset", out var upEl) && TryParseEnum(upEl, out ExportUsagePreset usage))
                {
                    state.ApplyUsagePreset(usage);
                    // ApplyUsagePreset の後に room/microphone の明示パッチがあれば優先上書き
                    if (TryGetProp(patch, "room", out var r2) && r2.ValueKind == JsonValueKind.Object)
                        ApplyRoomPatch(state.Room, r2, "scene.room", null);
                    if (TryGetProp(patch, "microphone", out var m2) && m2.ValueKind == JsonValueKind.Object)
                        ApplyMicrophonePatch(state.Microphone, m2, "scene.microphone", null);
                }
                ApplyExportPatch(state.Export, expEl, "scene.export", warnings);
            }

            bool aimRequested = (TryGetProp(patch, "aimAtBodyB", out var aimEl) && aimEl.ValueKind == JsonValueKind.True)
                || (TryGetProp(patch, "bodyA", out var bodyACheck)
                    && TryGetProp(bodyACheck, "aimAtBodyB", out var aimAEl) && aimAEl.ValueKind == JsonValueKind.True);
            if (aimRequested)
            {
                if (state.Simulation.StrictContacts)
                    throw new ArgumentException("scene.aimAtBodyB cannot be combined with simulation.strictContacts; specify the velocity directly.");
                AimBodyAToB(state);
            }

            return warnings;
        }

        private static void AimBodyAToB(PhysSESceneState state)
        {
            Vec3 delta = state.BodyB.Position - state.BodyA.Position;
            float speed = Math.Max(0.8f, state.BodyA.Velocity.Length);
            Vec3 dir = delta.Length > 0.05f ? delta.Normalized : Vec3.UnitX;
            state.BodyA.Velocity = dir * speed;
        }

        private static void ApplyBodyPatch(BodyParams body, JsonElement el, string role, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedBodyKeys, $"scene.{role}", warnings);

            if (TryGetProp(el, "label", out var l) && l.ValueKind == JsonValueKind.String)
                body.Label = l.GetString() ?? body.Label;
            if (TryGetProp(el, "material", out var m))
            {
                if (TryParseEnum(m, out MaterialId mat)) body.Material = mat;
                else warnings.Add($"scene.{role}.material: invalid MaterialId ignored.");
            }
            if (TryGetProp(el, "shape", out var s))
            {
                if (TryParseEnum(s, out ShapeKind shape)) body.Shape = shape;
                else warnings.Add($"scene.{role}.shape: invalid ShapeKind ignored.");
            }
            if (TryGetProp(el, "position", out var pos))
                body.Position = ParseVec3(pos, body.Position);

            bool hasExplicitVel = false;
            if (TryGetProp(el, "velocity", out var vel))
            {
                body.Velocity = ParseVec3(vel, body.Velocity);
                hasExplicitVel = true;
            }
            if (TryGetProp(el, "speedMs", out var spdEl) && TryGetFloat(spdEl, out float spd))
            {
                if (hasExplicitVel)
                {
                    warnings.Add($"scene.{role}: both 'velocity' and 'speedMs' specified; 'velocity' takes precedence and 'speedMs' was ignored.");
                }
                else
                {
                    Vec3 dir = body.Velocity.Length > 0.01f ? body.Velocity.Normalized : Vec3.UnitX;
                    body.Velocity = dir * MathEx.Clamp(spd, 0f, 450f);
                }
            }

            if (TryGetProp(el, "sizeMm", out var mmEl) && TryGetFloat(mmEl, out float sizeMm))
                body.SetUniformSize(sizeMm * 0.001f);
            else if (TryGetProp(el, "sizeM", out var mEl) && TryGetFloat(mEl, out float sizeM))
                body.SetUniformSize(sizeM);
            else if (TryGetProp(el, "size", out var sEl) && TryGetFloat(sEl, out float sizeRaw))
                body.SetUniformSize(sizeRaw);

            bool updatedAxisY = false;
            float explicitYVal = 0f;
            if (TryGetProp(el, "sizeMm3", out var mm3El))
            {
                Vec3 v3 = ParseVec3(mm3El, body.GetAxisSizesVector() * 1000f);
                body.SetAxisSize(0, v3.X * 0.001f);
                body.SetAxisSize(1, v3.Y * 0.001f);
                body.SetAxisSize(2, v3.Z * 0.001f);
                updatedAxisY = true;
                explicitYVal = body.GetAxisSizeY();
            }
            else if (TryGetProp(el, "sizeM3", out var m3El))
            {
                Vec3 v3 = ParseVec3(m3El, body.GetAxisSizesVector());
                body.SetAxisSize(0, v3.X);
                body.SetAxisSize(1, v3.Y);
                body.SetAxisSize(2, v3.Z);
                updatedAxisY = true;
                explicitYVal = body.GetAxisSizeY();
            }

            if (TryGetProp(el, "sizeXMm", out var sxMm) && TryGetFloat(sxMm, out float vxMm))
                body.SetAxisSize(0, vxMm * 0.001f);
            else if (TryGetProp(el, "sizeX", out var sxM) && TryGetFloat(sxM, out float vxM))
                body.SetAxisSize(0, vxM);

            if (TryGetProp(el, "sizeYMm", out var syMm) && TryGetFloat(syMm, out float vyMm))
            {
                body.SetAxisSize(1, vyMm * 0.001f);
                updatedAxisY = true;
                explicitYVal = body.GetAxisSizeY();
            }
            else if (TryGetProp(el, "sizeY", out var syM) && TryGetFloat(syM, out float vyM))
            {
                body.SetAxisSize(1, vyM);
                updatedAxisY = true;
                explicitYVal = body.GetAxisSizeY();
            }

            if (TryGetProp(el, "sizeZMm", out var szMm) && TryGetFloat(szMm, out float vzMm))
                body.SetAxisSize(2, vzMm * 0.001f);
            else if (TryGetProp(el, "sizeZ", out var szM) && TryGetFloat(szM, out float vzM))
                body.SetAxisSize(2, vzM);

            if (TryGetProp(el, "hardness", out var h) && TryGetFloat(h, out float hv))
                body.Hardness = MathEx.Clamp01(hv);
            if (TryGetProp(el, "resonance", out var r) && TryGetFloat(r, out float rv))
                body.Resonance = MathEx.Clamp01(rv);
            if (TryGetProp(el, "supportDecayMs", out var sd) && TryGetFloat(sd, out float sdv))
                body.SupportDecayMs = sdv < 0f ? -1f : MathEx.Clamp(sdv, 0f, 10000f);
            if (TryGetProp(el, "roughness", out var rg) && TryGetFloat(rg, out float rgv))
                body.Roughness = MathEx.Clamp01(rgv);
            if (TryGetProp(el, "unevenness", out var un) && TryGetFloat(un, out float unv))
                body.Unevenness = MathEx.Clamp01(unv);
            if (TryGetProp(el, "waterDepth", out var wd) && TryGetFloat(wd, out float wdv))
            {
                body.WaterDepth = MathEx.Clamp(wdv, 0.001f, 5.0f);
                if (!MaterialLibrary.Get(body.Material).IsLiquid && body.Shape != ShapeKind.WaterPool)
                    warnings.Add($"scene.{role}.waterDepth={wdv:F3} specified, but material is {body.Material} and shape is {body.Shape}; waterDepth only affects liquid/WaterPool acoustics.");
            }
            else if (updatedAxisY && body.Shape == ShapeKind.WaterPool && MaterialLibrary.Get(body.Material).IsLiquid)
                body.WaterDepth = MathEx.Clamp(explicitYVal, 0.001f, 5.0f);
            if (TryGetProp(el, "isStatic", out var st) && (st.ValueKind == JsonValueKind.True || st.ValueKind == JsonValueKind.False))
                body.IsStatic = st.GetBoolean();

            if (TryGetProp(el, "plateResonance", out var plate))
                body.PlateResonance = plate.ValueKind == JsonValueKind.Null
                    ? null
                    : ParsePlateResonance(plate, body.PlateResonance, $"scene.{role}.plateResonance");

            if (TryGetProp(el, "slopeDeg", out var sl) && TryGetFloat(sl, out float slopeDeg) && Math.Abs(slopeDeg) > 0.01f)
            {
                warnings.Add($"{role}.slopeDeg={slopeDeg:F1} は未対応です。流れる水の勾配は scene.flowingWater.slopeDeg を使用してください。");
            }
        }

        private static PlateResonanceSettings ParsePlateResonance(JsonElement el, PlateResonanceSettings? previous, string path)
        {
            ValidateObjectKeys(el, AllowedPlateResonanceKeys, path);
            PlateSupport support = previous?.Support ?? PlateSupport.SimplySupported;
            if (TryGetProp(el, "support", out var supportEl) && !TryParseEnumStrict(supportEl, out support))
                throw new ArgumentException($"'{path}.support' must be SimplySupported or ClampedFundamental.");
            float poisson = OptionalRange(el, "poissonRatio", path, previous?.PoissonRatio ?? 0.3f, -1f, 0.5f, exclusive: true);
            float damping = OptionalRange(el, "dampingRatio", path, previous?.DampingRatio ?? 0.015f, 0.0001f, 0.25f);
            return new PlateResonanceSettings(support, poisson, damping);
        }

        private static void ApplyMicrophonePatch(MicrophoneParams mic, JsonElement el, string contextPath, List<string>? warnings)
        {
            if (warnings != null) CollectUnknownSceneKeys(el, AllowedMicrophoneKeys, contextPath, warnings);
            if (TryGetProp(el, "position", out var pos)) mic.Position = ParseVec3(pos, mic.Position);
            if (TryGetProp(el, "yawDeg", out var yaw) && TryGetFloat(yaw, out float yv)) mic.YawDeg = yv;
            if (TryGetProp(el, "pitchDeg", out var pitch) && TryGetFloat(pitch, out float pv)) mic.PitchDeg = pv;
            if (TryGetProp(el, "stereoWidth", out var sw) && TryGetFloat(sw, out float swv)) mic.StereoWidth = MathEx.Clamp01(swv);
        }

        private static void ApplyRoomPatch(RoomParams room, JsonElement el, string contextPath, List<string>? warnings)
        {
            if (warnings != null) CollectUnknownSceneKeys(el, AllowedRoomKeys, contextPath, warnings);
            if (TryGetProp(el, "dimensions", out var dim)) room.Dimensions = ParseVec3(dim, room.Dimensions);
            if (TryGetProp(el, "absorption", out var abs) && TryGetFloat(abs, out float av)) room.Absorption = MathEx.Clamp(av, 0.05f, 0.95f);
            if (TryGetProp(el, "enableReverb", out var rev) && (rev.ValueKind == JsonValueKind.True || rev.ValueKind == JsonValueKind.False))
                room.EnableReverb = rev.GetBoolean();
            if (TryGetProp(el, "enableFloor", out var flr) && (flr.ValueKind == JsonValueKind.True || flr.ValueKind == JsonValueKind.False))
                room.EnableFloor = flr.GetBoolean();
            if (TryGetProp(el, "floorMaterial", out var fmat) && TryParseEnum(fmat, out MaterialId parsedFloorMat))
            {
                room.FloorMaterial = parsedFloorMat;
                MaterialDefinition def = MaterialLibrary.Get(parsedFloorMat);
                room.FloorHardness = def.DefaultHardness;
                room.FloorResonance = def.DefaultResonance;
                room.FloorRoughness = def.DefaultRoughness;
                room.FloorUnevenness = def.DefaultUnevenness;
            }
            if (TryGetProp(el, "floorHardness", out var fhard) && TryGetFloat(fhard, out float fhv)) room.FloorHardness = MathEx.Clamp01(fhv);
            if (TryGetProp(el, "floorResonance", out var fres) && TryGetFloat(fres, out float frsv)) room.FloorResonance = MathEx.Clamp01(frsv);
            if (TryGetProp(el, "floorRoughness", out var frough) && TryGetFloat(frough, out float frgv)) room.FloorRoughness = MathEx.Clamp01(frgv);
            if (TryGetProp(el, "floorUnevenness", out var funev) && TryGetFloat(funev, out float fuv)) room.FloorUnevenness = MathEx.Clamp01(fuv);
        }

        private static void ApplySimulationPatch(SimulationOptions sim, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedSimulationKeys, contextPath, warnings);
            if (TryGetProp(el, "mode", out var md) && TryParseEnum(md, out InteractionMode mode)) sim.Mode = mode;
            if (TryGetProp(el, "enableImpact", out var imp) && (imp.ValueKind == JsonValueKind.True || imp.ValueKind == JsonValueKind.False))
                sim.EnableImpact = imp.GetBoolean();
            if (TryGetProp(el, "enableFriction", out var fri) && (fri.ValueKind == JsonValueKind.True || fri.ValueKind == JsonValueKind.False))
                sim.EnableFriction = fri.GetBoolean();
            if (TryGetProp(el, "enableDebrisOrSplash", out var deb) && (deb.ValueKind == JsonValueKind.True || deb.ValueKind == JsonValueKind.False))
                sim.EnableDebrisOrSplash = deb.GetBoolean();
            if (TryGetProp(el, "strictContacts", out var strict)) sim.StrictContacts = RequireBool(strict, $"{contextPath}.strictContacts");
            if (TryGetProp(el, "spatializeEmissions", out var spatial)) sim.SpatializeEmissions = RequireBool(spatial, $"{contextPath}.spatializeEmissions");
            if (TryGetProp(el, "debrisAmount", out var da) && TryGetFloat(da, out float dav)) sim.DebrisAmount = MathEx.Clamp01(dav);
            if (TryGetProp(el, "slideDurationSec", out var sd) && TryGetFloat(sd, out float sdv)) sim.SlideDurationSec = MathEx.Clamp(sdv, 0.05f, 20f);
            if (TryGetProp(el, "durationSec", out var dur) && TryGetFloat(dur, out float durv)) sim.DurationSec = MathEx.Clamp(durv, 0.3f, 120f);
            if (TryGetProp(el, "enableAmbientScatter", out var eas) && (eas.ValueKind == JsonValueKind.True || eas.ValueKind == JsonValueKind.False)) sim.EnableAmbientScatter = eas.GetBoolean();
            if (TryGetProp(el, "denseBedMix", out var dbm) && TryGetFloat(dbm, out float dbmv)) sim.DenseBedMix = MathEx.Clamp01(dbmv);
            if (TryGetProp(el, "scatterRatePerSec", out var srp) && TryGetFloat(srp, out float srpv)) sim.ScatterRatePerSec = MathEx.Clamp(srpv, 0f, 160f);
            if (TryGetProp(el, "scatterDistanceMaxM", out var sdm) && TryGetFloat(sdm, out float sdmv)) sim.ScatterDistanceMaxM = MathEx.Clamp(sdmv, 1.5f, 25f);
            if (TryGetProp(el, "spatialReverbMix", out var srm) && TryGetFloat(srm, out float srmv)) sim.SpatialReverbMix = MathEx.Clamp01(srmv);
            if (TryGetProp(el, "spatialReverbRt60Sec", out var srr) && TryGetFloat(srr, out float srrv)) sim.SpatialReverbRt60Sec = MathEx.Clamp(srrv, 0.2f, 4.0f);
            if (TryGetProp(el, "seed", out var seedEl) && seedEl.TryGetInt32(out int seed)) sim.Seed = seed;
        }

        private static void ApplyExportPatch(ExportSettings exp, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedExportKeys, contextPath, warnings);
            if (TryGetProp(el, "sampleRate", out var sr) && sr.TryGetInt32(out int srv)) exp.SampleRate = MathEx.Clamp(srv, 22050, 96000);
            if (TryGetProp(el, "bitDepth", out var bd))
            {
                if (bd.ValueKind == JsonValueKind.Number && bd.TryGetInt32(out int bdv) && Enum.IsDefined(typeof(WavBitDepth), bdv))
                    exp.BitDepth = (WavBitDepth)bdv;
                else if (TryParseEnum(bd, out WavBitDepth bde))
                    exp.BitDepth = bde;
            }
            if (TryGetProp(el, "autoNormalize", out var an) && (an.ValueKind == JsonValueKind.True || an.ValueKind == JsonValueKind.False))
                exp.AutoNormalize = an.GetBoolean();
            if (TryGetProp(el, "targetPeakDb", out var tp) && TryGetFloat(tp, out float tpv)) exp.TargetPeakDb = MathEx.Clamp(tpv, -24f, -0.05f);
            if (TryGetProp(el, "outputGainDb", out var og) && TryGetFloat(og, out float ogv)) exp.OutputGainDb = MathEx.Clamp(ogv, -24f, 24f);
            if (TryGetProp(el, "trimSilence", out var ts) && (ts.ValueKind == JsonValueKind.True || ts.ValueKind == JsonValueKind.False))
                exp.TrimSilence = ts.GetBoolean();
            if (TryGetProp(el, "batchVelocitySteps", out var bvs) && bvs.TryGetInt32(out int bvsv)) exp.BatchVelocitySteps = MathEx.Clamp(bvsv, 1, 5);
            if (TryGetProp(el, "batchVariationsPerStep", out var bvp) && bvp.TryGetInt32(out int bvpv)) exp.BatchVariationsPerStep = MathEx.Clamp(bvpv, 1, 8);
            if (TryGetProp(el, "fileNamePrefix", out var fp) && fp.ValueKind == JsonValueKind.String) exp.FileNamePrefix = fp.GetString() ?? exp.FileNamePrefix;
        }

        private static void ApplyCavityPatch(CavityParams cavity, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedCavityKeys, contextPath, warnings);
            if (TryGetProp(el, "lengthM", out var lm) && TryGetFloat(lm, out float lmv))
                cavity.LengthM = MathEx.Clamp(lmv, 0f, 5.0f);
            if (TryGetProp(el, "damping", out var dp) && TryGetFloat(dp, out float dpv))
                cavity.Damping = MathEx.Clamp01(dpv);
            if (TryGetProp(el, "apertureBrightness", out var ab) && TryGetFloat(ab, out float abv))
                cavity.ApertureBrightness = MathEx.Clamp01(abv);
            if (TryGetProp(el, "wetMix", out var wm) && TryGetFloat(wm, out float wmv))
                cavity.WetMix = MathEx.Clamp01(wmv);
        }

        private static void ApplyCombustionPatch(CombustionParams combustion, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedCombustionKeys, contextPath, warnings);
            if (TryGetProp(el, "releaseEnergyJ", out var re) && TryGetFloat(re, out float rev))
                combustion.ReleaseEnergyJ = MathEx.Clamp(rev, 0.1f, 1e6f);
            if (TryGetProp(el, "pulseRateStartHz", out var rs) && TryGetFloat(rs, out float rsv))
                combustion.PulseRateStartHz = MathEx.Clamp(rsv, 0f, 300f);
            if (TryGetProp(el, "pulseRateEndHz", out var rend) && TryGetFloat(rend, out float rendv))
                combustion.PulseRateEndHz = MathEx.Clamp(rendv, 0f, 300f);
            if (TryGetProp(el, "regularity", out var reg) && TryGetFloat(reg, out float regv))
                combustion.Regularity = MathEx.Clamp01(regv);
            if (TryGetProp(el, "expansionMs", out var exp) && TryGetFloat(exp, out float expv))
                combustion.ExpansionMs = MathEx.Clamp(expv, 0.5f, 500f);
            if (TryGetProp(el, "turbulenceMix", out var tm) && TryGetFloat(tm, out float tmv))
                combustion.TurbulenceMix = MathEx.Clamp01(tmv);
            if (TryGetProp(el, "pulseMix", out var pm) && TryGetFloat(pm, out float pmv))
                combustion.PulseMix = MathEx.Clamp01(pmv);
            if (TryGetProp(el, "crackleMix", out var cm) && TryGetFloat(cm, out float cmv))
                combustion.CrackleMix = MathEx.Clamp01(cmv);
        }

        private static void ApplyAirWindPatch(AirWindParams airWind, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedAirWindKeys, contextPath, warnings);
            if (TryGetProp(el, "windSpeedStartMs", out var ws) && TryGetFloat(ws, out float wsv))
                airWind.WindSpeedStartMs = MathEx.Clamp(wsv, 0.5f, 100f);
            if (TryGetProp(el, "windSpeedEndMs", out var we) && TryGetFloat(we, out float wev))
                airWind.WindSpeedEndMs = MathEx.Clamp(wev, 0.5f, 100f);
            if (TryGetProp(el, "obstacleSizeMm", out var os) && TryGetFloat(os, out float osv))
                airWind.ObstacleSizeMm = MathEx.Clamp(osv, 1f, 5000f);
            if (TryGetProp(el, "turbulence", out var tb) && TryGetFloat(tb, out float tbv))
                airWind.Turbulence = MathEx.Clamp01(tbv);
            if (TryGetProp(el, "gustIntensity", out var gi) && TryGetFloat(gi, out float giv))
                airWind.GustIntensity = MathEx.Clamp01(giv);
            if (TryGetProp(el, "gustBodyMix", out var gbm) && TryGetFloat(gbm, out float gbmv))
                airWind.GustBodyMix = MathEx.Clamp01(gbmv);
            if (TryGetProp(el, "vortexMix", out var vm) && TryGetFloat(vm, out float vmv))
                airWind.VortexMix = MathEx.Clamp01(vmv);
            if (TryGetProp(el, "buffetingMix", out var bm) && TryGetFloat(bm, out float bmv))
                airWind.BuffetingMix = MathEx.Clamp01(bmv);

            airWind.LeafRustleMix = OptionalRange(el, "leafRustleMix", contextPath, airWind.LeafRustleMix, 0f, 1f);
            airWind.LeafSizeMm = OptionalRange(el, "leafSizeMm", contextPath, airWind.LeafSizeMm, 8f, 250f);
            airWind.LeafDensity = OptionalRange(el, "leafDensity", contextPath, airWind.LeafDensity, 0f, 1f);
        }

        private static void ApplyFlowingWaterPatch(FlowingWaterParams water, JsonElement el, string path)
        {
            ValidateObjectKeys(el, AllowedFlowingWaterKeys, path);
            water.FlowSpeedMs = OptionalRange(el, "flowSpeedMs", path, water.FlowSpeedMs, 0f, 8f);
            water.WaterDepthM = OptionalRange(el, "waterDepthM", path, water.WaterDepthM, 0.002f, 3f);
            water.SlopeDeg = OptionalRange(el, "slopeDeg", path, water.SlopeDeg, 0f, 45f);
            water.BedRoughnessM = OptionalRange(el, "bedRoughnessM", path, water.BedRoughnessM, 0f, 0.5f);
            water.Aeration = OptionalRange(el, "aeration", path, water.Aeration, 0f, 1f);
        }

        private static void ApplyPaperSheetPatch(PaperSheetParams p, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedPaperSheetKeys, contextPath, warnings);
            if (TryGetProp(el, "thicknessMm", out var v1) && TryGetFloat(v1, out float f1)) p.ThicknessMm = MathEx.Clamp(f1, 0.03f, 2.0f);
            if (TryGetProp(el, "stiffness", out var v2) && TryGetFloat(v2, out float f2)) p.Stiffness = MathEx.Clamp01(f2);
            if (TryGetProp(el, "gestureSpeed", out var v3) && TryGetFloat(v3, out float f3)) p.GestureSpeed = MathEx.Clamp(f3, 0.2f, 3.0f);
            if (TryGetProp(el, "eventCount", out var v4) && v4.TryGetInt32(out int i4)) p.EventCount = MathEx.Clamp(i4, 1, 16);
            if (TryGetProp(el, "frictionMix", out var v5) && TryGetFloat(v5, out float f5)) p.FrictionMix = MathEx.Clamp01(f5);
            if (TryGetProp(el, "snapMix", out var v6) && TryGetFloat(v6, out float f6)) p.SnapMix = MathEx.Clamp01(f6);
            if (TryGetProp(el, "flutterMix", out var v7) && TryGetFloat(v7, out float f7)) p.FlutterMix = MathEx.Clamp01(f7);
        }

        private static void ApplySpringRatchetPatch(SpringRatchetParams p, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedSpringRatchetKeys, contextPath, warnings);
            if (TryGetProp(el, "coilSizeMm", out var v1) && TryGetFloat(v1, out float f1)) p.CoilSizeMm = MathEx.Clamp(f1, 4f, 250f);
            if (TryGetProp(el, "tension", out var v2) && TryGetFloat(v2, out float f2)) p.Tension = MathEx.Clamp01(f2);
            if (TryGetProp(el, "teethRateStartHz", out var v3) && TryGetFloat(v3, out float f3)) p.TeethRateStartHz = MathEx.Clamp(f3, 0f, 180f);
            if (TryGetProp(el, "teethRateEndHz", out var v4) && TryGetFloat(v4, out float f4)) p.TeethRateEndHz = MathEx.Clamp(f4, 0f, 180f);
            if (TryGetProp(el, "ratchetMix", out var v5) && TryGetFloat(v5, out float f5)) p.RatchetMix = MathEx.Clamp01(f5);
            if (TryGetProp(el, "springMix", out var v6) && TryGetFloat(v6, out float f6)) p.SpringMix = MathEx.Clamp01(f6);
            if (TryGetProp(el, "frictionMix", out var v7) && TryGetFloat(v7, out float f7)) p.FrictionMix = MathEx.Clamp01(f7);
        }

        private static void ApplySizzleCutPatch(SizzleCutParams p, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedSizzleCutKeys, contextPath, warnings);
            if (TryGetProp(el, "intensity", out var v1) && TryGetFloat(v1, out float f1)) p.Intensity = MathEx.Clamp01(f1);
            if (TryGetProp(el, "crispness", out var v2) && TryGetFloat(v2, out float f2)) p.Crispness = MathEx.Clamp01(f2);
            if (TryGetProp(el, "popRateHz", out var v3) && TryGetFloat(v3, out float f3)) p.PopRateHz = MathEx.Clamp(f3, 0f, 350f);
            if (TryGetProp(el, "chopCount", out var v4) && v4.TryGetInt32(out int i4)) p.ChopCount = MathEx.Clamp(i4, 1, 16);
            if (TryGetProp(el, "sizzleMix", out var v5) && TryGetFloat(v5, out float f5)) p.SizzleMix = MathEx.Clamp01(f5);
            if (TryGetProp(el, "steamMix", out var v6) && TryGetFloat(v6, out float f6)) p.SteamMix = MathEx.Clamp01(f6);
            if (TryGetProp(el, "cutMix", out var v7) && TryGetFloat(v7, out float f7)) p.CutMix = MathEx.Clamp01(f7);
            if (TryGetProp(el, "boardImpactMix", out var v8) && TryGetFloat(v8, out float f8)) p.BoardImpactMix = MathEx.Clamp01(f8);
        }

        private static void ApplyCompoundActionPatch(CompoundActionParams p, JsonElement el, string contextPath, List<string> warnings)
        {
            CollectUnknownSceneKeys(el, AllowedCompoundActionKeys, contextPath, warnings);
            if (TryGetProp(el, "actionType", out var v1) && TryParseEnum(v1, out CompoundActionKind kind)) p.ActionType = kind;
            if (TryGetProp(el, "tempoScale", out var v2) && TryGetFloat(v2, out float f2)) p.TempoScale = MathEx.Clamp(f2, 0.35f, 3.0f);
            if (TryGetProp(el, "forceScale", out var v3) && TryGetFloat(v3, out float f3)) p.ForceScale = MathEx.Clamp(f3, 0.2f, 2.2f);
            if (TryGetProp(el, "tightness", out var v4) && TryGetFloat(v4, out float f4)) p.Tightness = MathEx.Clamp01(f4);
            if (TryGetProp(el, "steps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
            {
                int stepCount = stepsEl.GetArrayLength();
                if (stepCount > MaxCompoundActionSteps)
                    throw new ArgumentException($"compoundAction.steps count ({stepCount}) exceeds maximum ({MaxCompoundActionSteps}).");
                p.Steps = new List<CompoundActionStep>(stepCount);
                int sIdx = 0;
                foreach (var item in stepsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException($"compoundAction.steps[{sIdx}] must be an object.");
                    var st = new CompoundActionStep();
                    if (TryGetProp(item, "timeSec", out var s1))
                    {
                        float sf1 = RequireFiniteFloat(s1, $"compoundAction.steps[{sIdx}].timeSec");
                        if (sf1 < 0f || sf1 > 120f)
                            throw new ArgumentException($"compoundAction.steps[{sIdx}].timeSec={sf1} is out of allowed range [0..120].");
                        st.TimeSec = sf1;
                    }
                    if (TryGetProp(item, "durationSec", out var s2))
                    {
                        float sf2 = RequireFiniteFloat(s2, $"compoundAction.steps[{sIdx}].durationSec");
                        st.DurationSec = MathEx.Clamp(sf2, 0.005f, 10f);
                    }
                    if (TryGetProp(item, "kind", out var s3))
                    {
                        if (!TryParseEnumStrict(s3, out CompoundStepKind sk))
                            throw new ArgumentException($"compoundAction.steps[{sIdx}].kind has invalid value '{s3}'.");
                        st.Kind = sk;
                    }
                    if (TryGetProp(item, "pitchHz", out var s4)) st.PitchHz = MathEx.Clamp(RequireFiniteFloat(s4, $"compoundAction.steps[{sIdx}].pitchHz"), 30f, 16000f);
                    if (TryGetProp(item, "intensity", out var s5)) st.Intensity = MathEx.Clamp(RequireFiniteFloat(s5, $"compoundAction.steps[{sIdx}].intensity"), 0f, 3f);
                    if (TryGetProp(item, "damping", out var s6)) st.Damping = MathEx.Clamp01(RequireFiniteFloat(s6, $"compoundAction.steps[{sIdx}].damping"));
                    if (TryGetProp(item, "speedStart", out var s7)) st.SpeedStart = MathEx.Clamp(RequireFiniteFloat(s7, $"compoundAction.steps[{sIdx}].speedStart"), 0.1f, 5f);
                    if (TryGetProp(item, "speedEnd", out var s8)) st.SpeedEnd = MathEx.Clamp(RequireFiniteFloat(s8, $"compoundAction.steps[{sIdx}].speedEnd"), 0.1f, 5f);
                    p.Steps.Add(st);
                    sIdx++;
                }
            }
        }

        public static bool TryGetProp(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                if (obj.TryGetProperty(name, out value)) return true;
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        public static bool TryGetFloat(JsonElement el, out float val)
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetSingle(out val) && float.IsFinite(val))
                return true;
            if (el.ValueKind == JsonValueKind.String
                && float.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out val)
                && float.IsFinite(val))
                return true;
            val = 0f;
            return false;
        }

        public static bool TryParseEnum<TEnum>(JsonElement el, out TEnum value) where TEnum : struct
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                string raw = (el.GetString() ?? string.Empty).Trim();
                if (raw.Length == 0)
                {
                    value = default;
                    return false;
                }
                // 数値文字列（"999" など）による未定義 enum への通過を防ぐ
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    value = default;
                    return false;
                }
                if (raw.Equals("WaterSurface", StringComparison.OrdinalIgnoreCase)
                    || raw.Equals("WaterDrop", StringComparison.OrdinalIgnoreCase)
                    || raw.Equals("DeepWater", StringComparison.OrdinalIgnoreCase))
                {
                    raw = "Water";
                }
                if (Enum.TryParse(raw, ignoreCase: true, out value) && Enum.IsDefined(typeof(TEnum), value)) return true;
                string stripped = raw.Replace("_", "").Replace("-", "");
                if (Enum.TryParse(stripped, ignoreCase: true, out value) && Enum.IsDefined(typeof(TEnum), value)) return true;
            }
            else if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int intVal))
            {
                if (Enum.IsDefined(typeof(TEnum), intVal))
                {
                    value = (TEnum)Enum.ToObject(typeof(TEnum), intVal);
                    return true;
                }
            }
            value = default;
            return false;
        }

        public static bool TryParseEnumStrict<TEnum>(JsonElement el, out TEnum value) where TEnum : struct
        {
            if (el.ValueKind != JsonValueKind.String)
            {
                value = default;
                return false;
            }
            return TryParseEnum(el, out value);
        }

        private static float RequireFiniteFloat(JsonElement el, string fieldName)
        {
            if (TryGetFloat(el, out float val))
                return val;
            throw new ArgumentException($"'{fieldName}' には有限な数値を指定してください（受信値: '{el}'）。");
        }

        private static void ValidateObjectKeys(JsonElement el, HashSet<string> allowed, string path)
        {
            if (el.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"'{path}' must be an object.");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in el.EnumerateObject())
            {
                if (!allowed.Contains(prop.Name))
                    throw new ArgumentException($"'{path}.{prop.Name}' is not supported.");
                if (!seen.Add(prop.Name))
                    throw new ArgumentException($"'{path}.{prop.Name}' is specified more than once.");
            }
        }

        private static float RequireRange(JsonElement el, string path, float min, float max, bool exclusive = false)
        {
            if (el.ValueKind != JsonValueKind.Number || !el.TryGetSingle(out float value) || !float.IsFinite(value))
                throw new ArgumentException($"'{path}' must be a finite JSON number.");
            if (exclusive ? value <= min || value >= max : value < min || value > max)
                throw new ArgumentException($"'{path}' must be in {(exclusive ? "(" : "[")}{min}, {max}{(exclusive ? ")" : "]")}.");
            return value;
        }

        private static float OptionalRange(JsonElement el, string key, string path, float fallback, float min, float max, bool exclusive = false)
        {
            return TryGetProp(el, key, out var value) ? RequireRange(value, $"{path}.{key}", min, max, exclusive) : fallback;
        }

        private static int RequireInt(JsonElement el, string fieldName)
        {
            if (TryGetInt(el, out int val))
                return val;
            throw new ArgumentException($"'{fieldName}' には整数を指定してください（受信値: '{el}'）。");
        }

        private static bool RequireBool(JsonElement el, string fieldName)
        {
            if (TryGetBool(el, out bool val))
                return val;
            throw new ArgumentException($"'{fieldName}' には真偽値を指定してください（受信値: '{el}'）。");
        }

        private static Vec3 ParseVec3(JsonElement el, Vec3 fallback)
        {
            if (el.ValueKind == JsonValueKind.Array)
            {
                float x = fallback.X, y = fallback.Y, z = fallback.Z;
                int idx = 0;
                foreach (var item in el.EnumerateArray())
                {
                    if (idx == 0 && TryGetFloat(item, out float vx)) x = vx;
                    else if (idx == 1 && TryGetFloat(item, out float vy)) y = vy;
                    else if (idx == 2 && TryGetFloat(item, out float vz)) z = vz;
                    idx++;
                }
                return new Vec3(x, y, z);
            }
            if (el.ValueKind == JsonValueKind.Object)
            {
                float x = TryGetProp(el, "x", out var ex) && TryGetFloat(ex, out float fx) ? fx : fallback.X;
                float y = TryGetProp(el, "y", out var ey) && TryGetFloat(ey, out float fy) ? fy : fallback.Y;
                float z = TryGetProp(el, "z", out var ez) && TryGetFloat(ez, out float fz) ? fz : fallback.Z;
                return new Vec3(x, y, z);
            }
            return fallback;
        }


        public static bool TryGetInt(JsonElement el, out int val)
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out val)) return true;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d) && !double.IsNaN(d) && !double.IsInfinity(d))
            {
                val = (int)Math.Round(d);
                return true;
            }
            val = 0;
            return false;
        }

        public static bool TryGetBool(JsonElement el, out bool val)
        {
            if (el.ValueKind == JsonValueKind.True) { val = true; return true; }
            if (el.ValueKind == JsonValueKind.False) { val = false; return true; }
            val = false;
            return false;
        }

        public static Dictionary<string, object> SerializeAtomicLayer(AtomicLayer layer)
        {
            static double Round4(float value) => Math.Round(value, 4);

            var result = new Dictionary<string, object>
            {
                ["kind"] = layer.Kind.ToString(),
                ["timeSec"] = Round4(layer.TimeSec),
                ["durationSec"] = Round4(layer.DurationSec),
                ["gain"] = Round4(layer.Gain),
                ["pan"] = Round4(layer.Pan)
            };
            bool physical = layer.Kind is AtomicPrimitiveKind.MaterialImpact or AtomicPrimitiveKind.MaterialFriction
                or AtomicPrimitiveKind.MechLatch or AtomicPrimitiveKind.RailSlide or AtomicPrimitiveKind.RatchetTrain
                or AtomicPrimitiveKind.CoilSpring or AtomicPrimitiveKind.RotorHousing;
            if (physical || layer.Kind == AtomicPrimitiveKind.HardClick)
            {
                result["materialA"] = layer.MaterialA.ToString();
                result["materialB"] = layer.MaterialB.ToString();
            }
            if (physical)
            {
                result["shapeA"] = layer.ShapeA.ToString();
                result["shapeB"] = layer.ShapeB.ToString();
            }

            void Add(string key, float value, bool includeZero = false)
            {
                if (float.IsFinite(value) && (value > 0f || (includeZero && value == 0f)))
                    result[key] = Round4(value);
            }

            Add("sizeAMm", layer.SizeAMm);
            Add("sizeBMm", layer.SizeBMm);
            Add("wallThicknessMm", layer.WallThicknessMm);
            Add("wallThicknessAMm", layer.WallThicknessAMm);
            Add("wallThicknessBMm", layer.WallThicknessBMm);
            Add("speedMs", layer.SpeedMs);
            Add("speedEndMs", layer.SpeedEndMs);
            Add("normalLoad", layer.NormalLoad, includeZero: true);
            Add("hardness", layer.Hardness, includeZero: true);
            Add("resonance", layer.Resonance, includeZero: true);
            Add("supportDecayMs", layer.SupportDecayMs, includeZero: true);
            Add("freqStartHz", layer.FreqStartHz);
            Add("freqEndHz", layer.FreqEndHz);
            Add("attackMs", layer.AttackMs);
            Add("decayMs", layer.DecayMs);
            Add("q", layer.Q);
            Add("inharmonicity", layer.Inharmonicity, includeZero: true);
            Add("roughness", layer.Roughness, includeZero: true);
            Add("unevenness", layer.Unevenness, includeZero: true);
            Add("drive", layer.Drive);
            Add("rateStartHz", layer.RateStartHz);
            Add("rateEndHz", layer.RateEndHz);
            Add("regularity", layer.Regularity, includeZero: true);
            Add("modRateHz", layer.ModRateHz);
            Add("modDepth", layer.ModDepth);
            return result;
        }

        public static object SerializeAtomicRecipeForMcp(AtomicRecipe recipe)
        {
            var motion = recipe.SliderMotion;
            // McpResultOptions omits null optional objects from the wire representation.
            return new
            {
                name = recipe.Name,
                durationSec = recipe.DurationSec,
                tempoScale = recipe.TempoScale,
                pitchScale = recipe.PitchScale,
                seed = recipe.Seed,
                sampleRate = recipe.SampleRate,
                channels = recipe.Channels,
                listenerDistanceM = recipe.ListenerDistanceM,
                reverbMix = recipe.ReverbMix,
                reverbRt60Sec = recipe.ReverbRt60Sec,
                autoNormalize = recipe.AutoNormalize,
                targetPeakDb = recipe.TargetPeakDb,
                trimSilence = recipe.TrimSilence,
                cavity = recipe.Cavity is { LengthM: > 0.002f } cavity ? new
                {
                    lengthM = cavity.LengthM,
                    damping = cavity.Damping,
                    apertureBrightness = cavity.ApertureBrightness,
                    wetMix = cavity.WetMix
                } : null,
                sliderMotion = motion == null ? null : new
                {
                    minPositionM = motion.MinPositionM,
                    maxPositionM = motion.MaxPositionM,
                    minImpactSpeedMs = motion.MinImpactSpeedMs,
                    keyframes = motion.Keyframes.ConvertAll(frame => new { timeSec = frame.TimeSec, positionM = frame.PositionM }),
                    friction = SerializeAtomicLayer(motion.Friction),
                    endContact = SerializeAtomicLayer(motion.EndContact)
                },
                layers = recipe.Layers.ConvertAll(SerializeAtomicLayer)
            };
        }

        public static AtomicRecipe ParseAtomicRecipe(JsonElement el)
            => ParseAtomicRecipeWithMeta(el, out _);

        public static AtomicRecipe ParseAtomicRecipeWithMeta(JsonElement el, out List<ActionPartExpandedRange>? partRanges)
            => ParseAtomicRecipeWithMeta(el, out partRanges, out _);

        public static AtomicRecipe ParseAtomicRecipeWithMeta(
            JsonElement recipeEl, out List<ActionPartExpandedRange>? partRanges, out List<ActionPartPlacement>? placements)
        {
            partRanges = null;
            placements = null;
            if (recipeEl.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("'recipe' は JSON オブジェクトである必要があります。");

            bool hasMotion = TryGetProp(recipeEl, "sliderMotion", out var motionEl) && motionEl.ValueKind != JsonValueKind.Null;
            bool hasActionParts = TryGetProp(recipeEl, "actionParts", out var partsEl);
            if (hasActionParts && (partsEl.ValueKind != JsonValueKind.Array || partsEl.GetArrayLength() is < 1 or > 32))
                throw new ArgumentException("'recipe.actionParts' must be an array with 1–32 entries.");

            bool hasLayers = TryGetProp(recipeEl, "layers", out var layersEl);
            int layerCount = 0;
            if (hasLayers)
            {
                if (layersEl.ValueKind != JsonValueKind.Array)
                    throw new ArgumentException("'recipe.layers' must be an array.");
                layerCount = layersEl.GetArrayLength();
                int minLayers = hasMotion || hasActionParts ? 0 : 1;
                if (layerCount < minLayers || layerCount > AtomicRecipeSynthesizer.MaxLayers)
                    throw new ArgumentException($"'recipe.layers' の件数 ({layerCount}) は {minLayers}〜{AtomicRecipeSynthesizer.MaxLayers} の範囲で指定してください。");
            }
            else if (!hasMotion && !hasActionParts)
            {
                throw new ArgumentException("'recipe.actionParts', 'recipe.layers' or 'recipe.sliderMotion' is required.");
            }

            var r = ReadAtomicRecipeOptions(recipeEl);
            var extraLayers = new List<AtomicLayer>(layerCount);
            if (hasLayers)
            {
                foreach (var item in layersEl.EnumerateArray())
                    extraLayers.Add(ParseAtomicLayer(item, $"recipe.layers[{extraLayers.Count}]", r.TempoScale));
            }
            if (hasMotion)
                r.SliderMotion = ParseSliderMotion(motionEl, r.TempoScale);

            if (hasActionParts)
            {
                placements = new List<ActionPartPlacement>(partsEl.GetArrayLength());
                foreach (var item in partsEl.EnumerateArray())
                    placements.Add(ParseActionPartPlacement(item, $"recipe.actionParts[{placements.Count}]"));

                var composed = ActionPartCatalog.ComposeRecipe(r, placements, extraLayers);
                r = composed.Recipe;
                partRanges = composed.PartRanges;
                // Explicit layers were already checked by ParseAtomicLayer.
                for (int i = 0; i < r.Layers.Count - extraLayers.Count; i++)
                    ValidateRatchetLimits(r.Layers[i], $"recipe.expandedLayers[{i}]", r.TempoScale);
            }
            else
            {
                r.Layers = extraLayers;
            }
            return r;
        }

        private static readonly HashSet<string> AtomicRecipeOptionKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "name", "durationSec", "tempoScale", "pitchScale", "seed", "sampleRate", "channels",
            "listenerDistanceM", "reverbMix", "reverbRt60Sec", "autoNormalize", "targetPeakDb", "trimSilence", "cavity"
        };

        public static AtomicRecipe ParseAtomicRecipeOptions(JsonElement el)
        {
            ValidateObjectKeys(el, AtomicRecipeOptionKeys, "recipeOptions");
            if (TryGetProp(el, "cavity", out var cavity))
                ValidateObjectKeys(cavity, AllowedCavityKeys, "recipeOptions.cavity");
            return ReadAtomicRecipeOptions(el);
        }

        private static AtomicRecipe ReadAtomicRecipeOptions(JsonElement el)
        {
            var r = new AtomicRecipe();

            if (TryGetProp(el, "name", out var nEl) && nEl.ValueKind != JsonValueKind.Null)
            {
                if (nEl.ValueKind != JsonValueKind.String)
                    throw new ArgumentException("'recipe.name' は文字列で指定してください。");
                if (!string.IsNullOrWhiteSpace(nEl.GetString()))
                    r.Name = nEl.GetString()!;
            }
            if (TryGetProp(el, "durationSec", out var dEl) && dEl.ValueKind != JsonValueKind.Null)
            {
                float dv = RequireFiniteFloat(dEl, "recipe.durationSec");
                if (dv < 0f || dv > 30.0f)
                    throw new ArgumentException($"'recipe.durationSec' ({dv}) は 0.0〜30.0 の範囲で指定してください。");
                r.DurationSec = dv;
            }
            if (TryGetProp(el, "tempoScale", out var tEl) && tEl.ValueKind != JsonValueKind.Null) r.TempoScale = RequireFiniteFloat(tEl, "recipe.tempoScale");
            if (TryGetProp(el, "pitchScale", out var pEl) && pEl.ValueKind != JsonValueKind.Null) r.PitchScale = RequireFiniteFloat(pEl, "recipe.pitchScale");
            if (TryGetProp(el, "seed", out var sEl) && sEl.ValueKind != JsonValueKind.Null) r.Seed = RequireInt(sEl, "recipe.seed");
            if (TryGetProp(el, "sampleRate", out var srEl) && srEl.ValueKind != JsonValueKind.Null) r.SampleRate = RequireInt(srEl, "recipe.sampleRate");
            if (TryGetProp(el, "channels", out var chEl) && chEl.ValueKind != JsonValueKind.Null) r.Channels = RequireInt(chEl, "recipe.channels");
            if (TryGetProp(el, "listenerDistanceM", out var ldEl) && ldEl.ValueKind != JsonValueKind.Null)
            {
                float ldv = RequireFiniteFloat(ldEl, "recipe.listenerDistanceM");
                if (ldv < 0f || ldv > 50.0f)
                    throw new ArgumentException($"'recipe.listenerDistanceM' ({ldv}) は 0.0〜50.0 の範囲で指定してください。");
                r.ListenerDistanceM = ldv;
            }
            if (TryGetProp(el, "reverbMix", out var rmEl) && rmEl.ValueKind != JsonValueKind.Null) r.ReverbMix = RequireFiniteFloat(rmEl, "recipe.reverbMix");
            if (TryGetProp(el, "reverbRt60Sec", out var rtEl) && rtEl.ValueKind != JsonValueKind.Null) r.ReverbRt60Sec = RequireFiniteFloat(rtEl, "recipe.reverbRt60Sec");
            if (TryGetProp(el, "autoNormalize", out var anEl) && anEl.ValueKind != JsonValueKind.Null) r.AutoNormalize = RequireBool(anEl, "recipe.autoNormalize");
            if (TryGetProp(el, "targetPeakDb", out var tpEl) && tpEl.ValueKind != JsonValueKind.Null) r.TargetPeakDb = RequireFiniteFloat(tpEl, "recipe.targetPeakDb");
            if (TryGetProp(el, "trimSilence", out var tsEl) && tsEl.ValueKind != JsonValueKind.Null) r.TrimSilence = RequireBool(tsEl, "recipe.trimSilence");

            if (TryGetProp(el, "cavity", out var cavEl) && cavEl.ValueKind != JsonValueKind.Null)
            {
                if (cavEl.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("'recipe.cavity' は JSON オブジェクトである必要があります。");
                if (TryGetProp(cavEl, "lengthM", out var lm) && lm.ValueKind != JsonValueKind.Null) r.Cavity.LengthM = RequireFiniteFloat(lm, "recipe.cavity.lengthM");
                if (TryGetProp(cavEl, "damping", out var dp) && dp.ValueKind != JsonValueKind.Null) r.Cavity.Damping = RequireFiniteFloat(dp, "recipe.cavity.damping");
                if (TryGetProp(cavEl, "apertureBrightness", out var ab) && ab.ValueKind != JsonValueKind.Null) r.Cavity.ApertureBrightness = RequireFiniteFloat(ab, "recipe.cavity.apertureBrightness");
                if (TryGetProp(cavEl, "wetMix", out var wm) && wm.ValueKind != JsonValueKind.Null) r.Cavity.WetMix = RequireFiniteFloat(wm, "recipe.cavity.wetMix");
            }

            return r;
        }

        public static AtomicLayer ParseAtomicLayer(JsonElement item, string prefix, float tempoScale, AtomicLayer? defaults = null)
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"{prefix} は JSON オブジェクトである必要があります。");

            if (!TryGetProp(item, "kind", out var kEl) || !TryParseEnumStrict(kEl, out AtomicPrimitiveKind kind))
            {
                throw new ArgumentException(
                    $"{prefix}.kind が欠落しているか、未定義の値です（受信値: '{(kEl.ValueKind == JsonValueKind.Undefined ? "missing" : kEl.ToString())}'）。");
            }

            var layer = defaults?.Clone() ?? new AtomicLayer();
            layer.Kind = kind;
            if (TryGetProp(item, "timeSec", out var v) && v.ValueKind != JsonValueKind.Null)
            {
                float fv = RequireFiniteFloat(v, $"{prefix}.timeSec");
                if (fv < 0f || fv > 30.0f)
                    throw new ArgumentException($"{prefix}.timeSec ({fv}) は 0.0〜30.0 秒の範囲で指定してください。");
                layer.TimeSec = fv;
            }
            if (TryGetProp(item, "durationSec", out v) && v.ValueKind != JsonValueKind.Null)
            {
                float fv = RequireFiniteFloat(v, $"{prefix}.durationSec");
                if (fv < 0f || fv > 30.0f)
                    throw new ArgumentException($"{prefix}.durationSec ({fv}) は 0.0〜30.0 秒の範囲で指定してください。");
                layer.DurationSec = fv;
            }
            if (TryGetProp(item, "gain", out v) && v.ValueKind != JsonValueKind.Null) layer.Gain = RequireFiniteFloat(v, $"{prefix}.gain");
            if (TryGetProp(item, "pan", out v) && v.ValueKind != JsonValueKind.Null) layer.Pan = RequireFiniteFloat(v, $"{prefix}.pan");
            if (TryGetProp(item, "freqStartHz", out v) && v.ValueKind != JsonValueKind.Null) layer.FreqStartHz = RequireFiniteFloat(v, $"{prefix}.freqStartHz");
            if (TryGetProp(item, "freqEndHz", out v) && v.ValueKind != JsonValueKind.Null) layer.FreqEndHz = RequireFiniteFloat(v, $"{prefix}.freqEndHz");
            if (TryGetProp(item, "attackMs", out v) && v.ValueKind != JsonValueKind.Null) layer.AttackMs = RequireFiniteFloat(v, $"{prefix}.attackMs");
            if (TryGetProp(item, "decayMs", out v) && v.ValueKind != JsonValueKind.Null) layer.DecayMs = RequireFiniteFloat(v, $"{prefix}.decayMs");
            if (TryGetProp(item, "q", out v) && v.ValueKind != JsonValueKind.Null) layer.Q = RequireFiniteFloat(v, $"{prefix}.q");
            if (TryGetProp(item, "inharmonicity", out v) && v.ValueKind != JsonValueKind.Null) layer.Inharmonicity = RequireFiniteFloat(v, $"{prefix}.inharmonicity");
            if (TryGetProp(item, "roughness", out v) && v.ValueKind != JsonValueKind.Null) layer.Roughness = RequireFiniteFloat(v, $"{prefix}.roughness");
            if (TryGetProp(item, "unevenness", out v) && v.ValueKind != JsonValueKind.Null) layer.Unevenness = RequireFiniteFloat(v, $"{prefix}.unevenness");
            if (TryGetProp(item, "drive", out v) && v.ValueKind != JsonValueKind.Null) layer.Drive = RequireFiniteFloat(v, $"{prefix}.drive");
            if (TryGetProp(item, "rateStartHz", out v) && v.ValueKind != JsonValueKind.Null) layer.RateStartHz = RequireFiniteFloat(v, $"{prefix}.rateStartHz");
            if (TryGetProp(item, "rateEndHz", out v) && v.ValueKind != JsonValueKind.Null) layer.RateEndHz = RequireFiniteFloat(v, $"{prefix}.rateEndHz");
            if (TryGetProp(item, "regularity", out v) && v.ValueKind != JsonValueKind.Null) layer.Regularity = RequireFiniteFloat(v, $"{prefix}.regularity");
            if (TryGetProp(item, "modRateHz", out v) && v.ValueKind != JsonValueKind.Null) layer.ModRateHz = RequireFiniteFloat(v, $"{prefix}.modRateHz");
            if (TryGetProp(item, "modDepth", out v) && v.ValueKind != JsonValueKind.Null) layer.ModDepth = RequireFiniteFloat(v, $"{prefix}.modDepth");
            if (TryGetProp(item, "materialA", out v) && v.ValueKind != JsonValueKind.Null)
            {
                if (!TryParseEnumStrict(v, out MaterialId matA))
                    throw new ArgumentException($"{prefix}.materialA の値が不正です: '{v}'");
                layer.MaterialA = matA;
            }
            if (TryGetProp(item, "materialB", out v) && v.ValueKind != JsonValueKind.Null)
            {
                if (!TryParseEnumStrict(v, out MaterialId matB))
                    throw new ArgumentException($"{prefix}.materialB の値が不正です: '{v}'");
                layer.MaterialB = matB;
            }
            if (TryGetProp(item, "shapeA", out v) && v.ValueKind != JsonValueKind.Null)
            {
                if (!TryParseEnumStrict(v, out ShapeKind shpA))
                    throw new ArgumentException($"{prefix}.shapeA の値が不正です: '{v}'");
                layer.ShapeA = shpA;
            }
            if (TryGetProp(item, "shapeB", out v) && v.ValueKind != JsonValueKind.Null)
            {
                if (!TryParseEnumStrict(v, out ShapeKind shpB))
                    throw new ArgumentException($"{prefix}.shapeB の値が不正です: '{v}'");
                layer.ShapeB = shpB;
            }
            if (TryGetProp(item, "sizeAMm", out v) && v.ValueKind != JsonValueKind.Null) layer.SizeAMm = RequireFiniteFloat(v, $"{prefix}.sizeAMm");
            if (TryGetProp(item, "sizeBMm", out v) && v.ValueKind != JsonValueKind.Null) layer.SizeBMm = RequireFiniteFloat(v, $"{prefix}.sizeBMm");
            if (TryGetProp(item, "wallThicknessMm", out v) && v.ValueKind != JsonValueKind.Null) layer.WallThicknessMm = RequireFiniteFloat(v, $"{prefix}.wallThicknessMm");
            if (TryGetProp(item, "wallThicknessAMm", out v) && v.ValueKind != JsonValueKind.Null)
            {
                float thickness = RequireFiniteFloat(v, $"{prefix}.wallThicknessAMm");
                if (thickness <= 0f)
                    layer.WallThicknessAMm = -1f;
                else
                {
                    if (kind != AtomicPrimitiveKind.MaterialImpact || (layer.ShapeA != ShapeKind.Box && layer.ShapeA != ShapeKind.Cylinder))
                        throw new ArgumentException($"{prefix}.wallThicknessAMm requires a MaterialImpact layer with shapeA Box or Cylinder.");
                    layer.WallThicknessAMm = RequireRange(v, $"{prefix}.wallThicknessAMm", 0.2f, 500f);
                }
            }
            if (TryGetProp(item, "wallThicknessBMm", out v) && v.ValueKind != JsonValueKind.Null)
            {
                float thickness = RequireFiniteFloat(v, $"{prefix}.wallThicknessBMm");
                if (thickness <= 0f)
                    layer.WallThicknessBMm = -1f;
                else
                {
                    if (kind != AtomicPrimitiveKind.MaterialImpact && kind != AtomicPrimitiveKind.MaterialFriction
                        && kind != AtomicPrimitiveKind.MechLatch && kind != AtomicPrimitiveKind.RailSlide)
                        throw new ArgumentException($"{prefix}.wallThicknessBMm requires MaterialImpact, MaterialFriction, MechLatch or RailSlide.");
                    layer.WallThicknessBMm = RequireRange(v, $"{prefix}.wallThicknessBMm", 0.2f, 500f);
                }
            }
            if (TryGetProp(item, "speedMs", out v) && v.ValueKind != JsonValueKind.Null) layer.SpeedMs = RequireFiniteFloat(v, $"{prefix}.speedMs");
            if (TryGetProp(item, "speedEndMs", out v) && v.ValueKind != JsonValueKind.Null) layer.SpeedEndMs = RequireFiniteFloat(v, $"{prefix}.speedEndMs");
            if (TryGetProp(item, "normalLoad", out v) && v.ValueKind != JsonValueKind.Null) layer.NormalLoad = RequireFiniteFloat(v, $"{prefix}.normalLoad");
            if (TryGetProp(item, "hardness", out v) && v.ValueKind != JsonValueKind.Null) layer.Hardness = RequireFiniteFloat(v, $"{prefix}.hardness");
            if (TryGetProp(item, "resonance", out v) && v.ValueKind != JsonValueKind.Null) layer.Resonance = RequireFiniteFloat(v, $"{prefix}.resonance");
            if (TryGetProp(item, "supportDecayMs", out v) && v.ValueKind != JsonValueKind.Null) { float sdm = RequireFiniteFloat(v, $"{prefix}.supportDecayMs"); layer.SupportDecayMs = sdm < 0f ? -1f : MathEx.Clamp(sdm, 0f, 10000f); }

            ValidateRatchetLimits(layer, prefix, tempoScale);
            return layer;
        }

        private static void ValidateRatchetLimits(AtomicLayer layer, string prefix, float tempoScale)
        {
            if (layer.Kind == AtomicPrimitiveKind.RatchetTrain)
            {
                float rStart = layer.RateStartHz > 0f ? layer.RateStartHz : 18.0f;
                float rEnd = layer.RateEndHz > 0.01f ? layer.RateEndHz : rStart;
                if (rStart > AtomicRecipeSynthesizer.RatchetMaxRateHz || rEnd > AtomicRecipeSynthesizer.RatchetMaxRateHz)
                {
                    throw new ArgumentException(
                        $"{prefix}: RatchetTrain の rateStartHz/rateEndHz は実効上限 {AtomicRecipeSynthesizer.RatchetMaxRateHz} Hz 以下で指定してください (start={rStart}, end={rEnd})。");
                }
                float tempo = MathEx.Clamp(MathEx.Sanitize(tempoScale, 1.0f), 0.25f, 4.0f);
                double effDur = Math.Max(0.005, layer.DurationSec) / tempo;
                double avgRate = 0.5 * (Math.Max(2.0, rStart) + Math.Max(2.0, rEnd));
                if (effDur * avgRate > AtomicRecipeSynthesizer.RatchetMaxEvents)
                {
                    throw new ArgumentException(
                        $"{prefix}: RatchetTrain の推定イベント数 ({effDur * avgRate:F0}) が実効上限 ({AtomicRecipeSynthesizer.RatchetMaxEvents}) を超過します。durationSec または rate を下げてください。");
                }
            }
        }

        private static readonly HashSet<string> SliderMotionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "minPositionM", "maxPositionM", "minImpactSpeedMs", "keyframes", "friction", "endContact"
        };

        private static readonly HashSet<string> SliderKeyframeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "timeSec", "positionM"
        };

        private static readonly HashSet<string> AtomicLayerKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "kind", "timeSec", "durationSec", "gain", "pan", "freqStartHz", "freqEndHz",
            "attackMs", "decayMs", "q", "inharmonicity", "roughness", "unevenness", "drive",
            "rateStartHz", "rateEndHz", "regularity", "modRateHz", "modDepth",
            "materialA", "materialB", "shapeA", "shapeB", "sizeAMm", "sizeBMm",
            "wallThicknessMm", "wallThicknessAMm", "wallThicknessBMm",
            "speedMs", "speedEndMs", "normalLoad", "hardness", "resonance", "supportDecayMs"
        };

        private static readonly HashSet<string> ActionPartPlacementKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "partId", "timeSec", "gain", "pan", "materialA", "shapeA", "materialB", "shapeB",
            "tempoScale", "durationSec", "forceScale", "tightness", "layerOverrides"
        };

        private static readonly HashSet<string> ActionPartLayerOverrideKeys = BuildActionPartLayerOverrideKeys();

        private static HashSet<string> BuildActionPartLayerOverrideKeys()
        {
            var keys = new HashSet<string>(AtomicLayerKeys, StringComparer.OrdinalIgnoreCase)
            {
                "layerIndex", "mute", "timeOffsetSec", "gainScale"
            };
            keys.Remove("kind");
            return keys;
        }

        private static TEnum? OptionalActionPartEnum<TEnum>(JsonElement item, string key, string prefix) where TEnum : struct
        {
            if (!TryGetProp(item, key, out var value)) return null;
            if (!TryParseEnumStrict<TEnum>(value, out var result))
                throw new ArgumentException($"'{prefix}.{key}' is not a valid {typeof(TEnum).Name}.");
            return result;
        }

        public static ActionPartPlacement ParseActionPartPlacement(JsonElement item, string prefix)
        {
            ValidateObjectKeys(item, ActionPartPlacementKeys, prefix);
            if (!TryGetProp(item, "partId", out var id) || id.ValueKind != JsonValueKind.String)
                throw new ArgumentException($"'{prefix}.partId' must be a string.");
            string partId = id.GetString()!;
            var part = ActionPartCatalog.FindById(partId)
                ?? throw new ArgumentException($"Unknown '{prefix}.partId': '{partId}'.");

            var placement = new ActionPartPlacement { PartId = part.Id };
            placement.TimeSec = OptionalRange(item, "timeSec", prefix, placement.TimeSec, 0f, 30f);
            placement.DurationSec = OptionalRange(item, "durationSec", prefix, 0f, 0f, 5f);
            if (placement.DurationSec > 0f && placement.DurationSec < 0.05f)
                throw new ArgumentException($"'{prefix}.durationSec' must be 0 or between 0.05 and 5.0 seconds.");
            placement.Gain = OptionalRange(item, "gain", prefix, placement.Gain, 0f, 3f);
            placement.Pan = OptionalRange(item, "pan", prefix, placement.Pan, -1f, 1f);
            placement.TempoScale = OptionalRange(item, "tempoScale", prefix, placement.TempoScale, 0.25f, 4f);
            placement.ForceScale = OptionalRange(item, "forceScale", prefix, placement.ForceScale, 0.2f, 2.5f);
            placement.Tightness = OptionalRange(item, "tightness", prefix, placement.Tightness, 0f, 1f);
            placement.MaterialA = OptionalActionPartEnum<MaterialId>(item, "materialA", prefix) ?? placement.MaterialA;
            placement.MaterialB = OptionalActionPartEnum<MaterialId>(item, "materialB", prefix) ?? placement.MaterialB;
            placement.ShapeA = OptionalActionPartEnum<ShapeKind>(item, "shapeA", prefix) ?? placement.ShapeA;
            placement.ShapeB = OptionalActionPartEnum<ShapeKind>(item, "shapeB", prefix) ?? placement.ShapeB;

            if (TryGetProp(item, "layerOverrides", out var overrides))
            {
                if (overrides.ValueKind != JsonValueKind.Array || overrides.GetArrayLength() > 32)
                    throw new ArgumentException($"'{prefix}.layerOverrides' must be an array with at most 32 entries.");
                foreach (var entry in overrides.EnumerateArray())
                    placement.LayerOverrides.Add(ParseActionPartLayerOverride(entry, $"{prefix}.layerOverrides[{placement.LayerOverrides.Count}]"));
            }
            return placement;
        }

        private static ActionPartLayerOverride ParseActionPartLayerOverride(JsonElement item, string prefix)
        {
            ValidateObjectKeys(item, ActionPartLayerOverrideKeys, prefix);
            if (!TryGetProp(item, "layerIndex", out var index) || index.ValueKind != JsonValueKind.Number
                || !index.TryGetInt32(out int layerIndex) || layerIndex < 0)
                throw new ArgumentException($"'{prefix}.layerIndex' must be a non-negative integer.");

            float? Number(string key, float min = float.MinValue, float max = float.MaxValue)
                => TryGetProp(item, key, out var v) ? RequireRange(v, $"{prefix}.{key}", min, max) : null;

            return new ActionPartLayerOverride
            {
                LayerIndex = layerIndex,
                Mute = TryGetProp(item, "mute", out var mute) && RequireBool(mute, $"{prefix}.mute"),
                TimeOffsetSec = Number("timeOffsetSec"),
                GainScale = Number("gainScale", 0f),
                MaterialA = OptionalActionPartEnum<MaterialId>(item, "materialA", prefix),
                MaterialB = OptionalActionPartEnum<MaterialId>(item, "materialB", prefix),
                ShapeA = OptionalActionPartEnum<ShapeKind>(item, "shapeA", prefix),
                ShapeB = OptionalActionPartEnum<ShapeKind>(item, "shapeB", prefix),
                TimeSec = Number("timeSec", 0f, 30f),
                DurationSec = Number("durationSec", 0.005f, 30f),
                Gain = Number("gain", 0f, 3f),
                Pan = Number("pan", -1f, 1f),
                FreqStartHz = Number("freqStartHz", 20f, 20000f),
                FreqEndHz = Number("freqEndHz", 0f, 20000f),
                AttackMs = Number("attackMs", 0.05f, 2000f),
                DecayMs = Number("decayMs", 0.35f, 4000f),
                Q = Number("q", 0.4f, 32f),
                Inharmonicity = Number("inharmonicity", 0f, 1f),
                Roughness = Number("roughness", 0f, 1f),
                Unevenness = Number("unevenness", 0f, 1f),
                Drive = Number("drive", 0f, 1f),
                RateStartHz = Number("rateStartHz", 2f, 800f),
                RateEndHz = Number("rateEndHz", 0f, 800f),
                Regularity = Number("regularity", 0f, 1f),
                ModRateHz = Number("modRateHz", 0f, 600f),
                ModDepth = Number("modDepth", 0f, 1f),
                SizeAMm = Number("sizeAMm", 1f, 3000f),
                SizeBMm = Number("sizeBMm", 1f, 3000f),
                WallThicknessMm = Number("wallThicknessMm", 0.2f, 500f),
                WallThicknessAMm = Number("wallThicknessAMm", 0.2f, 500f),
                WallThicknessBMm = Number("wallThicknessBMm", 0.2f, 500f),
                SpeedMs = Number("speedMs", 0.05f, 80f),
                SpeedEndMs = Number("speedEndMs", 0f, 80f),
                NormalLoad = Number("normalLoad", 0f, 1f),
                Hardness = Number("hardness", 0f, 1f),
                Resonance = Number("resonance", 0f, 1f),
                SupportDecayMs = Number("supportDecayMs", -1f, 10000f)
            };
        }

        private static MechanismMotionRecipe ParseSliderMotion(JsonElement el, float tempoScale)
        {
            const string path = "recipe.sliderMotion";
            ValidateObjectKeys(el, SliderMotionKeys, path);
            var motion = new MechanismMotionRecipe();
            motion.MinPositionM = OptionalRange(el, "minPositionM", path, motion.MinPositionM, -10f, 10f);
            motion.MaxPositionM = OptionalRange(el, "maxPositionM", path, motion.MaxPositionM, -10f, 10f);
            motion.MinImpactSpeedMs = OptionalRange(el, "minImpactSpeedMs", path, motion.MinImpactSpeedMs, 0f, 80f);
            if (motion.MaxPositionM - motion.MinPositionM < MechanismMotionRecipe.MinStep)
                throw new ArgumentException($"'{path}' must have at least 0.001 m between limits.");
            if (!TryGetProp(el, "keyframes", out var frames) || frames.ValueKind != JsonValueKind.Array
                || frames.GetArrayLength() < 2 || frames.GetArrayLength() > MechanismMotionRecipe.MaxKeyframes)
                throw new ArgumentException($"'{path}.keyframes' must be an array with 2–{MechanismMotionRecipe.MaxKeyframes} entries.");

            int index = 0;
            float previousTime = 0f;
            foreach (var item in frames.EnumerateArray())
            {
                string keyframePath = $"{path}.keyframes[{index}]";
                ValidateObjectKeys(item, SliderKeyframeKeys, keyframePath);
                if (!TryGetProp(item, "timeSec", out var timeEl) || !TryGetProp(item, "positionM", out var positionEl))
                    throw new ArgumentException($"'{keyframePath}' requires timeSec and positionM.");
                float time = RequireRange(timeEl, $"{keyframePath}.timeSec", 0f, 30f);
                float position = RequireRange(positionEl, $"{keyframePath}.positionM", motion.MinPositionM, motion.MaxPositionM);
                if (index > 0 && time - previousTime < MechanismMotionRecipe.MinStep - 0.000002f)
                    throw new ArgumentException($"'{keyframePath}.timeSec' must be at least 0.001 s after the preceding keyframe.");
                motion.Keyframes.Add(new SliderKeyframe(time, position));
                previousTime = time;
                index++;
            }

            if (TryGetProp(el, "friction", out var friction))
            {
                ValidateObjectKeys(friction, AtomicLayerKeys, $"{path}.friction");
                motion.Friction = ParseAtomicLayer(friction, $"{path}.friction", tempoScale, motion.Friction);
                if (motion.Friction.Kind != AtomicPrimitiveKind.RailSlide)
                    throw new ArgumentException($"'{path}.friction.kind' must be RailSlide.");
            }
            if (TryGetProp(el, "endContact", out var endContact))
            {
                ValidateObjectKeys(endContact, AtomicLayerKeys, $"{path}.endContact");
                motion.EndContact = ParseAtomicLayer(endContact, $"{path}.endContact", tempoScale, motion.EndContact);
                if (motion.EndContact.Kind != AtomicPrimitiveKind.MaterialImpact && motion.EndContact.Kind != AtomicPrimitiveKind.MechLatch)
                    throw new ArgumentException($"'{path}.endContact.kind' must be MaterialImpact or MechLatch.");
            }
            return motion;
        }

        public static InverseSceneSpec ParseInverseScene(JsonElement el)
        {
            try
            {
                return InverseSceneJsonCodec.ParseInverseScene(el);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"Invalid inverse scene JSON: {ex.Message}", nameof(el), ex);
            }
        }


    }
}
