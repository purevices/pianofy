using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Pianofy.Engine;

/// <summary>
/// The neural networks behind <see cref="TempoGuess"/>. They say how likely each speed is, and how well each number of
/// steps per beat fits.
/// </summary>
/// <remarks>
/// The large ones read the start of a sheet chord by chord. Every layer has half as many places as the one before, so
/// each place hears a longer stretch of the song. At the end, what all layers heard is put together. The small ones only
/// get the clues of <see cref="TempoClues"/>. Each network makes mistakes of its own, so together they are better than
/// the best of them. The numbers in tempo.bin come in the order in which they are used.
/// </remarks>
static class TempoNet
{
    /// <summary>The speeds are logarithms of chords a second. These are the first one and how far apart they are.</summary>
    public const double Slowest = -0.35667494, Step = 0.1;
    /// <summary>How many answers there are: one for each speed, then one for each number of steps per beat.</summary>
    public const int Speeds = 36, Beats = 7;
    const int LargeOnes = 2, SmallOnes = 5;
    const float LargeCount = 0.72f / LargeOnes, SmallCount = 0.48f / SmallOnes;
    const int Most = 512, Seen = 74;

    static readonly float[] learned = Load();
    static ReadOnlySpan<int> Cells => [64, 64, 80, 96, 128];
    static ReadOnlySpan<int> Rounds => [2, 3, 4, 6, 8, 12, 16, 32];

    /// <returns>The answers as logarithms. Null when there are too few chords to go by.</returns>
    /// <param name="chords">How many chords the whole sheet has.</param>
    /// <param name="steps">How many steps there are from its first chord to its last.</param>
    /// <param name="exact">How exact its rhythm is, from 0 to 1.</param>
    public static float[]? Read(ReadOnlySpan<Note> notes, out int chords, out double steps, out double exact)
    {
        // A chord is one number with a bit for each key.
        var keys = new List<ulong>(Most);
        var times = new List<float>(Most);
        (chords, steps, exact) = (0, 1, 0);
        double last = double.NaN;
        foreach (ref readonly var note in notes)
        {
            if (note.Start != last && ++chords <= Most)
            {
                keys.Add(0);
                times.Add((float)(note.Start - notes[0].Start));
            }
            if (chords <= Most) keys[^1] |= 1UL << note.Pitch - PianoLayout.Low;
            last = note.Start;
        }
        if (chords == 0) return null;
        steps = Math.Max(last - notes[0].Start, 1);
        var clues = new float[TempoClues.Count];
        if (!TempoClues.Read(notes, chords, steps, clues)) return null;

        exact = Exact(times);
        var look = Look([.. keys], [.. times], out float usual, out float size);
        // How long and how full the sheet is.
        double[] whole = [Math.Log(chords) - 6, Math.Log(chords / steps * usual), Math.Log(keys.Count / Math.Max(times[^1], 1) * usual), Math.Log(usual), (double)keys.Count / Most, size / 3 - 0.7];
        ReadOnlySpan<float> rest = learned;
        var all = new float[Speeds + Beats];
        for (int n = 0; n < LargeOnes + SmallOnes; n++)
        {
            var (says, count) = n < LargeOnes ? (Large(ref rest, look, whole), LargeCount) : (Small(ref rest, clues), SmallCount);
            for (int i = 0; i < all.Length; i++) all[i] += count * says[i];
        }
        return all;
    }

    /// <summary>
    /// Whether the chords keep to every second, third or fourth step all the way. Someone who types spaces by feel loses
    /// that after a few bars. A program that turns music into a sheet doesn't.
    /// </summary>
    static double Exact(List<float> times)
    {
        // The same gap everywhere is no rhythm, however wide it is.
        double step = Math.Max(1, times.Zip(times.Skip(1), (one, next) => next - one).Min()), most = 0;
        foreach (int every in (int[])[2, 3, 4])
            most = Math.Max(most, times.Aggregate(Complex.Zero, (sum, time) => sum + Complex.FromPolarCoordinates(1, Math.Tau * time / step / every)).Magnitude / times.Count);
        return most * most / (most * most + 0.04);
    }

