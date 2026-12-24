namespace Pianofy.Engine;

/// <summary>One note. Start and Length are in song units: slots for text sheets, seconds for MIDI.</summary>
/// <param name="Velocity">How hard it is played, 1 to 127, or 0 when the song doesn't say.</param>
public readonly record struct Note(double Start, double Length, int Pitch, int Velocity = 0);

/// <param name="ChangesTempo">A text sheet with #BPM lines, so its slots are not all the same length.</param>
public sealed record Song(string Title, string Path, bool IsMidi, Note[] Notes, double Length, int Skipped, bool ChangesTempo = false)
{
    /// <summary>The sustain pedal as recorded in a MIDI file. Empty if it has none.</summary>
    public PedalMove[] Pedal { get; init; } = [];
}

/// <summary>The 61-key Virtual Piano layout, C2 to C7.</summary>
public static class PianoLayout
{
    public const int Low = 36, High = 96;
    public const string Keys = "1!2@34$5%6^78*9(0qQwWeErtTyYuiIoOpPasSdDfgGhHjJklLzZxcCvVbBnm";
    const string ShiftedDigits = "!@$%^*(", PlainDigits = "1245689";

    public static char KeyFor(int pitch) => Keys[pitch - Low];

    public static int? PitchFor(char key)
    {
        int i = Keys.IndexOf(key);
        return i < 0 ? null : Low + i;
    }

    public static bool IsSharp(int pitch) => (pitch % 12) is 1 or 3 or 6 or 8 or 10;

    /// <summary>The unshifted key that is physically pressed for a pitch.</summary>
    public static char PhysicalKey(int pitch)
    {
        char c = KeyFor(pitch);
        int i = ShiftedDigits.IndexOf(c);
        return i >= 0 ? PlainDigits[i] : char.ToLowerInvariant(c);
    }

    /// <summary>Moves a pitch by whole octaves until it is on the keyboard.</summary>
    public static int Fold(int pitch)
    {
        while (pitch < Low) pitch += 12;
        while (pitch > High) pitch -= 12;
        return pitch;
    }

    /// <summary>The shift within an octave that keeps most notes in range, then needs the fewest sharps.</summary>
    public static int BestTranspose(IReadOnlyCollection<Note> notes) =>
        Enumerable.Range(-12, 25)
            .OrderBy(t => notes.Count(n => n.Pitch + t is < Low or > High))
            .ThenBy(t => notes.Count(n => IsSharp(n.Pitch + t)))
            .ThenBy(Math.Abs)
            .First();
}
