using System.Diagnostics;

namespace PhoneBox.Agent;

public sealed record ControlResult(bool Ok, string? Error = null)
{
    public static ControlResult Success() => new(true);
    public static ControlResult Fail(string error) => new(false, error);
}

public sealed record WifiNetwork(string Name, bool Connected);
public sealed record WifiState(bool Available, bool? Enabled, string? Current, IReadOnlyList<WifiNetwork> Networks, string? Error = null);
public sealed record BluetoothDeviceInfo(string Id, string Name, bool Connected);
public sealed record BluetoothState(bool Available, bool? Enabled, IReadOnlyList<BluetoothDeviceInfo> Devices, string? Error = null);

internal interface IWifiBackend
{
    WifiState ReadState();
    Task<ControlResult> EnableAsync(CancellationToken ct);
    Task<ControlResult> DisableAsync(CancellationToken ct);
    Task<ControlResult> ConnectAsync(string target, CancellationToken ct);
    Task<ControlResult> DisconnectAsync(CancellationToken ct);
}

internal interface IBluetoothBackend
{
    BluetoothState ReadState();
    Task<ControlResult> EnableAsync(CancellationToken ct);
    Task<ControlResult> DisableAsync(CancellationToken ct);
    Task<ControlResult> ConnectAsync(string target, CancellationToken ct);
    Task<ControlResult> DisconnectAsync(string target, CancellationToken ct);
}

/// <summary>Only the named power action exists. There is no command string, shell, or generic action endpoint.</summary>
internal interface ISystemPower
{
    Task<ControlResult> ShutdownAsync(CancellationToken ct);
}

internal sealed class WindowsSystemPower : ISystemPower
{
    public Task<ControlResult> ShutdownAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(ControlResult.Fail("unsupported"));
        try
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
            };
            info.ArgumentList.Add("/s");
            info.ArgumentList.Add("/t");
            info.ArgumentList.Add("5");
            using var process = Process.Start(info);
            return Task.FromResult(process is null ? ControlResult.Fail("shutdown-failed") : ControlResult.Success());
        }
        catch { return Task.FromResult(ControlResult.Fail("shutdown-failed")); }
    }
}

internal sealed class UnavailableWifiBackend : IWifiBackend
{
    public WifiState ReadState() => new(false, null, null, [], "wifi-unavailable");
    public Task<ControlResult> EnableAsync(CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
    public Task<ControlResult> DisableAsync(CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
    public Task<ControlResult> ConnectAsync(string target, CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
    public Task<ControlResult> DisconnectAsync(CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
}

internal sealed class UnavailableBluetoothBackend : IBluetoothBackend
{
    public BluetoothState ReadState() => new(false, null, [], "bluetooth-unavailable");
    public Task<ControlResult> EnableAsync(CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
    public Task<ControlResult> DisableAsync(CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
    public Task<ControlResult> ConnectAsync(string target, CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
    public Task<ControlResult> DisconnectAsync(string target, CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
}

internal sealed class UnavailableSystemPower : ISystemPower
{
    public Task<ControlResult> ShutdownAsync(CancellationToken ct) => Task.FromResult(ControlResult.Fail("unsupported"));
}

/// <summary>Maps a numeric contract id to one local operation. Inputs are values or opaque list item ids, never commands.</summary>
internal sealed class ControlDeck(IAudioBackend audio, IWifiBackend wifi, IBluetoothBackend bluetooth, ISystemPower power)
{
    public AudioState AudioState() => audio.ReadState();
    public WifiState WifiState() => wifi.ReadState();
    public BluetoothState BluetoothState() => bluetooth.ReadState();

    public async Task<ControlResult> ExecuteAsync(int id, double? value, string? target, CancellationToken ct)
    {
        ControlResult result;
        switch (id)
        {
            case ControlContract.MasterVolume:
                result = Whole(value, 0, 100) is { } volume && audio.SetMasterVolume(volume)
                    ? ControlResult.Success() : ControlResult.Fail("invalid-value-or-operation-failed");
                break;
            case ControlContract.MasterMute:
                result = audio.ToggleMasterMute() ? ControlResult.Success() : ControlResult.Fail("operation-failed");
                break;
            case ControlContract.MasterVolumeUp:
            {
                var now = audio.ReadState().Master;
                result = now is not null && audio.SetMasterVolume(Math.Min(100, now.Volume + 5))
                    ? ControlResult.Success() : ControlResult.Fail("operation-failed");
                break;
            }
            case ControlContract.MasterVolumeDown:
            {
                var now = audio.ReadState().Master;
                result = now is not null && audio.SetMasterVolume(Math.Max(0, now.Volume - 5))
                    ? ControlResult.Success() : ControlResult.Fail("operation-failed");
                break;
            }
            case ControlContract.AppVolume:
                result = Target(target, 1024) is { } session && Whole(value, 0, 100) is { } appVolume
                    && audio.SetAppVolume(session, appVolume)
                    ? ControlResult.Success() : ControlResult.Fail("invalid-value-or-operation-failed");
                break;
            case ControlContract.AppMute:
                result = Target(target, 1024) is { } muteSession && audio.ToggleAppMute(muteSession)
                    ? ControlResult.Success() : ControlResult.Fail("invalid-target-or-operation-failed");
                break;
            case ControlContract.OutputSelect:
                result = Target(target, 1024) is { } output && audio.SelectOutput(output)
                    ? ControlResult.Success() : ControlResult.Fail("invalid-target-or-operation-failed");
                break;
            case ControlContract.WifiEnable:
                result = await wifi.EnableAsync(ct);
                break;
            case ControlContract.WifiDisable:
                result = await wifi.DisableAsync(ct);
                break;
            case ControlContract.WifiConnect:
                result = Target(target, 256) is { } network ? await wifi.ConnectAsync(network, ct) : ControlResult.Fail("invalid-target");
                break;
            case ControlContract.WifiDisconnect:
                result = await wifi.DisconnectAsync(ct);
                break;
            case ControlContract.BluetoothEnable:
                result = await bluetooth.EnableAsync(ct);
                break;
            case ControlContract.BluetoothDisable:
                result = await bluetooth.DisableAsync(ct);
                break;
            case ControlContract.BluetoothConnect:
                result = Target(target, 1024) is { } device ? await bluetooth.ConnectAsync(device, ct) : ControlResult.Fail("invalid-target");
                break;
            case ControlContract.BluetoothDisconnect:
                result = Target(target, 1024) is { } offDevice ? await bluetooth.DisconnectAsync(offDevice, ct) : ControlResult.Fail("invalid-target");
                break;
            case ControlContract.SystemShutdown:
                result = await power.ShutdownAsync(ct);
                break;
            default:
                result = ControlResult.Fail("unknown-id");
                break;
        }
        if (result.Ok) StateSignal.Poke();
        return result;
    }

    private static int? Whole(double? value, int min, int max) =>
        value is { } number && double.IsFinite(number) && number == Math.Floor(number) && number >= min && number <= max ? (int)number : null;

    private static string? Target(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length is > 0 && trimmed.Length <= max && !trimmed.Any(char.IsControl) ? trimmed : null;
    }
}
