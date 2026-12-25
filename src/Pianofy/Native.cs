using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Pianofy;

/// <summary>A key going down or coming up, by its place on the keyboard.</summary>
public readonly record struct KeyMove(ushort Scan, bool Down);

public sealed partial record TargetWindow(nint Handle, string Title, string Process)
{
    public override string ToString() => Title;

    /// <summary>
    /// Finds a window again whose title may be another by now, as with a browser. Of several it takes the one with the most
    /// words of the old title, and none if no title tells them apart, because notes typed into the wrong page do harm.
    /// </summary>
    /// <param name="windows">The one used last first.</param>
    public static TargetWindow? Again(IReadOnlyList<TargetWindow> windows, string process, string title)
    {
        TargetWindow[] own = [.. windows.Where(w => w.Process == process)];
        if (own.Length < 2) return own.FirstOrDefault();
        if (own.FirstOrDefault(w => w.Title == title) is { } same) return same;
        // Words that all of them have, such as the name of the browser, say nothing.
        var usual = own.Select(w => Words(w.Title)).Aggregate((a, b) => a.Intersect(b, StringComparer.CurrentCultureIgnoreCase));
        string[] wanted = [.. Words(title).Except(usual, StringComparer.CurrentCultureIgnoreCase)];
        int Shared(TargetWindow w) => Words(w.Title).Intersect(wanted, StringComparer.CurrentCultureIgnoreCase).Count();
        return own.Where(w => Shared(w) > 0).MaxBy(Shared);
    }

    static IEnumerable<string> Words(string title) => MorePages().Replace(title, "").Split([' ', '-', '\u2013', '\u2014', '|', ':', ',', '(', ')'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Edge adds how many tabs there are, in any language: "Virtual Piano and 3 more pages - Personal - Microsoft Edge".</summary>
    [GeneratedRegex(@"(?<=\S) \S+ \d+ [^-]*(?= - )")] private static partial Regex MorePages();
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

    /// <summary>Sends hardware scan codes, which games read more reliably than virtual keys. Nothing can come between the keys of one call.</summary>
    public static void SendKeys(IReadOnlyList<KeyMove> moves)
    {
        if (moves.Count == 0) return;
        var inputs = moves.Select(m => new Input
        {
            Type = 1,
            Data = new() { Key = new() { Scan = m.Scan, Flags = 0x0008u | (m.Down ? 0u : 0x0002u) } }
        }).ToArray();
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
            throw new InvalidOperationException("Windows blocked the key presses.");
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    /// <summary>True while Ctrl, Alt or a Windows key is held, which would turn notes into shortcuts such as Ctrl+W.</summary>
    public static bool ShortcutKeyDown() => ShortcutKeys.Exists(key => GetAsyncKeyState(key) < 0);
    static readonly List<int> ShortcutKeys = [0x11, 0x12, 0x5B, 0x5C];
    public static bool CapsLock() => (GetKeyState(0x14) & 1) == 1;

    // ---- a second Pianofy ----
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint process);
    /// <summary>Asks the one that is open already to come to the front. Only the program someone just started may allow that.</summary>
    public static void AskToShow(string message) { AllowSetForegroundWindow(uint.MaxValue); PostMessage(0xFFFF, RegisterWindowMessage(message), 0, 0); }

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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(nint token, int infoClass, out int info, int length, out int returnLength);

    static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
        { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "DV2ControlHost", "NotifyIconOverflowWindow" };

    public static bool OwnWindowFocused()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint id);
        return id == Environment.ProcessId;
    }

    public static bool IsShellWindow(nint window)
    {
        if (window == 0) return true;
        var cls = new StringBuilder(128);
        return GetClassName(window, cls, cls.Capacity) > 0 && ShellClasses.Contains(cls.ToString());
    }

    public static TargetWindow? Describe(nint window)
    {
        if (window == 0 || !IsWindow(window) || IsShellWindow(window)) return null;
        GetWindowThreadProcessId(window, out uint id);
        if (id == Environment.ProcessId) return null;
        var text = new StringBuilder(256);
        if (GetWindowText(window, text, text.Capacity) == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)id);
            return new(window, text.ToString(), process.ProcessName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>True when a window belongs to an elevated (administrator) process while we are not.</summary>
    public static bool IsWindowElevated(nint window)
    {
        if (window == 0 || Environment.IsPrivilegedProcess) return false;
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0) return false;
        nint proc = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (proc == 0) return false;
        nint token = 0;
        try
        {
            if (!OpenProcessToken(proc, 0x0008, out token)) return false; // TOKEN_QUERY
            return GetTokenInformation(token, 20, out int elevated, sizeof(int), out _) && elevated != 0; // TokenElevation
        }
        finally
        {
            if (token != 0) CloseHandle(token);
            CloseHandle(proc);
        }
    }

    /// <summary>The windows a person can see, the one used last first.</summary>
    public static List<TargetWindow> Windows()
    {
        var result = new List<TargetWindow>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsShellWindow(window)) return true;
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
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return true;
        }, 0);
        return result;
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
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(nint process, int kind, ref PowerThrottling info, int size);
    [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();

    static bool precise;

    /// <summary>
    /// Asks for 1 ms sleeps while a song plays. Windows 11 drops that for covered or minimised windows, which is
    /// exactly when a game is in front, so background throttling is turned off too.
    /// </summary>
    public static void PreciseTiming(bool on)
    {
        if (on == precise) return;
        precise = on;
        if (on) timeBeginPeriod(1); else timeEndPeriod(1);
        // No mask gives the choice back to Windows.
        var info = new PowerThrottling { Version = 1, ControlMask = on ? 0x1u | 0x4u : 0, StateMask = 0 };
        SetProcessInformation(GetCurrentProcess(), 4, ref info, Marshal.SizeOf<PowerThrottling>());
    }

    // ---- built-in synth ----
    [DllImport("winmm.dll")] public static extern int midiOutOpen(out nint handle, uint device, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] public static extern int midiOutShortMsg(nint handle, uint message);
    [DllImport("winmm.dll")] public static extern int midiOutClose(nint handle);
}
