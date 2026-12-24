namespace Pianofy.Engine;

/// <summary>Moves of the sustain pedal, in song units.</summary>
public readonly record struct PedalMove(double Time, bool Down);

/// <summary>
/// Plays the way a pianist would when a song doesn't say how: melody above the chords, softer fast notes,
/// and a pedal that changes with the harmony. The numbers are choices, not measurements.
/// </summary>
static class Expression
{
    public const int Even = 80;

    /// <summary>True when a song has real loudness of its own. Many MIDI files give every note the same.</summary>
    public static bool HasLoudness(Song song) => song.Notes.Select(n => n.Velocity).Distinct().Count() > 2;

    public static void Shape(Hit[] hits, double perSecond, int seed)
    {
        var random = new Random(seed);
        double melody = 0, melodyAt = double.MinValue, before = double.MinValue;
        foreach (var (from, to) in Chords(hits, perSecond))
        {
            double time = hits[from].Time, gap = (time - before) / perSecond;
            int top = Enumerable.Range(from, to - from).Max(i => hits[i].Pitch), low = Enumerable.Range(from, to - from).Min(i => hits[i].Pitch);
            // Notes well below the recent tune are accompaniment, even when they come one at a time.
            bool tune = top >= 57 && (to - from >= 3 || top >= melody - 7 || (time - melodyAt) / perSecond > 1.5);
            double rise = tune && melody > 0 ? Math.Clamp((top - melody) * 0.6, -3, 5) : 0;
            double phrase = 4 * Math.Sin(time / perSecond * 0.7) - (gap < 0.13 ? 6 : 0);
            for (int i = from; i < to; i++)
            {
                double v = hits[i].Pitch == top ? (tune ? 84 + rise : 66) : hits[i].Pitch == low ? 64 : 58;
                v += phrase + random.NextDouble() * 6 - 3;
                hits[i] = hits[i] with { Velocity = (int)Math.Clamp(v, 35, 105) };
            }
            if (tune) (melody, melodyAt) = (top, time);
            before = time;
        }
    }

    public static PedalMove[] Pedal(Hit[] hits, double perSecond)
    {
        var moves = new List<PedalMove>();
        var ringing = new List<int>();
        var chords = Chords(hits, perSecond).ToArray();
        bool down = false;
        double since = 0;
        for (int c = 0; c < chords.Length; c++)
        {
            var (from, to) = chords[c];
            double time = hits[from].Time;
            int[] now = [.. hits[from..to].Select(h => h.Pitch)];
            double next = c + 1 < chords.Length ? (hits[chords[c + 1].From].Time - time) / perSecond : 1;
            bool newBass = ringing.Count > 0 && now.Min() < 55 && now.Min() % 12 != ringing.Min() % 12;
            bool blurs = now.Any(p => ringing.Any(r => Math.Abs(p - r) is 1 or 2));
            if (down && (newBass || blurs || (time - since) / perSecond > 4))
            {
                moves.Add(new(time, false));
                down = false;
            }
            // Pressed again just after the notes, so the old harmony is gone. Quick runs stay dry.
            if (!down && next >= 0.16)
            {
                moves.Add(new(time + 0.07 * perSecond, true));
                down = true;
                since = time;
                ringing.Clear();
            }
            if (down) ringing.AddRange(now);
        }
        if (down) moves.Add(new(hits.Max(h => h.Release), false));
        return [.. moves];
    }

    /// <summary>Notes that start together, or rolled closely enough to sound that way.</summary>
    static IEnumerable<(int From, int To)> Chords(Hit[] hits, double perSecond)
    {
        for (int from = 0, to; from < hits.Length; from = to)
        {
            to = from + 1;
            while (to < hits.Length && hits[to].Time - hits[from].Time < 0.035 * perSecond) to++;
            yield return (from, to);
        }
    }
}
