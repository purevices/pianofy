using Pianofy.Engine;

namespace Pianofy;

/// <summary>Types notes into the focused window.</summary>
sealed class KeyboardOutput : IOutput
{
    const ushort Shift = 0x2A;
    static readonly Dictionary<char, ushort> Scans = BuildScans();

    /// <summary>The window to play into. Zero means any window except our own.</summary>
    public nint Target { get; set; }
    public bool RequireFocus { get; set; } = true;
    /// <summary>How long Shift stays down around sharps, for games that check it once per frame.</summary>
    public int ShiftMs { get; set; } = 8;

    public bool Ready => !Native.OwnWindowFocused()
        && (Target == 0 || !RequireFocus || Native.GetForegroundWindow() == Target);

    public void Press(IReadOnlyList<int> pitches)
    {
        // Shift only surrounds the sharps. Holding it for the note's length would turn
        // every other note of the chord into a sharp as well.
        Native.SendKeys([.. pitches.Where(p => !PianoLayout.IsSharp(p)).Select(Scan)], true);
        ushort[] sharps = [.. pitches.Where(PianoLayout.IsSharp).Select(Scan)];
        if (sharps.Length == 0) return;
        Native.SendKeys([Shift], true);
        try
        {
            Native.SendKeys(sharps, true);
            if (ShiftMs > 0) Thread.Sleep(ShiftMs);
        }
        finally { Native.SendKeys([Shift], false); }
    }

    public void Release(IReadOnlyList<int> pitches) => Native.SendKeys([.. pitches.Select(Scan)], false);

    static ushort Scan(int pitch) => Scans[PianoLayout.PhysicalKey(pitch)];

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

    public void Press(IReadOnlyList<int> pitches)
    {
        Press(pitches, [.. pitches.Select(_ => Expression.Even)]);
    }

    public void Press(IReadOnlyList<int> pitches, IReadOnlyList<int> velocities)
    {
        for (int i = 0; i < pitches.Count; i++)
            Native.midiOutShortMsg(opening!.Result, 0x90u | (uint)pitches[i] << 8 | (uint)velocities[i] << 16);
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
