using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhysSE.Core;
using PhysSE.McpServer;

// Baselines from PhysSE_Inverse_Audit_36dd110. Only the IO helpers have side effects.
internal static class InverseAuditFixtures
{
    public static InverseSceneSpec CreateBaseScene(string name = "audit_base", float durationSec = 1.0f)
    {
        var s = new InverseSceneSpec { Name = name, Seed = 2026, DurationSec = durationSec,
            Microphone = new MicrophoneParams { Position = new Vec3(0f, 1f, -0.6f),
                YawDeg = 0f, PitchDeg = 0f, StereoWidth = 0.8f },
            Room = new RoomParams { Dimensions = new Vec3(4.2f, 2.7f, 4.5f), Absorption = 0.38f,
                EnableReverb = false, EnableFloor = false },
            Export = new ExportSettings { SampleRate = 48000, BitDepth = WavBitDepth.Pcm16,
                UsagePreset = ExportUsagePreset.StandaloneStereoWet, AutoNormalize = false,
                TargetPeakDb = -3f, OutputGainDb = 0f, TrimSilence = false } };
        s.Parts.Add(Part("a", MaterialId.Steel, ShapeKind.Sphere, new Vec3(0.02f, 0.02f, 0.02f), true));
        s.Parts.Add(Part("b", MaterialId.HardwoodOak, ShapeKind.Plate, new Vec3(0.45f, 0.025f, 0.35f)));
        var c = Part("c", MaterialId.Glass, ShapeKind.Cylinder, new Vec3(0.1f, 0.13f, 0.1f));
        c.WallThicknessM = 0.003f; c.OpenFaces = 1; s.Parts.Add(c);
        s.Parts.Add(Part("w", MaterialId.Water, ShapeKind.WaterPool, new Vec3(0.4f, 0.1f, 0.4f)));
        return s;
    }

    private static InversePartSpec Part(string id, MaterialId material, ShapeKind shape, Vec3 size, bool free = false)
        => new() { Id = id, Material = material, Shape = shape, DimensionsM = size,
            PositionM = new Vec3(0.1f, 0.8f, 0f), Support = new InverseSupportSpec {
                Kind = free ? InverseSupportKind.Free : InverseSupportKind.RestingOnSurface } };

    public static InverseSceneSpec BuildHit(float diameterM = 0.02f, float dropHeightM = 0.05f)
    {
        var s = CreateBaseScene("hit");
        s.Parts[0].DimensionsM = new Vec3(diameterM, diameterM, diameterM);
        s.FreeImpacts.Add(new InverseFreeImpactSpec { MovingPartId = "a", TargetPartId = "b",
            DropHeightM = dropHeightM, AllowBrittleFracture = false, TransitionToRolling = false, MaxBounces = 1 });
        return s;
    }

    public static InverseSceneSpec BuildPour(float flowRateM3PerSec, Vec3 entryPos, bool withContainer)
    {
        var s = CreateBaseScene("pour");
        s.FluidInteractions.Add(new InverseFluidInteractionSpec { ContainerPartId = withContainer ? "c" : "",
            VolumeFlowRateM3PerSec = flowRateM3PerSec, EntryPositionM = entryPos, DurationSec = 0.8f });
        return s;
    }

    public static InverseSceneSpec BuildUnreferencedPartOrder(bool unrefAtStart)
    {
        var s = BuildHit();
        var p = Part("unused", MaterialId.Steel, ShapeKind.Sphere, new Vec3(0.02f, 0.02f, 0.02f));
        p.PositionM = new Vec3(-0.8f, 0.8f, 0f);
        s.Parts.Insert(unrefAtStart ? 0 : s.Parts.Count, p);
        return s;
    }

    public static InverseSceneSpec BuildFutureCavity()
    {
        var s = BuildHit();
        var box = Part("box2", MaterialId.Steel, ShapeKind.Box, new Vec3(0.3f, 0.2f, 0.24f));
        box.WallThicknessM = 0.002f; box.OpenFaces = 1;
        box.PositionM = new Vec3(-0.8f, 0.8f, 0f);
        var cover = Part("cover2", MaterialId.Steel, ShapeKind.Plate, new Vec3(0.3f, 0.002f, 0.24f));
        cover.PositionM = new Vec3(-0.8f, 0.9f, 0f);
        cover.Support = new InverseSupportSpec { Kind = InverseSupportKind.HingedJoint, ParentPartId = "box2" };
        s.Parts.Add(box); s.Parts.Add(cover);
        s.HingedClosures.Add(new InverseHingedClosureSpec { MovingPartId = "cover2", BasePartId = "box2", StartTimeSec = 2f });
        return s;
    }

