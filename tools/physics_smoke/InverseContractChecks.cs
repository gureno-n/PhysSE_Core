using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhysSE.Core;
using PhysSE.McpServer;

internal static class InverseContractChecks
{
    private static readonly string[] BatchFields = ["batchVelocitySteps", "batchVariationsPerStep", "fileNamePrefix"];
    private const string Minimal = "{\"inverseScene\":{\"parts\":[{\"id\":\"p1\"}]}}";

    public static void Run()
    {
        var failures = new List<Exception>();
        void Check(string label, Action action)
        {
            try { action(); }
            catch (Exception e) { failures.Add(new InvalidOperationException(label, e)); }
        }
        Check("schema contracts", () =>
        {
            var tools = JsonSerializer.SerializeToElement(McpToolDefinitions.GetToolDefinitions());
            var schema = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "synthesize_inverse")
                .GetProperty("inputSchema");
            CheckSchema(schema, Check);
        });
        CheckRuntime(Check);
        Check("M08/default provenance and derived identity", () => CheckResponse(Check));
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    // Paths omit 'properties'; [] selects the item schema, never a sample instance.
    private static JsonElement At(JsonElement node, string path)
    {
        foreach (string segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            bool array = segment.EndsWith("[]", StringComparison.Ordinal);
            node = node.GetProperty("properties").GetProperty(array ? segment[..^2] : segment);
            if (array) node = node.GetProperty("items");
        }
        return node;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Same(IEnumerable<string> actual, IEnumerable<string> expected)
    {
        var a = actual.ToArray(); var e = expected.ToArray();
        var missing = e.Except(a, StringComparer.Ordinal).ToArray();
        var extra = a.Except(e, StringComparer.Ordinal).ToArray();
        Require(missing.Length == 0 && extra.Length == 0 && a.Length == e.Length,
            $"missing=[{string.Join(",", missing)}], extra=[{string.Join(",", extra)}], counts={a.Length}/{e.Length}");
    }

    private static void CheckSchema(JsonElement root, Action<string, Action> check)
    {
        var scene = At(root, "inverseScene");
        (Type Type, string Path)[] mappings =
        [
            (typeof(InverseSceneSpec), ""), (typeof(InversePartSpec), "parts[]"),
            (typeof(InverseSupportSpec), "parts[].support"), (typeof(InverseLinearSlideSpec), "linearSlides[]"),
            (typeof(InverseHingedClosureSpec), "hingedClosures[]"), (typeof(InverseCamSnapSpec), "camSnaps[]"),
            (typeof(InverseFreeImpactSpec), "freeImpacts[]"), (typeof(InverseRollingSpec), "rolling[]"),
            (typeof(InverseRotaryRatchetSpec), "rotaryRatchets[]"),
            (typeof(InverseThreadedRotationSpec), "threadedRotations[]"),
            (typeof(InverseElasticReleaseSpec), "elasticReleases[]"),
            (typeof(InverseSheetDeformationSpec), "sheetDeformations[]"),
            (typeof(InverseFluidInteractionSpec), "fluidInteractions[]"),
            (typeof(InverseAirflowSpec), "airflows[]"), (typeof(InverseCombustionSpec), "combustion[]"),
            (typeof(MicrophoneParams), "microphone"), (typeof(RoomParams), "room"), (typeof(ExportSettings), "export")
        ];
        foreach (var (type, path) in mappings)
            check("DTO/inverseScene." + path, () => Same(At(scene, path).GetProperty("properties")
                .EnumerateObject().Select(p => p.Name), type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Select(f => JsonNamingPolicy.CamelCase.ConvertName(f.Name))
                .Where(n => type != typeof(ExportSettings) || !BatchFields.Contains(n))));
        foreach (string name in BatchFields)
            check("L01/schema export." + name, () => Require(!At(scene, "export").GetProperty("properties")
                .TryGetProperty(name, out _), "Batch-only field exposed"));
        ClosedObjects(root, "$", check);
        (string Path, string[] Names)[] required =
        [
            ("", ["inverseScene"]), ("inverseScene", ["parts"]), ("inverseScene.parts[]", ["id"]),
            ("inverseScene.linearSlides[]", ["movingPartId", "guidePartId"]),
            ("inverseScene.hingedClosures[]", ["movingPartId", "basePartId"]),
            ("inverseScene.camSnaps[]", ["actuatorPartId", "catchPartId"]),
            ("inverseScene.freeImpacts[]", ["movingPartId"]), ("inverseScene.rolling[]", ["movingPartId"]),
            ("inverseScene.rotaryRatchets[]", ["rotorPartId", "pawlOrStatorPartId"]),
            ("inverseScene.threadedRotations[]", ["rotatingPartId", "matingPartId"]),
            ("inverseScene.elasticReleases[]", ["elasticPartId", "stopPartId"]),
            ("inverseScene.sheetDeformations[]", ["sheetPartId"])
        ];
        foreach (var (path, names) in required)
            check("required/" + path, () => Same(At(root, path).GetProperty("required")
                .EnumerateArray().Select(n => n.GetString()!), names));
        foreach (var (path, names) in new[] {
            ("inverseScene.parts[].support.kind", Enum.GetNames<InverseSupportKind>()),
            ("inverseScene.export.bitDepth", Enum.GetNames<WavBitDepth>()),
            ("inverseScene.export.usagePreset", Enum.GetNames<ExportUsagePreset>()) })
            check("enum/" + path, () => Same(At(root, path).GetProperty("enum")
                .EnumerateArray().Select(n => n.GetString()!), names));
        check("enum/top-level bitDepth", () => Same(At(root, "bitDepth").GetProperty("enum")
            .EnumerateArray().Select(n => n.GetInt32().ToString()), ["16", "24", "32"]));
        foreach (string path in CatalogPaths)
            check("catalog string/" + path, () => Require(At(scene, path).GetProperty("type").GetString() == "string",
                "Catalog value must be a string"));
        CheckRanges(scene, check);
    }

    private static bool HasType(JsonElement node, string type) => node.TryGetProperty("type", out var t)
        && (t.ValueKind == JsonValueKind.String ? t.GetString() == type
            : t.ValueKind == JsonValueKind.Array && t.EnumerateArray().Any(x => x.GetString() == type));

    private static void ClosedObjects(JsonElement node, string path, Action<string, Action> check)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            if (HasType(node, "object") || node.TryGetProperty("properties", out _))
                check("closed object/" + path, () => Require(node.TryGetProperty("additionalProperties", out var a)
                    && a.ValueKind == JsonValueKind.False, "additionalProperties must be false"));
            foreach (var p in node.EnumerateObject()) ClosedObjects(p.Value, path + "." + p.Name, check);
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var item in node.EnumerateArray()) ClosedObjects(item, path + $"[{i++}]", check);
        }
    }

    private static void Number(JsonElement node, string keyword, double expected) =>
        Require(node.GetProperty(keyword).GetDouble() == expected, $"{keyword} must equal {expected}");

    private static void CheckRanges(JsonElement scene, Action<string, Action> check)
    {
        (string Path, double Min, double Max)[] ranges =
        [
            ("parts[].openFaces", 0, 6), ("parts[].support.contactAreaRatio", 0.01, 1),
            ("freeImpacts[].maxBounces", 0, 24), ("rolling[].surfaceSlopeDeg", -30, 30),
            ("rolling[].maxDurationSec", 0.05, 15), ("rotaryRatchets[].detentCountPerRev", 1, 360),
            ("threadedRotations[].turnStrokes", 1, 16), ("elasticReleases[].reboundCount", 0, 6),
            ("sheetDeformations[].cycleCount", 1, 16), ("airflows[].flowSpeedStartMs", 0, 120)
        ];
        foreach (var (path, min, max) in ranges)
        {
            check(path + "/minimum", () => Number(At(scene, path), "minimum", min));
            check(path + "/maximum", () => Number(At(scene, path), "maximum", max));
        }
        check("parts/minItems", () => Number(At(scene, "parts"), "minItems", 1));
        check("parts/maxItems", () => Number(At(scene, "parts"), "maxItems", 32));
        check("export/sampleRate", () => Number(At(scene, "export.sampleRate"), "minimum", 1));
        string[] vectors = ["parts[].dimensionsM", "parts[].positionM", "freeImpacts[].initialVelocityMs",
            "rolling[].travelDirection", "sheetDeformations[].travelDirection", "fluidInteractions[].entryPositionM",
            "airflows[].flowDirection", "airflows[].startPositionM", "airflows[].endPositionM",
            "combustion[].positionM", "microphone.position", "room.dimensions"];
        foreach (string path in vectors)
            check("Vec3/" + path, () =>
            {
                var node = At(scene, path);
                var branches = node.TryGetProperty("oneOf", out var one) ? one.EnumerateArray().ToArray() : [node];
                var arrays = branches.Where(b => HasType(b, "array")).ToArray();
                Require(arrays.Length > 0, "Missing array branch");
                foreach (var array in arrays)
                {
                    Number(array, "minItems", 3); Number(array, "maxItems", 3);
                    if (path == "parts[].dimensionsM")
                    { Number(array.GetProperty("items"), "minimum", 0.001); Number(array.GetProperty("items"), "maximum", 5); }
                    if (path == "room.dimensions") Number(array.GetProperty("items"), "exclusiveMinimum", 0);
                }
            });
    }

    private static readonly string[] CatalogPaths =
        ["parts[].material", "parts[].shape", "parts[].support.supportMaterial", "room.floorMaterial"];

    private static JsonObject SceneWith(string path, JsonNode value)
    {
        var scene = JsonNode.Parse(Minimal)!["inverseScene"]!.AsObject();
        JsonNode node = scene;
        var segments = path.Split('.');
        foreach (string segment in segments[..^1])
        {
            if (segment == "parts[]") node = node["parts"]![0]!;
            else { node[segment] ??= new JsonObject(); node = node[segment]!; }
        }
        node[segments[^1]] = value;
        return scene;
    }

    private static void Parse(JsonObject scene, bool direct = false)
    {
        using var doc = JsonDocument.Parse(scene.ToJsonString());
        if (direct) InverseSceneJsonCodec.ParseInverseScene(doc.RootElement);
        else JsonCodec.ParseInverseScene(doc.RootElement);
    }

    private static void Reject(Action action)
    {
        try { action(); } catch (ArgumentException) { return; }
        throw new InvalidOperationException("Expected ArgumentException");
    }

    private static void CheckRuntime(Action<string, Action> check)
    {
        check("missing part id", () => Reject(() => Parse(JsonNode.Parse("{\"parts\":[{}]}")!.AsObject())));
        foreach (string vector in new[] { "[0,1]", "[0,1,2,3]" })
            check("runtime Vec3/" + vector, () => Reject(() => Parse(SceneWith("parts[].positionM", JsonNode.Parse(vector)!))));
        foreach (string field in BatchFields)
            check("L01/runtime export." + field, () => Reject(() => Parse(SceneWith("export." + field,
                field == "fileNamePrefix" ? JsonValue.Create("custom")! : JsonValue.Create(field == "batchVelocitySteps" ? 5 : 4)!))));
        foreach (string path in CatalogPaths)
        {
            string[] values = path.EndsWith("shape") ? Enum.GetNames<ShapeKind>() : Enum.GetNames<MaterialId>();
            foreach (string value in values)
                check(path + "/accept/" + value, () => Parse(SceneWith(path, JsonValue.Create(value)!), true));
            check(path + "/reject", () => Reject(() => Parse(SceneWith(path,
                JsonValue.Create(path.EndsWith("shape") ? "InvalidShapeXYZ" : "InvalidMaterialXYZ")!), true)));
        }
    }

    private static void CheckResponse(Action<string, Action> check)
    {
        var args = JsonNode.Parse(Minimal)!.AsObject(); args["includeDerivedSummary"] = true;
        var result = InverseAuditFixtures.InvokeSynthesizeInverse(Path.GetTempPath(), args.ToJsonString());
        try
        {
            check("appliedDefaults array", () => Require(result.Response.GetProperty("appliedDefaults").ValueKind == JsonValueKind.Array,
                "Missing appliedDefaults array"));
            foreach (string path in new[] { "parts[0].material", "parts[0].shape", "parts[0].dimensionsM", "room", "microphone", "export" })
                check("default provenance/" + path, () => Require(result.Response.GetProperty("appliedDefaults")
                    .EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String ? x.GetString() == path
                        : x.TryGetProperty("path", out var p) && p.GetString() == path), "Untracked default: " + path));
            check("derivedParts identity", () => Require(result.Response.GetProperty("derivedParts")[0]
                .GetProperty("id").GetString() == "p1", "Missing derived part id"));
        }
        finally { File.Delete(result.WavPath); if (result.PhyssePath != null) File.Delete(result.PhyssePath); }
    }
}
