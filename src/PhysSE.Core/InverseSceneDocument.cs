using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    [Serializable]
    public sealed class InverseCompanionPreviewInfo
    {
        public bool IsApproximatePreview = true;
        public int TotalPlannedLayers;
        public int EmittedPreviewLayers;
        public int TruncatedLayerCount;
        public List<string> OmittedFeatures = new List<string>();
        public string Notice = "";

        public InverseCompanionPreviewInfo Clone()
        {
            var copy = (InverseCompanionPreviewInfo)MemberwiseClone();
            copy.OmittedFeatures = OmittedFeatures == null ? null : new List<string>(OmittedFeatures);
            return copy;
        }
    }

    /// <summary>Versioned inverse source and resolved settings, independent of its lossy preview.</summary>
    [Serializable]
    public sealed class InverseSceneDocument
    {
        public int FormatVersion = InversePhysicsContract.DocumentFormatVersion;
        public string ModelVersion = InversePhysicsContract.ModelVersion;
        public InverseSceneSpec Spec;
        public InverseResolvedConfig ResolvedConfig;
        public string LinkedWavFileName = "";
        public InverseCompanionPreviewInfo CompanionPreview;

        public InverseSceneDocument Clone()
        {
            var copy = (InverseSceneDocument)MemberwiseClone();
            copy.Spec = Spec == null ? null : Spec.Clone();
            copy.ResolvedConfig = ResolvedConfig == null ? null : ResolvedConfig.Clone();
            copy.CompanionPreview = CompanionPreview == null ? null : CompanionPreview.Clone();
            return copy;
        }

        public static InverseSceneDocument Create(CompiledInversePlan plan,
            InverseResolvedConfig resolved, string linkedWavFileName,
            out AtomicRecipe sanitizedCompanionPreview)
        {
            ValidateInputs(plan, resolved);
            InverseSceneSpec specCopy = plan.Scene.Clone();
            specCopy.Export.SampleRate = resolved.SampleRate;
            specCopy.Export.BitDepth = resolved.BitDepth;
            specCopy.Export.AutoNormalize = resolved.AutoNormalize;
            specCopy.Export.TargetPeakDb = resolved.TargetPeakDb;
            specCopy.Export.OutputGainDb = resolved.OutputGainDb;
            specCopy.Export.TrimSilence = resolved.TrimSilence;
            specCopy.Seed = resolved.Seed;
            if (resolved.HasExplicitDuration) specCopy.DurationSec = resolved.DurationSec;
            sanitizedCompanionPreview = BuildSanitizedCompanionPreview(plan, resolved,
                out InverseCompanionPreviewInfo previewInfo);
            return new InverseSceneDocument
            {
                Spec = specCopy,
                ResolvedConfig = resolved.Clone(),
                LinkedWavFileName = linkedWavFileName ?? "",
                CompanionPreview = previewInfo
            };
        }

        public static AtomicRecipe BuildSanitizedCompanionPreview(CompiledInversePlan plan,
            InverseResolvedConfig resolved, out InverseCompanionPreviewInfo previewInfo)
        {
            ValidateInputs(plan, resolved);
            AtomicRecipe raw = plan.BuildCompanionAtomicRecipe();
            raw.SampleRate = resolved.SampleRate;
            raw.Channels = resolved.Channels;
            raw.DurationSec = resolved.DurationSec;
            raw.Seed = resolved.Seed;
            raw.AutoNormalize = resolved.AutoNormalize;
            raw.TargetPeakDb = resolved.TargetPeakDb;
            raw.TrimSilence = resolved.TrimSilence;
            raw.ReverbMix = 0f;
            int totalPlanned = raw.Layers.Count;
            int truncated = Math.Max(0, totalPlanned - AtomicRecipeSynthesizer.MaxLayers);
            if (truncated > 0) raw.Layers.RemoveRange(AtomicRecipeSynthesizer.MaxLayers, truncated);
            foreach (AtomicLayer layer in raw.Layers) SanitizePreviewLayer(layer);
            previewInfo = new InverseCompanionPreviewInfo
            {
                IsApproximatePreview = true,
                TotalPlannedLayers = totalPlanned,
                EmittedPreviewLayers = raw.Layers.Count,
                TruncatedLayerCount = truncated,
                Notice = "Approximate AtomicRecipe preview; consult OmittedFeatures and the inverse source for full fidelity."
            };
            previewInfo.OmittedFeatures.Add("Exact3DSpatialAndRoomAcoustics");
            if (plan.DynamicCavities.Count > 0) previewInfo.OmittedFeatures.Add("DynamicCavities");
            if (plan.Fractures.Count > 0) previewInfo.OmittedFeatures.Add("BrittleFractureDebris");
            if (truncated > 0) previewInfo.OmittedFeatures.Add("LayersBeyond64");
            return raw;
        }

        private static void ValidateInputs(CompiledInversePlan plan, InverseResolvedConfig resolved)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (plan.Scene == null) throw new ArgumentException("Plan scene is required.", nameof(plan));
            if (resolved == null) throw new ArgumentNullException(nameof(resolved));
        }

        private static void SanitizePreviewLayer(AtomicLayer layer)
        {
            if (layer.Kind == AtomicPrimitiveKind.MaterialFriction ||
                layer.Kind == AtomicPrimitiveKind.FrictionSlide)
                layer.NormalLoad = InverseEnergyGain.NormalizeFrictionLoadRatio(layer.NormalLoad);
            else
                layer.NormalLoad = SafeClamp(layer.NormalLoad, -1f, 1f, -1f);

            layer.WallThicknessAMm = layer.Kind == AtomicPrimitiveKind.MaterialImpact &&
                (layer.ShapeA == ShapeKind.Box || layer.ShapeA == ShapeKind.Cylinder) &&
                layer.WallThicknessAMm >= 0.2f
                ? SafeClamp(layer.WallThicknessAMm, 0.2f, 500f, -1f) : -1f;
            bool supportsWallB = layer.Kind == AtomicPrimitiveKind.MaterialImpact ||
                layer.Kind == AtomicPrimitiveKind.MaterialFriction ||
                layer.Kind == AtomicPrimitiveKind.MechLatch || layer.Kind == AtomicPrimitiveKind.RailSlide;
            layer.WallThicknessBMm = supportsWallB && layer.WallThicknessBMm >= 0.2f
                ? SafeClamp(layer.WallThicknessBMm, 0.2f, 500f, -1f) : -1f;
            if (layer.Kind == AtomicPrimitiveKind.RatchetTrain)
            {
                layer.RateStartHz = SafeClamp(layer.RateStartHz, 2f,
                    AtomicRecipeSynthesizer.RatchetMaxRateHz, 2f);
                layer.RateEndHz = SafeClamp(layer.RateEndHz, 2f,
                    AtomicRecipeSynthesizer.RatchetMaxRateHz, 2f);
            }
            layer.Gain = SafeClamp(layer.Gain, 0f, 1f, 0f);
            // Preserve the existing -1 sentinel for material-derived defaults.
            layer.Regularity = SafeClamp(layer.Regularity, -1f, 1f, -1f);
            layer.Hardness = SafeClamp(layer.Hardness, -1f, 1f, -1f);
            layer.Resonance = SafeClamp(layer.Resonance, -1f, 1f, -1f);
            layer.Roughness = SafeClamp(layer.Roughness, -1f, 1f, -1f);
            layer.Unevenness = SafeClamp(layer.Unevenness, -1f, 1f, -1f);
        }

        private static float SafeClamp(float value, float min, float max, float fallback)
        {
            return float.IsNaN(value) ? fallback : MathEx.Clamp(value, min, max);
        }
    }
}
