using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var utf8 = new UTF8Encoding(false);
Console.InputEncoding = utf8;
Console.OutputEncoding = utf8;

var runtime = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
var pointer = Path.Combine(runtime, "current.json");
Child? active = null;
string? initialize = null;
string? initialized = null;
JsonNode? schema = null;

async Task Send(JsonNode message)
{
    await Console.Out.WriteLineAsync(message.ToJsonString());
    await Console.Out.FlushAsync();
}

async Task Error(JsonNode? id, int code, string message)
{
    await Send(new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    });
}

static string? SafeId(JsonNode? node)
{
    if (node is not JsonValue value || !value.TryGetValue<string>(out var id)
        || string.IsNullOrEmpty(id))
        return null;

    return id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? id : null;
}

async Task<bool> Refresh()
{
    if (active is { Alive: false })
    {
        active.Dispose();
        active = null;
    }

    string? current;
    string? previous;
    try
    {
        var config = JsonNode.Parse(await File.ReadAllTextAsync(pointer))!.AsObject();
        current = SafeId(config["current"]);
        previous = SafeId(config["previous"]);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Pointer: {ex.Message}");
        return active != null;
    }

    if (active != null && (active.Id == current || initialize == null || initialized == null))
        return true;

    foreach (var id in new[] { current, previous }.Distinct())
    {
        if (id == null || (active != null && id != current))
            continue;

        Child? candidate = null;
        JsonNode? nextSchema = null;
        try
        {
            var dll = Path.Combine(runtime, "releases", id, "PhysSE.McpServer.dll");
            candidate = new Child(id, dll, args, utf8);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token = timeout.Token;
            if (initialize != null)
            {
                var reply = await candidate.Request(initialize, token);
                Child.InitializeResult(reply);
                if (initialized != null)
                {
                    await candidate.Write(initialized, token);
                    nextSchema = await candidate.Probe(token);
                }
            }

            if (!candidate.Alive)
                throw new IOException("Server exited.");
        }
        catch (Exception ex)
        {
            candidate?.Dispose();
            Console.Error.WriteLine($"Release {id}: {ex.Message}");
            continue;
        }

        var old = active;
        active = candidate;
        old?.Dispose();

        if (nextSchema != null)
        {
            var changed = schema != null && !JsonNode.DeepEquals(schema, nextSchema);
            schema = nextSchema;
            if (changed)
                await Send(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "notifications/tools/list_changed"
                });
        }
        return true;
    }

    return active != null;
}

try
{
    while (await Console.In.ReadLineAsync() is { } line)
    {
        JsonObject request;
        try
        {
            request = JsonNode.Parse(line)!.AsObject();
        }
        catch
        {
            await Error(null, -32700, "Parse error");
            continue;
        }

        if (request["method"] is not JsonValue methodNode
            || !methodNode.TryGetValue<string>(out var method))
            continue;

        var hasId = request.ContainsKey("id");
        var id = request["id"];

        if (!await Refresh())
        {
            if (hasId)
                await Error(id, -32000, "No available PhysSE release.");
            else if (method == "notifications/initialized" && initialize != null)
                initialized = line;
            continue;
        }

        try
        {
            if (!hasId)
            {
                if (method == "notifications/initialized" && initialize != null)
                    initialized = line;

                await active!.Write(line, CancellationToken.None);

                if (method == "notifications/initialized" && initialize != null)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    schema = await active.Probe(timeout.Token);
                }
                continue;
            }

            JsonObject response;
            if (method == "initialize")
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                response = await active!.Request(line, timeout.Token);
                if (!response.ContainsKey("error"))
                {
                    var result = Child.InitializeResult(response);
                    var capabilities = result["capabilities"]!.AsObject();
                    capabilities["tools"] ??= new JsonObject();
                    capabilities["tools"]!["listChanged"] = true;
                    initialize = line;
                    initialized = null;
                    schema = null;
                }
            }
            else
            {
                response = await active!.Request(line, CancellationToken.None);
                if (method == "tools/list" && response["result"] is JsonObject result
                    && result["tools"] is JsonArray tools
                    && result["nextCursor"] == null
                    && request["params"]?["cursor"] == null)
                    schema = tools.DeepClone();
            }

            await Send(response);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Server: {ex.Message}");
            active?.Dispose();
            active = null;
            if (hasId)
                await Error(id, -32000, "PhysSE server failed. Request was not retried.");
        }
    }
}
finally
{
    active?.Dispose();
}

sealed class Child : IDisposable
{
    readonly Process process;
    public string Id { get; }
    public bool Alive => !process.HasExited;

    public Child(string id, string dll, string[] args, Encoding encoding)
    {
        Id = id;
        if (!File.Exists(dll))
            throw new FileNotFoundException("Server DLL missing.", dll);

        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            StandardInputEncoding = encoding,
            StandardOutputEncoding = encoding,
            WorkingDirectory = Path.GetDirectoryName(dll)!
        };
        start.ArgumentList.Add(dll);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        process = Process.Start(start) ?? throw new IOException("Cannot start server.");
    }

    public async Task Write(string line, CancellationToken token)
    {
        await process.StandardInput.WriteLineAsync(line.AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
    }

    public async Task<JsonObject> Request(string line, CancellationToken token)
    {
        var id = JsonNode.Parse(line)!["id"];
        await Write(line, token);
        var output = await process.StandardOutput.ReadLineAsync(token)
            ?? throw new EndOfStreamException("Server closed stdout.");
        var response = JsonNode.Parse(output)?.AsObject()
            ?? throw new InvalidDataException("Empty response.");

        if (response["jsonrpc"]?.GetValue<string>() != "2.0"
            || !response.ContainsKey("id")
            || !JsonNode.DeepEquals(response["id"], id)
            || response.ContainsKey("result") == response.ContainsKey("error")
            || (response.ContainsKey("error") && response["error"] is not JsonObject))
            throw new InvalidDataException("Invalid JSON-RPC response.");

        return response;
    }

    public static JsonObject InitializeResult(JsonObject response)
    {
        if (response["result"] is not JsonObject result
            || result["capabilities"] is not JsonObject
            || result["serverInfo"] is not JsonObject
            || string.IsNullOrWhiteSpace(result["protocolVersion"]?.GetValue<string>()))
            throw new InvalidDataException("Invalid initialize response.");

        return result;
    }

    public async Task<JsonNode> Probe(CancellationToken token)
    {
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = Guid.NewGuid().ToString("N"),
            ["method"] = "tools/list",
            ["params"] = new JsonObject()
        };

        var response = await Request(request.ToJsonString(), token);
        if (response["result"] is not JsonObject result
            || result["tools"] is not JsonArray tools
            || result["nextCursor"] != null)
            throw new InvalidDataException("Invalid tools/list response.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (tool is not JsonObject item
                || item["name"]?.GetValue<string>() is not string name
                || string.IsNullOrWhiteSpace(name)
                || !names.Add(name)
                || item["inputSchema"] is not JsonObject input
                || input["type"]?.GetValue<string>() != "object")
                throw new InvalidDataException("Invalid tool schema.");
        }

        return tools.DeepClone();
    }

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                try { process.StandardInput.Close(); } catch { }
                if (!process.WaitForExit(500))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Shutdown {Id}: {ex.Message}");
        }
        finally
        {
            process.Dispose();
        }
    }
}