    /// <summary>Each clue is compared with the usual one, and a strange sheet can only pull so far.</summary>
    static float[] Small(ref ReadOnlySpan<float> rest, float[] clues)
    {
        var usual = Take(ref rest, clues.Length);
        var scale = Take(ref rest, clues.Length);
        var x = new float[clues.Length];
        for (int i = 0; i < x.Length; i++) x[i] = Math.Clamp((clues[i] - usual[i]) * scale[i], -4, 4);
        x = Layer(ref rest, x, x.Length, 128, 1, reach: 1);
        return Layer(ref rest, x, 128, 48, 1, reach: 1, silent: false);
    }

    static float[] Large(ref ReadOnlySpan<float> rest, float[] look, double[] whole)
    {
        int wide = Cells[0], places = (look.Length / Seen + 1) / 2;
        var x = Layer(ref rest, look, Seen, wide, places, stride: 2);
        var heard = new List<float>();
        Gather(x, wide, heard);
        foreach (int next in Cells[1..])
        {
            var y = Layer(ref rest, x, wide, wide, places);
            for (int i = 0; i < y.Length; i++) y[i] += x[i];
            places = (places + 1) / 2;
            x = Layer(ref rest, y, wide, next, places, stride: 2);
            // The mean of every two places also goes up directly.
            var means = new float[places * wide];
            for (int i = 0; i < y.Length; i++) means[i / wide / 2 * wide + i % wide] += y[i] / 2;
            if (next != wide) means = Layer(ref rest, means, wide, next, places, reach: 1, silent: false);
            for (int i = 0; i < x.Length; i++) x[i] += means[i];
            Gather(x, wide = next, heard);
        }

        // All of it on one scale.
        var bias = Take(ref rest, heard.Count);
        var scale = Take(ref rest, heard.Count);
        double mean = heard.Average(), spread = Math.Sqrt(heard.Average(v => (v - mean) * (v - mean)) + 1e-5);
        for (int i = 0; i < heard.Count; i++) heard[i] = (float)((heard[i] - mean) / spread) * scale[i] + bias[i];
        foreach (double v in whole) heard.Add((float)v);
        x = Layer(ref rest, [.. heard], heard.Count, 128, 1, reach: 1);
        return Layer(ref rest, x, 128, 48, 1, reach: 1, silent: false);
    }

    /// <summary>What the network gets to know about each chord: its notes, how they moved, how long it lasts, and where it is in rounds of 2 to 32 gaps.</summary>
    /// <param name="usual">The most common gap between two chords, in steps.</param>
    /// <param name="size">How many notes a chord has on average.</param>
    static float[] Look(ulong[] keys, float[] times, out float usual, out float size)
    {
        var gaps = new int[65];
        for (int i = 1; i < times.Length; i++) gaps[(int)Math.Clamp(Math.Round((times[i] - times[i - 1]) * 4), 0, 64)]++;
        usual = Math.Max(1, Array.IndexOf(gaps, gaps.Max())) / 4f;
        size = 0;
        var x = new float[keys.Length * Seen];
        for (int i = 0; i < keys.Length; i++)
        {
            var row = x.AsSpan(i * Seen, Seen);
            ulong chord = keys[i], before = keys[Math.Max(i - 1, 0)];
            int count = BitOperations.PopCount(chord), low = BitOperations.TrailingZeroCount(chord), top = BitOperations.Log2(chord), names = Names(chord);
            int up = top - BitOperations.Log2(before), under = low - BitOperations.TrailingZeroCount(before);
            size += (float)count / keys.Length;
            for (int k = 0; k < 12; k++) row[k] = names >> k & 1;
            row[12 + low % 12] = row[24 + top % 12] = 1;
            row[36] = low / 30f - 1;
            row[37] = top / 30f - 1;
            row[38] = count / 4f;
            row[39] = (top - low) / 30f;
            row[40] = Math.Clamp(up / 12f, -2, 2);
            row[41] = Math.Abs(row[40]);
            row[42] = up == 0 ? 1 : 0;
            row[43] = Math.Clamp(under / 12f, -2, 2);
            row[44] = Math.Abs(row[43]);
            row[45] = under == 0 ? 1 : 0;
            if (i > 0) row[46] = (float)int.PopCount(names & Names(before)) / int.PopCount(names);
            if (i < keys.Length - 1)
            {
                float longer = MathF.Log2(Math.Max(times[i + 1] - times[i], 0.01f) / usual);
                row[47] = Math.Clamp(longer, -3, 4) / 2;
                row[52 + (int)Math.Clamp(MathF.Round(2 * longer), -4, 4)] = 1;
            }
            for (int k = 0; k < Rounds.Length; k++) (row[57 + k], row[65 + k]) = MathF.SinCos(2 * MathF.PI * (times[i] / usual) / Rounds[k]);
            row[73] = 1;
        }
        return x;
    }

