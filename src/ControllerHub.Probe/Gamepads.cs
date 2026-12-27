using SDL;
using static SDL.SDL3;

namespace ControllerHub.Probe;

static unsafe class Gamepads
{
    public static bool Start(Action<string> log)
    {
        // Same settings as the user's Dolphin, so names and order can be compared.
        SDL_SetHint("SDL_JOYSTICK_ENHANCED_REPORTS"u8, "1"u8);
        SDL_SetHint("SDL_JOYSTICK_WGI"u8, "0"u8);
        SDL_SetHint("SDL_JOYSTICK_DIRECTINPUT"u8, "1"u8);
        SDL_SetHint("SDL_JOYSTICK_HIDAPI_COMBINE_JOY_CONS"u8, "1"u8);
        SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS"u8, "1"u8);
        var ok = (bool)SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD);
        var v = SDL_GetVersion();
        log(ok ? $"  SDL {v / 1000000}.{v / 1000 % 1000}.{v % 1000} started" : $"  SDL failed: {SDL_GetError()}");
        return ok;
    }

    /// <summary>Lists gamepads in SDL order and reports which one each press comes from.</summary>
    public static void Listen(TimeSpan duration, Action<string> log)
    {
        var open = new Dictionary<SDL_JoystickID, (IntPtr Pad, int Index)>();
        var names = new Dictionary<string, int>();
        var seen = new HashSet<(int, int)>();
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            SDL_Event e;
            while (SDL_PollEvent(&e)) { }
            int count;
            var ids = SDL_GetGamepads(&count);
            for (var i = 0; ids != null && i < count; i++)
            {
                if (open.ContainsKey(ids[i])) continue;
                var pad = SDL_OpenGamepad(ids[i]);
                if (pad == null) { log($"  could not open a gamepad: {SDL_GetError()}"); open[ids[i]] = (IntPtr.Zero, -1); continue; }
                var name = SDL_GetGamepadName(pad) ?? "?";
                names.TryGetValue(name, out var number);
                names[name] = number + 1;
                var serial = SDL_GetGamepadSerial(pad);
                var tail = string.IsNullOrEmpty(serial) ? "none" : ".." + serial.Replace("-", "").Replace(":", "")[^Math.Min(4, serial.Length)..].ToUpperInvariant();
                log($"  #{open.Count}: SDL/{number}/{name}  id {SDL_GetGamepadVendor(pad):X4}:{SDL_GetGamepadProduct(pad):X4}  address {tail}  gyro {((bool)SDL_GamepadHasSensor(pad, SDL_SensorType.SDL_SENSOR_GYRO) ? "yes" : "no")}");
                open[ids[i]] = ((IntPtr)pad, open.Count);
            }
            SDL_free(ids);
            foreach (var (pad, index) in open.Values)
            {
                if (pad == IntPtr.Zero) continue;
                for (var b = 0; b < 15; b++)
                    if (SDL_GetGamepadButton((SDL_Gamepad*)pad, (SDL_GamepadButton)b) && seen.Add((index, b)))
                        log($"  press from #{index}: {(SDL_GamepadButton)b}");
            }
            Thread.Sleep(8);
        }
        if (open.Count == 0) log("  no gamepads found");
        foreach (var (pad, _) in open.Values) if (pad != IntPtr.Zero) SDL_CloseGamepad((SDL_Gamepad*)pad);
    }

    public static void Stop() => SDL_Quit();
}
