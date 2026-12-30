using System.Runtime.InteropServices;

namespace HaloReloaded;

// Bits correspond to SDL_GameControllerButton. Leave Guide and stick clicks to the OS.
[Flags]
internal enum Pad
{
    None = 0, A = 1, B = 2, X = 4, Y = 8, View = 16, Menu = 64,
    LB = 1 << 9, RB = 1 << 10, Up = 1 << 11, Down = 1 << 12, Left = 1 << 13, Right = 1 << 14
}

internal sealed class PadInput
{
    private const Pad Directions = Pad.Up | Pad.Down | Pad.Left | Pad.Right;
    private bool ready;
    private Pad previous, held;
    private long repeatAt;

    public Pad Read(Pad buttons, int x, int y, long now)
    {
        // Use the dominant axis, with a lower release threshold to avoid chatter.
        if ((buttons & Directions) == 0 && Math.Max(Math.Abs(x), Math.Abs(y)) >= (held == Pad.None ? 16000 : 10000))
            buttons |= Math.Abs(x) > Math.Abs(y) ? (x < 0 ? Pad.Left : Pad.Right) : (y < 0 ? Pad.Up : Pad.Down);

        // A newly connected pad or a button held while returning from a game must go neutral first.
        if (!ready)
        {
            ready = buttons == Pad.None;
            return Pad.None;
        }
        var pressed = buttons & ~previous & ~Directions;
        previous = buttons;
        var direction = buttons & Directions;
        if (pressed != Pad.None || (buttons & ~Directions) != 0)
        {
            held = Pad.None;
            return Single(pressed) ? pressed : Pad.None;
        }
        if (!Single(direction)) direction = Pad.None;
        if (direction != held)
        {
            held = direction;
            repeatAt = now + 380;
            return held;
        }
        if (held == Pad.None || now < repeatAt) return Pad.None;
        repeatAt = now + 105;
        return held;
    }

    private static bool Single(Pad value) => ((int)value & ((int)value - 1)) == 0;
}

// Only the controller subsystem is needed. Avalonia owns the window and event loop.
internal sealed class Gamepads : IDisposable
{
    private const uint Controllers = 0x2000;
    private readonly Dictionary<int, (nint Handle, PadInput Input)> devices = [];
    private long nextScan;
    public bool Connected => devices.Count > 0;

    static Gamepads()
    {
        if (!OperatingSystem.IsWindows())
            NativeLibrary.SetDllImportResolver(typeof(Gamepads).Assembly, (name, assembly, path) =>
                name == "SDL2" ? NativeLibrary.Load("SDL2-2.0", assembly, path) : 0);
    }

    public Gamepads()
    {
        Sdl.SDL_SetMainReady();
        if (Sdl.SDL_InitSubSystem(Controllers) != 0) throw new InvalidOperationException("SDL controller input unavailable.");
        Sdl.SDL_GameControllerEventState(0);
        Sdl.SDL_JoystickEventState(0);
    }

    public Pad Poll()
    {
        long now = Environment.TickCount64;
        Sdl.SDL_GameControllerUpdate();
        if (now >= nextScan)
        {
            nextScan = now + 500;
            int count = Sdl.SDL_NumJoysticks();
            for (int i = 0; i < count; i++)
            {
                int id = Sdl.SDL_JoystickGetDeviceInstanceID(i);
                if (id < 0 || devices.ContainsKey(id) || Sdl.SDL_IsGameController(i) == 0) continue;
                var handle = Sdl.SDL_GameControllerOpen(i);
                if (handle != 0) devices.Add(id, (handle, new PadInput()));
            }
        }
        var action = Pad.None;
        foreach (var (id, device) in devices)
        {
            var pad = device.Handle;
            if (Sdl.SDL_GameControllerGetAttached(pad) == 0)
            {
                Sdl.SDL_GameControllerClose(pad);
                devices.Remove(id);
                continue;
            }
            Pad buttons = Pad.None;
            for (int i = 0; i <= 14; i++)
            {
                if (i is 5 or 7 or 8) continue;
                if (Sdl.SDL_GameControllerGetButton(pad, i) != 0) buttons |= (Pad)(1 << i);
            }
            var next = device.Input.Read(buttons, Sdl.SDL_GameControllerGetAxis(pad, 0),
                Sdl.SDL_GameControllerGetAxis(pad, 1), now);
            if (action == Pad.None) action = next;
        }
        return action;
    }

    public void Dispose()
    {
        foreach (var device in devices.Values) Sdl.SDL_GameControllerClose(device.Handle);
        devices.Clear();
        Sdl.SDL_QuitSubSystem(Controllers);
    }

    private static class Sdl
    {
        private const string Library = "SDL2";
        private const CallingConvention Cdecl = CallingConvention.Cdecl;

        [DllImport(Library, CallingConvention = Cdecl)] public static extern void SDL_SetMainReady();
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_InitSubSystem(uint flags);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern void SDL_QuitSubSystem(uint flags);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_GameControllerEventState(int state);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_JoystickEventState(int state);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern void SDL_GameControllerUpdate();
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_NumJoysticks();
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_JoystickGetDeviceInstanceID(int index);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_IsGameController(int index);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern nint SDL_GameControllerOpen(int index);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern int SDL_GameControllerGetAttached(nint pad);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern byte SDL_GameControllerGetButton(nint pad, int button);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern short SDL_GameControllerGetAxis(nint pad, int axis);
        [DllImport(Library, CallingConvention = Cdecl)] public static extern void SDL_GameControllerClose(nint pad);
    }
}
