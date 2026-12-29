using System.Text;
using System.Text.Json;
using PhysSE.Core;
using static PhysSE.McpServer.JsonCodec;

namespace PhysSE.McpServer;

public static class InverseSceneJsonCodec
{
    public static InverseSceneSpec ParseInverseScene(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Inverse scene must be a JSON object.", nameof(el));
        var spec = JsonSerializer.Deserialize<InverseSceneSpec>(el.GetRawText(), JsonCodec.SceneJsonOptions)
            ?? throw new ArgumentException("Inverse scene must not be null.", nameof(el));
        spec.Microphone = TryGetProp(el, "microphone", out var mic) && mic.ValueKind != JsonValueKind.Null
            ? MergeMicrophone(mic) : InverseSceneDefaults.CreateMicrophone();
        spec.Room = TryGetProp(el, "room", out var room) && room.ValueKind != JsonValueKind.Null
            ? MergeRoom(room) : InverseSceneDefaults.CreateRoom();
        spec.Export = TryGetProp(el, "export", out var export) && export.ValueKind != JsonValueKind.Null
            ? MergeExport(export) : InverseSceneDefaults.CreateExport();
        if (spec.Parts != null && TryGetProp(el, "parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var part in parts.EnumerateArray())
            {
                var target = spec.Parts[i++];
                if (target == null) continue;
                target.Support = TryGetProp(part, "support", out var support) && support.ValueKind != JsonValueKind.Null
                    ? MergeSupport(support) : new InverseSupportSpec();
            }
        }
        spec.Validate();
        return spec;
    }

    private static T ParseEnum<T>(JsonElement value) where T : struct, Enum
    {
        string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        if (!Enum.TryParse<T>(text, true, out var parsed) || !Enum.IsDefined(typeof(T), parsed))
            throw new ArgumentException($"Invalid {typeof(T).Name}: {text}");
        return parsed;
    }

    private static MicrophoneParams MergeMicrophone(JsonElement obj)
    {
        var value = InverseSceneDefaults.CreateMicrophone();
        if (TryGetProp(obj, "position", out var v)) value.Position = v.Deserialize<Vec3>(SceneJsonOptions);
        if (TryGetProp(obj, "yawDeg", out v)) value.YawDeg = v.GetSingle();
        if (TryGetProp(obj, "pitchDeg", out v)) value.PitchDeg = v.GetSingle();
        if (TryGetProp(obj, "stereoWidth", out v)) value.StereoWidth = v.GetSingle();
        return value;
    }

    private static RoomParams MergeRoom(JsonElement obj)
    {
        var value = InverseSceneDefaults.CreateRoom();
        if (TryGetProp(obj, "dimensions", out var v)) value.Dimensions = v.Deserialize<Vec3>(SceneJsonOptions);
        if (TryGetProp(obj, "absorption", out v)) value.Absorption = v.GetSingle();
        if (TryGetProp(obj, "enableReverb", out v)) value.EnableReverb = v.GetBoolean();
        if (TryGetProp(obj, "enableFloor", out v)) value.EnableFloor = v.GetBoolean();
        if (TryGetProp(obj, "floorMaterial", out v)) value.FloorMaterial = ParseEnum<MaterialId>(v);
        if (TryGetProp(obj, "floorHardness", out v)) value.FloorHardness = v.GetSingle();
        if (TryGetProp(obj, "floorResonance", out v)) value.FloorResonance = v.GetSingle();
        if (TryGetProp(obj, "floorRoughness", out v)) value.FloorRoughness = v.GetSingle();
        if (TryGetProp(obj, "floorUnevenness", out v)) value.FloorUnevenness = v.GetSingle();
        return value;
    }

    private static ExportSettings MergeExport(JsonElement obj)
    {
        var value = InverseSceneDefaults.CreateExport();
        if (TryGetProp(obj, "sampleRate", out var v)) value.SampleRate = v.GetInt32();
        if (TryGetProp(obj, "bitDepth", out v)) value.BitDepth = ParseEnum<WavBitDepth>(v);
        if (TryGetProp(obj, "usagePreset", out v)) value.UsagePreset = ParseEnum<ExportUsagePreset>(v);
        if (TryGetProp(obj, "autoNormalize", out v)) value.AutoNormalize = v.GetBoolean();
        if (TryGetProp(obj, "targetPeakDb", out v)) value.TargetPeakDb = v.GetSingle();
        if (TryGetProp(obj, "outputGainDb", out v)) value.OutputGainDb = v.GetSingle();
        if (TryGetProp(obj, "trimSilence", out v)) value.TrimSilence = v.GetBoolean();
        if (TryGetProp(obj, "batchVelocitySteps", out v)) value.BatchVelocitySteps = v.GetInt32();
        if (TryGetProp(obj, "batchVariationsPerStep", out v)) value.BatchVariationsPerStep = v.GetInt32();
        if (TryGetProp(obj, "fileNamePrefix", out v))
            value.FileNamePrefix = v.GetString() ?? throw new ArgumentException("fileNamePrefix must not be null.");
        return value;
    }

    private static InverseSupportSpec MergeSupport(JsonElement obj)
    {
        var value = new InverseSupportSpec();
        if (TryGetProp(obj, "kind", out var v)) value.Kind = ParseEnum<InverseSupportKind>(v);
        if (TryGetProp(obj, "supportMaterial", out v)) value.SupportMaterial = ParseEnum<MaterialId>(v);
        if (TryGetProp(obj, "supportThicknessM", out v)) value.SupportThicknessM = v.GetSingle();
        if (TryGetProp(obj, "supportSpanM", out v)) value.SupportSpanM = v.GetSingle();
        if (TryGetProp(obj, "parentPartId", out v))
            value.ParentPartId = v.GetString() ?? throw new ArgumentException("parentPartId must not be null.");
        if (TryGetProp(obj, "jointPreloadN", out v)) value.JointPreloadN = v.GetSingle();
        if (TryGetProp(obj, "contactAreaRatio", out v)) value.ContactAreaRatio = v.GetSingle();
        return value;
    }

    public static string SerializePhysseDocumentForInverse(CompiledInversePlan compiled,
        InverseResolvedConfig resolved, string linkedWavFileName, out InverseSceneDocument document)
    {
        document = InverseSceneDocument.Create(compiled, resolved, linkedWavFileName, out AtomicRecipe preview);
        var state = new PhysSESceneState
        {
            Phenomenon = PhenomenonId.InverseScene, SynthesisMode = SynthesisMode.Compound,
            InverseScene = document, AtomicRecipe = preview,
            Microphone = document.Spec.Microphone.Clone(), Room = document.Spec.Room.Clone(),
            Export = document.Spec.Export.Clone(),
            Simulation = new SimulationOptions { Seed = resolved.Seed, DurationSec = resolved.DurationSec }
        };
        state.Export.SampleRate = resolved.SampleRate;
        state.Export.BitDepth = resolved.BitDepth;
        state.Export.AutoNormalize = resolved.AutoNormalize;
        state.Export.TargetPeakDb = resolved.TargetPeakDb;
        state.Export.OutputGainDb = resolved.OutputGainDb;
        state.Export.TrimSilence = resolved.TrimSilence;
        state.Export.UsagePreset = resolved.ForceMonoDry
            ? ExportUsagePreset.VRChatSpatialMonoDry : ExportUsagePreset.StandaloneStereoWet;
        return JsonCodec.SerializePhysseDocumentForScene(state);
    }

    public static InverseSceneDocument SavePhysseDocumentForInverse(string filePath,
        CompiledInversePlan compiled, InverseResolvedConfig resolved, string linkedWavFileName)
    {
        string json = SerializePhysseDocumentForInverse(compiled, resolved, linkedWavFileName, out var document);
        string? parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (parent != null) Directory.CreateDirectory(parent);
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
        return document;
    }

    public static Dictionary<string, object> BuildInverseResponse(CompiledInversePlan compiled,
        RenderResult result, InverseResolvedConfig resolved, InverseSceneDocument? document,
        string outputPath, string? physsePath, bool includeDerivedSummary, bool isSilent, bool clipped)
    {
        var response = new Dictionary<string, object>
        {
            ["name"] = compiled.Scene.Name, ["outputPath"] = outputPath,
            // Preserve explicit JSON null even when McpResultOptions omits CLR nulls.
            ["physsePath"] = physsePath is null ? JsonSerializer.SerializeToElement<string?>(null) : physsePath,
            ["durationSec"] = Math.Round(result.DurationSec, 4),
            ["impactCount"] = compiled.Impacts.Count, ["slideCount"] = compiled.Slides.Count,
            ["fractureCount"] = compiled.Fractures.Count, ["rollingCount"] = compiled.Rolls.Count,
            ["rotaryRatchetCount"] = compiled.RotaryRatchets.Count,
            ["elasticRingCount"] = compiled.ElasticRings.Count,
            ["sheetDeformationCount"] = compiled.SheetDeformations.Count,
            ["fluidPourCount"] = compiled.FluidPours.Count, ["fluidImpactCount"] = compiled.FluidImpacts.Count,
            ["airflowCount"] = compiled.Airflows.Count, ["combustionCount"] = compiled.Combustions.Count,
            ["isSilent"] = isSilent, ["clipped"] = clipped, ["wasSoftLimited"] = result.WasSoftLimited,
            ["diagnosticNotes"] = result.InverseDiagnostics?.Notes ?? new List<string>(),
            ["resolvedConfig"] = new
            {
                sampleRate = resolved.SampleRate, wasSampleRateClamped = resolved.WasSampleRateClamped,
                durationSec = resolved.DurationSec, wasDurationClamped = resolved.WasDurationClamped,
                channels = resolved.Channels, bitDepth = resolved.BitDepth.ToString(),
                bitDepthOverriddenByTopLevel = resolved.BitDepthOverriddenByTopLevel,
                autoNormalize = resolved.AutoNormalize, outputGainDb = resolved.OutputGainDb,
                trimSilence = resolved.TrimSilence, enableReverb = resolved.EnableReverb,
                seed = resolved.Seed, modelVersion = InversePhysicsContract.ModelVersion
            }
        };
        if (result.InverseDiagnostics is { } diagnostics)
        {
            double peakDb = 20.0 * Math.Log10(diagnostics.PrePostPeakLinear);
            response["signalHealth"] = new
            {
                prePostPeakDb = double.IsFinite(peakDb) ? peakDb : -180.0,
                nonFiniteCount = diagnostics.PrePostNonFiniteCount,
                maxLimiterAttenuationDb = diagnostics.MaxLimiterAttenuationDb,
                soundingEventCount = diagnostics.SoundingEventCount, skippedEventCount = diagnostics.SkippedEventCount
            };
        }
        if (document?.CompanionPreview is { } preview)
            response["companionPreview"] = new
            {
                isApproximatePreview = preview.IsApproximatePreview, totalPlannedLayers = preview.TotalPlannedLayers,
                emittedPreviewLayers = preview.EmittedPreviewLayers, truncatedLayerCount = preview.TruncatedLayerCount,
                omittedFeatures = preview.OmittedFeatures, notice = preview.Notice
            };
        if (includeDerivedSummary)
        {
            var derivedParts = new List<object>(compiled.Scene.Parts.Count);
            foreach (var part in compiled.Scene.Parts)
            {
                DerivedPartPhysics derived = compiled.PartsById[part.Id];
                derivedParts.Add(new
                {
                    massKg = derived.MassKg, isHollow = derived.IsHollow, panelFreqXzHz = derived.PanelFreqXzHz,
                    enclosedAirSpringFreqHz = derived.EnclosedAirSpringFreqHz,
                    derivedSupportDecayMs = derived.DerivedSupportDecayMs
                });
            }
            response["derivedParts"] = derivedParts;
        }
        return response;
    }
}
