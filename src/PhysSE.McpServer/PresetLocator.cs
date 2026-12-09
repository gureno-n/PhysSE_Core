using System;
using System.Collections.Generic;
using System.IO;
using PhysSE.Core;

namespace PhysSE.McpServer
{
    public sealed class PresetRecord
    {
        public int Index { get; init; }
        public string FileName { get; init; } = string.Empty;
        public string? FilePath { get; init; }
        public string Name { get; init; } = string.Empty;
        public string DescriptionJa { get; init; } = string.Empty;
        public PhysSESceneState State { get; init; } = new PhysSESceneState();
    }

    public sealed class PresetLocator
    {
        public string? ActivePresetsDirectory { get; }
        public bool AllowDevDiscovery { get; }
        public bool AllowArbitraryPresetPaths { get; }

        public PresetLocator(
            string? explicitPresetsDir = null,
            bool allowDevDiscovery = false,
            bool allowArbitraryPresetPaths = false)
        {
            AllowDevDiscovery = allowDevDiscovery || IsEnvFlagEnabled("PHYSSE_ALLOW_DEV_PRESET_DISCOVERY");
            AllowArbitraryPresetPaths = allowArbitraryPresetPaths || IsEnvFlagEnabled("PHYSSE_ALLOW_ARBITRARY_PRESET_PATHS");
            ActivePresetsDirectory = ResolvePresetsDirectory(explicitPresetsDir, AllowDevDiscovery);
        }

