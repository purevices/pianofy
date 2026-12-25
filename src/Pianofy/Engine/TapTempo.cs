namespace Pianofy.Engine;

/// <summary>What the taps say about the speed.</summary>
/// <param name="Seconds">How long one step of the sheet lasts.</param>
/// <param name="Near">How far off that usually is, as a logarithm.</param>
/// <param name="FromStart">They began at the first note of the sheet.</param>
public readonly record struct Tapped(double Seconds, double Near, bool FromStart);

/// <summary>Works out how fast a sheet goes from taps along with the real song.</summary>
/// <remarks>
/// The taps are laid over the chords of the sheet, whose spacing they should follow, wherever that fits best.
/// Counting every tap as one step, as Pianofy did at first, is wrong for any sheet with pauses in it. After 16 taps that
/// was within a quarter of the real speed for 47% of spaced sheets. This is for 67%, and together with the notes for 76%.
/// </remarks>
public sealed class TapTempo
{
    public const int Needed = 4;
    const int Most = 32;
    readonly List<double> taps = [];
    public int Count => taps.Count;

    /// <param name="chords">Where the chords of the sheet start, in steps.</param>
    /// <returns>Null until there are enough taps.</returns>
    public Tapped? Tap(double now, ReadOnlySpan<double> chords)
    {
        if (taps.Count > 0 && now - taps[^1] > 2.5) taps.Clear();
        taps.Add(now);
        if (taps.Count > Most) taps.RemoveAt(0);
        int count = Math.Min(taps.Count, chords.Length);
        if (count < Needed) return null;

        double top = double.MaxValue;
        Tapped best = default;
        // People usually start with the first note, so any other place has to fit clearly better.
        double elsewhere = 2 + Math.Log(chords.Length);
        for (int from = 0; from + count <= chords.Length; from++)
        {
            var (seconds, off) = Fit(chords.Slice(from, count), taps);
            double score = count * Math.Log(off) / 2 + (from == 0 ? 0 : elsewhere);
            if (score < top) (top, best) = (score, new(seconds, 2.1 * Math.Sqrt(off + 0.001), from == 0));
        }
        return best;
    }

    /// <summary>The straight line through the taps, and how much of their spacing it leaves unexplained, from 0 to 1.</summary>
    static (double Seconds, double Off) Fit(ReadOnlySpan<double> chords, List<double> taps)
    {
        double x = 0, y = 0, xx = 0, xy = 0, yy = 0;
        for (int i = 0; i < chords.Length; i++) { x += chords[i]; y += taps[i]; }
        x /= chords.Length;
        y /= chords.Length;
        for (int i = 0; i < chords.Length; i++)
        {
            double across = chords[i] - x, up = taps[i] - y;
            xx += across * across;
            xy += across * up;
            yy += up * up;
        }
        return (xy / xx, Math.Max(1 - xy * xy / (xx * yy), 1e-9));
    }
}
