using System.Text.Json;
using PhysSE.Core;
using PhysSE.McpServer;

internal static class InverseRegressionMatrixChecks
{
    public static void Run()
    {
        var failures = new List<Exception>();
        void Check(string label, Action action)
        {
            try { action(); }
            catch (Exception e) { failures.Add(new InvalidOperationException(label, e)); }
        }
        var pairs = InverseRegressionCases.BuildPairs();
        var reloadScenes = InverseRegressionCases.BuildReloadScenes();
        Check("representative pair count", () => Require(pairs.Length is >= 55 and <= 70, $"Got {pairs.Length} pairs"));
        foreach (string group in InverseRegressionCases.AllGroups)
            Check("coverage/" + group, () => Require(pairs.Any(p => p.Group == group), "Missing group"));
        Check("unique representative IDs", () => Require(pairs.Select(p => p.Id).Distinct().Count() == pairs.Length, "Duplicate IDs"));
        foreach (var pair in pairs)
        {
            Check(pair.Id, () => CheckPair(pair));
            // Independent probes prevent another responsive field from concealing an inert field.
            foreach (var probe in InverseRegressionCases.Expand(pair))
                if (probe.Id != pair.Id) Check(probe.Id, () => CheckPair(probe));
        }
        foreach (var scene in reloadScenes) Check("W=R/" + scene.Name, () => CheckReload(scene));
        CheckEvidence(Check);
        if (failures.Count != 0) throw new AggregateException("Inverse regression matrix failed", failures);
        Console.WriteLine($"Inverse regression matrix passed ({pairs.Length} pairs across {InverseRegressionCases.AllGroups.Length} groups, {reloadScenes.Length} W=R reloads).");
    }

    private static void CheckPair(RegressionPair pair)
    {
        var baseline = pair.BaseScene(); var variant = baseline.Clone(); pair.Mutate(variant);
        if (pair.Expectation == RegressionExpectation.Reject)
        {
            bool rejected = false;
            try { variant.Validate(); PhysSEEngine.RenderInverse(variant); }
            catch (ArgumentException) { rejected = true; }
            Require(rejected, "Expected ArgumentException"); return;
        }
        var v = PhysSEEngine.RenderInverse(variant);
        Healthy(v);
        switch (pair.Expectation)
        {
            case RegressionExpectation.AudioDiff:
                var b = PhysSEEngine.RenderInverse(baseline); Healthy(b);
                Require(InverseAuditFixtures.MaxAbsDiff(b.Samples, v.Samples) > 0, "Unexplained zero audio sensitivity");
                break;
            case RegressionExpectation.HeaderOrMetaDiff:
                var original = PhysSEEngine.RenderInverse(baseline); Healthy(original);
                Require(original.SampleRate != v.SampleRate || original.Channels != v.Channels
                    || original.Samples.Length != v.Samples.Length || baseline.Export.BitDepth != variant.Export.BitDepth
                    || !Bytes(original, baseline.Export.BitDepth).SequenceEqual(Bytes(v, variant.Export.BitDepth))
                    || Document(baseline) != Document(variant), "No WAV, header or native metadata difference");
                break;
            case RegressionExpectation.DiagnosticNote:
                Require(!string.IsNullOrWhiteSpace(pair.ExpectedNoteKeyword), "Missing diagnostic keyword");
                Require(v.InverseDiagnostics?.Notes.Any(n => n.Contains(pair.ExpectedNoteKeyword!, StringComparison.OrdinalIgnoreCase)) == true,
                    "Missing diagnostic: " + pair.ExpectedNoteKeyword);
                break;
            case RegressionExpectation.Silent:
                Require(v.Samples.All(x => x == 0f), "Expected exactly silent PCM"); break;
            default: throw new ArgumentOutOfRangeException(nameof(pair.Expectation));
        }
    }

    private static void CheckReload(InverseSceneSpec scene)
    {
        var plan = PhysSEEngine.CompileInverse(scene);
        var resolved = InverseResolvedConfig.Resolve(scene, plan.EstimatedDurationSec);
        var w = InverseCoupledSynthesizer.RenderPlan(plan);
        string json = InverseSceneJsonCodec.SerializePhysseDocumentForInverse(plan, resolved, "matrix.wav", out _);
        var r = PhysSEEngine.Render(JsonCodec.DeserializeScene(json));
        Healthy(w); Healthy(r);
        Require(w.SampleRate == r.SampleRate, "W/R sample rate mismatch");
        Require(w.Channels == r.Channels, "W/R channel mismatch");
        Require(InverseAuditFixtures.MaxAbsDiff(w.Samples, r.Samples) == 0, "W/R PCM mismatch");
        Require(Bytes(w, resolved.BitDepth).SequenceEqual(Bytes(r, resolved.BitDepth)), "W/R WAV bytes mismatch");
    }

    private static string Document(InverseSceneSpec scene)
    {
        var plan = PhysSEEngine.CompileInverse(scene);
        var resolved = InverseResolvedConfig.Resolve(scene, plan.EstimatedDurationSec);
        return InverseSceneJsonCodec.SerializePhysseDocumentForInverse(plan, resolved, "matrix.wav", out _);
    }
    private static byte[] Bytes(RenderResult result, WavBitDepth depth)
        => WavEncoder.EncodeToBytes(result.Samples, result.Channels, result.SampleRate, depth);
    private static void Healthy(RenderResult result)
    {
        Require(result.Samples.Length > 0, "Empty PCM");
        Require(result.Samples.All(float.IsFinite), "Nonfinite PCM");
        Require(result.Samples.All(x => Math.Abs(x) <= 1f), "Clipped PCM");
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private static void CheckEvidence(Action<string, Action> check)
    {
        string? dir = Environment.GetEnvironmentVariable("PHYSSE_AUDIT_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;
        string path = Path.Combine(dir, "requests.json");
        if (!File.Exists(path)) return;
        // Read only: requests are sufficient; an accompanying pairs.csv is optional.
        check("evidence/requests.json", () =>
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            int count = 0;
            foreach (var (id, request) in Requests(doc.RootElement, "$"))
            {
                count++;
                check("evidence/" + id, () => CheckReload(InverseSceneJsonCodec.ParseInverseScene(request)));
            }
            Require(count > 0, "No inverse requests found in requests.json");
        });
    }

    // Accept arrays, ID-keyed maps, raw JSON strings, and MCP request envelopes.
    private static IEnumerable<(string Id, JsonElement Scene)> Requests(JsonElement node, string id)
    {
        if (node.ValueKind == JsonValueKind.String)
        {
            using var nested = JsonDocument.Parse(node.GetString()!);
            foreach (var item in Requests(nested.RootElement, id)) yield return (item.Id, item.Scene.Clone());
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var item in node.EnumerateArray())
            {
                string itemId = id + "/" + i++;
                foreach (var request in Requests(item, itemId)) yield return request;
            }
        }
        else if (node.ValueKind == JsonValueKind.Object)
        {
            if (node.TryGetProperty("inverseScene", out var scene)) { yield return (id, scene); yield break; }
            if (node.TryGetProperty("parts", out _)) { yield return (id, node); yield break; }
            foreach (string wrapper in new[] { "requests", "arguments", "params", "request", "rawArgumentsJson" })
                if (node.TryGetProperty(wrapper, out var value))
                {
                    foreach (var request in Requests(value, id + "/" + wrapper)) yield return request;
                    yield break;
                }
            foreach (var p in node.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    foreach (var request in Requests(p.Value, id + "/" + p.Name)) yield return request;
        }
    }
}
