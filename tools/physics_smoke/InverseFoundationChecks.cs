using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhysSE.Core;
using PhysSE.McpServer;
using static InverseAuditFixtures;
internal static class InverseFoundationChecks
{
    public static void Run() => RunChecks(
        (nameof(CheckOrder0_DeterminismAndWavHeader), CheckOrder0_DeterminismAndWavHeader),
        (nameof(CheckOrder1_MassSensitivityAndZeroWork), CheckOrder1_MassSensitivityAndZeroWork),
        (nameof(CheckOrder2_UnifiedSpatialAndCavityIsolation), CheckOrder2_UnifiedSpatialAndCavityIsolation),
        (nameof(CheckOrder3_PartialConfigMergeAndNativeReload), CheckOrder3_PartialConfigMergeAndNativeReload));
    private static void RunChecks(params (string Name, Action Check)[] checks)
    {
        var failures = new List<Exception>();
        foreach (var (name, check) in checks)
        {
            try { check(); Console.WriteLine($"PASS {name}"); }
            catch (Exception e)
            {
                Console.Error.WriteLine($"FAIL {name}: {e.Message}");
                failures.Add(new InvalidOperationException($"{name}: {e.Message}", e));
            }
        }
        if (failures.Count > 0) throw new AggregateException(
            string.Join(Environment.NewLine, failures.Select(e => e.Message)), failures);
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    public static void CheckOrder0_DeterminismAndWavHeader() => RunChecks(
        ("Order0/hit deterministic", () => SameRender(BuildHit(), BuildHit())),
        ("Order0/WAV header", () =>
        {
            var s = BuildHit(); var r = PhysSEEngine.RenderInverse(s);
            string path = TempWav();
            try
            {
                WavEncoder.WriteWavFile(path, r, s.Export.BitDepth);
                var h = ReadWavHeader(path);
                Require(h.SampleRate == s.Export.SampleRate && h.Channels == 2 && h.BitsPerSample == 16,
                    $"Requested 48000Hz/2ch/16bit, got {h}.");
            }
            finally { File.Delete(path); }
        }),
        ("Order0/seed physics and waveform", () =>
        {
            var a = BuildHit(); var b = a.Clone(); b.Seed++;
            var x = PhysSEEngine.CompileInverse(a); var y = PhysSEEngine.CompileInverse(b);
            RunChecks(("seed masses", () => Require(x.PartsById.OrderBy(p => p.Key).Select(p => p.Value.MassKg)
                    .SequenceEqual(y.PartsById.OrderBy(p => p.Key).Select(p => p.Value.MassKg)), "Seed changed masses.")),
                ("seed first impact time", () => Require(x.Impacts[0].TimeSec == y.Impacts[0].TimeSec,
                    "Seed changed first impact time (later bounces intentionally jitter).")),
                ("seed waveform", () => Require(MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples,
                    PhysSEEngine.RenderInverse(b).Samples) > 0, "Different seeds produced identical samples.")));
        }));
    public static void CheckOrder1_MassSensitivityAndZeroWork() => RunChecks(
        ("H05/mass sensitivity", () =>
        {
            var light = PhysSEEngine.RenderInverse(BuildHit(0.001f)).Samples;
            var heavy = PhysSEEngine.RenderInverse(BuildHit(0.040f)).Samples;
            double l = ComputeTotalRmsDb(light), h = ComputeTotalRmsDb(heavy);
            double lp = light.Max(v => Math.Abs(v)), hp = heavy.Max(v => Math.Abs(v));
            RunChecks(("H05/RMS", () => Require(h > l, $"40mm RMS {h:F3} <= 1mm {l:F3} dB.")),
                ("H05/peak", () => Require(hp > lp, $"40mm peak {hp:G9} <= 1mm {lp:G9}.")));
        }),
        ("H06/zero normal work", () =>
        {
            var s = BuildHit(dropHeightM: 0f);
            s.FreeImpacts[0].InitialVelocityMs = Vec3.Zero; s.FreeImpacts[0].AngularSpeedRadSec = 20f;
            var plan = PhysSEEngine.CompileInverse(s);
            Require(plan.Impacts.Count == 0, "Zero normal work produced normal impacts.");
            Require(plan.Slides.Count >= 1, "Tangential spin work was not routed to contact friction.");
            var sep = BuildHit(dropHeightM: 0f);
            sep.FreeImpacts[0].InitialVelocityMs = new Vec3(0f, 1.2f, 0f);
            sep.FreeImpacts[0].AngularSpeedRadSec = 0f;
            plan = PhysSEEngine.CompileInverse(sep);
            Require(plan.Impacts.Count == 0, "Upward separation produced normal impacts.");
            Require(PhysSEEngine.RenderInverse(sep).Samples.All(v => v == 0f), "Upward separation emitted audio.");
        }));
    public static void CheckOrder2_UnifiedSpatialAndCavityIsolation() => RunChecks(
        ("C02/pour mirror", () =>
        {
            var a = PhysSEEngine.RenderInverse(BuildPour(9e-5f, new Vec3(-0.7f, 0.8f, 0f), false));
            var b = PhysSEEngine.RenderInverse(BuildPour(9e-5f, new Vec3(0.7f, 0.8f, 0f), false));
            Require(a.Channels == 2 && b.Channels == 2, "Pour must be stereo.");
            var l = ComputeChannelRmsDb(a.Samples, a.Channels); var r = ComputeChannelRmsDb(b.Samples, b.Channels);
            RunChecks(("C02/left dominance", () => Require(l.LeftDb > l.RightDb + 1, $"Left pour L/R={l}.")),
                ("C02/right dominance", () => Require(r.RightDb > r.LeftDb + 1, $"Right pour L/R={r}.")),
                ("C02/mirror symmetry", () => Require(Math.Abs(l.LeftDb - r.RightDb) < 0.2 &&
                    Math.Abs(l.RightDb - r.LeftDb) < 0.2, $"Mirror mismatch: left={l}, right={r}.")));
        }),
        ("C02/unreferenced part order", () => SameRender(BuildUnreferencedPartOrder(true), BuildUnreferencedPartOrder(false))),
        ("C02/pour unreferenced part order", () =>
        {
            var a = BuildPour(9e-5f, new Vec3(0.1f, 0.8f, 0f), false); var b = a.Clone();
            var unused = BuildUnreferencedPartOrder(true).Parts[0];
            a.Parts.Insert(0, unused); b.Parts.Add(unused); SameRender(a, b);
        }),
        ("C02/out-of-range pour", () =>
        {
            var a = BuildPour(9e-5f, new Vec3(-0.7f, 0.8f, 0f), false); var b = a.Clone();
            var future = BuildPour(9e-5f, new Vec3(0.7f, 0.8f, 0f), false).FluidInteractions[0];
            future.StartTimeSec = 2.5f; b.FluidInteractions.Add(future); SameRender(a, b);
        }),
        ("M04/explicit origin", () =>
        {
            var a = BuildPour(9e-5f, Vec3.Zero, false); var b = a.Clone();
            b.FluidInteractions[0].EntryPositionM = null;
            Require(MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples, PhysSEEngine.RenderInverse(b).Samples) > 0,
                "Explicit origin and fallback position produced identical samples.");
        }),
        ("H04/future cavity isolation", () => SameRender(BuildHit(), BuildFutureCavity())));
    private static void SameRender(InverseSceneSpec a, InverseSceneSpec b)
    {
        var x = PhysSEEngine.RenderInverse(a); var y = PhysSEEngine.RenderInverse(b);
        double diff = MaxAbsDiff(x.Samples, y.Samples);
        Require(x.SampleRate == y.SampleRate && x.Channels == y.Channels && diff == 0,
            $"PCM mismatch: {x.Samples.Length}/{y.Samples.Length} samples, maxAbsDiff={diff:G9}.");
    }
    public static void CheckOrder3_PartialConfigMergeAndNativeReload()
    {
        var checks = new List<(string, Action)> { ("H01/partial export merge", CheckPartialExport),
            ("H01/room and microphone merge", CheckPartialSpatial),
            ("M03/top-level bit depth", () => {
                var args = JsonNode.Parse(Arguments(BuildHit(), "{\"bitDepth\":\"Pcm16\"}"))!.AsObject();
                args["bitDepth"] = 24;
                WithInverse(args.ToJsonString(), (wav, _) => Require(ReadWavHeader(wav).BitsPerSample == 24,
                    "Top-level bitDepth did not override nested Pcm16.")); }),
            ("M03/nested bit depth", () => WithInverse(Arguments(BuildHit(), "{\"bitDepth\":\"Pcm24\"}"), (wav, _) =>
                Require(ReadWavHeader(wav).BitsPerSample == 24, $"Expected 24bit, got {ReadWavHeader(wav)}."))) };
        foreach (var (id, scene) in new (string, Func<InverseSceneSpec>)[] {
            ("C01/hit", () => BuildHit()), ("H02/pour", () => BuildPour(9e-5f, new Vec3(0.1f, 0.8f, 0f), true)),
            ("C01/shatter and debris", InverseAcousticsChecks.BuildGlassVesselDropShatter),
            ("C01/mono", () => { var s = BuildHit(); s.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry; return s; }),
            ("C01/boost", () => { var s = BuildHit(); s.Export.OutputGainDb = 6f; return s; }),
            ("H02/reverb", () => { var s = BuildHit(); s.Room.EnableReverb = true; return s; }),
            ("H03/short", () => { var s = BuildHit(); s.DurationSec = 0.05f; return s; }),
            ("H03/sr", () => { var s = BuildHit(); s.Export.SampleRate = 16000; return s; }),
            ("H03/splashzero", BuildSplashZeroBreakup), ("H21/cap65", BuildManyLayers65) })
            checks.Add((id, () => WithInverse(Arguments(scene()), CheckReload, (response, wav) => {
                if (id == "H03/short" || id == "H03/sr") {
                    var h = ReadWavHeader(wav); var c = response.GetProperty("resolvedConfig");
                    int rate = id == "H03/sr" ? 22050 : 48000; double duration = id == "H03/short" ? 0.10 : 1.0;
                    Require(h.SampleRate == rate && h.DataBytes == (int)(rate * duration) * h.Channels * (h.BitsPerSample / 8)
                        && c.GetProperty("sampleRate").GetInt32() == rate
                        && Math.Abs(c.GetProperty("durationSec").GetDouble() - duration) < 1e-7
                        && c.GetProperty("channels").GetInt32() == h.Channels
                        && c.GetProperty("bitDepth").GetString() == "Pcm" + h.BitsPerSample,
                        "Clamped WAV and resolvedConfig disagree.");
                }
                if (id == "H21/cap65") {
                    var p = response.GetProperty("companionPreview");
                    Require(p.GetProperty("isApproximatePreview").GetBoolean()
                        && p.GetProperty("truncatedLayerCount").GetInt32() > 0, "Missing preview truncation disclosure.");
                }
            })));
        RunChecks(checks.ToArray());
    }
    private static string Arguments(InverseSceneSpec scene, string? export = null)
    {
        var node = JsonSerializer.SerializeToNode(scene, JsonCodec.SceneJsonOptions)!.AsObject();
        if (export != null) { node.Remove("Export"); node["export"] = JsonNode.Parse(export); }
        return new JsonObject { ["inverseScene"] = node }.ToJsonString();
    }
    private static void WithInverse(string arguments, Action<string, string> check, Action<JsonElement, string>? responseCheck = null)
    {
        var result = InvokeSynthesizeInverse(Path.GetTempPath(), arguments);
        try
        {
            Require(result.PhyssePath != null, "Missing .physse companion.");
            check(result.WavPath, result.PhyssePath!);
            responseCheck?.Invoke(result.Response, result.WavPath);
        }
        finally { File.Delete(result.WavPath); if (result.PhyssePath != null) File.Delete(result.PhyssePath); }
    }
    private static void CheckPartialExport()
    {
        var omitted = JsonNode.Parse(Arguments(BuildHit()))!.AsObject();
        omitted["inverseScene"]!.AsObject().Remove("Export");
        WithInverse(omitted.ToJsonString(), (baseline, _) => RunChecks(
            ("H01/omitted duration and channels", () => CheckOneSecond(baseline)),
            ("H01/empty export", () => WithInverse(Arguments(BuildHit(), "{}"), (wav, _) => SameWav(baseline, wav))),
            ("H01/sampleRate only", () => WithInverse(Arguments(BuildHit(), "{\"sampleRate\":48000}"),
                (wav, _) => SameWav(baseline, wav)))));
    }
    private static void CheckPartialSpatial()
    {
        foreach (string field in new[] { "Room", "Microphone" })
        {
            var args = JsonNode.Parse(Arguments(BuildHit()))!.AsObject();
            var scene = args["inverseScene"]!.AsObject(); scene.Remove(field);
            WithInverse(args.ToJsonString(), (baseline, _) => {
                scene[field.ToLowerInvariant()] = new JsonObject();
                WithInverse(args.ToJsonString(), (wav, _) => SameWav(baseline, wav));
            });
        }
    }
    private static void CheckOneSecond(string wav)
    {
        var h = ReadWavHeader(wav);
        Require(h.Channels == 2 && h.SampleRate == 48000 && h.DataBytes == h.SampleRate * h.Channels * (h.BitsPerSample / 8),
            $"Expected stereo 48000Hz/1.0s; got {h}.");
    }
    private static void CheckReload(string original, string companion) => RunChecks(
        ("native reload/header and PCM", () =>
        {
            string regenerated = TempWav();
            try
            {
                var state = JsonCodec.LoadSceneFromFile(companion);
                WavEncoder.WriteWavFile(regenerated, PhysSEEngine.Render(state), state.Export.BitDepth);
                SameWav(original, regenerated);
            }
            finally { File.Delete(regenerated); }
        }),
        ("H22/saved AtomicRecipe accepted", () =>
        {
            string wav = TempWav();
            try
            {
                var state = JsonCodec.LoadSceneFromFile(companion);
                CallTool(Path.GetTempPath(), "synthesize_recipe", new JsonObject {
                    ["recipe"] = JsonSerializer.SerializeToNode(state.AtomicRecipe, JsonCodec.SceneJsonOptions),
                    ["outputPath"] = wav, ["writePhysse"] = false, ["overwrite"] = false });
                Require(File.Exists(wav), "synthesize_recipe did not write WAV.");
            }
            finally { File.Delete(wav); File.Delete(Path.ChangeExtension(wav, ".physse")); }
        }));
    private static void SameWav(string a, string b)
    {
        var x = ReadWavHeader(a); var y = ReadWavHeader(b);
        RunChecks(("WAV header", () => Require(x == y, $"Header mismatch: {x} vs {y}.")),
            ("WAV PCM", () => Require(ReadPcm(a).SequenceEqual(ReadPcm(b)), "WAV data chunks differ.")));
    }
    private static byte[] ReadPcm(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path)); r.BaseStream.Position = 12;
        while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
        {
            string tag = Encoding.ASCII.GetString(r.ReadBytes(4)); int size = checked((int)r.ReadUInt32());
            if (tag == "data") return r.ReadBytes(size);
            r.BaseStream.Seek(size + (size & 1), SeekOrigin.Current);
        }
        throw new InvalidDataException("Missing data chunk.");
    }
    private static string TempWav() => Path.Combine(Path.GetTempPath(), "PhysSE_audit_" + Guid.NewGuid().ToString("N") + ".wav");
}
