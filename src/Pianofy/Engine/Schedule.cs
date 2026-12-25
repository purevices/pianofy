namespace Pianofy.Engine;

/// <param name="UnitSeconds">Seconds per song unit at normal speed.</param>
/// <param name="Hold">How long a note is held, of the time it has. 0.9 plays a MIDI file's notes as long as they were recorded.</param>
/// <param name="Feel">0 is exact, 1 is loose. Moves notes around the beat without changing the song's length.</param>
/// <param name="Mistakes">0 is none, 1 is a clumsy player.</param>
/// <param name="Strength">How much soft and loud, breath and slowing at the end a song gets. 0 is none, 1 is usual, 2 is a lot.</param>
/// <param name="Sustain">Uses the sustain pedal.</param>
/// <param name="Fps">Frames per second of the game being played into.</param>
/// <param name="Wide">Uses all 88 keys, for games that have them.</param>
/// <param name="Pedal">What the pedal is in the game being played into.</param>
/// <param name="Loudness">Tells the game how loud each chord is, for games that want to know.</param>
public sealed record PlaySettings(
    double UnitSeconds = 1, double Speed = 1, double Hold = 0.9,
    double Feel = 0, double Mistakes = 0, int Transpose = 0, int Seed = 1,
    double Strength = 1, bool Sustain = true, int Fps = 60, bool Wide = false, GamePedal Pedal = GamePedal.Keys, bool Loudness = false)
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
    /// <summary>When the last note has ended. Slowing down at the end makes this a little later than the song's own length.</summary>
    public double Length { get; }

    Schedule(Hit[] hits, PedalMove[] pedal, double length)
    {
        (Hits, Pedal, Length) = (hits, pedal, length);
        LongestHit = hits.Length == 0 ? 0 : hits.Max(h => h.Release - h.Time);
    }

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
        double perSecond = s.UnitsPerSecond, length = song.Length;
        var (low, high) = s.Wide ? (PianoLayout.Lowest, PianoLayout.Highest) : (PianoLayout.Low, PianoLayout.High);
        var notes = Arranger.Fit(song, s.Transpose, low, high);
        if (!Expression.HasLoudness(song)) Expression.Shape(notes, perSecond, s.Seed);
        Expression.Scale(notes, s.Strength);
        // A MIDI file and a recording take their own time.
        if (!song.IsMidi && !song.IsRecorded) length = Expression.Breathe(notes, length, perSecond, s.Strength);
        var hits = Perform(notes, song.IsMidi, s, low, high);
        if (hits.Length == 0) return Empty;

        // Lift a key shortly before it is needed again, so repeats are heard as separate notes.
        var next = new Dictionary<int, double>();
        double gap = 0.02 * perSecond;
        for (int i = hits.Length - 1; i >= 0; i--)
        {
            var h = hits[i];
            if (next.TryGetValue(h.Pitch, out double again) && h.Release > again - gap)
                hits[i] = h with { Release = Math.Max(again - gap, (h.Time + again) / 2) };
            next[h.Pitch] = h.Time;
        }

        // A MIDI file already says how long each note rings, so only sheets get a pedal of our own.
        return new(hits, !s.Sustain ? [] : song.IsMidi ? song.Pedal : Expression.Pedal(hits, perSecond), length);
    }

    /// <summary>Gives every note its moment, a little before or after the beat the way hands do it.</summary>
    static Hit[] Perform(Note[] notes, bool midi, PlaySettings s, int low, int high)
    {
        var random = new Random(s.Seed);
        var drift = new Drift(random);
        double perSecond = s.UnitsPerSecond, previous = 0;
        var hits = new List<Hit>(notes.Length);
        var chords = notes.GroupBy(n => n.Start).OrderBy(g => g.Key).Select(g => g.OrderBy(n => n.Pitch).ToArray()).ToArray();
        for (int c = 0; c < chords.Length; c++)
        {
            var chord = chords[c];
            double start = chord[0].Start, after = c + 1 < chords.Length ? chords[c + 1][0].Start - start : double.MaxValue;
            // Never drift past a third of the gap to the previous notes, so fast runs stay in order.
            double limit = Math.Max(0, (start - previous) / 3);
            double lean = s.Feel * 0.012 * drift.Next() * perSecond;
            // Wide and full chords are rolled from the bottom up when there is time for it. The tune still lands on the beat.
            bool full = chord.Length > 4 || chord.Length > 2 && chord[^1].Pitch - chord[0].Pitch > 16;
            double roll = s.Feel * (full ? Math.Min(0.1 * perSecond, 0.25 * after) : 0.012 * perSecond);

            for (int i = 0; i < chord.Length; i++)
            {
                double early = chord.Length == 1 ? 0 : roll * (chord.Length - 1 - i + 0.5 * (random.NextDouble() - 0.5)) / (chord.Length - 1);
                double holdJitter = 1 + s.Feel * 0.25 * (random.NextDouble() * 2 - 1);
                double chance = random.NextDouble();
                bool up = random.Next(2) == 0;
                if (chance < 0.05 * s.Mistakes) continue;

                int pitch = chord[i].Pitch;
                if (chance > 1 - 0.03 * s.Mistakes) pitch = PianoLayout.Fold(pitch + (up ? 1 : -1), low, high);

                double time = Math.Max(0, start + Math.Clamp(lean - Math.Max(0, early), -limit, limit));
                double length = chord[i].Length * (midi ? Math.Min(1, s.Hold / 0.9) : s.Hold);
                hits.Add(new(time, time + Math.Max(length * holdJitter, 0.02 * perSecond), pitch, chord[i].Velocity));
            }
            previous = start;
        }
        return [.. hits.OrderBy(h => h.Time)];
    }

    /// <summary>
    /// The way people wander around a beat: slowly and quickly at once, each note depending a little on those before.
    /// Adds up numbers that are renewed every 1, 2, 4, 8 and 16 notes, which gives about the 1/f mix measured in players.
    /// </summary>
    sealed class Drift(Random random)
    {
        const int Layers = 5;
        readonly double[] layers = [.. Enumerable.Range(0, Layers).Select(_ => Gaussian(random))];
        int count;

        public double Next()
        {
            count++;
            for (int i = 0; i < Layers; i++) if (count % (1 << i) == 0) layers[i] = Gaussian(random);
            return layers.Sum() / Math.Sqrt(Layers);
        }

        static double Gaussian(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
    }
}
