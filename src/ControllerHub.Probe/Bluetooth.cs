using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ControllerHub.Probe;

[StructLayout(LayoutKind.Sequential)]
struct SystemTime { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Ms; }

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct BtDevice
{
    public uint Size;
    public ulong Address;
    public uint ClassOfDevice;
    public int Connected, Remembered, Authenticated;
    public SystemTime LastSeen, LastUsed;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;

    public static BtDevice Create(ulong address = 0) =>
        new() { Size = (uint)Marshal.SizeOf<BtDevice>(), Address = address, Name = "" };
}

/// <summary>Win32 classic Bluetooth. Every action is limited to known controller names.</summary>
sealed class Bluetooth : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct FindRadioParams { public uint Size; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RadioInfo
    {
        public uint Size;
        public ulong Address;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        public uint ClassOfDevice;
        public ushort Subversion, Manufacturer;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SearchParams
    {
        public uint Size;
        public int Authenticated, Remembered, Unknown, Connected, Inquiry;
        public byte TimeoutMultiplier;
        public IntPtr Radio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AuthCallbackParams
    {
        public BtDevice Device;
        public int Method, IoCapability, Requirements;
        public uint NumericValue;
    }

    // Address(8) method(4) union(32, at offset 12) negativeResponse(1, at offset 44)
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    unsafe struct AuthResponse
    {
        [FieldOffset(0)] public ulong Address;
        [FieldOffset(8)] public int Method;
        [FieldOffset(12)] public fixed byte Pin[16];
        [FieldOffset(28)] public byte PinLength;
        [FieldOffset(12)] public uint NumericValue;
        [FieldOffset(44)] public byte Negative;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int AuthCallback(IntPtr context, IntPtr parameters);

    const string Dll = "bthprops.cpl";
    [DllImport(Dll, SetLastError = true)] static extern IntPtr BluetoothFindFirstRadio(ref FindRadioParams p, out IntPtr radio);
    [DllImport(Dll)] static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothGetRadioInfo(IntPtr radio, ref RadioInfo info);
    [DllImport(Dll, SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr BluetoothFindFirstDevice(ref SearchParams p, ref BtDevice device);
    [DllImport(Dll, SetLastError = true, CharSet = CharSet.Unicode)] static extern bool BluetoothFindNextDevice(IntPtr find, ref BtDevice device);
    [DllImport(Dll)] static extern bool BluetoothFindDeviceClose(IntPtr find);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothGetDeviceInfo(IntPtr radio, ref BtDevice device);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothRegisterForAuthenticationEx(ref BtDevice device, out IntPtr registration, AuthCallback callback, IntPtr context);
    [DllImport(Dll)] static extern bool BluetoothUnregisterAuthentication(IntPtr registration);
    [DllImport(Dll)] static extern uint BluetoothSendAuthenticationResponseEx(IntPtr radio, ref AuthResponse response);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothAuthenticateDeviceEx(IntPtr parent, IntPtr radio, ref BtDevice device, IntPtr oob, int requirements);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothAuthenticateDevice(IntPtr parent, IntPtr radio, ref BtDevice device, [In] ushort[] passKey, uint length);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothEnumerateInstalledServices(IntPtr radio, ref BtDevice device, ref uint count, IntPtr services);
    [DllImport(Dll, CharSet = CharSet.Unicode)] static extern uint BluetoothSetServiceState(IntPtr radio, ref BtDevice device, ref Guid service, uint flags);
    [DllImport("kernel32", SetLastError = true)] static extern bool DeviceIoControl(IntPtr handle, uint code, ref ulong input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    const uint IOCTL_BTH_DISCONNECT_DEVICE = 0x41000C;
    const int MethodLegacy = 1, MethodNumericComparison = 3;
    const int NotRequiredGeneralBonding = 4;
    static Guid HidService = new("00001124-0000-1000-8000-00805F9B34FB");

    readonly IntPtr _radio;
    readonly ulong _hostAddress;
    readonly Action<string> _log;

    /// <summary>Set when Windows handed a pairing request to this app.</summary>
    public bool CallbackFired { get; private set; }

    public Bluetooth(Action<string> log)
    {
        _log = log;
        var p = new FindRadioParams { Size = (uint)Marshal.SizeOf<FindRadioParams>() };
        var find = BluetoothFindFirstRadio(ref p, out _radio);
        if (find == IntPtr.Zero) throw new InvalidOperationException("No Bluetooth radio found. Is Bluetooth on?");
        BluetoothFindRadioClose(find);
        var info = new RadioInfo { Size = (uint)Marshal.SizeOf<RadioInfo>(), Name = "" };
        var error = BluetoothGetRadioInfo(_radio, ref info);
        if (error != 0) throw new Win32Exception((int)error);
        _hostAddress = info.Address;
    }

    public static bool IsWiiRemote(string name) => name is "Nintendo RVL-CNT-01" or "Nintendo RVL-CNT-01-TR";

    public static bool IsController(string name) =>
        IsWiiRemote(name) || name is "Pro Controller" or "Joy-Con (L)" or "Joy-Con (R)" ||
        name.StartsWith("8BitDo", StringComparison.OrdinalIgnoreCase);

    public static string Label(BtDevice d) => $"{(d.Name.Length > 0 ? d.Name : "(no name yet)")} [..{d.Address & 0xFFFF:X4}]";

    /// <param name="inquiry">Units of 1.28 s; 0 lists devices Windows already knows.</param>
    public List<BtDevice> Find(byte inquiry)
    {
        var results = new List<BtDevice>();
        var search = new SearchParams
        {
            Size = (uint)Marshal.SizeOf<SearchParams>(),
            Authenticated = 1, Remembered = 1, Unknown = 1, Connected = 1,
            Inquiry = inquiry > 0 ? 1 : 0, TimeoutMultiplier = inquiry, Radio = _radio,
        };
        var device = BtDevice.Create();
        var find = BluetoothFindFirstDevice(ref search, ref device);
        if (find == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 259) _log($"  search error {error}");
            return results;
        }
        do
        {
            results.Add(device);
            device = BtDevice.Create();
        } while (BluetoothFindNextDevice(find, ref device));
        BluetoothFindDeviceClose(find);
        return results;
    }

    public BtDevice? Refresh(ulong address)
    {
        var device = BtDevice.Create(address);
        return BluetoothGetDeviceInfo(_radio, ref device) == 0 ? device : null;
    }

    public bool WaitConnected(ulong address, bool wanted, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            if ((Refresh(address)?.Connected == 1) == wanted) return true;
            Thread.Sleep(250);
        }
        return false;
    }

    public bool Pair(BtDevice device, bool oldCall)
    {
        if (!IsController(device.Name)) throw new InvalidOperationException("Not a known controller.");
        CallbackFired = false;
        var name = device.Name;
        uint error;

        if (oldCall)
        {
            // Same call as Dolphin's Sync: each address byte is passed as one character.
            var key = new ushort[6];
            for (var i = 0; i < 6; i++) key[i] = (ushort)((_hostAddress >> (8 * i)) & 0xFF);
            error = BluetoothAuthenticateDevice(IntPtr.Zero, _radio, ref device, key, 6);
        }
        else
        {
            AuthCallback callback = (_, p) => { Answer(p, name); return 1; };
            var filter = device;
            error = BluetoothRegisterForAuthenticationEx(ref filter, out var registration, callback, IntPtr.Zero);
            if (error != 0) { _log($"  could not register for pairing requests: {Describe(error)}"); return false; }
            try { error = BluetoothAuthenticateDeviceEx(IntPtr.Zero, _radio, ref device, IntPtr.Zero, NotRequiredGeneralBonding); }
            finally { BluetoothUnregisterAuthentication(registration); GC.KeepAlive(callback); }
        }

        _log($"  pairing result ({(oldCall ? "old call" : "new call")}): {Describe(error)}");
        if (error != 0) return false;

        // Needed straight away: without it a Wii Remote drops the link and forgets the PC.
        uint count = 0;
        var services = BluetoothEnumerateInstalledServices(_radio, ref device, ref count, IntPtr.Zero);
        var hid = BluetoothSetServiceState(_radio, ref device, ref HidService, 1);
        _log($"  services query: {Describe(services)}; enable controller input: {Describe(hid)}");
        return true;
    }

    unsafe void Answer(IntPtr parameters, string expectedName)
    {
        CallbackFired = true;
        var request = Marshal.PtrToStructure<AuthCallbackParams>(parameters);
        _log($"  Windows asked this app to pair (method {request.Method})");
        var response = new AuthResponse { Address = request.Device.Address, Method = request.Method };
        if (request.Method == MethodLegacy && IsWiiRemote(expectedName))
        {
            for (var i = 0; i < 6; i++) response.Pin[i] = (byte)(_hostAddress >> (8 * i));
            response.PinLength = 6;
        }
        else if (request.Method == MethodNumericComparison) response.NumericValue = request.NumericValue;
        else response.Negative = 1;
        _log($"  answer sent: {Describe(BluetoothSendAuthenticationResponseEx(_radio, ref response))}");
    }

    /// <summary>Drops the link but keeps the pairing.</summary>
    public bool Disconnect(BtDevice device)
    {
        if (!IsController(device.Name)) throw new InvalidOperationException("Not a known controller.");
        var address = device.Address;
        var ok = DeviceIoControl(_radio, IOCTL_BTH_DISCONNECT_DEVICE, ref address, 8, IntPtr.Zero, 0, out _, IntPtr.Zero);
        _log(ok ? "  disconnect request accepted" : $"  disconnect failed: {Describe((uint)Marshal.GetLastWin32Error())}");
        return ok;
    }

    public static string Describe(uint error) => error == 0 ? "OK" : $"error {error} ({new Win32Exception((int)error).Message})";

    public static string LayoutCheck() =>
        $"device={Marshal.SizeOf<BtDevice>()} (560) search={Marshal.SizeOf<SearchParams>()} (40) radio={Marshal.SizeOf<RadioInfo>()} (520) callback={Marshal.SizeOf<AuthCallbackParams>()} (576) response={Marshal.SizeOf<AuthResponse>()} (48)";

    public void Dispose() => CloseHandle(_radio);
}
