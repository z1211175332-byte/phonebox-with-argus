using System.Runtime.InteropServices;
using Windows.Devices.Radios;

namespace PhoneBox.Agent;

/// <summary>
/// Native Windows WLAN control (wlanapi.dll). It only reads saved profiles and the active connection until the user
/// invokes a numbered control action. No scan or new-network credentials are created here.
/// This backend is deliberately not exercised against the development machine's live network; see docs/TESTING.md.
/// </summary>
internal sealed class WindowsWifiBackend : IWifiBackend, IDisposable
{
    private readonly Lock _gate = new();
    private IntPtr _handle;
    private bool _opened;

    // wlan_intf_opcode values from wlanapi.h.
    private const int OpcodeRadioState = 4;
    private const int OpcodeCurrentConnection = 7;
    private const uint ClientVersion = 2;
    private const int RadioStateOff = 2;
    private const int Dot11BssTypeInfrastructure = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanInterfaceInfo
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        public uint State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanProfileInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlanPhyRadioState
    {
        public uint PhyIndex;
        public uint SoftwareRadioState;
        public uint HardwareRadioState;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanConnectionParameters
    {
        public int Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid;
        public IntPtr BssidList;
        public int BssType;
        public uint Flags;
    }

    private sealed record Interface(Guid Id, string Description);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opcode, IntPtr reserved,
        out uint dataSize, out IntPtr data, out int opcodeValueType);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanSetInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opcode, uint dataSize, IntPtr data, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanGetProfileList(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr reserved, out IntPtr profileList);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanConnect(IntPtr clientHandle, ref Guid interfaceGuid, ref WlanConnectionParameters parameters, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanDisconnect(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr reserved);

    private TResult WithHandle<TResult>(Func<IntPtr, TResult> work, TResult unavailable)
    {
        lock (_gate)
        {
            if (!OperatingSystem.IsWindows()) return unavailable;
            try
            {
                if (!_opened)
                {
                    var opened = WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out _handle);
                    if (opened != 0) return unavailable;
                    _opened = true;
                }
                return work(_handle);
            }
            catch { return unavailable; }
        }
    }

