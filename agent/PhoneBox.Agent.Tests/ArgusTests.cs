using System.Text.Json;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class ArgusTests
{
    [Fact]
    public void RealShape_ExpandsTenPathsToFourteenCells()
    {
        var frame = ArgusReadings.Parse(Sample.RealShape, 7);
        Assert.True(frame.Available);
        Assert.Equal("2026-12-27T22:40:01+08:00", frame.SampledAt);
        Assert.Equal(7, frame.Revision);
        Assert.Equal(14, frame.Cells.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 5, 6, 7, 8, 9, 10 }, frame.Cells.Select(c => c.Id).ToArray());
        Assert.Equal(4.5, frame.Cells.Single(c => c.Id == 1).Value);
        Assert.Equal(36.5, frame.Cells.Single(c => c.Id == 2).Value);
        Assert.Equal(43.9, frame.Cells.Single(c => c.Id == 3).Value);
        Assert.Equal(46.7, frame.Cells.Single(c => c.Id == 4).Value);
        var discrete = frame.Cells.Where(c => c.Instance == "gpu:0").ToArray();
        Assert.Equal(4, discrete.Length);
        Assert.All(discrete, c => Assert.Equal("Discrete GPU", c.Name));
        Assert.Equal(new double?[] { 30.0, 27.9, 41.1, 1796.2 }, discrete.Select(c => c.Value).ToArray());
        var integrated = frame.Cells.Where(c => c.Instance == "gpu:1").ToArray();
        Assert.Equal(4, integrated.Length);
        Assert.Equal(0.5, integrated[3].Value);
        Assert.Equal("WLAN", frame.Cells[12].Name);
        Assert.Equal(2.2, frame.Cells[12].Value);
        Assert.Equal(12.0, frame.Cells[13].Value);
        Assert.Equal(2, frame.Cells.Select(c => c.Instance).Distinct().Count(i => i.StartsWith("gpu:", StringComparison.Ordinal)));
    }

    [Fact]
    public void Null_Missing_AndWrongTypes_AreNull_NotZeroOrOldValues()
    {
        const string text = """
        {
          "sampledAt":"2026-01-02T03:04:05+08:00",
          "cpu":{"usagePercent":null,"packageWatts":"12.5"},
          "memory":{},
          "gpus":[{"name":"G","usagePercent":12.5,"watts":null,"celsius":40.0},{"usagePercent":0}],
          "networkAdapters":[{"name":"N","sendKiBps":3.25,"receiveKiBps":null}]
        }
        """;
        var frame = ArgusReadings.Parse(text, 1);
        Assert.Equal(14, frame.Cells.Count);
        Assert.Null(frame.Cells.Single(c => c.Id == 1).Value);
        Assert.Null(frame.Cells.Single(c => c.Id == 2).Value);
        Assert.Null(frame.Cells.Single(c => c.Id == 3).Value); // missing CPU field
        Assert.Null(frame.Cells.Single(c => c.Id == 4).Value); // missing memory group
        var g0 = frame.Cells.Where(c => c.Instance == "gpu:0").ToArray();
        Assert.Equal(new double?[] { 12.5, null, 40.0, null }, g0.Select(c => c.Value).ToArray());
        var g1 = frame.Cells.Where(c => c.Instance == "gpu:1").ToArray();
        Assert.Equal(0, g1[0].Value); // a real zero is preserved as zero
        Assert.All(g1.Skip(1), c => Assert.Null(c.Value));
        Assert.Equal("", g1[0].Name);
        Assert.Equal(3.25, frame.Cells[12].Value);
        Assert.Null(frame.Cells[13].Value);
    }

    [Fact]
    public void MissingOrEmptyArrays_UsePlaceholdersWithoutInventingInstances()
    {
        const string missing = """{"sampledAt":"t","cpu":{"usagePercent":1},"memory":{"usedPercent":2}}""";
        var absent = ArgusReadings.Parse(missing, 1);
        Assert.Equal(10, absent.Cells.Count);
        Assert.Equal(1, absent.Cells.Single(c => c.Id == 1).Value);
        Assert.All(absent.Cells.Where(c => c.Id >= 5), c => Assert.Null(c.Value));
        Assert.All(absent.Cells.Where(c => c.Id >= 5), c => Assert.Equal("", c.Instance));

        const string empty = """{"sampledAt":"t","cpu":{"usagePercent":1},"memory":{"usedPercent":2},"gpus":[],"networkAdapters":[]}""";
        var none = ArgusReadings.Parse(empty, 1);
        Assert.Equal(new[] { 1, 2, 3, 4 }, none.Cells.Select(c => c.Id).ToArray());
        Assert.Equal(1, none.Cells[0].Value);
        Assert.Null(none.Cells[1].Value);
        Assert.Null(none.Cells[2].Value);
        Assert.Equal(2, none.Cells[3].Value);
    }

    [Fact]
    public void Store_DedupesSampledAt_ClearsOnFailure_AndRecovers()
    {
        var store = new ArgusReadingsStore();
        Assert.False(store.Current.Available);
        Assert.Equal(10, store.Current.Cells.Count);
        Assert.All(store.Current.Cells, c => Assert.Null(c.Value));

        Assert.True(store.Publish(Sample.RealShape));
        Assert.Equal(1, store.Current.Revision);
        Assert.True(store.Current.Available);
        Assert.Equal(14, store.Current.Cells.Count);
        Assert.False(store.Publish(Sample.RealShape));
        Assert.Equal(1, store.Current.Revision);

        Assert.True(store.Publish(Sample.With("\"2026-12-27T22:40:01+08:00\"", "\"2026-12-27T22:40:06+08:00\"")));
        Assert.Equal(2, store.Current.Revision);
        Assert.Equal("2026-12-27T22:40:06+08:00", store.Current.SampledAt);

        Assert.True(store.MarkUnavailable());
        Assert.False(store.Current.Available);
        Assert.Null(store.Current.SampledAt);
        Assert.Equal(10, store.Current.Cells.Count);
        Assert.All(store.Current.Cells, c => Assert.Null(c.Value));
        Assert.False(store.MarkUnavailable());

        Assert.True(store.Publish(Sample.RealShape));
        Assert.Equal(3, store.Current.Revision);
        Assert.True(store.Current.Available);
        Assert.Equal(14, store.Current.Cells.Count);
    }

    [Fact]
    public void MalformedOverview_Throws_AndDoesNotChangeTheStore()
    {
        var store = new ArgusReadingsStore();
        Assert.True(store.Publish(Sample.RealShape));
        Assert.ThrowsAny<JsonException>(() => store.Publish("{"));
        Assert.Throws<FormatException>(() => store.Publish("[]"));
        Assert.Throws<FormatException>(() => store.Publish("""{"cpu":{"usagePercent":1}}"""));
        Assert.True(store.Current.Available);
        Assert.Equal("2026-12-27T22:40:01+08:00", store.Current.SampledAt);
    }

    [Fact]
    public async Task Rpc_UsesInitializeNotificationAndToolsCall()
    {
        var lines = string.Join("\n",
            """{"jsonrpc":"2.0","method":"notifications/message","params":{"level":"info"}}""",
            """{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{}}}}""",
            """{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"{\"sampledAt\":\"t\",\"cpu\":{}}"}],"isError":false}}""") + "\n";
        var output = new StringWriter();
        var rpc = new ArgusRpcClient(new StringReader(lines), output);
        await rpc.InitializeAsync(1000, CancellationToken.None);
        var text = await rpc.GetOverviewAsync(1000, CancellationToken.None);
        Assert.Equal("""{"sampledAt":"t","cpu":{}}""", text);
        var written = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l)).ToArray();
        Assert.Equal(3, written.Length);
        Assert.Equal("initialize", written[0].RootElement.GetProperty("method").GetString());
        Assert.Equal("2025-06-18", written[0].RootElement.GetProperty("params").GetProperty("protocolVersion").GetString());
        Assert.Equal("notifications/initialized", written[1].RootElement.GetProperty("method").GetString());
        Assert.False(written[1].RootElement.TryGetProperty("id", out _));
        Assert.Equal("tools/call", written[2].RootElement.GetProperty("method").GetString());
        Assert.Equal("get_overview", written[2].RootElement.GetProperty("params").GetProperty("name").GetString());
        Assert.Empty(written[2].RootElement.GetProperty("params").GetProperty("arguments").EnumerateObject());
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"result":{"isError":true,"content":[{"type":"text","text":"no access"}]}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"result":{"content":[]}}""")]
    [InlineData("not-json")]
    public async Task Rpc_ProtocolFailures_AreExplicit(string response)
    {
        var rpc = new ArgusRpcClient(new StringReader(response + "\n"), new StringWriter());
        await Assert.ThrowsAsync<ArgusProtocolException>(() => rpc.GetOverviewAsync(1000, CancellationToken.None));
    }

    [Fact]
    public async Task Rpc_ClosedStdoutOrTimeout_IsReportedNotHung()
    {
        var closed = new ArgusRpcClient(new StringReader(""), new StringWriter());
        await Assert.ThrowsAsync<IOException>(() => closed.GetOverviewAsync(1000, CancellationToken.None));
        var silent = new ArgusRpcClient(new SilentReader(), new StringWriter());
        await Assert.ThrowsAsync<TimeoutException>(() => silent.GetOverviewAsync(30, CancellationToken.None));
    }

    private sealed class SilentReader : TextReader
    {
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        }
    }
}
