using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace PhoneBox.Agent;

// AudioSnapshot is the compact state passed around by the retained AudioControl and the new state frame.
public sealed record AudioSnapshot(int Volume, bool Muted);
public sealed record AudioMaster(int Volume, bool Muted);
public sealed record AudioOutput(string Id, string Name, int Volume, bool Muted, bool Default);
public sealed record AudioSession(string Id, string Name, int Pid, int Volume, bool Muted);
public sealed record AudioState(bool Available, AudioMaster? Master, IReadOnlyList<AudioOutput> Outputs,
    IReadOnlyList<AudioSession> Sessions, string? Error = null);

internal interface IAudioBackend
{
    AudioState ReadState();
    bool SetMasterVolume(int level);
    bool ToggleMasterMute();
    bool SetAppVolume(string target, int level);
    bool ToggleAppMute(string target);
    bool SelectOutput(string target);
}

internal sealed class UnavailableAudioBackend : IAudioBackend
{
    public AudioState ReadState() => new(false, null, [], [], "audio-unavailable");
    public bool SetMasterVolume(int level) => false;
    public bool ToggleMasterMute() => false;
    public bool SetAppVolume(string target, int level) => false;
    public bool ToggleAppMute(string target) => false;
    public bool SelectOutput(string target) => false;
}

/// <summary>Windows Core Audio: the retained AudioControl for the default endpoint, NAudio for outputs and mixer sessions.</summary>
internal sealed class WindowsAudioBackend : IAudioBackend
{
    private readonly AudioControl _master = new();
    private readonly Lock _gate = new();

    public AudioState ReadState()
    {
        lock (_gate)
        {
            try
            {
                var outputs = new List<AudioOutput>();
                var sessions = new List<AudioSession>();
                string? defaultId = null;
                using var enumerator = new MMDeviceEnumerator();
                try
                {
                    using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    defaultId = defaultDevice.ID;
                }
                catch (COMException) { /* no active render endpoint */ }
                using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var device in devices)
                {
                    using (device)
                    {
                        try
                        {
                            var endpoint = device.AudioEndpointVolume;
                            outputs.Add(new AudioOutput(device.ID, device.FriendlyName,
                                (int)Math.Round(endpoint.MasterVolumeLevelScalar * 100), endpoint.Mute, device.ID == defaultId));
                            var list = device.AudioSessionManager.Sessions;
                            for (var i = 0; i < list.Count; i++)
                            {
                                using var session = list[i];
                                try
                                {
                                    if (session.State != AudioSessionState.AudioSessionStateActive) continue;
                                    var pid = (int)session.GetProcessID;
                                    var name = FriendlySessionName(pid, session.DisplayName);
                                    sessions.Add(new AudioSession(session.GetSessionInstanceIdentifier, name, pid,
                                        (int)Math.Round(session.SimpleAudioVolume.Volume * 100), session.SimpleAudioVolume.Mute));
                                }
                                catch (COMException) { /* a session can disappear during enumeration */ }
                            }
                        }
                        catch { /* a device can disappear or a third-party driver can throw non-COM exceptions */ }
                    }
                }
                var snapshot = _master.Snapshot();
                var master = snapshot is null ? null : new AudioMaster(snapshot.Volume, snapshot.Muted);
                return new AudioState(true, master, outputs, sessions);
            }
            catch
            {
                return new AudioState(false, null, [], [], "audio-unavailable");
            }
        }
    }

    private static string FriendlySessionName(int pid, string? displayName)
    {
        if (pid == 0) return "系统声音";
        if (!string.IsNullOrWhiteSpace(displayName) && !displayName.StartsWith('@')) return displayName.Trim();
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch { return "应用"; }
    }

    public bool SetMasterVolume(int level)
    {
        if (level is < 0 or > 100) return false;
        lock (_gate) return _master.SetVolume(level);
    }

    public bool ToggleMasterMute()
    {
        lock (_gate) return _master.ToggleMute();
    }

    public bool SetAppVolume(string target, int level)
    {
        if (level is < 0 or > 100 || !ValidTarget(target)) return false;
        lock (_gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                for (var d = 0; d < devices.Count; d++)
                using (var device = devices[d])
                {
                    var list = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < list.Count; i++)
                    using (var session = list[i])
                    {
                        try
                        {
                            if (session.GetSessionInstanceIdentifier != target) continue;
                            session.SimpleAudioVolume.Volume = level / 100f;
                            if (level > 0) session.SimpleAudioVolume.Mute = false;
                            return true;
                        }
                        catch (COMException) { }
                    }
                }
            }
            catch { }
            return false;
        }
    }

    public bool ToggleAppMute(string target)
    {
        if (!ValidTarget(target)) return false;
        lock (_gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                for (var d = 0; d < devices.Count; d++)
                using (var device = devices[d])
                {
                    var list = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < list.Count; i++)
                    using (var session = list[i])
                    {
                        try
                        {
                            if (session.GetSessionInstanceIdentifier != target) continue;
                            session.SimpleAudioVolume.Mute = !session.SimpleAudioVolume.Mute;
                            return true;
                        }
                        catch (COMException) { }
                    }
                }
            }
            catch { }
            return false;
        }
    }

    private static bool ValidTarget(string? target) => !string.IsNullOrWhiteSpace(target) && target.Length <= 1024;

    public bool SelectOutput(string target)
    {
        if (!ValidTarget(target)) return false;
        lock (_gate)
        {
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                using (var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    var found = false;
                    for (var i = 0; i < devices.Count; i++)
                    using (var device = devices[i]) if (device.ID == target) { found = true; break; }
                    if (!found) return false;
                }
                var policy = (IPolicyConfig)new PolicyConfig();
                try
                {
                    for (var role = 0; role < 3; role++) Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(target, role));
                }
                finally { Marshal.ReleaseComObject(policy); }
                using var verify = new MMDeviceEnumerator();
                using var selected = verify.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return selected.ID == target;
            }
            catch { return false; }
        }
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfig;

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