    private static List<Interface> Interfaces(IntPtr handle)
    {
        var result = new List<Interface>();
        if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) != 0 || list == IntPtr.Zero) return result;
        try
        {
            var count = Marshal.ReadInt32(list, 0);
            var stride = Marshal.SizeOf<WlanInterfaceInfo>();
            for (var i = 0; i < count && i < 64; i++)
            {
                var item = Marshal.PtrToStructure<WlanInterfaceInfo>(IntPtr.Add(list, 8 + i * stride));
                result.Add(new Interface(item.InterfaceGuid, item.Description ?? "WiFi"));
            }
        }
        finally { WlanFreeMemory(list); }
        return result;
    }

    private static List<WlanPhyRadioState> RadioStates(IntPtr handle, Guid interfaceId)
    {
        var result = new List<WlanPhyRadioState>();
        if (WlanQueryInterface(handle, ref interfaceId, OpcodeRadioState, IntPtr.Zero, out var size, out var data, out _) != 0 || data == IntPtr.Zero) return result;
        try
        {
            var count = Marshal.ReadInt32(data, 0);
            var stride = Marshal.SizeOf<WlanPhyRadioState>();
            if (size < 4 || count is < 0 or > 64 || size < 4 + count * stride) return result;
            for (var i = 0; i < count; i++) result.Add(Marshal.PtrToStructure<WlanPhyRadioState>(IntPtr.Add(data, 4 + i * stride)));
        }
        finally { WlanFreeMemory(data); }
        return result;
    }

    private static bool? RadioOn(IntPtr handle, IEnumerable<Interface> interfaces)
    {
        bool? on = null;
        foreach (var iface in interfaces)
        {
            var phys = RadioStates(handle, iface.Id);
            if (phys.Count == 0) continue;
            // Radio is on on a PHY only when both its software and hardware switches are on.
            var ifaceOn = phys.Any(p => p.SoftwareRadioState == 1 && p.HardwareRadioState != RadioStateOff);
            on = (on ?? false) || ifaceOn;
        }
        return on;
    }

    private static string? CurrentProfile(IntPtr handle, Guid interfaceId)
    {
        if (WlanQueryInterface(handle, ref interfaceId, OpcodeCurrentConnection, IntPtr.Zero, out var size, out var data, out _) != 0 || data == IntPtr.Zero) return null;
        try
        {
            if (size < 12) return null;
            // WLAN_CONNECTION_ATTRIBUTES starts with isState, wlanConnectionMode, then WCHAR strProfileName[256].
            if (Marshal.ReadInt32(data, 0) != 1) return null; // wlan_interface_state_connected
            var name = Marshal.PtrToStringUni(IntPtr.Add(data, 8)) ?? "";
            return name.Length == 0 ? null : name;
        }
        finally { WlanFreeMemory(data); }
    }

    private static List<string> SavedProfiles(IntPtr handle, Guid interfaceId)
    {
        var names = new List<string>();
        if (WlanGetProfileList(handle, ref interfaceId, IntPtr.Zero, out var list) != 0 || list == IntPtr.Zero) return names;
        try
        {
            var count = Marshal.ReadInt32(list, 0);
            var stride = Marshal.SizeOf<WlanProfileInfo>();
            for (var i = 0; i < count && i < 1024; i++)
            {
                var item = Marshal.PtrToStructure<WlanProfileInfo>(IntPtr.Add(list, 8 + i * stride));
                if (!string.IsNullOrWhiteSpace(item.Name) && !names.Contains(item.Name)) names.Add(item.Name);
            }
        }
        finally { WlanFreeMemory(list); }
        return names;
    }

    public WifiState ReadState()
    {
        var unavailable = new WifiState(false, null, null, [], "wifi-unavailable");
        return WithHandle(handle =>
        {
            var interfaces = Interfaces(handle);
            if (interfaces.Count == 0) return unavailable;
            string? current = null;
            foreach (var iface in interfaces) current ??= CurrentProfile(handle, iface.Id);
            var names = SavedProfiles(handle, interfaces[0].Id);
            foreach (var iface in interfaces.Skip(1)) foreach (var name in SavedProfiles(handle, iface.Id)) if (!names.Contains(name)) names.Add(name);
            var networks = names.OrderBy(n => n.Equals(current, StringComparison.Ordinal) ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => new WifiNetwork(n, n.Equals(current, StringComparison.Ordinal))).ToList();
            return new WifiState(true, RadioOn(handle, interfaces), current, networks);
        }, unavailable);
    }

    private Task<ControlResult> Run(Func<IntPtr, bool> work, string failure) => Task.FromResult(
        WithHandle(handle => work(handle) ? ControlResult.Success() : ControlResult.Fail(failure), ControlResult.Fail("unsupported")));

    public Task<ControlResult> EnableAsync(CancellationToken ct) => SetRadioAsync(true, ct);
    public Task<ControlResult> DisableAsync(CancellationToken ct) => SetRadioAsync(false, ct);

    private Task<ControlResult> SetRadioAsync(bool on, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<ControlResult>(ct);
        return Run(handle =>
        {
            var any = false;
            foreach (var iface in Interfaces(handle))
            {
                var interfaceId = iface.Id;
                var phys = RadioStates(handle, iface.Id);
                for (var i = 0; i < phys.Count; i++)
                {
                    var desired = new WlanPhyRadioState { PhyIndex = phys[i].PhyIndex, SoftwareRadioState = on ? 1u : 2u, HardwareRadioState = 0 };
                    var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<WlanPhyRadioState>());
                    try
                    {
                        Marshal.StructureToPtr(desired, buffer, false);
                        if (WlanSetInterface(handle, ref interfaceId, OpcodeRadioState, (uint)Marshal.SizeOf<WlanPhyRadioState>(), buffer, IntPtr.Zero) == 0) any = true;
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
            }
            return any;
        }, "operation-failed");
    }

    public Task<ControlResult> ConnectAsync(string target, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<ControlResult>(ct);
        return Run(handle =>
        {
            foreach (var iface in Interfaces(handle))
            {
                var interfaceId = iface.Id;
                if (!SavedProfiles(handle, iface.Id).Contains(target, StringComparer.Ordinal)) continue;
                var parameters = new WlanConnectionParameters
                {
                    Mode = 0, Profile = target, Ssid = IntPtr.Zero, BssidList = IntPtr.Zero,
                    BssType = Dot11BssTypeInfrastructure, Flags = 0,
                };
                if (WlanConnect(handle, ref interfaceId, ref parameters, IntPtr.Zero) == 0) return true;
            }
            return false;
        }, "invalid-target-or-operation-failed");
    }

    public Task<ControlResult> DisconnectAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<ControlResult>(ct);
        return Run(handle =>
        {
            foreach (var iface in Interfaces(handle))
            {
                var interfaceId = iface.Id;
                if (WlanDisconnect(handle, ref interfaceId, IntPtr.Zero) == 0) return true;
            }
            return false;
        }, "operation-failed");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_opened) { try { WlanCloseHandle(_handle, IntPtr.Zero); } catch { } _opened = false; }
        }
    }
}

