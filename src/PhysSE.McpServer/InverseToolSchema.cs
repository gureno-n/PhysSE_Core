using System.Text.Json;
using System.Text.Json.Nodes;
using PhysSE.Core;

namespace PhysSE.McpServer;

public static class InverseToolSchema
{
    public static object CreateDefinition() => new
    {
        name = "synthesize_inverse",
        description = "Synthesize deterministic physical audio WAV from 3D structural part geometries, physical materials, support impedances, and kinematic interactions (linearSlides, hingedClosures, camSnaps, freeImpacts, rolling, rotaryRatchets, threadedRotations, elasticReleases, sheetDeformations, fluidInteractions, airflows, combustion) without timbral presets.",
        inputSchema = BuildInputSchema()
    };

    public static JsonElement BuildInputSchema()
    {
        var sceneProps = new JsonObject
        {
            ["name"] = Str(), ["durationSec"] = Num(), ["seed"] = Int(),
            ["parts"] = Arr(BuildPartSchema(), minItems: 1, maxItems: 32)
        };
        InverseInteractionSchemas.AddAll(sceneProps);
        sceneProps["microphone"] = Obj(new JsonObject
        {
            ["position"] = Vec3(), ["yawDeg"] = Num(), ["pitchDeg"] = Num(),
            ["stereoWidth"] = Num(0, 1)
        });
        sceneProps["room"] = Obj(new JsonObject
        {
            ["dimensions"] = Vec3(exclusiveMin: 0), ["absorption"] = Num(0, 1),
            ["enableReverb"] = Bool(), ["enableFloor"] = Bool(), ["floorMaterial"] = Str(1),
            ["floorHardness"] = Num(0, 1), ["floorResonance"] = Num(0, 1),
            ["floorRoughness"] = Num(0, 1), ["floorUnevenness"] = Num(0, 1)
        });
        sceneProps["export"] = Obj(new JsonObject
        {
            ["sampleRate"] = Int(min: 1), ["bitDepth"] = EnumStr<WavBitDepth>(),
            ["usagePreset"] = EnumStr<ExportUsagePreset>(), ["autoNormalize"] = Bool(),
            ["targetPeakDb"] = Num(), ["outputGainDb"] = Num(), ["trimSilence"] = Bool()
        });
        return JsonSerializer.SerializeToElement(Obj(new JsonObject
        {
            ["inverseScene"] = Obj(sceneProps, "parts"), ["outputPath"] = Str(),
            ["writePhysse"] = Bool(true), ["overwrite"] = Bool(false),
            ["bitDepth"] = Int(enumValues: new[] { 16, 24, 32 }, defaultValue: 16),
            ["includeDerivedSummary"] = Bool(false)
        }, "inverseScene"));
    }

    private static JsonObject BuildPartSchema() => Obj(new JsonObject
    {
        ["id"] = Str(1), ["material"] = Str(1), ["shape"] = Str(1),
        ["dimensionsM"] = Vec3(0.001, 5.0), ["wallThicknessM"] = Num(0, 0.5),
        ["bottomWallThicknessM"] = Num(0, 0.5), ["openFaces"] = Int(0, 6),
        ["positionM"] = Vec3(), ["surfaceRoughness"] = Num(max: 1),
        ["macroUnevenness"] = Num(max: 1), ["geometricToleranceM"] = Num(0),
        ["support"] = Obj(new JsonObject
        {
            ["kind"] = EnumStr<InverseSupportKind>(), ["supportMaterial"] = Str(1),
            ["supportThicknessM"] = Num(), ["supportSpanM"] = Num(0),
            ["parentPartId"] = Str(), ["jointPreloadN"] = Num(0),
            ["contactAreaRatio"] = Num(0.01, 1.0)
        })
    }, "id");

    internal static JsonObject Obj(JsonObject props, params string[] required)
    {
        var result = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false, ["properties"] = props
        };
        if (required.Length > 0)
        {
            var values = new JsonArray();
            foreach (var value in required) values.Add(value);
            result["required"] = values;
        }
        return result;
    }

    internal static JsonObject Arr(JsonNode items, int? minItems = null, int? maxItems = null)
    {
        var result = new JsonObject { ["type"] = "array", ["items"] = items };
        if (minItems.HasValue) result["minItems"] = minItems.Value;
        if (maxItems.HasValue) result["maxItems"] = maxItems.Value;
        return result;
    }

    internal static JsonObject Str(int? minLength = null, IEnumerable<string>? enumValues = null)
    {
        var result = new JsonObject { ["type"] = "string" };
        if (minLength.HasValue) result["minLength"] = minLength.Value;
        if (enumValues != null)
        {
            var values = new JsonArray();
            foreach (var value in enumValues) values.Add(value);
            result["enum"] = values;
        }
        return result;
    }

    internal static JsonObject Num(double? min = null, double? max = null, double? exclusiveMin = null)
    {
        var result = new JsonObject { ["type"] = "number" };
        if (min.HasValue) result["minimum"] = min.Value;
        if (max.HasValue) result["maximum"] = max.Value;
        if (exclusiveMin.HasValue) result["exclusiveMinimum"] = exclusiveMin.Value;
        return result;
    }

    internal static JsonObject Int(int? min = null, int? max = null, int[]? enumValues = null,
        int? defaultValue = null)
    {
        var result = new JsonObject { ["type"] = "integer" };
        if (min.HasValue) result["minimum"] = min.Value;
        if (max.HasValue) result["maximum"] = max.Value;
        if (enumValues != null)
        {
            var values = new JsonArray();
            foreach (var value in enumValues) values.Add(value);
            result["enum"] = values;
        }
        if (defaultValue.HasValue) result["default"] = defaultValue.Value;
        return result;
    }

    internal static JsonObject Bool(bool? defaultValue = null)
    {
        var result = new JsonObject { ["type"] = "boolean" };
        if (defaultValue.HasValue) result["default"] = defaultValue.Value;
        return result;
    }

    internal static JsonObject Vec3(double? min = null, double? max = null,
        double? exclusiveMin = null, bool nullable = false)
    {
        var branches = new JsonArray
        {
            Arr(Num(min, max, exclusiveMin), 3, 3),
            Obj(new JsonObject
            {
                ["x"] = Num(min, max, exclusiveMin), ["y"] = Num(min, max, exclusiveMin),
                ["z"] = Num(min, max, exclusiveMin)
            }, "x", "y", "z")
        };
        if (nullable) branches.Add(new JsonObject { ["type"] = "null" });
        return new JsonObject { ["oneOf"] = branches };
    }

    internal static JsonObject EnumStr<TEnum>() where TEnum : struct, Enum =>
        Str(enumValues: Enum.GetNames<TEnum>());
}
