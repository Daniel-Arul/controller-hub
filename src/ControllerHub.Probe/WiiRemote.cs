using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ControllerHub.Probe;

/// <summary>Reads Wii Remotes through the Windows HID driver.</summary>
static class WiiRemote
{
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid guid, string? id, int flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? id, [Out] char[] buffer, int length, int flags);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    static readonly string[] Buttons = ["2", "1", "B", "A", "-", "", "", "Home", "Left", "Right", "Down", "Up", "+"];

    public static List<string> Paths()
    {
        var hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        if (CM_Get_Device_Interface_List_SizeW(out var length, ref hid, null, 0) != 0) return [];
        var buffer = new char[length];
        if (CM_Get_Device_Interface_ListW(ref hid, null, buffer, length, 0) != 0) return [];
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Contains("057e", StringComparison.OrdinalIgnoreCase) &&
                        (p.Contains("pid&0306", StringComparison.OrdinalIgnoreCase) || p.Contains("pid&0330", StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>Lights LED 1, then reports each button seen until the time is up.</summary>
    public static async Task<HashSet<string>> ListenAsync(TimeSpan duration, Action<string> log)
    {
        var seen = new HashSet<string>();
        var paths = Paths();
        log($"  Wii Remote input devices found: {paths.Count}");
        foreach (var path in paths)
        {
            using var handle = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (handle.IsInvalid) { log($"  could not open: error {Marshal.GetLastWin32Error()}"); continue; }
            using var stream = new FileStream(handle, FileAccess.ReadWrite, 0, true);
            using var stop = new CancellationTokenSource(duration);
            try
            {
                await Send(stream, stop.Token, 0x11, 0x10);        // LED 1
                await Send(stream, stop.Token, 0x15, 0x00);        // status, for battery
                await Send(stream, stop.Token, 0x12, 0x00, 0x31);  // buttons + accelerometer
                var report = new byte[22];
                var motion = false;
                while (true)
                {
                    if (await stream.ReadAsync(report, stop.Token) < 3) continue;
                    if (report[0] == 0x20)
                    {
                        log($"  battery about {Math.Min(100, report[6] * 100 / 200)}%");
                        await Send(stream, stop.Token, 0x12, 0x00, 0x31);
                    }
                    if (report[0] == 0x31 && !motion) { motion = true; log("  motion data arriving"); }
                    var bits = ((report[2] & 0x9F) | (report[1] & 0x1F) << 8);
                    for (var i = 0; i < Buttons.Length; i++)
                        if ((bits & (1 << i)) != 0 && Buttons[i] != "" && seen.Add(Buttons[i])) log($"  button seen: {Buttons[i]}");
                }
            }
            catch (OperationCanceledException) { return seen; }
            catch (IOException e) { log($"  not responding: {e.Message}"); }
        }
        return seen;
    }

    static async Task Send(FileStream stream, CancellationToken token, params byte[] data)
    {
        var report = new byte[22];
        data.CopyTo(report, 0);
        await stream.WriteAsync(report, token);
    }
}
