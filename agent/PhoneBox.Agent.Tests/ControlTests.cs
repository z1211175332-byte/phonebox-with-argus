using Xunit;

namespace PhoneBox.Agent.Tests;

public class ControlTests
{
    private sealed class FakeAudio : IAudioBackend
    {
        public AudioMaster? Master { get; set; } = new(50, false);
        public List<AudioOutput> Outputs { get; } = [new("out-default", "Speakers", 80, false, true), new("out-hdmi", "HDMI", 100, false, false)];
        public List<AudioSession> Sessions { get; set; } = [new("session:player", "Music", 10, 35, false)];
        public int Writes { get; private set; }
        public AudioState ReadState() => new(true, Master, Outputs, Sessions);
        public bool SetMasterVolume(int level) { Writes++; if (Master is null) return false; Master = new(level, level > 0 ? false : Master.Muted); return true; }
        public bool ToggleMasterMute() { Writes++; if (Master is null) return false; Master = Master with { Muted = !Master.Muted }; return true; }
        public bool SetAppVolume(string target, int level)
        {
            Writes++;
            for (var i = 0; i < Sessions.Count; i++) if (Sessions[i].Id == target) { Sessions[i] = Sessions[i] with { Volume = level, Muted = level > 0 ? false : Sessions[i].Muted }; return true; }
            return false;
        }
        public bool ToggleAppMute(string target)
        {
            Writes++;
            for (var i = 0; i < Sessions.Count; i++) if (Sessions[i].Id == target) { Sessions[i] = Sessions[i] with { Muted = !Sessions[i].Muted }; return true; }
            return false;
        }
        public bool SelectOutput(string target)
        {
            Writes++;
            if (!Outputs.Any(o => o.Id == target)) return false;
            for (var i = 0; i < Outputs.Count; i++) Outputs[i] = Outputs[i] with { Default = Outputs[i].Id == target };
            return true;
        }
    }

    private abstract class FakeWireless
    {
        public List<string> Calls { get; } = [];
        public bool Succeeds { get; set; } = true;
        protected ControlResult Result() => Succeeds ? ControlResult.Success() : ControlResult.Fail("operation-failed");
    }
    private sealed class FakeWifi : FakeWireless, IWifiBackend
    {
        public WifiState State { get; set; } = new(true, true, "Home", [new("Home", true), new("Cafe", false)]);
        public WifiState ReadState() => State;
        public Task<ControlResult> EnableAsync(CancellationToken ct) { Calls.Add("wifi-enable"); return Task.FromResult(Result()); }
        public Task<ControlResult> DisableAsync(CancellationToken ct) { Calls.Add("wifi-disable"); return Task.FromResult(Result()); }
        public Task<ControlResult> ConnectAsync(string target, CancellationToken ct) { Calls.Add("wifi-connect:" + target); return Task.FromResult(Result()); }
        public Task<ControlResult> DisconnectAsync(CancellationToken ct) { Calls.Add("wifi-disconnect"); return Task.FromResult(Result()); }
    }
    private sealed class FakeBluetooth : FakeWireless, IBluetoothBackend
    {
        public BluetoothState State { get; set; } = new(true, true, [new("001122334455", "Headphones", true)]);
        public BluetoothState ReadState() => State;
        public Task<ControlResult> EnableAsync(CancellationToken ct) { Calls.Add("bt-enable"); return Task.FromResult(Result()); }
        public Task<ControlResult> DisableAsync(CancellationToken ct) { Calls.Add("bt-disable"); return Task.FromResult(Result()); }
        public Task<ControlResult> ConnectAsync(string target, CancellationToken ct) { Calls.Add("bt-connect:" + target); return Task.FromResult(Result()); }
        public Task<ControlResult> DisconnectAsync(string target, CancellationToken ct) { Calls.Add("bt-disconnect:" + target); return Task.FromResult(Result()); }
    }
    private sealed class FakePower : ISystemPower
    {
        public int Shutdowns { get; private set; }
        public Task<ControlResult> ShutdownAsync(CancellationToken ct) { Shutdowns++; return Task.FromResult(ControlResult.Success()); }
    }

    private static (ControlDeck Deck, FakeAudio Audio, FakeWifi Wifi, FakeBluetooth Bluetooth, FakePower Power) Build()
    {
        var audio = new FakeAudio();
        var wifi = new FakeWifi();
        var bluetooth = new FakeBluetooth();
        var power = new FakePower();
        return (new ControlDeck(audio, wifi, bluetooth, power), audio, wifi, bluetooth, power);
    }

    [Fact]
    public async Task MasterVolume_IsClampedToWholePercent_AndPokesOnSuccess()
    {
        var (deck, audio, _, _, _) = Build();
        var before = StateSignal.Version;
        Assert.True((await deck.ExecuteAsync(ControlContract.MasterVolume, 73, null, CancellationToken.None)).Ok);
        Assert.Equal(73, audio.Master!.Volume);
        Assert.Equal(1, audio.Writes);
        Assert.True(StateSignal.Version > before);
        foreach (var bad in new double?[] { -1, 101, 50.5, null })
        {
            var result = await deck.ExecuteAsync(ControlContract.MasterVolume, bad, null, CancellationToken.None);
            Assert.False(result.Ok);
            Assert.StartsWith("invalid-value", result.Error);
        }
        Assert.Equal(73, audio.Master!.Volume);
    }

