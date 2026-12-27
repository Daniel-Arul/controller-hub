using System.Diagnostics;
using ControllerHub.Probe;

// usage: ControllerHub.Probe [check] [log-file]
var checkOnly = args.Contains("check");
var logPath = args.FirstOrDefault(a => a.EndsWith(".log")) ?? "phase0.log";
using var file = new StreamWriter(logPath, append: false) { AutoFlush = true };
var gate = new object();
void Log(string text) { lock (gate) { Console.WriteLine(text); file.WriteLine($"{DateTime.Now:HH:mm:ss.f} {text}"); } }

using var bt = new Bluetooth(Log);

if (checkOnly)
{
    Log("struct sizes: " + Bluetooth.LayoutCheck());
    var timer = Stopwatch.StartNew();
    var found = bt.Find(2);
    Log($"search took {timer.Elapsed.TotalSeconds:F1}s, {found.Count} device(s), {found.Count(d => Bluetooth.IsController(d.Name))} controller(s)");
    Log($"Wii Remote input devices: {WiiRemote.Paths().Count}");
    if (Gamepads.Start(Log)) { Gamepads.Listen(TimeSpan.FromSeconds(2), Log); Gamepads.Stop(); }
    return;
}

if (Process.GetProcessesByName("Dolphin").Length > 0)
{
    Console.WriteLine("Please close Dolphin first, then run this again.");
    return;
}

Console.WriteLine("Controller Hub - Phase 0 test. Takes about 5 minutes. Type s at any step to skip it.\n");
var results = new List<string>();
var paired = new List<BtDevice>();
void Result(string name, bool? pass) { var line = $"{(pass is null ? "SKIP" : pass.Value ? "PASS" : "FAIL")}  {name}"; results.Add(line); Log("=> " + line); }

try
{
    // 1-3: Wii Remote
    if (Ask("STEP 1: Wii Remote. Turn off any nearby Wii. Press Enter here, THEN press the red sync button."))
    {
        var remote = PairOne("Wii Remote", Bluetooth.IsWiiRemote);
        Result("Wii Remote pairs", remote is not null);
        if (remote is { } r)
        {
            Result("Windows did not show its own PIN prompt", !YesNo("Did Windows show its own pairing or PIN popup?"));
            Log("Press every button on the Wii Remote now (12 seconds)...");
            var seen = await WiiRemote.ListenAsync(TimeSpan.FromSeconds(12), Log);
            Result("Wii Remote buttons are readable", seen.Count > 0);

            if (Ask("\nSTEP 2: Disconnect test. Press Enter and watch the remote's lights."))
            {
                bt.Disconnect(r);
                var dropped = bt.WaitConnected(r.Address, false, TimeSpan.FromSeconds(6));
                var kept = bt.Refresh(r.Address)?.Authenticated == 1;
                Log($"  disconnected={dropped} stillPaired={kept}");
                Result("Disconnects without unpairing", dropped && kept);
            }
            if (Ask("\nSTEP 3: Reconnect test. Wait until its lights are off, press Enter, THEN press A once (not sync)."))
            {
                var back = bt.WaitConnected(r.Address, true, TimeSpan.FromSeconds(25));
                var readable = false;
                if (back)
                {
                    Thread.Sleep(1500);
                    Log("Connected. Press a few buttons (8 seconds)...");
                    readable = (await WiiRemote.ListenAsync(TimeSpan.FromSeconds(8), Log)).Count > 0;
                }
                Log($"  reconnected={back} readable={readable}");
                Result("Wii Remote reconnects with a button press", back && readable);
            }
        }
    }
    else Result("Wii Remote", null);

    // 4-5: pads
    if (Ask("\nSTEP 4: real Pro Controller. Press Enter, THEN hold its small pairing button until the lights sweep."))
        Result("Pro Controller pairs", PairOne("Pro Controller", IsPad) is not null);
    else Result("Pro Controller", null);

    if (Ask("\nSTEP 5: 8BitDo. Turn it on in the mode you normally use, press Enter, THEN hold its pairing button."))
        Result("8BitDo pairs", PairOne("8BitDo", IsPad) is not null);
    else Result("8BitDo", null);

    if (Ask("\nSTEP 6: Button test. Press Enter, press A on the REAL Pro Controller, then A on the 8BitDo (20 seconds)."))
    {
        if (Gamepads.Start(Log)) { Gamepads.Listen(TimeSpan.FromSeconds(20), Log); Gamepads.Stop(); }
        Result("Both pads gave input (your answer)", YesNo("Did a 'press from' line appear for both pads?"));
    }
}
finally
{
    Log("\nDisconnecting the controllers used in this test...");
    foreach (var d in paired)
        if (bt.Refresh(d.Address) is { Connected: 1 } now) { bt.Disconnect(now); Log($"  {Bluetooth.Label(now)} disconnected={bt.WaitConnected(d.Address, false, TimeSpan.FromSeconds(5))}"); }
    Log("\n===== RESULTS =====");
    results.ForEach(Log);
    Console.WriteLine("\nDone. Tell Claude you've finished; it can read the log.");
}

bool IsPad(string name) => Bluetooth.IsController(name) && !Bluetooth.IsWiiRemote(name);

BtDevice? PairOne(string what, Func<string, bool> matches)
{
    Log($"Searching for {what} (up to 60 seconds)...");
    var end = DateTime.UtcNow.AddSeconds(60);
    var attempts = 0;
    while (DateTime.UtcNow < end)
    {
        foreach (var d in bt.Find(2))
        {
            if (paired.Any(p => p.Address == d.Address)) continue;
            if (d.Name == "" && (d.ClassOfDevice & 0x1F00) == 0x0500) { Log($"  controller-like device without a name yet (class {d.ClassOfDevice:X6})"); continue; }
            if (!matches(d.Name)) continue;
            Log($"  found {Bluetooth.Label(d)} class {d.ClassOfDevice:X6} connected={d.Connected} paired={d.Authenticated}");
            if (d.Authenticated == 1 && d.Connected == 0) { Log("  already paired but not connected; turn it on or press a button"); continue; }
            // Try the raw-byte method twice before the call Dolphin uses.
            var ok = d.Authenticated == 1 || bt.Pair(d, oldCall: Bluetooth.IsWiiRemote(d.Name) && attempts >= 2);
            attempts++;
            if (!ok) continue;
            Log($"  request reached this app: {bt.CallbackFired}");
            var connected = bt.WaitConnected(d.Address, true, TimeSpan.FromSeconds(8));
            var now = bt.Refresh(d.Address);
            Log($"  after pairing: connected={connected} paired={now?.Authenticated == 1}");
            if (!connected) continue;
            Thread.Sleep(2000); // let Windows load the input driver
            paired.Add(now ?? d);
            return now ?? d;
        }
    }
    Log("  not paired in time");
    return null;
}

bool Ask(string prompt) { Console.Write(prompt + " > "); return !string.Equals(Console.ReadLine()?.Trim(), "s", StringComparison.OrdinalIgnoreCase); }
bool YesNo(string prompt)
{
    while (true)
    {
        Console.Write(prompt + " (y/n) > ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        file.WriteLine($"{prompt} {answer}");
        if (answer is "y" or "yes") return true;
        if (answer is "n" or "no" or null) return false;
    }
}
