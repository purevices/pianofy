namespace Pianofy.Engine;

/// <param name="UnitSeconds">Seconds per song unit at normal speed.</param>
/// <param name="Feel">0 is exact, 1 is loose. Moves notes around the beat without changing the song's length.</param>
/// <param name="Mistakes">0 is none, 1 is a clumsy player.</param>
/// <param name="Expressive">Soft and loud notes and the sustain pedal, for outputs that can play them.</param>
public sealed record PlaySettings(
    double UnitSeconds = 1, double Speed = 1, double Hold = 0.9,
    double Feel = 0, double Mistakes = 0, int Transpose = 0, int Seed = 1, bool Expressive = true)
{
    public double UnitsPerSecond => Speed / UnitSeconds;
}

/// <summary>A key press, in song units.</summary>
public readonly record struct Hit(double Time, double Release, int Pitch, int Velocity = Expression.Even);

public sealed class Schedule
{
    public static readonly Schedule Empty = new([], [], 0);
    public IReadOnlyList<Hit> Hits { get; }
    public IReadOnlyList<PedalMove> Pedal { get; }
    public double LongestHit { get; }

    Schedule(Hit[] hits, PedalMove[] pedal, double longest) { Hits = hits; Pedal = pedal; LongestHit = longest; }

    public bool PedalAt(double time)
    {
        int lo = 0, hi = Pedal.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Pedal[mid].Time <= time) lo = mid + 1; else hi = mid; }
        return lo > 0 && Pedal[lo - 1].Down;
    }

    /// <summary>Index of the first hit at or after a time.</summary>
    public int IndexAt(double time)
    {
        int lo = 0, hi = Hits.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Hits[mid].Time < time) lo = mid + 1; else hi = mid; }
        return lo;
    }

    public static Schedule Build(Song song, PlaySettings s)
    {
        var random = new Random(s.Seed);
        double perSecond = s.UnitsPerSecond;
        var hits = new List<Hit>(song.Notes.Length);
        double previous = 0;

        foreach (var chord in song.Notes.GroupBy(n => n.Start).OrderBy(g => g.Key))
        {
            double start = chord.Key, seconds = start / perSecond;
            // Never drift past a third of the gap to the previous notes, so fast runs stay in order.
            double limit = Math.Max(0, (start - previous) / 3);
            double lean = s.Feel * (0.018 * Gaussian(random) + 0.02 * Math.Sin(seconds * 0.9));
            double offset = Math.Clamp(lean * perSecond, -limit, limit);
            double spread = Math.Min(0.03 * s.Feel * perSecond, limit);

            var ordered = chord.OrderBy(n => n.Pitch).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                double roll = ordered.Length == 1 ? 0 : spread * (i + random.NextDouble()) / ordered.Length;
                double holdJitter = 1 + s.Feel * 0.25 * (random.NextDouble() * 2 - 1);
                double chance = random.NextDouble();
                bool up = random.Next(2) == 0;
                if (chance < 0.05 * s.Mistakes) continue;

                int pitch = ordered[i].Pitch + s.Transpose;
                if (chance > 1 - 0.03 * s.Mistakes) pitch += up ? 1 : -1;

                double time = Math.Max(0, start + offset + roll);
                double hold = Math.Max(ordered[i].Length * s.Hold * holdJitter, 0.02 * perSecond);
                hits.Add(new(time, time + hold, PianoLayout.Fold(pitch), s.Expressive && ordered[i].Velocity > 0 ? ordered[i].Velocity : Expression.Even));
            }
            previous = start;
        }

        var sorted = hits.OrderBy(h => h.Time).ToArray();

        // Lift a key shortly before it is needed again, so repeats register as separate presses.
        var next = new Dictionary<char, double>();
        double gap = 0.02 * perSecond, longest = 0;
        for (int i = sorted.Length - 1; i >= 0; i--)
        {
            var h = sorted[i];
            char key = PianoLayout.PhysicalKey(h.Pitch);
            if (next.TryGetValue(key, out double again) && h.Release > again - gap)
                sorted[i] = h with { Release = Math.Max(again - gap, (h.Time + again) / 2) };
            next[key] = h.Time;
            longest = Math.Max(longest, sorted[i].Release - h.Time);
        }
        if (!s.Expressive) return new(sorted, [], longest);
        if (!Expression.HasLoudness(song)) Expression.Shape(sorted, perSecond, s.Seed);
        // A MIDI file already says how long each note rings, so only sheets get a pedal of our own.
        return new(sorted, song.IsMidi ? song.Pedal : Expression.Pedal(sorted, perSecond), longest);
    }

    static double Gaussian(Random r) =>
        Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
}
