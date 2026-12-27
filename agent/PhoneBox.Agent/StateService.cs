using System.Reflection;

namespace PhoneBox.Agent;

/// <summary>The complete live frame. ts is deliberately the first serialized property for StateFrameCache's dedupe.</summary>
public sealed record StateFrame(
    long Ts,
    string Host,
    string AgentVersion,
    string CfgVersion,
    int ContractVersion,
    string PcId,
    PcFrame Pc,
    AudioState Audio,
    WifiState Wifi,
    BluetoothState Bluetooth);

internal sealed class StateService(ArgusReadingsStore readings, ControlDeck deck, string pcId)
{
    public static string Version { get; } = typeof(StateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(StateService).Assembly.GetName().Version?.ToString(3) ?? "0.14.0";

    public StateFrame Build()
    {
        var unavailableAudio = new AudioState(false, null, [], [], "audio-unavailable");
        var unavailableWifi = new WifiState(false, null, null, [], "wifi-unavailable");
        var unavailableBluetooth = new BluetoothState(false, null, [], "bluetooth-unavailable");
        // These reads can call into hardware or wait on a driver lock. StateParts keeps one stuck part out of later frames.
        var pc = StateParts.Read("pc", () => readings.Current) ?? PcFrame.Unavailable(readings.Current.Revision);
        var audio = StateParts.Read("audio", deck.AudioState) ?? unavailableAudio;
        var wifi = StateParts.Read("wifi", deck.WifiState) ?? unavailableWifi;
        var bluetooth = StateParts.Read("bluetooth", deck.BluetoothState) ?? unavailableBluetooth;
        return new StateFrame(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Environment.MachineName,
            Version,
            ControlContract.CfgVersion,
            ControlContract.Version,
            pcId,
            pc, audio, wifi, bluetooth);
    }
}
