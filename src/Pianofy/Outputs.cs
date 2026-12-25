using Pianofy.Engine;

namespace Pianofy;

/// <summary>Types notes into the focused window.</summary>
/// <param name="send">Where key presses go. Tests pass their own, so nothing is really typed.</param>
/// <param name="inFront">Whether the window to play into is in front. Tests say so themselves, as with the next one.</param>
/// <param name="shortcut">Whether Ctrl, Alt or a Windows key is down.</param>
sealed class KeyboardOutput(Action<IReadOnlyList<KeyMove>>? send = null, Func<bool>? inFront = null, Func<bool>? shortcut = null) : ITyping
{
    public const ushort Shift = 0x2A, Control = 0x1D, Alt = 0x38, Space = 0x39;
    static readonly Dictionary<char, ushort> Scans = BuildScans();
    readonly Action<IReadOnlyList<KeyMove>> send = send ?? Native.SendKeys;
    readonly HashSet<ushort> down = [], lost = [];
    readonly List<KeyMove> moves = [];
    /// <summary>When Ctrl or Alt last moved for a note. For a moment after that, they may still seem to be down.</summary>
    long own;

    /// <summary>The window to play into. Zero means lock onto the first window clicked during this run.</summary>
    public nint Target { get; set; }
    volatile nint lockedTarget;
    /// <summary>The active target window (explicit or auto-locked for this run).</summary>
    public nint ActiveTarget => Target != 0 ? Target : lockedTarget;
    public bool RequireFocus { get; set; } = true;

    public void ClearLock() => lockedTarget = 0;

    /// <summary>
    /// Not while someone holds Ctrl, Alt or a Windows key: with Ctrl+Tab, a "w" in between would be Ctrl+W and close the tab.
    /// </summary>
    public bool Ready => (inFront is null ? InFront() : inFront())
        && (down.Contains(Control) || Environment.TickCount64 - own < 30 || !(shortcut is null ? Native.ShortcutKeyDown() : shortcut()));

    bool InFront()
    {
        if (Native.OwnWindowFocused()) return false;
        nint fg = Native.GetForegroundWindow();
        if (Target != 0) return !RequireFocus || fg == Target;
        if (lockedTarget != 0 && !Native.IsWindow(lockedTarget)) lockedTarget = 0;
        if (lockedTarget == 0)
        {
            if (fg == 0 || Native.IsShellWindow(fg)) return false;
            lockedTarget = fg;
            return true;
        }
        return !RequireFocus || fg == lockedTarget;
    }

    public void Type(Stroke stroke)
    {
        moves.Clear();
        // The game never saw the keys come up that were let go while another window was in front.
        if (lost.Count > 0 && Ready) { foreach (ushort key in lost) moves.Add(new(key, false)); lost.Clear(); }
        foreach (char key in stroke.Up) Move(Scans[key], false);
        if (stroke.Held != Modifier.Shift) Move(Shift, false);
        if (stroke.Held != Modifier.Control) Move(Control, false);
        // Down and up in one go. Were Alt down any longer, the player's own F4 could become Alt+F4 and close the game.
        if (stroke.Loudness != '\0')
            foreach (var (key, press) in new[] { (Alt, true), (Scans[stroke.Loudness], true), (Scans[stroke.Loudness], false), (Alt, false) }) moves.Add(new(key, press));
        Move(Space, stroke.Space);
        // Shift is only down around the sharps. Held for a note's length it would turn all the others into sharps as well.
        Move(Shift, stroke.Held == Modifier.Shift);
        Move(Control, stroke.Held == Modifier.Control);
        foreach (char key in stroke.Down) Move(Scans[key], true);
        if (moves.Count == 0) return;
        if (!Ready) foreach (var move in moves) if (!move.Down) lost.Add(move.Scan);
        send(moves);
        if (moves.Exists(m => m.Scan is Control or Alt)) own = Environment.TickCount64;
    }

    void Move(ushort key, bool press)
    {
        if (press ? down.Add(key) : down.Remove(key)) moves.Add(new(key, press));
    }

    static Dictionary<char, ushort> BuildScans()
    {
        var map = new Dictionary<char, ushort>();
        foreach (var (row, first) in new[] { ("1234567890", 0x02), ("qwertyuiop", 0x10), ("asdfghjkl", 0x1E), ("zxcvbnm", 0x2C) })
            for (int i = 0; i < row.Length; i++) map[row[i]] = (ushort)(first + i);
        return map;
    }
}

/// <summary>Plays notes through the synthesiser built into Windows.</summary>
sealed class SynthOutput : IPiano
{
    Task<nint>? opening;
    volatile float volume = 1;

    public double Volume
    {
        get => volume;
        set => volume = (float)Math.Clamp(value, 0, 1);
    }

    /// <summary>Opening the synth can take seconds, so it happens off the playback thread.</summary>
    public void Open() => opening ??= Task.Run(() =>
        Native.midiOutOpen(out nint h, 0xFFFFFFFF, 0, 0, 0) == 0 ? h : 0);

    public bool Ready
    {
        get
        {
            Open();
            if (!opening!.IsCompleted) return false;
            if (opening.Result != 0) return true;
            opening = null; // Try again the next time Play is pressed.
            throw new InvalidOperationException("Windows couldn't open its built-in piano sound.");
        }
    }

    public void Press(IReadOnlyList<int> pitches, IReadOnlyList<int> velocities)
    {
        float vol = volume;
        if (vol <= 0) return;
        for (int i = 0; i < pitches.Count; i++)
        {
            int v = Math.Clamp((int)Math.Round(velocities[i] * vol), 1, 127);
            Native.midiOutShortMsg(opening!.Result, 0x90u | (uint)pitches[i] << 8 | (uint)v << 16);
        }
    }

    public void Pedal(bool down) => Native.midiOutShortMsg(opening!.Result, 0xB0u | 64u << 8 | (down ? 127u : 0) << 16);

    public void Release(IReadOnlyList<int> pitches)
    {
        foreach (int p in pitches) Native.midiOutShortMsg(opening!.Result, 0x80u | (uint)p << 8);
    }

    public void Dispose()
    {
        // Still opening: Windows cleans up when the process ends.
        if (opening is { IsCompletedSuccessfully: true, Result: not 0 }) Native.midiOutClose(opening.Result);
    }
}
