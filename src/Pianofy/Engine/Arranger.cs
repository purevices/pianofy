namespace Pianofy.Engine;

/// <summary>
/// Fits music to the keys there are, the way someone arranging it would: whole phrases move by an octave rather than
/// single notes, and the tune and the bass come before everything between them.
/// </summary>
static class Arranger
{
    /// <summary>What it costs to move a note that would have fitted, and to break a line in two.</summary>
    const double Needless = 0.5, Break = 2;
    /// <summary>How far from the end of the keyboard a line still belongs to it. Notes further in are the other hand.</summary>
    const int Reach = 36;
    /// <summary>More notes at once than this are a crowd. Only MIDI files are thinned out: a sheet says what to press.</summary>
    const int Crowd = 8;

    /// <summary>One note while it is being placed.</summary>
    sealed class Placed(Note note, int pitch)
    {
        public Note Note = note;
        public int Pitch = pitch;
        /// <summary>The highest note of its chord, which is what people hear as the tune.</summary>
        public bool Tune;
        public bool Dropped;
    }

    /// <param name="low">The lowest key there is.</param>
    /// <param name="high">The highest key there is.</param>
    public static Note[] Fit(Song song, int transpose, int low = PianoLayout.Low, int high = PianoLayout.High)
    {
        Placed[] notes = [.. song.Notes.Select(n => new Placed(n, n.Pitch + transpose))];
        var chords = Chords(notes, song.IsMidi ? 0.035 : 0);
        // Downwards from the top is the same work as upwards from the bottom with the piano turned around.
        if (notes.Any(n => n.Pitch > high)) MoveIn(chords, high, 1);
        if (notes.Any(n => n.Pitch < low)) MoveIn(chords, low, -1);
        // Anything still off the keyboard was deep inside a chord wider than a hand.
        foreach (var n in notes) n.Pitch = PianoLayout.Fold(n.Pitch, low, high);
        foreach (var chord in chords) Tidy(chord, song.IsMidi);
        return [.. notes.Where(n => !n.Dropped).Select(n => n.Note with { Pitch = n.Pitch })];
    }

    /// <summary>Notes that start together, lowest first.</summary>
    static List<Placed[]> Chords(Placed[] notes, double together)
    {
        var chords = new List<Placed[]>();
        for (int from = 0, to; from < notes.Length; from = to)
        {
            for (to = from + 1; to < notes.Length && notes[to].Note.Start - notes[from].Note.Start <= together; to++) ;
            chords.Add([.. notes[from..to].OrderBy(n => n.Pitch)]);
            chords[^1][^1].Tune = true;
        }
        return chords;
    }

    /// <summary>Brings one outer line, and the hand that plays it, back over the edge of the keyboard.</summary>
    /// <param name="side">1 for the top line, -1 for the bottom one.</param>
    static void MoveIn(List<Placed[]> chords, int edge, int side)
    {
        // Measured outwards, so both hands look the same: anything above 0 is off the keyboard.
        int Beyond(Placed n) => side * (n.Pitch - edge);
        var line = chords.Where(c => Beyond(Outer(c)) > -Reach).ToArray();
        Placed Outer(Placed[] chord) => side > 0 ? chord[^1] : chord[0];

        var gaps = line.Zip(line.Skip(1), (a, b) => b[0].Note.Start - a[0].Note.Start).ToArray();
        // An octave played together already has its inner note in place, so losing the outer one costs nothing.
        bool Doubled(Placed[] chord) => chord.Any(n => n.Pitch == Outer(chord).Pitch - 12 * side);
        bool Rested(int i) => gaps[i - 1] > 2.5 * Usual(gaps, i - 1);
        int[] octaves = Octaves([.. line.Select((c, i) => (Beyond(Outer(c)), i > 0 && Rested(i), Doubled(c)))]);

        for (int i = 0; i < line.Length; i++)
        {
            if (octaves[i] == 0) continue;
            int outer = Outer(line[i]).Pitch;
            bool doubled = Doubled(line[i]);
            // The whole hand goes along, except where the octave below is there already.
            foreach (var n in line[i])
                if (side * (outer - n.Pitch) <= 12 && (!doubled || Beyond(n) > 0 || n.Pitch == outer)) n.Pitch -= 12 * octaves[i] * side;
            Array.Sort(line[i], (a, b) => a.Pitch - b.Pitch);
        }
    }

