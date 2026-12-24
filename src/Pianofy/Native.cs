using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Pianofy;

public sealed record TargetWindow(nint Handle, string Title, string Process)
{
    public override string ToString() => Title;
}

static class Native
{
    // ---- keyboard ----
    [StructLayout(LayoutKind.Sequential)]
    struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public KeyInput Key; [FieldOffset(0)] public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)]
    struct Input { public uint Type; public InputUnion Data; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, Input[] inputs, int size);

    /// <summary>Sends hardware scan codes, which games read more reliably than virtual keys.</summary>
    public static void SendKeys(IReadOnlyList<ushort> scans, bool down)
    {
        if (scans.Count == 0) return;
        var inputs = scans.Select(s => new Input
        {
            Type = 1,
            Data = new() { Key = new() { Scan = s, Flags = 0x0008u | (down ? 0u : 0x0002u) } }
        }).ToArray();
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
            throw new InvalidOperationException("Windows blocked the key presses.");
    }

    // ---- hotkeys ----
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint window, int id);

    // ---- clipboard ----
    [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(nint window);
    [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(nint window);

    // ---- windows ----
    delegate bool EnumProc(nint window, nint state);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, nint state);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    public static bool OwnWindowFocused()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint id);
        return id == Environment.ProcessId;
    }

    public static List<TargetWindow> Windows()
    {
        var result = new List<TargetWindow>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            var text = new StringBuilder(256);
            if (GetWindowText(window, text, 256) == 0) return true;
            if (DwmGetWindowAttribute(window, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(window, out uint id);
            if (id == Environment.ProcessId) return true;
            try
            {
                using var process = Process.GetProcessById((int)id);
                if (text.ToString() != "Program Manager") result.Add(new(window, text.ToString(), process.ProcessName));
            }
            catch (ArgumentException) { } // The process ended while we were listing.
            return true;
        }, 0);
        return [.. result.OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static void Activate(nint window)
    {
        if (IsIconic(window)) ShowWindow(window, 9);
        SetForegroundWindow(window);
    }

    public static void StyleTitleBar(nint window, bool dark, System.Windows.Media.Color c)
    {
        int on = dark ? 1 : 0, color = c.R | (c.G << 8) | (c.B << 16);
        DwmSetWindowAttribute(window, 20, ref on, 4);
        DwmSetWindowAttribute(window, 35, ref color, 4);
    }

    // ---- timing ----
    [StructLayout(LayoutKind.Sequential)]
    struct PowerThrottling { public uint Version, ControlMask, StateMask; }
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(nint process, int kind, ref PowerThrottling info, int size);
    [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();

    /// <summary>
    /// Asks for 1 ms sleeps. Windows 11 drops that for covered or minimised windows, which is
    /// exactly when a game is in front, so background throttling is turned off too.
    /// </summary>
    public static void UsePreciseTiming()
    {
        timeBeginPeriod(1);
        var info = new PowerThrottling { Version = 1, ControlMask = 0x1 | 0x4, StateMask = 0 };
        SetProcessInformation(GetCurrentProcess(), 4, ref info, Marshal.SizeOf<PowerThrottling>());
    }

    // ---- built-in synth ----
    [DllImport("winmm.dll")] public static extern int midiOutOpen(out nint handle, uint device, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] public static extern int midiOutShortMsg(nint handle, uint message);
    [DllImport("winmm.dll")] public static extern int midiOutClose(nint handle);
}
