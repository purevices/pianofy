namespace Pianofy.Engine;

/// <summary>Moves of the sustain pedal, in song units.</summary>
public readonly record struct PedalMove(double Time, bool Down);

/// <summary>
/// Plays the way a pianist would when a song doesn't say how: the tune above the chords, a chorus louder than a verse, a
/// breath after a rest, a slower ending, and a pedal that changes with the harmony. In between the beat stays steady,
/// because listeners rate that above a tempo that wanders.
/// </summary>
static class Expression
{
    public const int Even = 80;
    /// <summary>Notes closer than this, in seconds, are one chord.</summary>
    const double Together = 0.035;

    /// <summary>True when a song has real loudness of its own. Many MIDI files give every note the same.</summary>
    public static bool HasLoudness(Song song) => song.Notes.Select(n => n.Velocity).Distinct().Count() > 2;

    // ---- loudness ----
    /// <summary>
    /// Gives every note the loudness it has at the usual strength. Pianists play higher notes and fuller passages louder,
    /// and anything over a deep bass. How much was learned from half the performances in POP909, and it holds for the
    /// other half and for concert pianists.
    /// </summary>
    public static void Shape(Note[] notes, double perSecond, int seed)
    {
        var chords = Chords(notes, n => n.Start, perSecond).ToArray();
        if (chords.Length == 0) return;
        double[] times = [.. chords.Select(c => notes[c.From].Start / perSecond)];
        int[] tops = [.. chords.Select(c => notes[c.From..c.To].Max(n => n.Pitch))], lows = [.. chords.Select(c => notes[c.From..c.To].Min(n => n.Pitch))];
        int First(double time) => Array.BinarySearch(times, time) is var i && i < 0 ? ~i : i;
        int Before(double time) => First(time) is var c && c < chords.Length ? chords[c].From : notes.Length;
        Range Near(int chord, double seconds) => First(times[chord] - seconds)..First(times[chord] + seconds);

        const double Passage = 12;
        double usual = notes.Length * 2 * Passage / times[^1];
        var loud = new double[notes.Length];
        for (int c = 0; c < chords.Length; c++)
        {
            var (from, to) = chords[c];
            double full = (Before(times[c] + Passage) - Before(times[c] - Passage)) / usual, bass = lows[Near(c, 4)].Average();
            // Single notes well below others around them are accompaniment.
            bool tune = to - from >= 3 || tops[c] >= tops[Near(c, 0.5)].Max() - 7;
            for (int i = from; i < to; i++)
                loud[i] = 1.1 * Math.Max(notes[i].Pitch, 54) + (tune && notes[i].Pitch == tops[c] ? 10 : 0) + 24 * Math.Min(full, 2) - 0.8 * bass;
        }

        double middle = loud.Average();
        var random = new Random(seed);
        for (int i = 0; i < notes.Length; i++)
            notes[i] = notes[i] with { Velocity = (int)Math.Clamp(72 + loud[i] - middle + random.NextDouble() * 5 - 2.5, 30, 110) };
    }

    /// <summary>Brings loud and soft closer together or further apart. 0 plays every note alike, 1 leaves the song as it is.</summary>
    public static void Scale(Note[] notes, double strength)
    {
        if (strength == 1 || notes.Length == 0) return;
        double middle = notes.Average(n => n.Velocity), around = Even + (middle - Even) * Math.Min(strength, 1);
        for (int i = 0; i < notes.Length; i++)
            notes[i] = notes[i] with { Velocity = (int)Math.Round(Math.Clamp(around + (notes[i].Velocity - middle) * strength, 15, 127)) };
    }

    // ---- timing ----
    /// <summary>Lets the music breathe after a rest and slow down into its last chord. Returns when it ends now.</summary>
    public static double Breathe(Note[] notes, double length, double perSecond, double strength)
    {
        var chords = Chords(notes, n => n.Start, perSecond).ToArray();
        if (strength <= 0 || chords.Length < 2) return length;
        int[] phrases = Phrases(chords, notes, perSecond);
        double Start(int chord) => notes[chords[chord].From].Start;

        // Each phrase comes in a moment late and is back on the beat within a second, so nothing adds up.
        const double Late = 0.04, Back = 1;
        var breaths = phrases[1..^1].Select(c => (At: Start(c), By: Math.Min(Late * strength, 0.1 * (Start(c) - Start(c - 1)) / perSecond) * perSecond)).ToArray();
        double Breath(double time)
        {
            int i = Array.FindLastIndex(breaths, b => b.At <= time);
            return i < 0 ? time : time + breaths[i].By * Math.Max(0, 1 - (time - breaths[i].At) / (Back * perSecond));
        }

        // The way runners come to a stop, which is also how people like music to end: Friberg and Sundberg (1999).
        // Only for something long enough to have an ending.
        double last = Start(chords.Length - 1), window = Math.Min(3 * perSecond, 0.1 * last), slowest = Math.Max(1 - 0.35 * strength, 0.3);
        bool ends = chords.Length >= 32 && window > 1.5 * perSecond;
        double a = Math.Pow(slowest, 3) - 1, stretch = (Math.Pow(1 + a, 2 / 3.0) - 1) / (a * 2 / 3) - 1;
        double Slow(double time)
        {
            double x = (time - last) / window + 1;
            return !ends || x <= 0 ? time
                : x >= 1 ? last + stretch * window + (time - last) / slowest
                : last - window + window * (Math.Pow(1 + a * x, 2 / 3.0) - 1) / (a * 2 / 3);
        }

        double Move(double time) => Slow(Breath(time));
        for (int i = 0; i < notes.Length; i++)
        {
            double start = Move(notes[i].Start);
            notes[i] = notes[i] with { Start = start, Length = Move(notes[i].Start + notes[i].Length) - start };
        }
        return Move(length);
    }

    /// <summary>The first chord of each phrase, and one past the last chord. A phrase starts after a rest clearly longer than the notes around it.</summary>
    static int[] Phrases((int From, int To)[] chords, Note[] notes, double perSecond)
    {
        double[] gaps = [.. chords.Zip(chords.Skip(1), (a, b) => (notes[b.From].Start - notes[a.From].Start) / perSecond)];
        var starts = new List<int> { 0 };
        for (int i = 0; i < gaps.Length; i++)
        {
            double[] near = [.. gaps[Math.Max(0, i - 8)..Math.Min(gaps.Length, i + 9)].Order()];
            if (gaps[i] > Math.Max(0.3, 1.8 * near[near.Length / 2])) starts.Add(i + 1);
        }
        return [.. starts, chords.Length];
    }

    // ---- pedal ----
    public static PedalMove[] Pedal(Hit[] hits, double perSecond)
    {
        var moves = new List<PedalMove>();
        var ringing = new List<int>();
        var chords = Chords(hits, h => h.Time, perSecond).ToArray();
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
    static IEnumerable<(int From, int To)> Chords<T>(T[] notes, Func<T, double> start, double perSecond)
    {
        for (int from = 0, to; from < notes.Length; from = to)
        {
            to = from + 1;
            while (to < notes.Length && start(notes[to]) - start(notes[from]) < Together * perSecond) to++;
            yield return (from, to);
        }
    }
}
