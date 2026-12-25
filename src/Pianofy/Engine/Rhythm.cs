using System.Globalization;

namespace Pianofy.Engine;

/// <summary>The rhythm a real recording plays a sheet with. It is kept in the sheet's file, as the wait after each chord in hundredths of a step.</summary>
public static class Rhythm
{
    const int PerStep = 100;

    /// <summary>Every wait in a sheet, going by when a recording plays the chords.</summary>
    /// <remarks>
    /// Where the recording doesn't have a chord, the wait is what this kind of gap usually turned out to be. After hearing
    /// a minute of a song, that is within 50 ms for 65% of the rest, and the spacing of the sheet for 55%.
    /// </remarks>
    public static int[] Of(Song sheet, SheetMatch match)
    {
        double[] starts = Starts(sheet), times = match.Times;
        var waits = new double[starts.Length - 1];
        var heard = Enumerable.Range(0, waits.Length).Where(i => match.Follows[i + 1]).ToArray();
        foreach (int i in heard) waits[i] = times[i + 1] - times[i];
        var usual = heard.GroupBy(Kind).Where(g => g.Count() >= 4).ToDictionary(g => g.Key, g => Middle(g.Select(i => waits[i])));
        for (int i = 0; i < waits.Length; i++)
            if (!match.Follows[i + 1]) waits[i] = usual.GetValueOrDefault(Kind(i), (starts[i + 1] - starts[i]) * match.Step);
        // Two chords found at the same moment are still two chords. The one after them keeps its place.
        for (int i = 0; i < waits.Length; i++)
        {
            double least = Math.Min(0.05, (starts[i + 1] - starts[i]) * match.Step / 2), late = least - waits[i];
            if (late <= 0) continue;
            waits[i] = least;
            if (i + 1 < waits.Length) waits[i + 1] -= late;
        }
        return [.. waits.Select(w => (int)Math.Round(Math.Max(w, 0) / match.Step * PerStep))];

        int Kind(int i) => (int)Math.Round((starts[i + 1] - starts[i]) * 16);
    }

    static double Middle(IEnumerable<double> of) { double[] sorted = [.. of.Order()]; return sorted[sorted.Length / 2]; }

    /// <summary>The sheet with this rhythm. Null when it has other notes now.</summary>
    public static Song? Apply(Song sheet, string saved)
    {
        double[] old = Starts(sheet);
        if (Read(saved, sheet) is not { } waits || waits.Length != old.Length - 1) return null;
        var now = new double[old.Length];
        for (int i = 0; i < waits.Length; i++) now[i + 1] = now[i] + waits[i] / (double)PerStep;

        // Everything between two chords moves along with them, so a note still ends where the sheet ends it.
        double At(double time)
        {
            int i = Array.BinarySearch(old, time);
            if (i >= 0) return now[i];
            i = ~i - 1;
            return i < 0 ? time - old[0] : i == old.Length - 1 ? now[i] + time - old[i] : now[i] + (time - old[i]) / (old[i + 1] - old[i]) * (now[i + 1] - now[i]);
        }
        return sheet with
        {
            Notes = [.. sheet.Notes.Select(n => n with { Start = At(n.Start), Length = At(n.Start + n.Length) - At(n.Start) })],
            Length = At(sheet.Length),
            ChangesTempo = false,
            Rhythm = saved,
        };
    }

    /// <summary>The waits as text: which notes they belong to, the tempo of the recording, then two characters for each.</summary>
    public static string Write(Song sheet, int[] waits, double bpm, double perBeat)
    {
        var bytes = new List<byte>(waits.Length + waits.Length / 4);
        foreach (int wait in waits)
        {
            int left = wait;
            for (; left > 127; left >>= 7) bytes.Add((byte)(left & 127 | 128));
            bytes.Add((byte)left);
        }
        return string.Create(CultureInfo.InvariantCulture, $"{Mark(sheet):x8} {bpm} {perBeat:0.####} {Convert.ToBase64String([.. bytes])}");
    }

    /// <summary>The tempo of the recording. Null when it can't be read.</summary>
    public static (double Bpm, double PerBeat)? Tempo(string saved) => saved.Split(' ') is [_, var bpm, var perBeat, _]
        && double.TryParse(bpm, NumberStyles.Float, CultureInfo.InvariantCulture, out double beats) && beats is >= 1 and <= 2000
        && double.TryParse(perBeat, NumberStyles.Float, CultureInfo.InvariantCulture, out double steps) && steps is >= 0.05 and <= 64 ? (beats, steps) : null;

    static int[]? Read(string saved, Song sheet)
    {
        if (Tempo(saved) is null || saved.Split(' ') is not [var mark, _, _, var data] || !uint.TryParse(mark, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint of) || of != Mark(sheet)) return null;
        var bytes = new byte[data.Length];
        if (!Convert.TryFromBase64String(data, bytes, out int count)) return null;
        var waits = new List<int>();
        for (int i = 0, wait = 0, shift = 0; i < count; i++)
        {
            wait |= (bytes[i] & 127) << shift;
            shift += 7;
            if (bytes[i] < 128) { waits.Add(wait); (wait, shift) = (0, 0); }
            else if (shift > 21) return null;
        }
        return [.. waits];
    }

    /// <summary>A number that changes when any note does.</summary>
    static uint Mark(Song sheet)
    {
        uint mark = 2166136261;
        double last = -1;
        foreach (var note in sheet.Notes)
        {
            mark = (mark ^ (uint)(note.Start == last ? note.Pitch : note.Pitch + 128)) * 16777619;
            last = note.Start;
        }
        return mark;
    }

    static double[] Starts(Song sheet) => [.. sheet.Notes.Select(n => n.Start).Distinct().Order()];
}