    [Fact]
    public async Task VolumeUpDownAndMute_AreBoundedActions()
    {
        var (deck, audio, _, _, _) = Build();
        audio.Master = new(98, true);
        Assert.True((await deck.ExecuteAsync(ControlContract.MasterVolumeUp, null, null, CancellationToken.None)).Ok);
        Assert.Equal(100, audio.Master!.Volume);
        audio.Master = new(3, false);
        Assert.True((await deck.ExecuteAsync(ControlContract.MasterVolumeDown, null, null, CancellationToken.None)).Ok);
        Assert.Equal(0, audio.Master!.Volume);
        Assert.True((await deck.ExecuteAsync(ControlContract.MasterMute, null, null, CancellationToken.None)).Ok);
        Assert.True(audio.Master!.Muted);
    }

    [Fact]
    public async Task AppVolumeAndMute_TargetOnlyAnOpaqueSessionId()
    {
        var (deck, audio, _, _, _) = Build();
        Assert.True((await deck.ExecuteAsync(ControlContract.AppVolume, 42, "session:player", CancellationToken.None)).Ok);
        Assert.Equal(42, audio.Sessions.Single().Volume);
        Assert.True((await deck.ExecuteAsync(ControlContract.AppMute, null, "session:player", CancellationToken.None)).Ok);
        Assert.True(audio.Sessions.Single().Muted);
        var missing = await deck.ExecuteAsync(ControlContract.AppVolume, 42, null, CancellationToken.None);
        Assert.Equal("invalid-value-or-operation-failed", missing.Error);
        var badTarget = await deck.ExecuteAsync(ControlContract.AppVolume, 42, "no-such-session", CancellationToken.None);
        Assert.Equal("invalid-value-or-operation-failed", badTarget.Error);
    }

    [Fact]
    public async Task OutputSelection_ChangesDefaultOnlyToAnExistingDevice()
    {
        var (deck, audio, _, _, _) = Build();
        Assert.True((await deck.ExecuteAsync(ControlContract.OutputSelect, null, "out-hdmi", CancellationToken.None)).Ok);
        Assert.Equal("out-hdmi", audio.Outputs.Single(o => o.Default).Id);
        var missing = await deck.ExecuteAsync(ControlContract.OutputSelect, null, "not-a-device", CancellationToken.None);
        Assert.Equal("invalid-target-or-operation-failed", missing.Error);
        Assert.False((await deck.ExecuteAsync(ControlContract.OutputSelect, null, new string('x', 1025), CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task WifiAndBluetooth_UseTheirNumericActionsAndCarryOnlyTarget()
    {
        var (deck, _, wifi, bluetooth, _) = Build();
        Assert.True((await deck.ExecuteAsync(ControlContract.WifiEnable, null, null, CancellationToken.None)).Ok);
        Assert.True((await deck.ExecuteAsync(ControlContract.WifiDisable, null, null, CancellationToken.None)).Ok);
        Assert.True((await deck.ExecuteAsync(ControlContract.WifiConnect, null, "Home", CancellationToken.None)).Ok);
        Assert.True((await deck.ExecuteAsync(ControlContract.WifiDisconnect, null, null, CancellationToken.None)).Ok);
        Assert.Equal(new[] { "wifi-enable", "wifi-disable", "wifi-connect:Home", "wifi-disconnect" }, wifi.Calls);

        Assert.True((await deck.ExecuteAsync(ControlContract.BluetoothEnable, null, null, CancellationToken.None)).Ok);
        Assert.True((await deck.ExecuteAsync(ControlContract.BluetoothDisable, null, null, CancellationToken.None)).Ok);
        Assert.True((await deck.ExecuteAsync(ControlContract.BluetoothConnect, null, "001122334455", CancellationToken.None)).Ok);
        Assert.True((await deck.ExecuteAsync(ControlContract.BluetoothDisconnect, null, "001122334455", CancellationToken.None)).Ok);
        Assert.Equal(new[] { "bt-enable", "bt-disable", "bt-connect:001122334455", "bt-disconnect:001122334455" }, bluetooth.Calls);
        Assert.Equal("invalid-target", (await deck.ExecuteAsync(ControlContract.BluetoothConnect, null, "", CancellationToken.None)).Error);
    }

    [Fact]
    public async Task UnknownIds_NeverReachBackends_AndShutdownIsOneFixedAction()
    {
        var (deck, audio, wifi, bluetooth, power) = Build();
        foreach (var id in new[] { 0, 999, -1, 10000 })
        {
            var result = await deck.ExecuteAsync(id, 100, "whatever", CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Equal("unknown-id", result.Error);
        }
        Assert.Equal(0, audio.Writes);
        Assert.Empty(wifi.Calls);
        Assert.Empty(bluetooth.Calls);
        Assert.Equal(0, power.Shutdowns);
        var before = StateSignal.Version;
        Assert.True((await deck.ExecuteAsync(ControlContract.SystemShutdown, null, null, CancellationToken.None)).Ok);
        Assert.Equal(1, power.Shutdowns);
        Assert.True(StateSignal.Version > before);
    }

    [Fact]
    public async Task FailedWirelessOperations_DoNotClaimSuccessOrPoke()
    {
        var (deck, _, wifi, _, _) = Build();
        wifi.Succeeds = false;
        var before = StateSignal.Version;
        var result = await deck.ExecuteAsync(ControlContract.WifiDisable, null, null, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal("operation-failed", result.Error);
        Assert.Equal(before, StateSignal.Version);
    }

    [Fact]
    public void Signal_NotifiesSubscribersAndIncrementsVersion()
    {
        var calls = 0;
        void Handler() => calls++;
        StateSignal.Changed += Handler;
        try
        {
            var before = StateSignal.Version;
            StateSignal.Poke();
            Assert.Equal(before + 1, StateSignal.Version);
            Assert.Equal(1, calls);
        }
        finally { StateSignal.Changed -= Handler; }
    }
}
