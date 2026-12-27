using System.Text.Json;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class StateTests
{
    private static StateService Build(ArgusReadingsStore store)
    {
        var deck = new ControlDeck(new UnavailableAudioBackend(), new UnavailableWifiBackend(), new UnavailableBluetoothBackend(), new UnavailableSystemPower());
        return new StateService(store, deck, "pc-fingerprint");
    }

    [Fact]
    public void OneFrame_CarriesReadingsAndAllControlsTogether()
    {
        var store = new ArgusReadingsStore();
        Assert.True(store.Publish(Sample.RealShape));
        var frame = Build(store).Build();
        Assert.True(frame.Ts > 0);
        Assert.False(string.IsNullOrWhiteSpace(frame.Host));
        Assert.False(string.IsNullOrWhiteSpace(frame.AgentVersion));
        Assert.Equal("1", frame.CfgVersion);
        Assert.Equal(1, frame.ContractVersion);
        Assert.Equal("pc-fingerprint", frame.PcId);
        Assert.True(frame.Pc.Available);
        Assert.Equal(14, frame.Pc.Cells.Count);
        Assert.False(frame.Audio.Available);
        Assert.False(frame.Wifi.Available);
        Assert.False(frame.Bluetooth.Available);
        var json = JsonSerializer.Serialize(frame, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("ts").GetInt64() > 0);
        Assert.Equal("1", doc.RootElement.GetProperty("cfgVersion").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("contractVersion").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("pc", out _));
        Assert.True(doc.RootElement.TryGetProperty("audio", out _));
        Assert.True(doc.RootElement.TryGetProperty("wifi", out _));
        Assert.True(doc.RootElement.TryGetProperty("bluetooth", out _));
        Assert.False(doc.RootElement.TryGetProperty("update", out _));
        Assert.False(doc.RootElement.TryGetProperty("widgets", out _));
    }

    [Fact]
    public void NoArgusSample_ShowsOnlyMissingPlaceholders()
    {
        var frame = Build(new ArgusReadingsStore()).Build();
        Assert.False(frame.Pc.Available);
        Assert.Null(frame.Pc.SampledAt);
        Assert.Equal(10, frame.Pc.Cells.Count);
        Assert.All(frame.Pc.Cells, c => Assert.Null(c.Value));
    }

    [Fact]
    public void FrameCache_SerializesSseAndStripsOnlySendTimeForDedupe()
    {
        var store = new ArgusReadingsStore();
        Assert.True(store.Publish(Sample.RealShape));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var frames = new StateFrameCache(() => Build(store).Build(), options);
        var signal = StateSignal.Version;
        var (text, content) = frames.GetFrame(0, signal);
        Assert.StartsWith("event: state\ndata: {", text);
        Assert.EndsWith("\n\n", text);
        Assert.Contains("\"ts\":", text);
        Assert.DoesNotContain("\"ts\":", content);
        Assert.Contains("\"cfgVersion\":\"1\"", content);
        var data = content[(content.IndexOf("data: ", StringComparison.Ordinal) + 6)..].TrimEnd('\n');
        Assert.DoesNotContain("\n", data);
    }

    [Fact]
    public void Gate_SuppressesOnlyIdenticalFramesUntilKeepalive()
    {
        var gate = new StateFrameGate(keepaliveMs: 1500);
        Assert.True(gate.ShouldSend("a", 1000));
        Assert.False(gate.ShouldSend("a", 1200));
        Assert.False(gate.ShouldSend("a", 2499));
        Assert.True(gate.ShouldSend("a", 2500));
        Assert.True(gate.ShouldSend("b", 2501));
    }
}
