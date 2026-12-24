using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace PhysSE.McpServer
{
    public sealed class McpStdioServer
    {
        public const int MaxMessageBytes = 4 * 1024 * 1024; // 4 MiB per JSON-RPC line
        private const int SoftMaxToolResponseChars = 32000;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly McpToolHandlers _handlers;

        public static string GetServerVersion()
        {
            var asm = typeof(McpStdioServer).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus > 0 ? info.Substring(0, plus) : info;
            }
            Version? v = asm.GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "0.6.0";
        }

        public McpStdioServer(McpToolHandlers handlers)
        {
            _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        }

        public void Run(TextReader input, TextWriter output, TextWriter? errorLog = null)
        {
            while (true)
            {
                string? line = ReadBoundedLine(input, MaxMessageBytes, out bool exceeded);
                if (line == null && !exceeded) break;

                if (exceeded)
                {
                    errorLog?.WriteLine($"[PhysSE.McpServer] Message exceeded MaxMessageBytes ({MaxMessageBytes}).");
                    string err = SerializeError(null, -32600, $"Invalid Request: message exceeds maximum size limit ({MaxMessageBytes} bytes).");
                    output.WriteLine(err);
                    output.Flush();
                    continue;
                }

                line = line!.TrimStart('\uFEFF');
                if (string.IsNullOrWhiteSpace(line)) continue;

                string? responseLine = ProcessLine(line, errorLog);
                if (responseLine != null)
                {
                    output.WriteLine(responseLine);
                    output.Flush();
                }
            }
        }

        internal static string? ReadBoundedLine(TextReader input, int maxBytes, out bool exceeded)
        {
            exceeded = false;
            int first = input.Read();
            if (first == -1) return null;

            var sb = new StringBuilder(256);
            int byteCount = 0;
            int ch = first;
            while (ch != -1)
            {
                if (ch == '\n') break;
                if (ch != '\r')
                {
                    if (!exceeded)
                    {
                        byteCount += EstimateUtf8CharBytes((char)ch);
                        if (byteCount > maxBytes)
                        {
                            exceeded = true;
                            sb.Clear();
                        }
                        else
                        {
                            sb.Append((char)ch);
                        }
                    }
                }
                ch = input.Read();
            }

            return exceeded ? null : sb.ToString();
        }

        private static int EstimateUtf8CharBytes(char c)
        {
            if (c <= 0x7F) return 1;
            if (c <= 0x7FF) return 2;
            if (char.IsSurrogate(c)) return 2; // surrogate pair = 4 bytes total (2 per UTF-16 code unit)
            return 3;
        }

        public string? ProcessLine(string jsonLine, TextWriter? errorLog = null)
        {
            if (string.IsNullOrEmpty(jsonLine))
                return SerializeError(null, -32600, "Invalid Request: empty message.");
            if (Utf8NoBom.GetByteCount(jsonLine) > MaxMessageBytes)
            {
                return SerializeError(null, -32600, $"Invalid Request: message exceeds maximum size limit ({MaxMessageBytes} bytes).");
            }

            JsonElement? idEl = null;
            try
            {
                using var doc = JsonDocument.Parse(jsonLine);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return SerializeError(null, -32600, "Invalid Request: expected JSON object.");

                if (root.TryGetProperty("id", out var foundId))
                    idEl = foundId.Clone();

                if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
                {
                    return SerializeError(idEl, -32600, "Invalid Request: missing 'method'.");
                }

                string method = methodEl.GetString()!;
                bool isNotification = !idEl.HasValue || idEl.Value.ValueKind == JsonValueKind.Null;

                JsonElement @params = root.TryGetProperty("params", out var pEl) ? pEl : default;

                if (method == "notifications/initialized" || method == "notifications/cancelled" || method.StartsWith("notifications/", StringComparison.Ordinal))
                {
                    return null;
                }

                object? result = method switch
                {
                    "initialize" => HandleInitialize(@params),
                    "ping" => new { },
                    "tools/list" => new { tools = McpToolDefinitions.GetToolDefinitions() },
                    "tools/call" => HandleToolsCall(@params),
                    _ => throw new MissingMethodException($"Method not found: {method}")
                };

                if (isNotification) return null;
                return SerializeResult(idEl, result);
            }
            catch (JsonException jex)
            {
                errorLog?.WriteLine($"[PhysSE.McpServer] JSON parse error: {jex.Message}");
                return SerializeError(idEl, -32700, $"Parse error: {jex.Message}");
            }
            catch (MissingMethodException mex)
            {
                if (!idEl.HasValue) return null;
                return SerializeError(idEl, -32601, mex.Message);
            }
            catch (Exception ex)
            {
                errorLog?.WriteLine($"[PhysSE.McpServer] Error: {ex}");
                if (!idEl.HasValue) return null;
                return SerializeError(idEl, -32603, ex.Message);
            }
        }

        private static object HandleInitialize(JsonElement @params)
        {
            string protocolVersion = "2024-11-05";
            if (@params.ValueKind == JsonValueKind.Object
                && @params.TryGetProperty("protocolVersion", out var pvEl)
                && pvEl.ValueKind == JsonValueKind.String)
            {
                string req = pvEl.GetString() ?? "";
                if (req == "2025-03-26" || req == "2024-11-05")
                    protocolVersion = req;
            }

            return new
            {
                protocolVersion,
                capabilities = new
                {
                    tools = new { listChanged = false }
                },
                serverInfo = new
                {
                    name = "physse-generator",
                    version = GetServerVersion(),
                    icons = new[]
                    {
                        new
                        {
                            src = McpServerIcon.Png64DataUri,
                            mimeType = "image/png",
                            sizes = new[] { "64x64" }
                        }
                    }
                },
                instructions = "PhysSoundGenerator3D (PhysSE) Pure C# physical sound synthesizer MCP server. Translate requested sounds into physical scene parameters (materials, 3-axis dimensions, velocity, waterDepth, contact/friction/debris, room/microphone). Call inspect_capabilities for available materials, shapes, presets, action parts, and parameter ranges. For multi-stage or mechanical sounds, you can inspect and expand reusable physical action parts with expand_action_parts, synthesize directly from actionParts (with optional per-layer overrides or extra primitive layers) via synthesize_recipe, or author custom AtomicRecipe layers from scratch. generate_material synthesizes single impacts/frictions or continuous 3D ambient streams (using enableAmbientScatter:true for single material or ambientLayers for multi-material/multi-preset blends with built-in balanced DenseBed + 3D Poisson + SpatialReverb) and returns only minimal factual fields (path, durationSec, impactCount, isSilent, clipped). process_audio applies non-timbral editing, spatial, peak-safety, and spatial_reverb operations. mix_timeline composes WAV files or inline scenes with explicit timed events and discrete Poisson/GranularLoop scatter tracks (DenseBed is internal to generate_material ambient scatter). Mandatory iterative verification workflow: after generating any WAV, ALWAYS verify the actual rendered audio by listening via read_file (when supported) and/or inspecting with analyze_audio (including its 5-panel diagnostic PNG when helpful), and iterate until the sound reaches convincing, satisfactory quality. Preserve and output ALL intermediate WAV files created during iteration using distinct filenames (e.g., _v1, _v2, _final; do not overwrite or discard earlier takes) and report every intermediate and final WAV path."
            };
        }

        private object HandleToolsCall(JsonElement @params)
        {
            if (@params.ValueKind != JsonValueKind.Object
                || !@params.TryGetProperty("name", out var nameEl)
                || nameEl.ValueKind != JsonValueKind.String)
            {
                throw new ArgumentException("tools/call requires 'name' string.");
            }

            string toolName = nameEl.GetString()!;
            JsonElement args = @params.TryGetProperty("arguments", out var argsEl) ? argsEl : ParseEmptyObject();

            try
            {
                object data = _handlers.Dispatch(toolName, args);
                string formatted = JsonSerializer.Serialize(data, JsonCodec.McpResultOptions);
                if (formatted.Length > SoftMaxToolResponseChars)
                {
                    int previewLen = Math.Max(1024, SoftMaxToolResponseChars - 512);
                    formatted = JsonSerializer.Serialize(new
                    {
                        truncated = true,
                        tool = toolName,
                        originalChars = formatted.Length,
                        maxChars = SoftMaxToolResponseChars,
                        note = "Response exceeded tool response size guard; use narrower filters, fewer items, or presetFilter.",
                        preview = formatted.Substring(0, Math.Min(previewLen, formatted.Length))
                    }, JsonCodec.McpResultOptions);
                }
                return new
                {
                    content = new object[]
                    {
                        new { type = "text", text = formatted }
                    },
                    isError = false
                };
            }
            catch (Exception ex)
            {
                string errJson = JsonSerializer.Serialize(new
                {
                    error = ex.Message,
                    errorType = ex.GetType().Name,
                    tool = toolName
                }, JsonCodec.McpResultOptions);
                return new
                {
                    content = new object[]
                    {
                        new { type = "text", text = errJson }
                    },
                    isError = true
                };
            }
        }

        private static JsonElement ParseEmptyObject()
        {
            using var doc = JsonDocument.Parse("{}");
            return doc.RootElement.Clone();
        }

        private static string SerializeResult(JsonElement? idEl, object? result)
        {
            var payload = new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idEl,
                ["result"] = result
            };
            return JsonSerializer.Serialize(payload, JsonCodec.WireLineOptions);
        }

        private static string SerializeError(JsonElement? idEl, int code, string message)
        {
            object? idVal = idEl.HasValue ? idEl.Value : (object?)null;
            var payload = new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idVal,
                ["error"] = new { code, message }
            };
            return JsonSerializer.Serialize(payload, JsonCodec.ErrorLineOptions);
        }
    }
}
