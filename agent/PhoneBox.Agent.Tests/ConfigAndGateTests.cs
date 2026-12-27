using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class ConfigAndGateTests
{
    private sealed class TempConfig : IDisposable
    {
        public string Dir { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "phonebox-agent-tests-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(Dir, "config.json");
        public TempConfig() => Directory.CreateDirectory(Dir);
        public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
    }

    [Fact]
    public void Config_GeneratesStableToken_AndRotatesItAtomically()
    {
        using var temp = new TempConfig();
        var store = new ConfigStore(temp.Path);
        var first = store.Get();
        Assert.True(first.Lan.Enabled);
        Assert.Equal(8766, first.Lan.Port);
        Assert.Equal(1000, first.Argus.PollMs);
        Assert.Equal(43, first.Lan.Token.Length);
        Assert.True(File.Exists(temp.Path));
        var reloaded = new ConfigStore(temp.Path).Get();
        Assert.Equal(first.Lan.Token, reloaded.Lan.Token);

        var changed = 0;
        store.Changed += () => changed++;
        store.RotateToken();
        Assert.NotEqual(first.Lan.Token, store.Get().Lan.Token);
        Assert.Equal(1, changed);
        Assert.Equal(store.Get().Lan.Token, new ConfigStore(temp.Path).Get().Lan.Token);
        Assert.Empty(Directory.GetFiles(temp.Dir, "*.tmp-*"));
    }

    [Fact]
    public void Config_IgnoresUnknownOldFields_AndNormalizesLanOnlyValues()
    {
        using var temp = new TempConfig();
        File.WriteAllText(temp.Path, """
        {
          "port": 9999, "weather": {"city":"old"}, "widgets": [1,2,3],
          "lan": {"enabled": true, "port": 9001, "token": "known-token", "extraHosts": ["192.168.1.2", "192.168.1.2", "8.8.8.8", "100.64.0.1", "bogus", "10.0.0.9"]},
          "argus": {"executable": "C:\\tools\\argus.exe", "pollMs": 5000}
        }
        """);
        var cfg = new ConfigStore(temp.Path).Get();
        Assert.Equal("known-token", cfg.Lan.Token);
        Assert.Equal(9001, cfg.Lan.Port);
        Assert.Equal(new[] { "192.168.1.2", "10.0.0.9" }, cfg.Lan.ExtraHosts);
        Assert.Equal("C:\\tools\\argus.exe", cfg.Argus.Executable);
        Assert.Equal(1000, cfg.Argus.PollMs);
        Assert.DoesNotContain("weather", File.ReadAllText(temp.Path));
    }

    [Fact]
    public void RuntimeOptions_ParseDevOverrides_AndRejectUnknownFlags()
    {
        var opts = AgentRuntimeOptions.Parse(["--config", "relative.json", "--port", "19001", "--lan-port", "19002", "--no-lan", "--no-argus", "--no-wireless"]);
        Assert.Equal(Path.GetFullPath("relative.json"), opts.ConfigPath);
        Assert.Equal(19001, opts.LocalPort);
        Assert.Equal(19002, opts.LanPortOverride);
        Assert.True(opts.ForceNoLan);
        Assert.True(opts.NoArgus);
        Assert.True(opts.NoWireless);
        Assert.Throws<ArgumentException>(() => AgentRuntimeOptions.Parse(["--bad"]));
        Assert.Throws<ArgumentException>(() => AgentRuntimeOptions.Parse(["--port", "0"]));
    }

    [Theory]
    [InlineData("192.168.1.2", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("fe80::1", false)]
    [InlineData("127.0.0.1", false)]
    public void OnlyPrivateLanAddresses_AreOffered(string address, bool accepted)
    {
        Assert.Equal(accepted, Lan.IsPrivateLanV4(IPAddress.Parse(address)));
    }

    private static DefaultHttpContext Context(int localPort, bool https, string host, string method, string path,
        string? token = null, string origin = "", string? remote = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.LocalPort = localPort;
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote ?? "127.0.0.1");
        ctx.Request.Scheme = https ? "https" : "http";
        ctx.Request.Host = new HostString(host);
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        if (!string.IsNullOrEmpty(token)) ctx.Request.Headers.Authorization = "Bearer " + token;
        if (!string.IsNullOrEmpty(origin)) ctx.Request.Headers.Origin = origin;
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    private static async Task<(bool Next, int Status)> Pass(RequestGate gate, HttpContext ctx)
    {
        var next = false;
        await gate.InvokeAsync(ctx, () => { next = true; return Task.CompletedTask; });
        return (next, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task LocalPort_RequiresLoopbackLocalHost_AndRejectsForeignOrigins()
    {
        using var temp = new TempConfig();
        var store = new ConfigStore(temp.Path);
        var gate = new RequestGate(8765, 8766, store);
        Assert.True((await Pass(gate, Context(8765, false, "127.0.0.1:8765", "GET", "/api/state"))).Next);
        Assert.True((await Pass(gate, Context(8765, false, "localhost:8765", "POST", "/api/pair/start",
            origin: "http://localhost:8765"))).Next);
        Assert.False((await Pass(gate, Context(8765, false, "evil.test:8765", "GET", "/api/state"))).Next);
        Assert.False((await Pass(gate, Context(8765, false, "127.0.0.1:8765", "POST", "/api/lan/rotate",
            origin: "https://evil.test"))).Next);
        Assert.False((await Pass(gate, Context(8765, false, "127.0.0.1:8765", "GET", "/api/state", remote: "192.168.1.5"))).Next);
    }

    [Fact]
    public async Task LanPort_IsHttpsTokenAndAllowlistOnly_ExceptPairClaim()
    {
        using var temp = new TempConfig();
        var store = new ConfigStore(temp.Path);
        var token = store.Get().Lan.Token;
        var gate = new RequestGate(8765, 8766, store);
        Assert.True((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "POST", "/api/pair/claim"))).Next);
        Assert.False((await Pass(gate, Context(8766, false, "192.168.1.10:8766", "POST", "/api/pair/claim"))).Next);
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/state"))).Next);
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/state", "wrong-token"))).Next);
        Assert.True((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/state", token))).Next);
        Assert.True((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/stream", token))).Next);
        Assert.True((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "POST", "/api/run/101", token))).Next);
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "POST", "/api/run/not-a-number", token))).Next);
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/config", token))).Next);
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/state", token, "https://evil.test"))).Next);
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/", token))).Next);
    }

    [Fact]
    public async Task RotatingToken_ClosesTheOldCredentialImmediately()
    {
        using var temp = new TempConfig();
        var store = new ConfigStore(temp.Path);
        var oldToken = store.Get().Lan.Token;
        var gate = new RequestGate(8765, 8766, store);
        Assert.True((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/stream", oldToken))).Next);
        store.RotateToken();
        var newToken = store.Get().Lan.Token;
        Assert.False((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/stream", oldToken))).Next);
        Assert.True((await Pass(gate, Context(8766, true, "192.168.1.10:8766", "GET", "/api/stream", newToken))).Next);
    }

    [Fact]
    public async Task SecurityHeaders_AreSetOnDeniedResponsesToo()
    {
        using var temp = new TempConfig();
        var gate = new RequestGate(8765, null, new ConfigStore(temp.Path));
        var ctx = Context(8766, true, "x", "GET", "/api/state");
        await gate.InvokeAsync(ctx, () => Task.CompletedTask);
        Assert.Equal(403, ctx.Response.StatusCode);
        Assert.Equal("nosniff", ctx.Response.Headers.XContentTypeOptions.ToString());
        Assert.Equal("no-store", ctx.Response.Headers.CacheControl.ToString());
    }
}
