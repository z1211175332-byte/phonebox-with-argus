using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>One cell sent to the phone. Value is the freshly sampled raw number; null means unavailable, never zero or old.</summary>
public sealed record ArgusReadingCell(int Id, string Instance, string Name, double? Value);

/// <summary>The projected get_overview reading. Array paths become multiple cells, so the count is data-driven.</summary>
public sealed record PcFrame(bool Available, string? SampledAt, long Revision, IReadOnlyList<ArgusReadingCell> Cells)
{
    public static PcFrame Unavailable(long revision) => new(false, null, revision,
    [
        new(ControlContract.ReadingCpuUsagePercent, "", "", null),
        new(ControlContract.ReadingCpuPackageWatts, "", "", null),
        new(ControlContract.ReadingCpuPackageCelsius, "", "", null),
        new(ControlContract.ReadingMemoryUsedPercent, "", "", null),
        new(ControlContract.ReadingGpusUsagePercent, "", "", null),
        new(ControlContract.ReadingGpusWatts, "", "", null),
        new(ControlContract.ReadingGpusCelsius, "", "", null),
        new(ControlContract.ReadingGpusDedicatedUsedMiB, "", "", null),
        new(ControlContract.ReadingNetworkAdaptersSendKiBps, "", "", null),
        new(ControlContract.ReadingNetworkAdaptersReceiveKiBps, "", "", null),
    ]);
}

internal static class ArgusReadings
{
    private static double? Number(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number)) return null;
        return number;
    }

    private static string Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static PcFrame Project(JsonElement root, string sampledAt, long revision)
    {
        var cells = new List<ArgusReadingCell>(16);
        AddScalar(ControlContract.ReadingCpuUsagePercent, "cpu", "usagePercent");
        AddScalar(ControlContract.ReadingCpuPackageWatts, "cpu", "packageWatts");
        AddScalar(ControlContract.ReadingCpuPackageCelsius, "cpu", "packageCelsius");
        AddScalar(ControlContract.ReadingMemoryUsedPercent, "memory", "usedPercent");

        if (TryArray(root, "gpus", out var gpus))
        {
            for (var i = 0; i < gpus.GetArrayLength(); i++)
            {
                var gpu = gpus[i];
                AddExpanded(gpu, i, "gpu", ControlContract.ReadingGpusUsagePercent, "usagePercent");
                AddExpanded(gpu, i, "gpu", ControlContract.ReadingGpusWatts, "watts");
                AddExpanded(gpu, i, "gpu", ControlContract.ReadingGpusCelsius, "celsius");
                AddExpanded(gpu, i, "gpu", ControlContract.ReadingGpusDedicatedUsedMiB, "dedicatedUsedMiB");
            }
        }
        else
        {
            foreach (var id in new[]
            {
                ControlContract.ReadingGpusUsagePercent, ControlContract.ReadingGpusWatts,
                ControlContract.ReadingGpusCelsius, ControlContract.ReadingGpusDedicatedUsedMiB,
            }) cells.Add(new(id, "", "", null));
        }

        if (TryArray(root, "networkAdapters", out var adapters))
        {
            for (var i = 0; i < adapters.GetArrayLength(); i++)
            {
                var adapter = adapters[i];
                AddExpanded(adapter, i, "adapter", ControlContract.ReadingNetworkAdaptersSendKiBps, "sendKiBps");
                AddExpanded(adapter, i, "adapter", ControlContract.ReadingNetworkAdaptersReceiveKiBps, "receiveKiBps");
            }
        }
        else
        {
            cells.Add(new(ControlContract.ReadingNetworkAdaptersSendKiBps, "", "", null));
            cells.Add(new(ControlContract.ReadingNetworkAdaptersReceiveKiBps, "", "", null));
        }
        return new PcFrame(true, sampledAt, revision, cells);

        void AddScalar(int id, string group, string field)
        {
            if (!root.TryGetProperty(group, out var obj) || obj.ValueKind != JsonValueKind.Object)
            {
                cells.Add(new(id, "", "", null));
                return;
            }
            cells.Add(new(id, "", "", Number(obj, field)));
        }

        void AddExpanded(JsonElement item, int index, string prefix, int id, string field)
        {
            var name = item.ValueKind == JsonValueKind.Object ? Text(item, "name") : "";
            cells.Add(new(id, $"{prefix}:{index}", name, item.ValueKind == JsonValueKind.Object ? Number(item, field) : null));
        }
    }

    private static bool TryArray(JsonElement root, string name, out JsonElement array)
    {
        if (root.TryGetProperty(name, out array) && array.ValueKind == JsonValueKind.Array) return true;
        array = default;
        return false;
    }

    /// <summary>Denormalizes the text block of a get_overview reply. Throws on malformed payloads.</summary>
    public static PcFrame Parse(string overviewJson, long revision)
    {
        using var doc = JsonDocument.Parse(overviewJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Argus overview is not an object");
        var sampledAt = root.TryGetProperty("sampledAt", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(sampledAt)) throw new FormatException("Argus overview has no sampledAt");
        return Project(root, sampledAt, revision);
    }
}