    static double Usual(double[] gaps, int at)
    {
        double[] near = [.. gaps[Math.Max(0, at - 8)..Math.Min(gaps.Length, at + 9)].Order()];
        return near[near.Length / 2];
    }

    /// <summary>
    /// How many octaves inwards each note of a line goes. It stays in one place for as long as it can, and changes where
    /// that is heard least: after a rest, or where the tune leaps anyway.
    /// </summary>
    static int[] Octaves((int Beyond, bool Rested, bool Doubled)[] line)
    {
        const int Most = 6;
        var from = new int[line.Length, Most];
        var cost = new double[Most];
        for (int i = 0; i < line.Length; i++)
        {
            var next = new double[Most];
            for (int k = 0; k < Most; k++)
            {
                int need = (Math.Max(0, line[i].Beyond) + 11) / 12;
                next[k] = double.MaxValue;
                if (k < need || k > need && line[i].Beyond - 12 * k < -Reach) continue;
                for (int j = 0; j < Most; j++)
                {
                    if (cost[j] == double.MaxValue) continue;
                    double c = cost[j];
                    if (i > 0 && j != k)
                    {
                        int step = line[i].Beyond - line[i - 1].Beyond, now = step - 12 * (k - j);
                        c += (Break + Math.Max(0, Math.Abs(now) - Math.Abs(step)) / 3.0) * (line[i].Rested ? 0.3 : 1);
                    }
                    if (c < next[k]) (next[k], from[i, k]) = (c, j);
                }
                if (next[k] < double.MaxValue) next[k] += Needless * Math.Max(0, k - Math.Max(need, line[i].Doubled ? 1 : 0));
            }
            cost = next;
        }
        var octaves = new int[line.Length];
        int at = Array.IndexOf(cost, cost.Min());
        for (int i = line.Length - 1; i >= 0; i--) (octaves[i], at) = (at, from[i, at]);
        return octaves;
    }

    static void Tidy(Placed[] chord, bool thin)
    {
        if (chord.Length < 2) return;
        int tune = chord.Single(n => n.Tune).Pitch;
        // Two notes that ended up on the same key are one note, as long and as loud as either.
        foreach (var same in chord.GroupBy(n => n.Pitch).Where(g => g.Count() > 1))
        {
            var keep = same.MaxBy(n => n.Note.Start + n.Note.Length)!;
            keep.Note = keep.Note with { Start = same.Min(n => n.Note.Start), Length = keep.Note.Start + keep.Note.Length - same.Min(n => n.Note.Start), Velocity = same.Max(n => n.Note.Velocity) };
            foreach (var n in same) n.Dropped = n != keep;
        }
        // Nothing that was below the tune may end up above it.
        foreach (var n in chord) if (n.Pitch > tune) n.Dropped = true;
        if (thin) Thin([.. chord.Where(n => !n.Dropped).OrderBy(n => n.Pitch)]);
    }

    /// <summary>Takes notes out of the middle of a crowded chord, starting with those that are heard in another octave anyway.</summary>
    static void Thin(List<Placed> chord)
    {
        bool Twice(Placed n) => chord.Any(o => o != n && o.Pitch % 12 == n.Pitch % 12);
        void Drop(Placed n) { n.Dropped = true; chord.Remove(n); }

        // Close notes far down growl instead of sounding like a chord.
        foreach (var n in chord.Skip(1).SkipLast(1).Where(n => n.Pitch < 48 && n.Pitch - chord[0].Pitch < 7).ToArray())
            if (chord.Count > 3 && Twice(n)) Drop(n);

        while (chord.Count > Crowd && chord.Skip(1).SkipLast(1).Where(Twice).MinBy(n => Closest(n)) is { } extra) Drop(extra);
        // Then the ones squeezed in most tightly between their neighbours.
        int Closest(Placed n)
        {
            int i = chord.IndexOf(n);
            return Math.Min(n.Pitch - chord[i - 1].Pitch, chord[i + 1].Pitch - n.Pitch);
        }
    }
}
