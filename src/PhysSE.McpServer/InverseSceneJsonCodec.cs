using System.Text;
using System.Text.Json;
using PhysSE.Core;
using static PhysSE.McpServer.JsonCodec;

namespace PhysSE.McpServer;

public sealed record InverseAppliedDefault(string Path, object Value);

public static class InverseSceneJsonCodec
{
    public static InverseSceneSpec ParseInverseScene(JsonElement el) => ParseInverseScene(el, out _);

    public static InverseSceneSpec ParseInverseScene(JsonElement el, out List<InverseAppliedDefault> appliedDefaults)
    {
        appliedDefaults = new();
        try
        {
            if (el.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Inverse scene must be a JSON object.", nameof(el));
            if (!TryGetProp(el, "parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Inverse scene parts must be an array.", nameof(el));
            int i = 0;
            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object || !TryGetProp(part, "id", out _))
                    throw new ArgumentException($"parts[{i}] must be an object with an id.", nameof(el));
                i++;
            }
            if (TryGetProp(el, "export", out var export) && export.ValueKind == JsonValueKind.Object)
                ValidateSingleShotExport(export);
            var spec = JsonSerializer.Deserialize<InverseSceneSpec>(el.GetRawText(), SceneJsonOptions)
                ?? throw new ArgumentException("Inverse scene must not be null.", nameof(el));
            spec.Microphone = TryGetProp(el, "microphone", out var mic) && mic.ValueKind != JsonValueKind.Null
                ? MergeMicrophone(mic) : InverseSceneDefaults.CreateMicrophone();
            spec.Room = TryGetProp(el, "room", out var room) && room.ValueKind != JsonValueKind.Null
                ? MergeRoom(room) : InverseSceneDefaults.CreateRoom();
            spec.Export = export.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                ? MergeExport(export) : InverseSceneDefaults.CreateExport();
            i = 0;
            foreach (var part in parts.EnumerateArray())
            {
                var target = spec.Parts[i];
                target.Support = TryGetProp(part, "support", out var support) && support.ValueKind != JsonValueKind.Null
                    ? MergeSupport(support) : new InverseSupportSpec();
                RecordMissing(part, $"parts[{i}]", appliedDefaults,
                    ("material", target.Material.ToString()), ("shape", target.Shape.ToString()),
                    ("dimensionsM", VecArray(target.DimensionsM)), ("positionM", VecArray(target.PositionM)),
                    ("support", new { kind = target.Support.Kind.ToString(), supportMaterial = target.Support.SupportMaterial.ToString(),
                        supportThicknessM = target.Support.SupportThicknessM, supportSpanM = target.Support.SupportSpanM,
                        contactAreaRatio = target.Support.ContactAreaRatio }));
                i++;
            }
            RecordGroupDefaults(mic, room, export, spec, appliedDefaults);
            spec.Validate();
            return spec;
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"Invalid inverse scene JSON: {ex.Message}", nameof(el), ex);
        }
    }

    private static float[] VecArray(Vec3 v) => new[] { v.X, v.Y, v.Z };

    private static void RecordMissing(JsonElement obj, string path, List<InverseAppliedDefault> defaults,
        params (string Name, object Value)[] fields)
    {
        foreach (var field in fields)
            if (!TryGetProp(obj, field.Name, out _))
                defaults.Add(new InverseAppliedDefault($"{path}.{field.Name}", field.Value));
    }

    private static void RecordGroupDefaults(JsonElement mic, JsonElement room, JsonElement export,
        InverseSceneSpec spec, List<InverseAppliedDefault> defaults)
    {
        var m = spec.Microphone;
        var r = spec.Room;
        var e = spec.Export;
        if (mic.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            defaults.Add(new("microphone", new { position = VecArray(m.Position), yawDeg = m.YawDeg,
                pitchDeg = m.PitchDeg, stereoWidth = m.StereoWidth }));
        else RecordMissing(mic, "microphone", defaults, ("position", VecArray(m.Position)),
            ("yawDeg", m.YawDeg), ("pitchDeg", m.PitchDeg), ("stereoWidth", m.StereoWidth));
        if (room.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            defaults.Add(new("room", new { dimensions = VecArray(r.Dimensions), absorption = r.Absorption,
                enableReverb = r.EnableReverb, enableFloor = r.EnableFloor, floorMaterial = r.FloorMaterial.ToString() }));
        else RecordMissing(room, "room", defaults, ("dimensions", VecArray(r.Dimensions)), ("absorption", r.Absorption),
            ("enableReverb", r.EnableReverb), ("enableFloor", r.EnableFloor), ("floorMaterial", r.FloorMaterial.ToString()));
        if (export.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            defaults.Add(new("export", new { sampleRate = e.SampleRate, bitDepth = e.BitDepth.ToString(),
                usagePreset = e.UsagePreset.ToString(), autoNormalize = e.AutoNormalize, targetPeakDb = e.TargetPeakDb,
                outputGainDb = e.OutputGainDb, trimSilence = e.TrimSilence }));
        else RecordMissing(export, "export", defaults, ("sampleRate", e.SampleRate), ("bitDepth", e.BitDepth.ToString()),
            ("usagePreset", e.UsagePreset.ToString()), ("autoNormalize", e.AutoNormalize),
            ("targetPeakDb", e.TargetPeakDb), ("outputGainDb", e.OutputGainDb), ("trimSilence", e.TrimSilence));
    }

    private static void ValidateSingleShotExport(JsonElement obj)
    {
        foreach (string name in new[] { "batchVelocitySteps", "batchVariationsPerStep" })
            if (TryGetProp(obj, name, out var v) &&
                (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n) || n != 3))
                throw new ArgumentException($"{name} is not supported by single-shot synthesize_inverse.");
        if (TryGetProp(obj, "fileNamePrefix", out var prefix) &&
            (prefix.ValueKind != JsonValueKind.String || prefix.GetString() != "PhysSE"))
            throw new ArgumentException("fileNamePrefix is not supported by single-shot synthesize_inverse.");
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
        ValidateSingleShotExport(obj);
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

}