/// <summary>Latest accepted sample. Equal sampledAt values are one frame; a failed poll clears all old values.</summary>
internal sealed class ArgusReadingsStore
{
    private readonly Lock _gate = new();
    private PcFrame _current = PcFrame.Unavailable(0);
    private long _revision;

    public PcFrame Current { get { lock (_gate) return _current; } }

    /// <summary>Returns true only for a new sample or for recovery from an unavailable state.</summary>
    public bool Publish(string overviewJson)
    {
        lock (_gate)
        {
            // Revision is only known inside the gate; parse here on the single polling thread.
            var raw = ArgusReadings.Parse(overviewJson, _revision);
            // A parse cannot use a future revision. Re-create with the actual next number below.
            if (_current.Available && string.Equals(_current.SampledAt, raw.SampledAt, StringComparison.Ordinal)) return false;
            _revision++;
            _current = raw with { Revision = _revision };
            return true;
        }
    }

    /// <summary>Returns true when a live frame became unavailable; absent Argus reads become -- and never keep old cells.</summary>
    public bool MarkUnavailable()
    {
        lock (_gate)
        {
            if (!_current.Available) return false;
            _current = PcFrame.Unavailable(_revision);
            return true;
        }
    }
}

internal sealed class ArgusProtocolException(string message) : Exception(message);

/// <summary>Newline-delimited JSON-RPC 2.0 MCP client over the child's redirected stdio streams. One request is in flight.</summary>
internal sealed class ArgusRpcClient(TextReader reader, TextWriter writer)
{
    private int _nextId;

    private async Task<JsonDocument> RequestAsync(string method, object? parameters, int timeoutMs, CancellationToken ct)
    {
        var id = ++_nextId;
        var message = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } });
        await writer.WriteAsync((message + "\n").AsMemory(), ct);
        await writer.FlushAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        while (true)
        {
            string? line;
            try { line = await reader.ReadLineAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Argus MCP did not answer {method} in {timeoutMs} ms");
            }
            if (line is null) throw new IOException("Argus MCP closed stdout");
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); } catch (JsonException ex) { throw new ArgusProtocolException("Argus MCP returned invalid JSON: " + ex.Message); }
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("id", out var responseId)
                || responseId.ValueKind != JsonValueKind.Number
                || !responseId.TryGetInt32(out var responseNumber)
                || responseNumber != id)
            {
                doc.Dispose(); // notifications are allowed between replies
                continue;
            }
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            {
                var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : (int?)null;
                doc.Dispose();
                throw new ArgusProtocolException($"Argus MCP error for {method}" + (code is { } n ? $" ({n})" : ""));
            }
            return doc;
        }
    }

    public async Task InitializeAsync(int timeoutMs, CancellationToken ct)
    {
        using var reply = await RequestAsync("initialize", new
        {
            protocolVersion = "2025-06-18",
            capabilities = new { },
            clientInfo = new { name = "phonebox-lan-console", version = "1.0.0" },
        }, timeoutMs, ct);
        if (!reply.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            throw new ArgusProtocolException("Argus MCP initialize returned no result");
        await writer.WriteAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\",\"params\":{}}\n".AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    public async Task<string> GetOverviewAsync(int timeoutMs, CancellationToken ct)
    {
        using var reply = await RequestAsync("tools/call", new { name = "get_overview", arguments = new { } }, timeoutMs, ct);
        if (!reply.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            throw new ArgusProtocolException("get_overview returned no result");
        if (result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True)
            throw new ArgusProtocolException("get_overview returned isError=true");
        if (!result.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array || content.GetArrayLength() == 0)
            throw new ArgusProtocolException("get_overview returned no content");
        var block = content[0];
        if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type) || type.GetString() != "text"
            || !block.TryGetProperty("text", out var textBlock) || textBlock.ValueKind != JsonValueKind.String)
            throw new ArgusProtocolException("get_overview content[0] is not a text block");
        return textBlock.GetString() ?? throw new ArgusProtocolException("get_overview text block is null");
    }
}

