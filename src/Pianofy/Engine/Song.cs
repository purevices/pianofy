namespace Pianofy.Engine;

/// <summary>One note. Start and Length are in song units: slots for text sheets, seconds for MIDI.</summary>
/// <param name="Velocity">How hard it is played, 1 to 127, or 0 when the song doesn't say.</param>
public readonly record struct Note(double Start, double Length, int Pitch, int Velocity = 0);

/// <param name="ChangesTempo">A text sheet with #BPM lines, so its slots are not all the same length.</param>
public sealed record Song(string Title, string Path, bool IsMidi, Note[] Notes, double Length, int Skipped, bool ChangesTempo = false)
{
    /// <summary>The sustain pedal as recorded in a MIDI file. Empty if it has none.</summary>
    public PedalMove[] Pedal { get; init; } = [];
    /// <summary>A text sheet whose rhythm follows how it is typed, and not the same time for every note.</summary>
    public bool IsSpaced { get; init; }
    /// <summary>The rhythm of a real recording that a text sheet was given, the way it is saved.</summary>
    public string? Rhythm { get; init; }
    public bool IsRecorded => Rhythm is not null;
    /// <summary>How many chords have only one of their two brackets.</summary>
    public int MissingBrackets { get; init; }
    /// <summary>Sample of distinct characters that were not piano keys.</summary>
    public string UnknownChars { get; init; } = "";

    /// <summary>What looks wrong in a sheet, in words for the user. Null when nothing does.</summary>
    public string? Doubts => Skipped + MissingBrackets == 0 ? null : string.Join(" · ", new[]
    {
        Skipped > 0 ? $"{Skipped:N0} not piano keys ({UnknownChars})" : null,
        MissingBrackets > 0 ? MissingBrackets == 1 ? "1 bracket missing" : $"{MissingBrackets:N0} brackets missing" : null,
    }.OfType<string>());
}

/// <summary>The 61-key Virtual Piano layout, C2 to C7, and the keys at both ends that some games add to it.</summary>
public static class PianoLayout
{
    public const int Low = 36, High = 96;
    public const string Keys = "1!2@34$5%6^78*9(0qQwWeErtTyYuiIoOpPasSdDfgGhHjJklLzZxcCvVbBnm";
    const string ShiftedDigits = "!@$%^*(", PlainDigits = "1245689";

    /// <summary>The letter or symbol of a pitch, as sheets write it.</summary>
    public static char KeyFor(int pitch) => pitch < Low ? BelowKeys[pitch - Lowest] : pitch > High ? AboveKeys[pitch - High - 1] : Keys[pitch - Low];

    public static int? PitchFor(char key)
    {
        int i = Keys.IndexOf(key);
        return i < 0 ? null : Low + i;
    }

    /// <summary>
    /// The whole piano, A0 to C8. Games with an 88-key setting reach the notes beyond the 61 keys with Ctrl.
    /// Three separate players for the same games use exactly these keys: Tessera Piano, MIDI++ and nanoMIDIPlayer.
    /// </summary>
    public const int Lowest = 21, Highest = 108;
    const string BelowKeys = "1234567890qwert", AboveKeys = "yuiopasdfghj";

    public static bool IsSharp(int pitch) => (pitch % 12) is 1 or 3 or 6 or 8 or 10;

    /// <summary>The unshifted key that is physically pressed for a pitch.</summary>
    public static char PhysicalKey(int pitch)
    {
        char c = KeyFor(pitch);
        int i = ShiftedDigits.IndexOf(c);
        return i >= 0 ? PlainDigits[i] : char.ToLowerInvariant(c);
    }

    /// <summary>The key a pitch is typed with, and what is held down with it.</summary>
    public static (char Key, Modifier With) Typed(int pitch) =>
        (PhysicalKey(pitch), pitch is < Low or > High ? Modifier.Control : IsSharp(pitch) ? Modifier.Shift : Modifier.None);

    /// <summary>Moves a pitch by whole octaves until it is on the keyboard.</summary>
    public static int Fold(int pitch, int low = Low, int high = High)
    {
        while (pitch < low) pitch += 12;
        while (pitch > high) pitch -= 12;
        return pitch;
    }

    /// <summary>
    /// The shift within an octave that best fits the 61-key range, weighting melody and bass higher,
    /// avoiding natural+sharp collisions on the same key, and minimizing sharps.
    /// </summary>
    public static int BestTranspose(IReadOnlyCollection<Note> notes)
    {
        if (notes.Count == 0) return 0;
        var weighted = new List<(int Pitch, int Weight)>(notes.Count);
        var chords = notes.GroupBy(n => n.Start).ToArray();
        foreach (var chord in chords)
        {
            int low = chord.Min(n => n.Pitch), high = chord.Max(n => n.Pitch);
            foreach (var n in chord)
                weighted.Add((n.Pitch, n.Pitch == high || n.Pitch == low ? 3 : 1));
        }

        return Enumerable.Range(-12, 25)
            .OrderBy(t => weighted.Where(w => w.Pitch + t is < Low or > High).Sum(w => w.Weight))
            .ThenBy(t => chords.Sum(c =>
            {
                var keys = c.Select(n => Fold(n.Pitch + t)).Distinct().ToArray();
                return keys.Length - keys.Select(PhysicalKey).Distinct().Count();
            }))
            .ThenBy(t => weighted.Where(w => IsSharp(w.Pitch + t)).Sum(w => w.Weight))
            .ThenBy(Math.Abs)
            .First();
    }
}
