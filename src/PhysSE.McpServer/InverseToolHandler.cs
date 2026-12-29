using System.Text.Json;
using PhysSE.Core;
using static PhysSE.McpServer.JsonCodec;

namespace PhysSE.McpServer;

public static class InverseToolHandler
{
    public static object Handle(JsonElement args, PathGuard pathGuard, string defaultOutputDir)
    {
        try
        {
            if (!TryGetProp(args, "inverseScene", out var invEl))
                throw new ArgumentException("Required parameter 'inverseScene' is missing.");
            var spec = InverseSceneJsonCodec.ParseInverseScene(invEl, out var appliedDefaults);
            bool writePhysse = !TryGetProp(args, "writePhysse", out var flag) || flag.ValueKind != JsonValueKind.False;
            bool overwrite = TryGetProp(args, "overwrite", out var ov) && ov.ValueKind == JsonValueKind.True;
            var bitDepth = ReadBitDepth(args);
            var (outputPath, physsePath) = PlanOutputs(args, spec, pathGuard, defaultOutputDir, writePhysse, overwrite);
            string? parent = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
            var compiled = PhysSEEngine.CompileInverse(spec);
            var resolved = InverseResolvedConfig.Resolve(spec, compiled.EstimatedDurationSec, bitDepth);
            var result = InverseCoupledSynthesizer.RenderPlan(compiled, bitDepth);
            WavEncoder.WriteWavFile(outputPath, result, resolved.BitDepth);
            var document = physsePath != null
                ? InverseSceneJsonCodec.SavePhysseDocumentForInverse(physsePath, compiled, resolved, Path.GetFileName(outputPath))
                : null;
            ComputeSignalHealth(result.Samples, out bool isSilent, out bool clipped);
            bool summary = TryGetProp(args, "includeDerivedSummary", out var s) && s.ValueKind == JsonValueKind.True;
            return BuildResponse(compiled, result, resolved, document, outputPath, physsePath,
                summary, isSilent, clipped, appliedDefaults);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"Invalid inverse scene JSON: {ex.Message}", nameof(args), ex);
        }
    }

    private static WavBitDepth? ReadBitDepth(JsonElement args)
    {
        if (!TryGetProp(args, "bitDepth", out var el) || !TryGetInt(el, out int value)) return null;
        return value switch { 24 => WavBitDepth.Pcm24, 32 => WavBitDepth.Float32, _ => WavBitDepth.Pcm16 };
    }

    private static (string OutputPath, string? PhyssePath) PlanOutputs(JsonElement args, InverseSceneSpec spec,
        PathGuard guard, string outputDir, bool writePhysse, bool overwrite)
    {
        string? rawPath = TryGetProp(args, "outputPath", out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() : null;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            string name = string.IsNullOrWhiteSpace(spec.Name) ? "inverse_scene" : spec.Name;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            rawPath = Path.Combine(outputDir, $"{name.Trim()}_{spec.Seed}.wav");
        }
        var plan = guard.CreatePlan();
        string outputPath = plan.AddOutput("outputPath", rawPath, OutputFileKind.Wav);
        string? physsePath = writePhysse
            ? plan.AddOutput("physsePath", Path.ChangeExtension(outputPath, ".physse"), OutputFileKind.Physse) : null;
        plan.Validate(overwrite);
        return (outputPath, physsePath);
    }

    private static void ComputeSignalHealth(float[] samples, out bool isSilent, out bool clipped)
    {
        if (samples == null || samples.Length == 0) { isSilent = true; clipped = false; return; }
        float peak = 0f;
        bool hasClipOrInvalid = false;
        foreach (float s in samples)
        {
            if (float.IsNaN(s) || float.IsInfinity(s)) { hasClipOrInvalid = true; continue; }
            float a = Math.Abs(s);
            if (a > peak) peak = a;
            if (a > 0.9999f) hasClipOrInvalid = true;
        }
        isSilent = peak < 1e-4f;
        clipped = hasClipOrInvalid;
    }

    public static Dictionary<string, object> BuildResponse(CompiledInversePlan compiled,
        RenderResult result, InverseResolvedConfig resolved, InverseSceneDocument? document,
        string outputPath, string? physsePath, bool includeDerivedSummary, bool isSilent, bool clipped,
        List<InverseAppliedDefault> appliedDefaults)
    {
        var response = new Dictionary<string, object>
        {
            ["appliedDefaults"] = appliedDefaults.ConvertAll(d => (object)new { path = d.Path, value = d.Value }),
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
                    id = part.Id, material = part.Material.ToString(), shape = part.Shape.ToString(),
                    dimensionsM = new[] { part.DimensionsM.X, part.DimensionsM.Y, part.DimensionsM.Z },
                    effectiveWallM = derived.EffectiveWallM, thicknessRegime = derived.ThicknessRegime.ToString(),
                    wasThicknessClamped = derived.WasThicknessClamped,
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
