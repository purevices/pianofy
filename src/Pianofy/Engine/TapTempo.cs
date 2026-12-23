namespace Pianofy.Engine;

/// <summary>Works out the time between steps from taps, using a line fit so one uneven tap matters little.</summary>
public sealed class TapTempo
{
    public const int Needed = 4;
    readonly List<double> taps = [];
    public int Count => taps.Count;

    /// <returns>Seconds per step, or null until there are enough taps.</returns>
    public double? Tap(double now)
    {
        if (taps.Count > 0 && now - taps[^1] > 2.5) taps.Clear();
        taps.Add(now);
        if (taps.Count > 32) taps.RemoveAt(0);
        if (taps.Count < Needed) return null;

        double middle = (taps.Count - 1) / 2.0, mean = taps.Average(), top = 0, bottom = 0;
        for (int i = 0; i < taps.Count; i++)
        {
            top += (i - middle) * (taps[i] - mean);
            bottom += (i - middle) * (i - middle);
        }
        return top / bottom;
    }
}
