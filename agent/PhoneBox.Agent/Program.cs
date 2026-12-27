using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using PhoneBox.Agent;

var runtime = AgentRuntimeOptions.Parse(args);
if (runtime.PrintConfig)
{
    Console.WriteLine(Path.GetFullPath(runtime.ConfigPath));
    return;
}

var configStore = new ConfigStore(runtime.ConfigPath);
var config = configStore.Get();
var configDir = Path.GetDirectoryName(configStore.Path)!;
Directory.CreateDirectory(configDir);
var certificate = Lan.Certificate(configDir);
var pcId = Lan.Fingerprint(certificate);
int? lanPort = runtime.ForceNoLan ? null : runtime.LanPortOverride ?? config.Lan.Port;
if (!config.Lan.Enabled || lanPort == runtime.LocalPort) lanPort = null;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 16 * 1024;
    options.Listen(IPAddress.Loopback, runtime.LocalPort);
    if (lanPort is { } wifi) options.Listen(IPAddress.Any, wifi, listener => listener.UseHttps(certificate));
});
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
});

var readings = new ArgusReadingsStore();
string? argusPath = null;
string? argusProblem = null;
if (!runtime.NoArgus)
{
    try
    {
        argusPath = ArgusProcessClient.ResolveExecutable(config.Argus.Executable,
            Environment.GetEnvironmentVariable("PHONEBOX_ARGUS_EXE") ?? Environment.GetEnvironmentVariable("ARGUS_EXE"));
        if (argusPath is null) argusProblem = "Argus was not found in the standard install directory or PATH";
    }
    catch (Exception ex) { argusProblem = ex.Message; }
}
var argusClient = new ArgusProcessClient(argusPath);
var audioBackend = new WindowsAudioBackend();
var wifiBackend = runtime.NoWireless ? (IWifiBackend)new UnavailableWifiBackend() : new WindowsWifiBackend();
var bluetoothBackend = runtime.NoWireless ? (IBluetoothBackend)new UnavailableBluetoothBackend() : new WindowsBluetoothBackend();
var deck = new ControlDeck(audioBackend, wifiBackend, bluetoothBackend, new WindowsSystemPower());
var state = new StateService(readings, deck, pcId);
var pairing = new PairingCodes();

builder.Services.AddSingleton(configStore);
builder.Services.AddSingleton(readings);
builder.Services.AddSingleton(argusClient);
builder.Services.AddSingleton(deck);
builder.Services.AddSingleton(state);
builder.Services.AddSingleton(pairing);
if (!runtime.NoArgus)
{
    builder.Services.AddHostedService(sp => new ArgusMonitor(
        sp.GetRequiredService<ArgusReadingsStore>(), sp.GetRequiredService<ArgusProcessClient>(),
        sp.GetRequiredService<ILoggerFactory>().CreateLogger("PhoneBox.Agent.Argus"), config.Argus.PollMs));
}

var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(() => { try { if (wifiBackend is IDisposable disposable) disposable.Dispose(); } catch { } });
StateParts.Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PhoneBox.Agent.StateParts");
if (argusProblem is not null) app.Logger.LogWarning("Argus readings are unavailable: {Problem}", argusProblem);
app.Logger.LogInformation("PhoneBox LAN console {Version}: local http://127.0.0.1:{LocalPort}, LAN {Lan}",
    StateService.Version, runtime.LocalPort, lanPort is null ? "disabled" : $"https://<private-ip>:{lanPort}");

var gate = new RequestGate(runtime.LocalPort, lanPort, configStore);
app.Use(gate.InvokeAsync);

var settingsCsp = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'";

IResult Resource(string name, string contentType)
{
    var stream = typeof(Program).Assembly.GetManifestResourceStream(name);
    return stream is null ? Results.NotFound() : Results.Stream(stream, contentType);
}

IResult Page(string resource, string htmlName)
{
    var stream = typeof(Program).Assembly.GetManifestResourceStream(resource);
    if (stream is null) return Results.NotFound();
    app.Logger.LogDebug("serving UI resource {Resource}", resource);
    return Results.Stream(stream, "text/html; charset=utf-8");
}

app.MapGet("/", (HttpContext ctx) =>
{
    ctx.Response.Headers.ContentSecurityPolicy = settingsCsp;
    return Page("settings.html", "settings.html");
});
app.MapGet("/settings.js", () => Resource("settings.js", "text/javascript; charset=utf-8"));
app.MapGet("/settings.css", () => Resource("settings.css", "text/css; charset=utf-8"));

var panelFiles = new Dictionary<string, (string Resource, string ContentType)>(StringComparer.Ordinal)
{
    ["index.html"] = ("www/index.html", "text/html; charset=utf-8"),
    ["app.js"] = ("www/app.js", "text/javascript; charset=utf-8"),
    ["style.css"] = ("www/style.css", "text/css; charset=utf-8"),
    ["contract.js"] = ("www/contract.js", "text/javascript; charset=utf-8"),
    ["nav.js"] = ("www/nav.js", "text/javascript; charset=utf-8"),
    ["icons.js"] = ("www/icons.js", "text/javascript; charset=utf-8"),
};
app.MapGet("/panel", (HttpContext ctx) =>
{
    ctx.Response.Headers.ContentSecurityPolicy = settingsCsp;
    return Resource("www/index.html", "text/html; charset=utf-8");
});
app.MapGet("/panel/{*file}", (string? file, HttpContext ctx) =>
{
    var key = string.IsNullOrEmpty(file) ? "index.html" : file;
    if (!panelFiles.TryGetValue(key, out var item)) return Results.NotFound();
    if (key == "index.html") ctx.Response.Headers.ContentSecurityPolicy = settingsCsp;
    return Resource(item.Resource, item.ContentType);
});