    public static InverseSceneSpec BuildSplashZeroBreakup()
    {
        var s = CreateBaseScene("splashzero");
        s.FluidInteractions.Add(new InverseFluidInteractionSpec { ImpactorPartId = "a", FluidPartId = "w",
            ImpactSpeedMs = 1f, SurfaceBreakupRatio = 0f });
        return s;
    }

    public static InverseSceneSpec BuildManyLayers65()
    {
        var s = BuildHit(); s.Name = "cap65"; s.FreeImpacts.Clear();
        for (int i = 0; i < 70; i++)
            s.FreeImpacts.Add(new InverseFreeImpactSpec { MovingPartId = "a", TargetPartId = "b",
                StartTimeSec = i * 0.01f, DropHeightM = 0.05f, MaxBounces = 1,
                AllowBrittleFracture = false, TransitionToRolling = false });
        return s;
    }

    public static (int SampleRate, int Channels, int BitsPerSample, int DataBytes) ReadWavHeader(string wavPath)
    {
        using var r = new BinaryReader(File.OpenRead(wavPath));
        string Tag() => Encoding.ASCII.GetString(r.ReadBytes(4));
        if (Tag() != "RIFF") throw new InvalidDataException("Missing RIFF.");
        long end = 8L + r.ReadUInt32();
        if (Tag() != "WAVE" || end > r.BaseStream.Length) throw new InvalidDataException("Invalid WAVE extent.");
        int rate = 0, channels = 0, bits = 0, data = -1;
        while (r.BaseStream.Position + 8 <= end)
        {
            string tag = Tag(); uint size = r.ReadUInt32(); long next = r.BaseStream.Position + size;
            if (next > end) throw new InvalidDataException("Truncated WAV chunk.");
            if (tag == "fmt ")
            {
                if (size < 16) throw new InvalidDataException("Short fmt chunk.");
                r.ReadUInt16(); channels = r.ReadUInt16(); rate = checked((int)r.ReadUInt32());
                r.ReadUInt32(); r.ReadUInt16(); bits = r.ReadUInt16();
            }
            if (tag == "data") data = checked((int)size);
            r.BaseStream.Position = next + (size & 1);
        }
        if (rate <= 0 || channels <= 0 || bits <= 0 || data < 0) throw new InvalidDataException("Missing fmt/data.");
        return (rate, channels, bits, data);
    }

    public static (double LeftDb, double RightDb) ComputeChannelRmsDb(float[] samples, int channels)
    {
        if (channels < 1 || samples.Length % channels != 0) throw new ArgumentException("Invalid channel layout.");
        double Channel(int c) => ComputeTotalRmsDb(samples.Where((_, i) => i % channels == c).ToArray());
        return (Channel(0), Channel(channels == 1 ? 0 : 1));
    }

    public static double ComputeTotalRmsDb(float[] samples)
        => samples.Length == 0 ? double.NegativeInfinity : 10 * Math.Log10(samples.Sum(s => (double)s * s) / samples.Length);

    public static double MaxAbsDiff(float[] a, float[] b)
        => a.Length != b.Length ? double.PositiveInfinity : a.Zip(b, (x, y) => Math.Abs((double)x - y)).DefaultIfEmpty(0).Max();

    public static (JsonElement Response, string WavPath, string? PhyssePath) InvokeSynthesizeInverse(string root, string rawArgumentsJson)
    {
        string wav = Path.Combine(Path.GetTempPath(), "PhysSE_audit_" + Guid.NewGuid().ToString("N") + ".wav");
        string companion = Path.ChangeExtension(wav, ".physse");
        try
        {
            var args = JsonNode.Parse(rawArgumentsJson)!.AsObject();
            args["outputPath"] = wav; args["writePhysse"] = true; args["overwrite"] = false;
            var response = CallTool(root, "synthesize_inverse", args);
            return (response, wav, File.Exists(companion) ? companion : null);
        }
        catch { File.Delete(wav); File.Delete(companion); throw; }
    }

    internal static JsonElement CallTool(string root, string name, JsonObject arguments)
    {
        var server = new McpStdioServer(new McpToolHandlers(new PresetLocator(null), root, Path.GetTempPath()));
        string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new { name, arguments } });
        using var rpc = JsonDocument.Parse(server.ProcessLine(request) ?? throw new InvalidOperationException("Empty MCP response."));
        if (rpc.RootElement.TryGetProperty("error", out _)) throw new InvalidOperationException(rpc.RootElement.ToString());
        var result = rpc.RootElement.GetProperty("result");
        if (result.TryGetProperty("isError", out var error) && error.GetBoolean()) throw new InvalidOperationException(result.ToString());
        using var body = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        return body.RootElement.Clone();
    }
}
