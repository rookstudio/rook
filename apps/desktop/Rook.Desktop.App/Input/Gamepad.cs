using System.Runtime.InteropServices;

namespace Rook.Desktop.App.Input;

/// <summary>Only directions repeat. Refocusing never accepts a button held in the game.</summary>
internal struct PadRepeat
{
    private PadKey _held;
    private long _repeatAt;
    private bool _awaitRelease;

    internal PadKey Sample(PadKey key, bool active, long now)
    {
        if (!active || key == PadKey.None)
        {
            _awaitRelease = !active;
            _held = PadKey.None;
            return PadKey.None;
        }
        if (_awaitRelease) return PadKey.None;
        if (key == _held && (key is not (PadKey.Left or PadKey.Right or PadKey.Up or PadKey.Down) || now < _repeatAt))
            return PadKey.None;
        _repeatAt = now + (key == _held ? 170 : 420);
        _held = key;
        return key;
    }
}

/// <summary>SDL3 standard gamepads only. Avalonia owns the window and event loop.</summary>
internal sealed class Gamepad : IDisposable
{
    private const uint GamepadSubsystem = 0x2000;
    // SDL_GamepadButton values, in the priority order used when multiple buttons are down.
    private static readonly (int Button, PadKey Key)[] Buttons =
    [
        (0, PadKey.Accept), (1, PadKey.Back), (2, PadKey.Option), (3, PadKey.About),
        (9, PadKey.Previous), (10, PadKey.Next), (4, PadKey.Couch), (6, PadKey.Menu),
        (11, PadKey.Up), (12, PadKey.Down), (13, PadKey.Left), (14, PadKey.Right),
    ];
    private PadRepeat _repeat;
    private readonly Dictionary<uint, nint> _devices = [];
    private long _nextScan;
    private nint _current;
    internal bool Connected => _current != 0;
    internal string? Name { get; private set; }
    internal bool Available { get; private set; }

    static Gamepad()
    {
        // Runtime packages on Linux normally only provide the versioned soname.
        if (OperatingSystem.IsLinux())
            NativeLibrary.SetDllImportResolver(typeof(Gamepad).Assembly, static (name, _, _) =>
                name == "SDL3" && NativeLibrary.TryLoad("libSDL3.so.0", out var handle) ? handle : 0);
    }

    internal Gamepad()
    {
        try { Available = SDL_InitSubSystem(GamepadSubsystem) != 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // SDL is optional; mouse and keyboard input remain available.
        }
    }

    internal PadKey Poll(bool active)
    {
        if (!Available) return PadKey.None;
        SDL_PumpEvents();
        // Consume only controller events, never events owned by another SDL subsystem.
        SDL_FlushEvents(0x600, 0x65F);
        var now = Environment.TickCount64;
        foreach (var (id, handle) in _devices)
        {
            if (SDL_GamepadConnected(handle) != 0) continue;
            _devices.Remove(id);
            SDL_CloseGamepad(handle);
            if (handle == _current)
            {
                SetCurrent(0);
                _repeat = default;
            }
            _nextScan = 0;
        }
        if (now >= _nextScan)
        {
            _nextScan = now + 500;
            var ids = SDL_GetGamepads(out var count);
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var id = unchecked((uint)Marshal.ReadInt32(ids, i * sizeof(uint)));
                    if (_devices.ContainsKey(id)) continue;
                    var handle = SDL_OpenGamepad(id);
                    if (handle != 0) _devices.Add(id, handle);
                }
            }
            finally { SDL_free(ids); }
        }
        // A receiver or virtual controller can be first in SDL's list but idle.
        var key = PadKey.None;
        foreach (var handle in _devices.Values)
        {
            if (!Connected) SetCurrent(handle);
            if (active && (key = Read(handle)) != PadKey.None)
            {
                if (_current != handle) SetCurrent(handle);
                break;
            }
        }
        return _repeat.Sample(key, active, now);
    }

    private void SetCurrent(nint handle)
    {
        _current = handle;
        Name = handle == 0 ? null : Marshal.PtrToStringUTF8(SDL_GetGamepadName(handle)) ?? "Gamepad";
    }

    private static PadKey Read(nint device)
    {
        foreach (var (button, key) in Buttons)
            if (SDL_GetGamepadButton(device, button) != 0) return key;
        return Stick(SDL_GetGamepadAxis(device, 0), SDL_GetGamepadAxis(device, 1));
    }

    internal static PadKey Stick(int x, int y)
    {
        if (Math.Max(Math.Abs(x), Math.Abs(y)) <= 32767 * .6) return PadKey.None;
        if (Math.Abs(x) > Math.Abs(y)) return x < 0 ? PadKey.Left : PadKey.Right;
        return y < 0 ? PadKey.Up : PadKey.Down;
    }

    public void Dispose()
    {
        if (!Available) return;
        foreach (var handle in _devices.Values) SDL_CloseGamepad(handle);
        _devices.Clear();
        SetCurrent(0);
        SDL_QuitSubSystem(GamepadSubsystem);
        Available = false;
    }

    [DllImport("SDL3")] private static extern byte SDL_InitSubSystem(uint flags);
    [DllImport("SDL3")] private static extern void SDL_QuitSubSystem(uint flags);
    [DllImport("SDL3")] private static extern void SDL_PumpEvents();
    [DllImport("SDL3")] private static extern nint SDL_GetGamepadName(nint gamepad);
    [DllImport("SDL3")] private static extern void SDL_FlushEvents(uint first, uint last);
    [DllImport("SDL3")] private static extern nint SDL_GetGamepads(out int count);
    [DllImport("SDL3")] private static extern void SDL_free(nint memory);
    [DllImport("SDL3")] private static extern nint SDL_OpenGamepad(uint id);
    [DllImport("SDL3")] private static extern byte SDL_GamepadConnected(nint gamepad);
    [DllImport("SDL3")] private static extern void SDL_CloseGamepad(nint gamepad);
    [DllImport("SDL3")] private static extern byte SDL_GetGamepadButton(nint gamepad, int button);
    [DllImport("SDL3")] private static extern short SDL_GetGamepadAxis(nint gamepad, int axis);
}