app.MapGet("/api/lan", () => Results.Json(new
{
    enabled = lanPort is not null,
    configured = configStore.Get().Lan.Enabled && !runtime.ForceNoLan,
    port = lanPort ?? configStore.Get().Lan.Port,
    hosts = Lan.Addresses(configStore.Get().Lan.ExtraHosts),
    fingerprint = pcId,
}));

app.MapPost("/api/lan/rotate", (HttpContext ctx) =>
{
    configStore.RotateToken();
    StateSignal.Poke(); // long streams re-check the current token and close at once
    return Results.Json(new { ok = true });
});

app.MapPost("/api/pair/start", () =>
{
    var current = configStore.Get();
    if (lanPort is not { } port)
        return Results.Json(new { enabled = false, configured = current.Lan.Enabled && !runtime.ForceNoLan });
    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    var (code, expiresAt, attempt) = pairing.Start(now);
    var hosts = Lan.Addresses(current.Lan.ExtraHosts);
    var link = PairingCodes.Link(Environment.MachineName, pcId, port, hosts, code);
    return Results.Json(new
    {
        enabled = true, pc = Environment.MachineName, hosts, port, expiresAt, claims = pairing.Claims, attempt,
        check = PairingCodes.Check(pcId), link, qr = PairingCodes.Svg(link),
    });
});
app.MapPost("/api/pair/cancel", (long attempt) => { pairing.Cancel(attempt); return Results.Ok(); });
app.MapGet("/api/pair/status", () => Results.Json(new { claims = pairing.Claims }));
app.MapPost("/api/pair/claim", async (HttpContext ctx) =>
{
    // The gate already refused non-HTTPS/foreign origins. These checks cover a direct local call and a disabled LAN.
    if (lanPort is not { } port || ctx.Connection.LocalPort != port || !ctx.Request.IsHttps || !configStore.Get().Lan.Enabled)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (ctx.Request.ContentLength is > 1024) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 1024;
    string? code;
    try { code = await PairingCodes.ReadClaimCodeAsync(ctx.Request); }
    catch (BadHttpRequestException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    catch (IOException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    if (code is null || !pairing.Claim(code, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    var current = configStore.Get();
    app.Logger.LogInformation("phone paired over LAN");
    return Results.Json(new
    {
        enabled = true, pc = Environment.MachineName, port, token = current.Lan.Token, fingerprint = pcId,
        hosts = Lan.Addresses(current.Lan.ExtraHosts), macs = Array.Empty<string>(),
    });
});

app.MapGet("/api/state", () => Results.Json(state.Build()));

var streamJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var frames = new StateFrameCache(() => state.Build(), streamJson);

bool StillAuthorized(HttpContext ctx)
{
    if (ctx.Connection.LocalPort == runtime.LocalPort) return true;
    var current = configStore.Get().Lan;
    return lanPort is { } port && ctx.Connection.LocalPort == port && current.Enabled
        && Lan.Matches(ctx.Request.Headers.Authorization.ToString(), current.Token);
}

app.MapGet("/api/stream", async (HttpContext ctx, IHostApplicationLifetime lifetime) =>
{
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, lifetime.ApplicationStopping);
    var ct = linked.Token;
    ctx.Response.ContentType = "text/event-stream; charset=utf-8";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    using var wake = new SemaphoreSlim(0);
    var poked = 0;
    void OnChanged()
    {
        Volatile.Write(ref poked, 1);
        if (!StillAuthorized(ctx)) { try { linked.Cancel(); } catch (ObjectDisposedException) { } }
        try { wake.Release(); } catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException) { }
    }
    StateSignal.Changed += OnChanged;
    try
    {
        await ctx.Response.WriteAsync(": connected\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
        var next = 0L;
        var lastState = 0L;
        var gateFrames = new StateFrameGate();
        while (!ct.IsCancellationRequested && StillAuthorized(ctx))
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var tickDue = now >= next;
            var pokeDue = Volatile.Read(ref poked) == 1 && now - lastState >= 100;
            if (tickDue || pokeDue)
            {
                Volatile.Write(ref poked, 0);
                var (frame, content) = frames.GetFrame(0, StateSignal.Version);
                if (gateFrames.ShouldSend(content, now))
                {
                    await ctx.Response.WriteAsync(frame, ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
                lastState = now;
            }
            if (tickDue) next = (now / 1000 + 1) * 1000;
            var waitMs = next - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (Volatile.Read(ref poked) == 1) waitMs = Math.Min(waitMs, lastState + 100 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(5, waitMs)), ct);
        }
    }
    catch (OperationCanceledException) { }
    catch (IOException) { }
    finally { StateSignal.Changed -= OnChanged; }
});

// The Android shell forwards method + path + query only; inputs therefore travel as query values, not a request body.
app.MapPost("/api/run/{id:int}", async (int id, double? value, string? target, CancellationToken ct) =>
{
    var result = await deck.ExecuteAsync(id, value, target, ct);
    if (result.Ok) return Results.Json(new { ok = true });
    var status = result.Error == "unknown-id" ? StatusCodes.Status404NotFound
        : result.Error?.StartsWith("invalid", StringComparison.Ordinal) == true ? StatusCodes.Status400BadRequest
        : StatusCodes.Status409Conflict;
    return Results.Json(new { ok = false, error = result.Error ?? "operation-failed" }, statusCode: status);
});

app.Run();

public partial class Program;