        private static bool IsEnvFlagEnabled(string name)
        {
            string? v = Environment.GetEnvironmentVariable(name);
            return string.Equals(v, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string? ResolvePresetsDirectory(string? explicitDir, bool allowDevDiscovery)
        {
            if (!string.IsNullOrWhiteSpace(explicitDir) && Directory.Exists(explicitDir))
                return Path.GetFullPath(explicitDir);

            string? envDir = Environment.GetEnvironmentVariable("PHYSSE_PRESETS_DIR");
            if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
                return Path.GetFullPath(envDir);

            string appAdjacent = Path.Combine(AppContext.BaseDirectory, "Presets");
            if (Directory.Exists(appAdjacent))
                return Path.GetFullPath(appAdjacent);

            if (allowDevDiscovery)
            {
                // 明示フラグ時のみ、開発リポジトリ内からの起動時に Assets/StreamingAssets/Presets を自動検出
                DirectoryInfo? cur = new DirectoryInfo(AppContext.BaseDirectory);
                for (int depth = 0; depth < 7 && cur != null; depth++)
                {
                    string candidate = Path.Combine(cur.FullName, "Assets", "StreamingAssets", "Presets");
                    if (Directory.Exists(candidate))
                        return Path.GetFullPath(candidate);
                    cur = cur.Parent;
                }

                string cwdCandidate = Path.Combine(Environment.CurrentDirectory, "Assets", "StreamingAssets", "Presets");
                if (Directory.Exists(cwdCandidate))
                    return Path.GetFullPath(cwdCandidate);
            }

            // 外部プリセットフォルダが見つからない場合は内蔵 ScenePresetLibrary にフォールバック
            return null;
        }

        public List<PresetRecord> LoadAllPresets()
        {
            var list = new List<PresetRecord>();
            if (!string.IsNullOrEmpty(ActivePresetsDirectory) && Directory.Exists(ActivePresetsDirectory))
            {
                string[] files = Directory.GetFiles(ActivePresetsDirectory, "*.physse.json", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        PhysSESceneState st = JsonCodec.LoadSceneFromFile(files[i]);
                        string fileName = Path.GetFileName(files[i]);
                        string name = StripPresetFileNameToTitle(fileName);
                        st.PresetName = name;
                        string desc = FindBuiltInDescription(name);
                        list.Add(new PresetRecord
                        {
                            Index = list.Count + 1,
                            FileName = fileName,
                            FilePath = Path.GetFullPath(files[i]),
                            Name = name,
                            DescriptionJa = desc,
                            State = st
                        });
                    }
                    catch
                    {
                        // 壊れた外部JSONは無視して継続
                    }
                }
            }

            if (list.Count == 0)
            {
                var builtIns = ScenePresetLibrary.Presets;
                for (int i = 0; i < builtIns.Count; i++)
                {
                    list.Add(new PresetRecord
                    {
                        Index = i + 1,
                        FileName = $"{i + 1:00}_{builtIns[i].Name}.physse.json",
                        FilePath = null,
                        Name = builtIns[i].Name,
                        DescriptionJa = builtIns[i].DescriptionJa,
                        State = builtIns[i].Factory()
                    });
                }
            }
            return list;
        }

        public PhysSESceneState ResolveBaseState(string? basePreset)
        {
            if (string.IsNullOrWhiteSpace(basePreset))
                return LoadAllPresets()[0].State.Clone();

            string query = basePreset.Trim();
            if (AllowArbitraryPresetPaths)
            {
                if (File.Exists(query))
                    return JsonCodec.LoadSceneFromFile(query);

                if (!string.IsNullOrEmpty(ActivePresetsDirectory))
                {
                    string combined = Path.Combine(ActivePresetsDirectory, query);
                    string resolvedRoot = PathGuard.ResolveRealPath(ActivePresetsDirectory);
                    string resolvedTarget = PathGuard.ResolveRealPath(combined);
                    if (PathGuard.IsSubPathOf(resolvedTarget, resolvedRoot) && File.Exists(resolvedTarget))
                        return JsonCodec.LoadSceneFromFile(resolvedTarget);
                }
            }
            else if (query.Contains('/') || query.Contains('\\') || Path.IsPathRooted(query))
            {
                throw new UnauthorizedAccessException(
                    $"basePreset への任意ファイルパス指定は既定で無効です: '{basePreset}'。プリセット番号・名前・ファイル名を指定するか、--allow-arbitrary-preset-paths / PHYSSE_ALLOW_ARBITRARY_PRESET_PATHS=1 を有効化してください。");
            }

            List<PresetRecord> all = LoadAllPresets();

            if (int.TryParse(query, out int oneBasedIdx) && oneBasedIdx >= 1 && oneBasedIdx <= all.Count)
                return all[oneBasedIdx - 1].State.Clone();

            foreach (var p in all)
            {
                if (string.Equals(p.FileName, query, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Name, query, StringComparison.OrdinalIgnoreCase))
                    return p.State.Clone();
            }

            foreach (var p in all)
            {
                if (p.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return p.State.Clone();
            }

            throw new ArgumentException($"指定されたベースプリセットまたはファイルが見つかりません: '{basePreset}'");
        }

        /// <summary>
        /// 現在の (BodyA.Material, BodyB.Material) 組み合わせに対応するプリセットの抑制値を適用する。
        /// プリセット指定済みかつ素材ペア未変更の場合は元のプリセット値を保持する。
        /// </summary>
        public void ApplyPresetSuppressionForMaterialPair(
            PhysSESceneState state,
            bool hadExplicitBasePreset,
            MaterialId? originalMatA = null,
            MaterialId? originalMatB = null)
        {
            if (state == null) return;
            if (hadExplicitBasePreset
                && originalMatA.HasValue && originalMatB.HasValue
                && state.BodyA.Material == originalMatA.Value
                && state.BodyB.Material == originalMatB.Value)
            {
                return;
            }

            List<PresetRecord> all = LoadAllPresets();
            // 1. 順序一致を優先
            foreach (var p in all)
            {
                if (p.State.BodyA.Material == state.BodyA.Material
                    && p.State.BodyB.Material == state.BodyB.Material)
                {
                    state.Simulation.ResonanceSuppression = p.State.Simulation.ResonanceSuppression;
                    state.Simulation.BubbleToneSuppression = p.State.Simulation.BubbleToneSuppression;
                    return;
                }
            }
            // 2. 逆順一致
            foreach (var p in all)
            {
                if (p.State.BodyA.Material == state.BodyB.Material
                    && p.State.BodyB.Material == state.BodyA.Material)
                {
                    state.Simulation.ResonanceSuppression = p.State.Simulation.ResonanceSuppression;
                    state.Simulation.BubbleToneSuppression = p.State.Simulation.BubbleToneSuppression;
                    return;
                }
            }

            // 該当プリセットがない組み合わせは物理そのまま (0.0)
            state.Simulation.ResonanceSuppression = 0f;
            state.Simulation.BubbleToneSuppression = 0f;
        }

        private static string StripPresetFileNameToTitle(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return "カスタムプリセット";
            string name = Path.GetFileName(fileName);
            const string ext = ".physse.json";
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - ext.Length);
            else if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 5);

            int digitEnd = 0;
            while (digitEnd < name.Length && char.IsDigit(name[digitEnd]))
                digitEnd++;
            if (digitEnd > 0 && digitEnd <= 3 && digitEnd < name.Length)
            {
                char sep = name[digitEnd];
                if (sep == '_' || sep == '-' || sep == ' ')
                {
                    string stripped = name.Substring(digitEnd + 1).Trim();
                    if (!string.IsNullOrEmpty(stripped))
                        return stripped;
                }
            }
            return name.Trim();
        }

        private static string FindBuiltInDescription(string name)
        {
            foreach (var p in ScenePresetLibrary.Presets)
            {
                if (string.Equals(p.Name, name, StringComparison.Ordinal))
                    return p.DescriptionJa;
            }
            return string.Empty;
        }
    }
}