    /// <summary>Which of the twelve note names a chord has.</summary>
    static int Names(ulong chord) => (int)((chord | chord >> 12 | chord >> 24 | chord >> 36 | chord >> 48 | chord >> 60) & 0xFFF);

    /// <summary>Adds the mean of each cell over all places, and then its highest value.</summary>
    static void Gather(float[] x, int wide, List<float> heard)
    {
        var (mean, most) = (new float[wide], x[..wide]);
        for (int i = 0; i < x.Length; i++)
        {
            mean[i % wide] += x[i] * wide / x.Length;
            most[i % wide] = Math.Max(most[i % wide], x[i]);
        }
        heard.AddRange(mean);
        heard.AddRange(most);
    }

    /// <summary>One layer. Each cell adds up what is at the places around its own in the layer before, all with their own weights.</summary>
    /// <param name="from">How many cells each place of the layer before has.</param>
    /// <param name="silent">Cells below zero say nothing.</param>
    static float[] Layer(ref ReadOnlySpan<float> rest, float[] x, int from, int cells, int places, int stride = 1, int reach = 5, bool silent = true)
    {
        var bias = Take(ref rest, cells);
        var weights = Take(ref rest, reach * from * cells);
        var y = new float[places * cells];
        for (int p = 0; p < places; p++)
        {
            var row = y.AsSpan(p * cells, cells);
            bias.CopyTo(row);
            for (int i = 0; i < reach * from; i++)
            {
                int at = (p * stride - reach / 2) * from + i;
                if (at >= 0 && at < x.Length && x[at] != 0) Add(row, weights.Slice(i * cells, cells), x[at]);
            }
            if (silent) foreach (ref float cell in row) cell = Math.Max(cell, 0);
        }
        return y;
    }

    /// <summary>Adds the weights times a number. Their count is always a multiple of 16, so they fill whole vectors.</summary>
    static void Add(Span<float> to, ReadOnlySpan<float> weights, float times)
    {
        var sums = MemoryMarshal.Cast<float, Vector<float>>(to);
        var each = MemoryMarshal.Cast<float, Vector<float>>(weights);
        var by = new Vector<float>(times);
        for (int i = 0; i < sums.Length; i++) sums[i] = Vector.MultiplyAddEstimate(each[i], by, sums[i]);
    }

    static ReadOnlySpan<float> Take(ref ReadOnlySpan<float> rest, int count)
    {
        var taken = rest[..count];
        rest = rest[count..];
        return taken;
    }

    static float[] Load()
    {
        using var file = typeof(TempoNet).Assembly.GetManifestResourceStream("tempo.bin")!;
        var numbers = new Half[file.Length / 2];
        file.ReadExactly(MemoryMarshal.AsBytes(numbers.AsSpan()));
        return Array.ConvertAll(numbers, n => (float)n);
    }
}
