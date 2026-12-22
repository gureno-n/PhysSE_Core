using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace PhysSE.McpServer
{
    public enum OutputFileKind
    {
        Wav,
        Json,
        Png,
        Physse
    }

    /// <summary>
    /// 全 MCP ツールのファイル入出力境界を統一検証するヘルパ。
    /// 書き込み開始前に全入出力パスを正規化・シンボリックリンク解決し、
    /// 拡張子種別・許可出力ルート逸脱・出力同士の衝突・入出力衝突・暗黙上書きを一括拒否する。
    /// </summary>
    public sealed class PathGuard
    {
        private static readonly StringComparison PathComparison =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

        private static readonly StringComparer PathComparer =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

        public string DefaultOutputDir { get; }
        public string? AllowedOutputRoot { get; }
        public bool DefaultAllowOverwrite { get; }

        public PathGuard(string defaultOutputDir, string? allowedOutputRoot = null, bool defaultAllowOverwrite = false)
        {
            if (string.IsNullOrWhiteSpace(defaultOutputDir))
                throw new ArgumentException("defaultOutputDir must not be empty.", nameof(defaultOutputDir));

            DefaultOutputDir = ResolveRealPath(Path.GetFullPath(defaultOutputDir));

            string? envRoot = Environment.GetEnvironmentVariable("PHYSSE_ALLOWED_OUTPUT_ROOT");
            string? effectiveRoot = !string.IsNullOrWhiteSpace(allowedOutputRoot)
                ? allowedOutputRoot
                : envRoot;

            if (string.IsNullOrWhiteSpace(effectiveRoot))
            {
                string? strictFlag = Environment.GetEnvironmentVariable("PHYSSE_STRICT_OUTPUT_ROOT");
                if (string.Equals(strictFlag, "1", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(strictFlag, "true", StringComparison.OrdinalIgnoreCase))
                {
                    effectiveRoot = DefaultOutputDir;
                }
            }

            AllowedOutputRoot = !string.IsNullOrWhiteSpace(effectiveRoot)
                ? ResolveRealPath(Path.GetFullPath(effectiveRoot!))
                : null;
            DefaultAllowOverwrite = defaultAllowOverwrite;
        }

        public WritePlan CreatePlan() => new WritePlan(this);

        public string ResolveOutputPath(string rawPath, out bool wasRelative)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                throw new ArgumentException("出力パスが空です。", nameof(rawPath));
            if (rawPath.IndexOf('\0') >= 0)
                throw new ArgumentException("出力パスに不正な NUL 文字が含まれています。", nameof(rawPath));

            wasRelative = !Path.IsPathRooted(rawPath);
            string combined = wasRelative
                ? Path.Combine(DefaultOutputDir, rawPath)
                : rawPath;
            return ResolveRealPath(Path.GetFullPath(combined));
        }

        public string ResolveInputPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                throw new ArgumentException("入力パスが空です。", nameof(rawPath));
            if (rawPath.IndexOf('\0') >= 0)
                throw new ArgumentException("入力パスに不正な NUL 文字が含まれています。", nameof(rawPath));
            return ResolveRealPath(Path.GetFullPath(rawPath));
        }

        public string ResolveOutputDirectory(string? rawDir)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
                return DefaultOutputDir;
            bool wasRelative = !Path.IsPathRooted(rawDir);
            string combined = wasRelative
                ? Path.Combine(DefaultOutputDir, rawDir!)
                : rawDir!;
            string resolved = ResolveRealPath(Path.GetFullPath(combined));
            if (wasRelative && !IsSubPathOf(resolved, DefaultOutputDir))
                throw new UnauthorizedAccessException($"相対出力ディレクトリ '{rawDir}' が既定出力ルート外へ逸脱しています。");
            if (AllowedOutputRoot != null && !IsSubPathOf(resolved, AllowedOutputRoot))
                throw new UnauthorizedAccessException($"出力ディレクトリ '{rawDir}' が許可出力ルート外です。");
            return resolved;
        }

        public static string ResolveRealPath(string fullPath)
        {
            string normalized = Path.GetFullPath(fullPath);

            // 既存の最も深い祖先（または対象自身）まで遡ってシンボリックリンク／ジャンクションを解決する
            var trailingSegments = new Stack<string>();
            string? probe = normalized;

            while (!string.IsNullOrEmpty(probe))
            {
                if (File.Exists(probe))
                {
                    var fi = new FileInfo(probe);
                    FileSystemInfo? target = TryResolveLinkTarget(fi);
                    probe = target != null ? Path.GetFullPath(target.FullName) : fi.FullName;
                    break;
                }
                if (Directory.Exists(probe))
                {
                    var di = new DirectoryInfo(probe);
                    FileSystemInfo? target = TryResolveLinkTarget(di);
                    probe = target != null ? Path.GetFullPath(target.FullName) : di.FullName;
                    break;
                }

                string? parent = Path.GetDirectoryName(probe);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, PathComparison))
                    break;

                string name = Path.GetFileName(probe);
                if (!string.IsNullOrEmpty(name))
                    trailingSegments.Push(name);
                probe = parent;
            }

            string result = probe ?? normalized;
            while (trailingSegments.Count > 0)
                result = Path.Combine(result, trailingSegments.Pop());

            return Path.GetFullPath(result);
        }

        private static FileSystemInfo? TryResolveLinkTarget(FileSystemInfo info)
        {
            try
            {
                return info.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch
            {
                return null;
            }
        }

        public static bool IsSubPathOf(string candidatePath, string rootPath)
        {
            string normCandidate = TrimEndingSeparators(Path.GetFullPath(candidatePath));
            string normRoot = TrimEndingSeparators(Path.GetFullPath(rootPath));

            if (string.Equals(normCandidate, normRoot, PathComparison))
                return true;

            string rootWithSep = normRoot + Path.DirectorySeparatorChar;
            return normCandidate.StartsWith(rootWithSep, PathComparison);
        }

        private static string TrimEndingSeparators(string p)
        {
            string root = Path.GetPathRoot(p) ?? string.Empty;
            if (string.Equals(p, root, PathComparison))
                return p;
            return p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static void ValidateExtension(string path, OutputFileKind kind, string roleName)
        {
            string ext = Path.GetExtension(path);
            string expected = kind switch
            {
                OutputFileKind.Wav => ".wav",
                OutputFileKind.Json => ".json",
                OutputFileKind.Png => ".png",
                OutputFileKind.Physse => ".physse",
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };

            if (!string.Equals(ext, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"{roleName}: 種別 {kind} に対して許可されない拡張子 '{ext}' です（'{expected}' のみ許可）。");
            }
        }

        public sealed class WritePlan
        {
            private readonly PathGuard _guard;
            private readonly List<(string Role, string Path)> _inputs = new List<(string, string)>();
            private readonly List<(string Role, string RawPath, string ResolvedPath, OutputFileKind Kind, bool WasRelative)> _outputs
                = new List<(string, string, string, OutputFileKind, bool)>();

            internal WritePlan(PathGuard guard)
            {
                _guard = guard;
            }

            public string AddInput(string role, string rawPath)
            {
                string resolved = _guard.ResolveInputPath(rawPath);
                _inputs.Add((role, resolved));
                return resolved;
            }

            public string AddOutput(string role, string rawPath, OutputFileKind kind)
            {
                string resolved = _guard.ResolveOutputPath(rawPath, out bool wasRelative);
                _outputs.Add((role, rawPath, resolved, kind, wasRelative));
                return resolved;
            }

            public void Validate(bool? overwriteOverride = null)
            {
                bool allowOverwrite = overwriteOverride ?? _guard.DefaultAllowOverwrite;
                var inputSet = new Dictionary<string, string>(PathComparer);
                foreach (var inp in _inputs)
                {
                    if (!inputSet.ContainsKey(inp.Path))
                        inputSet[inp.Path] = inp.Role;
                }

                var outputSet = new Dictionary<string, string>(PathComparer);
                foreach (var o in _outputs)
                {
                    ValidateExtension(o.ResolvedPath, o.Kind, o.Role);

                    if (Directory.Exists(o.ResolvedPath))
                        throw new ArgumentException($"{o.Role}: 出力先に既存ディレクトリは指定できません: '{o.RawPath}'");

                    if (o.WasRelative && !IsSubPathOf(o.ResolvedPath, _guard.DefaultOutputDir))
                    {
                        throw new UnauthorizedAccessException(
                            $"{o.Role}: 相対出力パス '{o.RawPath}' が既定出力ルート外へ逸脱しています。");
                    }

                    if (_guard.AllowedOutputRoot != null && !IsSubPathOf(o.ResolvedPath, _guard.AllowedOutputRoot))
                    {
                        throw new UnauthorizedAccessException(
                            $"{o.Role}: 出力パス '{o.RawPath}' が許可出力ルート外です（シンボリックリンク解決後）。");
                    }

                    if (outputSet.TryGetValue(o.ResolvedPath, out string? existingRole))
                    {
                        throw new ArgumentException(
                            $"出力先が衝突しています: '{existingRole}' と '{o.Role}' が同一の実体ファイルを指しています。");
                    }
                    outputSet[o.ResolvedPath] = o.Role;

                    if (inputSet.TryGetValue(o.ResolvedPath, out string? inputRole))
                    {
                        throw new ArgumentException(
                            $"入力と出力が衝突しています: 出力 '{o.Role}' が入力 '{inputRole}' と同一の実体ファイルを指しています。");
                    }

                    if (!allowOverwrite && File.Exists(o.ResolvedPath))
                    {
                        throw new IOException(
                            $"{o.Role}: 出力ファイルが既に存在するため上書きを拒否しました。上書きする場合は overwrite: true を明示指定してください。");
                    }
                }
            }
        }
    }
}
