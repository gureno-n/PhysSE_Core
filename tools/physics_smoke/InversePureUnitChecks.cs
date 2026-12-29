using System.Text.Json;
using System.Text.Json.Nodes;
using PhysSE.Core;
using PhysSE.McpServer;
using static InverseAuditFixtures;
using static PhysSE.Core.InverseEnergyGain;

internal static class InversePureUnitChecks
{
    public static void Run()
    {
        var failures = new List<Exception>();
        foreach (var check in new Action[] { CheckInverseEnergyGain,
                     CheckResolvedConfigAndDiagnostics, CheckJsonContractBoundaries })
        {
            try { check(); }
            catch (Exception error)
            { failures.Add(new InvalidOperationException(check.Method.Name, error)); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException(label + ": expected ArgumentException");
    }

    private static void Increasing(string label, Func<float, float> function, params float[] inputs)
    {
        float previous = 0f;
        foreach (float input in inputs)
        {
            float actual = function(input);
            Require(float.IsFinite(actual) && actual > previous,
                $"{label}: input={input}, previous={previous}, actual={actual}");
            previous = actual;
        }
    }

    private static void ZeroAndIncreasing(string label, Func<float, float> function)
    {
        foreach (float input in new[] { 0f, -5f, float.NaN })
            Require(function(input) == 0f, $"{label}: {input} must produce exactly zero");
        Increasing(label, function, 0.01f, 0.02f, 0.04f);
    }

    public static void CheckInverseEnergyGain()
    {
        foreach (float input in new[] { 0f, -5f, float.NaN, float.PositiveInfinity })
            Require(NormalizeFrictionLoadRatio(input) == 0f, $"H08/load {input}");
        Increasing("H08/load", NormalizeFrictionLoadRatio, 0.1f, 1f, 5f, 12f, 20f, 30f, 100f);
        foreach (float input in new[] { 0f, -5f, float.NaN })
        {
            Require(ComputeContactDissipatedWorkJ(input, 2f) == 0f, "work/invalid mass");
            Require(ComputeContactDissipatedWorkJ(2f, input) == 0f, "work/invalid speed");
            Require(ComputeFreeImpactAmplitudeScale(input, 1f, 2f) == 0f, "H05/invalid mass");
            Require(ComputeFreeImpactAmplitudeScale(1f, 1f, input) == 0f, "H05/invalid speed");
        }
        Require(ComputeFreeImpactAmplitudeScale(1f, float.NaN, 2f) == 0f, "H05/NaN striker");
        foreach (float e in new[] { 0f, 0.5f, 1f })
        {
            float expected = 0.5f * 2f * 3f * 3f * (1f - e * e);
            Require(Math.Abs(ComputeContactDissipatedWorkJ(2f, 3f, e) - expected) <= 1e-6f,
                $"work/energy formula e={e}");
        }
        // Steel sphere masses: density * pi/6 * diameter^3 (1, 20 and 40 mm).
        Increasing("H05/sphere mass", diameter =>
        {
            float mass = 7850f * MathF.PI / 6f * diameter * diameter * diameter;
            return ComputeFreeImpactAmplitudeScale(mass, mass, 1f);
        }, 0.001f, 0.020f, 0.040f);
        ZeroAndIncreasing("H12/friction load", x => ComputeFrictionTargetPeak(x, 0.5f));
        ZeroAndIncreasing("H12/friction speed", x => ComputeFrictionTargetPeak(10f, x));
        ZeroAndIncreasing("H12/rail load", x => ComputeRailSlideGain(x, 0.5f));
        ZeroAndIncreasing("H12/rail speed", x => ComputeRailSlideGain(10f, x));
        ZeroAndIncreasing("H12/pour", ComputeFluidPourGain);
        ZeroAndIncreasing("H12/air", x => ComputeAirflowGain(x));
        ZeroAndIncreasing("H12/spring mix", x => ComputeElasticRingAmplitude(x, 0.04f));
        ZeroAndIncreasing("H12/spring energy", x => ComputeElasticRingAmplitude(0.5f, x));

        Require(ComputeBoundedLocalSampleCount(1f, 1f, 0f, 1f, 48000) == 0, "H24/start=end");
        Require(ComputeBoundedLocalSampleCount(2f, 1f, 0f, 1f, 48000) == 0, "H24/start>end");
        Require(ComputeBoundedLocalSampleCount(0.25f, 100000f, 2f, 1f, 48000) == 36000,
            "H24/huge duration bounded by remaining scene");
        Require(ComputeBoundedLocalSampleCount(0f, 0f, 0f, 1f, 48000) == 0, "H24/empty event");
        foreach (int rate in new[] { 0, -1 })
            Reject(() => ComputeBoundedLocalSampleCount(0f, 1f, 0f, 1f, rate), "H24/rate");
        // Sample rate is int; NaN is tested independently in every floating timing argument.
        Reject(() => ComputeBoundedLocalSampleCount(float.NaN, 1f, 0f, 1f, 48000), "H24/start NaN");
        Reject(() => ComputeBoundedLocalSampleCount(0f, float.NaN, 0f, 1f, 48000), "H24/event NaN");
        Reject(() => ComputeBoundedLocalSampleCount(0f, 1f, float.NaN, 1f, 48000), "H24/tail NaN");
        Reject(() => ComputeBoundedLocalSampleCount(0f, 1f, 0f, float.NaN, 48000), "H24/scene NaN");
        // Keep the strict energy requirement even if the implementation currently returns a constant.
        ZeroAndIncreasing("H12/combustion shot", x => ComputeCombustionGain(true, x, 0f));
        ZeroAndIncreasing("H12/combustion continuous", x => ComputeCombustionGain(false, 0f, x));
    }

    public static void CheckResolvedConfigAndDiagnostics()
    {
        Reject(() => InverseResolvedConfig.Resolve(null!, 1f), "H03/null scene");
        var scene = BuildHit();
        scene.DurationSec = float.NaN;
        Reject(() => InverseResolvedConfig.Resolve(scene, 1f), "H03/NaN duration");
        scene.DurationSec = 0f;
        Reject(() => InverseResolvedConfig.Resolve(scene, float.NaN), "H03/NaN estimate");
        foreach (var (rate, expected) in new[] { (16000, 22050), (192000, 96000) })
        {
            scene.Export.SampleRate = rate;
            var config = InverseResolvedConfig.Resolve(scene, 1f);
            Require(config.SampleRate == expected && config.WasSampleRateClamped, "H03/SR clamp");
        }
        scene.Export.SampleRate = 48000;
        foreach (var (duration, expected) in new[] { (0.05f, 0.10f), (25f, 20f) })
        {
            scene.DurationSec = duration;
            var config = InverseResolvedConfig.Resolve(scene, 1f);
            Require(config.DurationSec == expected && config.WasDurationClamped, "H03/duration clamp");
        }
        scene.DurationSec = 1f;
        scene.Export.BitDepth = WavBitDepth.Pcm24;
        var nested = InverseResolvedConfig.Resolve(scene, 1f);
        Require(nested.BitDepth == WavBitDepth.Pcm24 && !nested.BitDepthOverriddenByTopLevel,
            "M03/nested bit depth");
        Require(!nested.WasSampleRateClamped && !nested.WasDurationClamped, "H03/in-range config");
        var top = InverseResolvedConfig.Resolve(scene, 1f, WavBitDepth.Pcm16);
        Require(top.BitDepth == WavBitDepth.Pcm16 && top.BitDepthOverriddenByTopLevel, "M03/top bit depth");
        var diagnostics = PhysSEEngine.RenderInverse(BuildHit()).InverseDiagnostics
            ?? throw new InvalidOperationException("M11/missing diagnostics");
        Require(diagnostics.PrePostNonFiniteCount == 0, "M11/non-finite samples");
        Require(diagnostics.SoundingEventCount >= 1, "M11/sounding events");
        Require(diagnostics.Buses.TryGetValue("Impacts", out var impacts) && impacts.ActiveCount >= 1,
            "M11/active impact bus");
        Require(diagnostics.PrePostPeakLinear > 0f, "M11/pre-post peak");
        Require(diagnostics.FinalPeakLinear > 0f, "M11/final peak");
        Require(diagnostics.MaxLimiterAttenuationDb >= 0f, "M11/limiter attenuation");
    }

    public static void CheckJsonContractBoundaries()
    {
        var json = JsonSerializer.SerializeToNode(BuildHit(), JsonCodec.SceneJsonOptions)!;
        // First prove the fixture is accepted, so rejection cannot be due to an unrelated field.
        using (var valid = JsonDocument.Parse(json.ToJsonString()))
            JsonCodec.ParseInverseScene(valid.RootElement);
        json["microphone"]!["position"] = new JsonArray(0, 1, 2, 3);
        using (var invalid = JsonDocument.Parse(json.ToJsonString()))
            Reject(() => JsonCodec.ParseInverseScene(invalid.RootElement), "M08/four-element Vec3");
        using (var recipeJson = JsonDocument.Parse("""
            {"sliderMotion":null,"layers":[{"kind":"MaterialImpact",
              "wallThicknessAMm":-1,"wallThicknessBMm":0}]}
            """))
        {
            var recipe = JsonCodec.ParseAtomicRecipeWithMeta(recipeJson.RootElement, out _);
            Require(recipe.SliderMotion == null && recipe.Layers.Count == 1, "H22/accepted recipe");
        }
        var pour = BuildPour(9e-5f, new Vec3(0f, 0f, 0f), true);
        pour.Validate();
        pour.FluidInteractions[0].EntryPositionM = null;
        pour.Validate();
    }
}