/// <summary>Owns at most one argus.exe --mcp child and reuses it. A failed or timed-out request kills that child before reuse.</summary>
internal sealed class ArgusProcessClient : IAsyncDisposable
{
    public const int InitializeTimeoutMs = 5000;
    public const int OverviewTimeoutMs = 2000;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly string? _executable;
    private Process? _process;
    private StreamWriter? _input;
    private StreamReader? _output;
    private Task? _stderrDrain;
    private ArgusRpcClient? _rpc;

    public ArgusProcessClient(string? executable) { _executable = executable; }

    public static string? ResolveExecutable(string configured, string? environmentOverride = null)
    {
        var explicitPath = !string.IsNullOrWhiteSpace(environmentOverride) ? environmentOverride : configured;
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var path = explicitPath.Trim();
            if (File.Exists(path)) return Path.GetFullPath(path);
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir.Trim(), path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : path + ".exe");
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            throw new FileNotFoundException("The configured Argus executable was not found", path);
        }
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var standard = Path.Combine(pf, "Argus", "argus.exe");
        if (File.Exists(standard)) return standard;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "argus.exe");
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    public async Task<string> GetOverviewAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            try
            {
                if (_process is null || _process.HasExited || _rpc is null || _output is null)
                {
                    Stop();
                    Start();
                    await _rpc!.InitializeAsync(InitializeTimeoutMs, ct);
                }
                return await _rpc!.GetOverviewAsync(OverviewTimeoutMs, ct);
            }
            catch
            {
                Stop();
                throw;
            }
        }
        finally { _one.Release(); }
    }

    private void Start()
    {
        var exe = _executable ?? throw new FileNotFoundException("Argus was not found in the standard install directory or PATH");
        if (!File.Exists(exe)) throw new FileNotFoundException("Argus executable not found", exe);
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add("--mcp");
        _process = Process.Start(start) ?? throw new IOException("Argus MCP child did not start");
        _input = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = false, NewLine = "\n" };
        _output = new StreamReader(_process.StandardOutput.BaseStream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
        _rpc = new ArgusRpcClient(_output, _input);
        // stderr is drained so a chatty child can never block on a full pipe. Its text is not forwarded to the phone.
        var startedProcess = _process;
        _stderrDrain = Task.Run(async () =>
        {
            try { while (await startedProcess.StandardError.ReadLineAsync() is not null) { } }
            catch { }
        });
    }

    private void Stop()
    {
        var p = _process;
        _process = null;
        _rpc = null;
        try { _input?.Dispose(); } catch { }
        try { _output?.Dispose(); } catch { }
        _input = null; _output = null;
        if (p is not null)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            try { p.Dispose(); } catch { }
        }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _one.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Polls once a second, feeds only sampledAt changes to the store and pokes any open state stream.</summary>
internal sealed class ArgusMonitor : BackgroundService
{
    private readonly ArgusReadingsStore _store;
    private readonly ArgusProcessClient _client;
    private readonly ILogger _log;
    private readonly int _pollMs;

    public ArgusMonitor(ArgusReadingsStore store, ArgusProcessClient client, ILogger log, int pollMs)
    {
        _store = store; _client = client; _log = log; _pollMs = Math.Clamp(pollMs, 1000, 2000);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? lastProblem = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var text = await _client.GetOverviewAsync(stoppingToken);
                if (_store.Publish(text)) StateSignal.Poke();
                lastProblem = null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (_store.MarkUnavailable()) StateSignal.Poke();
                var problem = ex.GetType().Name + ": " + ex.Message;
                if (problem != lastProblem)
                {
                    _log.LogWarning("Argus readings unavailable ({Problem})", problem);
                    lastProblem = problem;
                }
            }
            try { await Task.Delay(_pollMs, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
