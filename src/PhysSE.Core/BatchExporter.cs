using System;
using System.Collections.Generic;
using System.IO;

namespace PhysSE.Core
{
    public sealed class BatchExportSummary
    {
        public string OutputDirectory { get; }
        public IReadOnlyList<string> GeneratedFiles { get; }
        public IReadOnlyList<int> ImpactCounts { get; }
        public double TotalElapsedMs { get; }

        public BatchExportSummary(
            string outputDirectory,
            IReadOnlyList<string> generatedFiles,
            double totalElapsedMs,
            IReadOnlyList<int> impactCounts = null)
        {
            OutputDirectory = outputDirectory;
            GeneratedFiles = generatedFiles;
            ImpactCounts = impactCounts ?? Array.Empty<int>();
            TotalElapsedMs = totalElapsedMs;
        }
    }

    /// <summary>
    /// 衝突速度ステップ（弱/中/強等）× 微小揺らぎバリエーションの連番 WAV 一括出力。
    /// </summary>
    public static class BatchExporter
    {
        private static readonly string[] StepLabels3 = { "weak", "mid", "strong" };

        public static BatchExportSummary ExportVelocityVariations(
            PhysSESceneState baseState,
            string outputDirectory,
            IProgress<float> progress = null)
        {
            if (baseState == null) throw new ArgumentNullException(nameof(baseState));
            if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("出力先フォルダが空です。", nameof(outputDirectory));

            Directory.CreateDirectory(outputDirectory);
            int velocitySteps = MathEx.Clamp(baseState.Export.BatchVelocitySteps, 1, 5);
            int variations = MathEx.Clamp(baseState.Export.BatchVariationsPerStep, 1, 8);
            string prefix = SanitizeFileName(string.IsNullOrWhiteSpace(baseState.Export.FileNamePrefix) ? "PhysSE" : baseState.Export.FileNamePrefix);

            var files = new List<string>(velocitySteps * variations);
            var impactCounts = new List<int>(velocitySteps * variations);
            double totalMs = 0.0;
            int totalCount = velocitySteps * variations;
            int done = 0;

            for (int vIdx = 0; vIdx < velocitySteps; vIdx++)
            {
                float speedScale = velocitySteps == 1
                    ? 1.0f
                    : MathEx.Lerp(0.45f, 1.55f, (float)vIdx / (velocitySteps - 1));
                string stepTag = velocitySteps == 3 ? StepLabels3[vIdx] : $"v{vIdx + 1}";

                for (int rIdx = 0; rIdx < variations; rIdx++)
                {
                    var cloned = baseState.Clone();
                    var rng = new DeterministicRng(baseState.Simulation.Seed + vIdx * 1009 + rIdx * 97 + 13);

                    cloned.BodyA.Velocity = cloned.BodyA.Velocity * (speedScale * rng.Range(0.95f, 1.05f));
                    cloned.BodyB.Velocity = cloned.BodyB.Velocity * (speedScale * rng.Range(0.95f, 1.05f));
                    cloned.BodyA.Hardness = MathEx.Clamp01(cloned.BodyA.Hardness + rng.Range(-0.04f, 0.04f));
                    cloned.BodyA.ScaleUniformlyTo(cloned.BodyA.GetEquivalentSize() * rng.Range(0.97f, 1.03f));
                    cloned.Simulation.Seed = baseState.Simulation.Seed + vIdx * 313 + rIdx * 57;

                    var result = PhysSEEngine.Render(cloned);
                    totalMs += result.RenderTimeMs;

                    string fileName = $"{prefix}_{stepTag}_{rIdx + 1:00}.wav";
                    string fullPath = Path.Combine(outputDirectory, fileName);
                    WavEncoder.WriteWavFile(fullPath, result, cloned.Export.BitDepth);
                    files.Add(fullPath);
                    int impacts = result.Timeline != null
                        ? result.Timeline.Impacts.Count + (cloned.Room.EnableFloor ? result.Timeline.FloorImpacts.Count : 0)
                        : 0;
                    impactCounts.Add(impacts);

                    done++;
                    progress?.Report((float)done / totalCount);
                }
            }

            return new BatchExportSummary(outputDirectory, files, totalMs, impactCounts);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }
    }
}