/// <summary>
/// Windows radio switch and paired-device list. Classic connect/disconnect enables/disables the services Windows
/// installed for that paired device through BluetoothSetServiceState. This is best-effort OEM-independent Bluetooth
/// behaviour and must be verified on the target machine (never against the machine running the tests).
/// </summary>
internal sealed class WindowsBluetoothBackend : IBluetoothBackend
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothAddress { public ulong Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBluetoothDeviceInfo
    {
        public int Size;
        public BluetoothAddress Address;
        public uint ClassOfDevice;
        public int Connected;
        public int Remembered;
        public int Authenticated;
        public SystemTime LastSeen;
        public SystemTime LastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothDeviceSearchParams
    {
        public int Size;
        public int ReturnAuthenticated;
        public int ReturnRemembered;
        public int ReturnUnknown;
        public int ReturnConnected;
        public int IssueInquiry;
        public byte TimeoutMultiplier;
        public IntPtr Radio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothFindRadioParams { public uint Size; }

    private const uint ServiceEnable = 0x00000001;
    private const uint ServiceDisable = 0x00000000;

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BluetoothFindRadioParams parameters, out IntPtr radio);
    [DllImport("bthprops.cpl")]
    private static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BluetoothDeviceSearchParams parameters, ref NativeBluetoothDeviceInfo device);
    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode)]
    private static extern bool BluetoothFindNextDevice(IntPtr find, ref NativeBluetoothDeviceInfo device);
    [DllImport("bthprops.cpl")]
    private static extern bool BluetoothFindDeviceClose(IntPtr find);
    [DllImport("bthprops.cpl")]
    private static extern uint BluetoothEnumerateInstalledServices(IntPtr radio, ref NativeBluetoothDeviceInfo device, ref uint count, IntPtr services);
    [DllImport("bthprops.cpl")]
    private static extern uint BluetoothSetServiceState(IntPtr radio, ref NativeBluetoothDeviceInfo device, ref Guid service, uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static async Task<Radio?> FindRadioAsync()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var radios = await Radio.GetRadiosAsync();
            return radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
        }
        catch { return null; }
    }

    private static bool? Enabled(Radio? radio) => radio is null ? null : radio.State switch
    {
        RadioState.On => true, RadioState.Off or RadioState.Disabled => false, _ => null,
    };

    public BluetoothState ReadState()
    {
        if (!OperatingSystem.IsWindows()) return new(false, null, [], "bluetooth-unavailable");
        try
        {
            var radio = Task.Run(FindRadioAsync).GetAwaiter().GetResult();
            if (radio is null) return new(false, null, [], "bluetooth-unavailable");
            var devices = new List<NativeBluetoothDeviceInfo>();
            EnumeratePaired((info, _) =>
            {
                var name = info.Name ?? "";
                if (name.Length == 0) return true;
                devices.Add(info);
                return true;
            }, out _);
            var list = devices.Select(d => new BluetoothDeviceInfo(Id(d.Address), d.Name, d.Connected != 0)).ToList();
            return new BluetoothState(true, Enabled(radio), list);
        }
        catch { return new(false, null, [], "bluetooth-unavailable"); }
    }

    private static string Id(BluetoothAddress address) => address.Value.ToString("x12");

    private static bool EnumeratePaired(Func<NativeBluetoothDeviceInfo, IntPtr, bool> each, out IntPtr radio)
    {
        radio = IntPtr.Zero;
        var radioParams = new BluetoothFindRadioParams { Size = (uint)Marshal.SizeOf<BluetoothFindRadioParams>() };
        var radioFind = BluetoothFindFirstRadio(ref radioParams, out radio);
        if (radioFind == IntPtr.Zero) return false;
        try
        {
            var search = new BluetoothDeviceSearchParams
            {
                Size = Marshal.SizeOf<BluetoothDeviceSearchParams>(), ReturnAuthenticated = 1, ReturnRemembered = 1,
                ReturnUnknown = 0, ReturnConnected = 1, IssueInquiry = 0, Radio = radio,
            };
            var info = new NativeBluetoothDeviceInfo { Name = "", Size = Marshal.SizeOf<NativeBluetoothDeviceInfo>() };
            var find = BluetoothFindFirstDevice(ref search, ref info);
            if (find == IntPtr.Zero) return false;
            try
            {
                do
                {
                    if (!each(info, radio)) break;
                } while (BluetoothFindNextDevice(find, ref info));
            }
            finally { BluetoothFindDeviceClose(find); }
            return true;
        }
        finally
        {
            if (radio != IntPtr.Zero) CloseHandle(radio);
            BluetoothFindRadioClose(radioFind);
        }
    }

    public async Task<ControlResult> EnableAsync(CancellationToken ct) => await SetRadio(true);
    public async Task<ControlResult> DisableAsync(CancellationToken ct) => await SetRadio(false);

    private static async Task<ControlResult> SetRadio(bool on)
    {
        if (!OperatingSystem.IsWindows()) return ControlResult.Fail("unsupported");
        try
        {
            var radio = await FindRadioAsync();
            if (radio is null) return ControlResult.Fail("unsupported");
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) return ControlResult.Fail("operation-failed");
            var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
            return result == RadioAccessStatus.Allowed ? ControlResult.Success() : ControlResult.Fail("operation-failed");
        }
        catch { return ControlResult.Fail("operation-failed"); }
    }

    private static Task<ControlResult> SetServicesAsync(string target, bool enable, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<ControlResult>(ct);
        if (!OperatingSystem.IsWindows()) return Task.FromResult(ControlResult.Fail("unsupported"));
        try
        {
            var found = false;
            var any = false;
            EnumeratePaired((device, radio) =>
            {
                if (!string.Equals(Id(device.Address), target, StringComparison.OrdinalIgnoreCase)) return true;
                found = true;
                uint count = 0;
                // First ask how many installed service GUIDs this paired device has, then allocate exactly that many.
                var probe = BluetoothEnumerateInstalledServices(radio, ref device, ref count, IntPtr.Zero);
                if ((probe != 0 && count == 0) || count is 0 or > 256) return false;
                var buffer = Marshal.AllocHGlobal((int)count * 16);
                try
                {
                    var rc = BluetoothEnumerateInstalledServices(radio, ref device, ref count, buffer);
                    if (rc != 0) return false;
                    for (var i = 0; i < count; i++)
                    {
                        var guid = Marshal.PtrToStructure<Guid>(IntPtr.Add(buffer, i * 16));
                        var state = BluetoothSetServiceState(radio, ref device, ref guid, enable ? ServiceEnable : ServiceDisable);
                        // ERROR_SUCCESS; E_INVALIDARG also means the requested state already held.
                        if (state == 0 || state == 0x80070057) any = true;
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
                return false;
            }, out _);
            return Task.FromResult(found && any ? ControlResult.Success() : ControlResult.Fail(found ? "operation-failed" : "invalid-target"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            return Task.FromResult(ControlResult.Fail("unsupported"));
        }
    }

    public Task<ControlResult> ConnectAsync(string target, CancellationToken ct) => SetServicesAsync(target, true, ct);
    public Task<ControlResult> DisconnectAsync(string target, CancellationToken ct) => SetServicesAsync(target, false, ct);
}
