using System.Numerics;

namespace Pianofy.Engine;

/// <summary>When a recording, or a MIDI file, plays each chord of a sheet.</summary>
/// <param name="Times">Seconds into the recording for each chord, or NaN for one that isn't in it.</param>
/// <param name="Follows">Whether a chord comes right after the one before it, with nothing skipped in between.</param>
/// <param name="Shift">Semitones from the sheet up to the recording.</param>
/// <param name="Step">How long one step of the sheet lasts, in seconds.</param>
/// <param name="Beat">Seconds from one pulse to the next in a recording with a steady beat, otherwise 0.</param>
/// <param name="Lead">How clearly the sheet fits better this way than in other keys and than backwards.</param>
/// <remarks>
/// The chords are laid over the recording in order, so that they sound where their notes are heard and keep roughly to
/// the spacing of the sheet. Either may have parts the other doesn't.
/// </remarks>
public sealed record SheetMatch(double[] Times, bool[] Follows, int Shift, double Step, double Beat, double Lead)
{
    /// <summary>Whether it is the same song at all. Of 1,096 wrong recordings 12 got this far, and of 1,879 wrong MIDI files 16. Right ones usually get 10 to 50.</summary>
    public bool IsSame => Lead >= 4;
    /// <summary>Whether there is hardly any doubt. One wrong recording got this far, and two wrong MIDI files.</summary>
    public bool IsClear => Lead >= 6;
    /// <summary>How much of the sheet is in the recording, from 0 to 1.</summary>
    public double Found => Times.Count(t => !double.IsNaN(t)) / (double)Times.Length;

    // How much each thing counts. Tuned on half of 25 piano recordings and 17 pop mixes with known note times.
    const float Tone = 0.7f, Hit = 1.25f, Usual = 0.13f, Pace = 0.5f, Cap = 2.5f, Jump = 8, Beaten = 1.5f, Never = -1e9f;
    const double Longest = 4, Steady = 80, Exact = 0.7;

    /// <param name="step">A first idea of how long one step of the sheet lasts, in seconds. It can be three times too long or short.</param>
    /// <param name="hear">Listens this many times a second.</param>
    public static SheetMatch? Find(Song sheet, double step, Func<int, HeardKeys> hear)
    {
        var groups = sheet.Notes.GroupBy(n => n.Start).OrderBy(g => g.Key).ToArray();
        int[][] chords = [.. groups.Select(g => g.Select(n => n.Pitch).Distinct().Order().ToArray())];
        double[] starts = [.. groups.Select(g => g.Key)], gaps = [.. starts.Zip(starts.Skip(1), (a, b) => b - a)];
        if (chords.Length < 8) return null;

        // First roughly, in every key and at a few speeds.
        var rough = hear(10);
        if (rough.Frames < 50) return null;
        double[] speeds = [0.6 * step, step, 1.7 * step];
        const int Keys = 13;
        var totals = new (double Total, double Step)[Keys];
        Parallel.For(0, Keys, new() { MaxDegreeOfParallelism = 4 }, key =>
        {
            var fits = new Fits(rough, chords, key - Keys / 2);
            totals[key] = speeds.Select(s => (Lay(fits, fits.Of, gaps, s), s)).Max();
        });
        int best = Array.IndexOf(totals, totals.Max());
        var fit = new Fits(rough, chords, best - Keys / 2);
        // The same chords in the opposite order have the same key and rhythm, but they aren't the song.
        int[] back = [.. fit.Of.Reverse()];
        double[] backGaps = [.. gaps.Reverse()];
        var other = new double[speeds.Length];
        Parallel.For(0, speeds.Length, s => other[s] = Lay(fit, back, backGaps, speeds[s]));

        var (times, follows) = (new double[chords.Length], new bool[chords.Length]);
        Lay(fit, fit.Of, gaps, totals[best].Step, times, follows);
        double nextKey = totals.Where((_, key) => key != best).Max(t => t.Total);
        double lead = (2 * totals[best].Total - nextKey - other.Max()) / Math.Sqrt(times.Count(t => !double.IsNaN(t)));
        // Known notes stand out more than heard ones, in wrong songs too.
        if (rough.IsExact) lead *= Exact;
        double pace = StepOf(times, follows, starts, totals[best].Step);

        // Then exactly, close to where they were.
        var close = new Fits(hear(50), chords, best - Keys / 2, keep: false);
        var usual = new Dictionary<int, float[]>();
        times = Adjust(close, times, follows, i =>
        {
            int kind = Kind(gaps[i]);
            return usual.TryGetValue(kind, out var cost) ? cost : usual[kind] = Penalties(kind / 16.0 * pace * close.PerSecond, close.PerSecond);
        });
        // Most songs have a steady beat. Every chord is on it, and the same gap in the sheet usually lasts as long.
        double[] placed = [.. times.Where(t => !double.IsNaN(t))];
        var (every, at, fits) = Pulse(placed);
        if (fits * fits * placed.Length <= Steady) every = 0;
        else
        {
            pace = StepOf(times, follows, starts, pace);
            var learned = Learn(times, follows, gaps, pace, close.PerSecond);
            var beat = new float[close.Frames];
            for (int t = 0; t < beat.Length; t++) beat[t] = Beaten * (float)(Math.Cos(2 * Math.PI * (t / close.PerSecond - at) / every) - 1);
            times = Adjust(close, times, follows, i => learned[Kind(gaps[i])], beat);
            for (int i = 0; i < times.Length; i++) times[i] = at + every * Math.Round((times[i] - at) / every);
        }
        return new(times, follows, best - Keys / 2, StepOf(times, follows, starts, pace), every, lead);
    }

    static int Kind(double gap) => (int)Math.Round(gap * 16);

    /// <summary>One way to place the sheet: what every chord earns in every frame. Chords that are the same share it.</summary>
    sealed class Fits
    {
        readonly HeardKeys heard;
        readonly HeardKeys.Shape[] shapes;
        readonly float[] average;
        readonly float much;
        readonly (float[] Hits, float[] Sums)[]? kept;
        public int[] Of { get; }
        public int Frames => heard.Frames;
        public double PerSecond => heard.PerSecond;

        /// <param name="keep">Works everything out once. Without it, only the part asked for.</param>
        public Fits(HeardKeys heard, int[][] chords, int shift, bool keep = true)
        {
            this.heard = heard;
            var ids = new Dictionary<string, int>();
            Of = [.. chords.Select(c => ids.TryGetValue(string.Join(' ', c), out int id) ? id : ids[string.Join(' ', c)] = ids.Count)];
            shapes = [.. ids.Values.Select(id => HeardKeys.ShapeOf(chords[Array.IndexOf(Of, id)], shift))];
            // Next to what the average chord of this sheet would earn, so a loud part is not worth more than a quiet one.
            var all = new float[shapes[0].Tone.Length];
            foreach (int id in Of) for (int key = 0; key < all.Length; key++) all[key] += shapes[id].Tone[key] / Of.Length;
            heard.Tones(all, 0, average = new float[Frames]);
            much = (float)(Tone * 10 / PerSecond);
            if (keep) kept = [.. ids.Values.Select(id => (Hits(id, 0, Frames), Sums(id, 0, Frames)))];
        }

        /// <summary>For starting a chord in each frame.</summary>
        public float[] Hits(int id, int from, int count)
        {
            if (kept is not null) return kept[id].Hits;
            var hits = new float[count];
            heard.Hits(shapes[id].Hit, from, hits);
            foreach (ref float x in hits.AsSpan()) x *= Hit;
            return hits;
        }

        /// <summary>For sounding on, added up from the first frame to each of the others.</summary>
        public float[] Sums(int id, int from, int count)
        {
            if (kept is not null) return kept[id].Sums;
            var sums = new float[count + 1];
            heard.Tones(shapes[id].Tone, from, sums.AsSpan(1));
            for (int t = 1; t <= count; t++) sums[t] = sums[t - 1] + much * (sums[t] - average[from + t - 1] - Usual);
            return sums;
        }
    }

    /// <summary>How unlikely each number of frames until the next chord is, when the sheet expects a certain number.</summary>
    static float[] Penalties(double expected, double perSecond)
    {
        int most = (int)(Math.Clamp(6 * expected / perSecond, 1, Longest) * perSecond);
        var cost = new float[most + 1];
        for (int d = 0; d <= most; d++) cost[d] = -Math.Min(Cap, Pace * (float)Math.Pow(Math.Abs(Math.Log(Math.Max(d, 0.4) / Math.Max(expected, 0.2))), 1.5));
        return cost;
    }

    /// <summary>Lays the chords over the recording in order. Either can skip a part that the other doesn't have.</summary>
    /// <returns>How well they fit altogether.</returns>
    static double Lay(Fits fits, int[] of, double[] gaps, double step, double[]? times = null, bool[]? follows = null)
    {
        int count = of.Length, frames = fits.Frames, wide = Vector<float>.Count;
        var costs = new Dictionary<int, float[]>();
        float[] totals = new float[frames], next = new float[frames], from = new float[frames], best = new float[frames];
        Array.Fill(best, Never);
        // For finding the way back: how many frames after the last chord each one is, or -1 and where it jumped from.
        var (lags, jumps, bestBy) = times is null ? (null, null, null) : (new short[count][], new int[count][], new int[frames]);
        int[] lag = new int[frames];
        for (int i = 0; i < count; i++)
        {
            float[] hit = fits.Hits(of[i], 0, frames);
            if (i > 0)
            {
                float[] sum = fits.Sums(of[i - 1], 0, frames);
                int kind = Kind(gaps[i - 1]);
                if (!costs.TryGetValue(kind, out var cost)) costs[kind] = cost = Penalties(kind / 16.0 * step * fits.PerSecond, fits.PerSecond);
                // Two chords in one frame happen in fast parts, but one loud moment must not count for a whole row of chords.
                for (int t = 0; t < frames; t++)
                {
                    from[t] = totals[t] - sum[t];
                    (next[t], lag[t]) = (from[t] + cost[0] - Math.Max(hit[t], 0), 0);
                }
                for (int d = 1; d < cost.Length && d < frames; d++)
                {
                    var (minus, many) = (new Vector<float>(cost[d]), new Vector<int>(d));
                    int t = d;
                    if (lags is null) for (; t <= frames - wide; t += wide) Vector.Max(new Vector<float>(next, t), new Vector<float>(from, t - d) + minus).CopyTo(next, t);
                    else for (; t <= frames - wide; t += wide)
                    {
                        Vector<float> now = new(next, t), here = new Vector<float>(from, t - d) + minus;
                        var better = Vector.GreaterThan(here, now);
                        Vector.ConditionalSelect(better, here, now).CopyTo(next, t);
                        Vector.ConditionalSelect(better, many, new Vector<int>(lag, t)).CopyTo(lag, t);
                    }
                    for (; t < frames; t++) if (from[t - d] + cost[d] > next[t]) (next[t], lag[t]) = (from[t - d] + cost[d], d);
                }
                if (lags is not null) (lags[i], jumps![i]) = (new short[frames], new int[frames]);
                float run = Never;
                int by = 0;
                for (int t = 0; t < frames; t++)
                {
                    next[t] += sum[t];
                    if (lags is not null) lags[i][t] = (short)lag[t];
                    if (run - Jump > next[t])
                    {
                        next[t] = run - Jump;
                        if (lags is not null) (lags[i][t], jumps![i][t]) = (-1, by);
                    }
                    if (totals[t] > best[t]) { best[t] = totals[t]; if (bestBy is not null) bestBy[t] = i - 1; }
                    if (best[t] > run) { run = best[t]; if (bestBy is not null) by = bestBy[t] * frames + t; }
                }
            }
            for (int t = 0; t < frames; t++) next[t] += hit[t];
            (totals, next) = (next, totals);
        }
        int end = Array.IndexOf(totals, totals.Max());
        if (times is null) return totals[end];

        Array.Fill(times, double.NaN);
        for (var (chord, frame) = (count - 1, end); ;)
        {
            times[chord] = frame / fits.PerSecond;
            if (chord == 0) break;
            int back = lags![chord][frame];
            if (back < 0) (chord, frame) = Math.DivRem(jumps![chord][frame], frames);
            else { follows![chord] = true; (chord, frame) = (chord - 1, frame - back); }
        }
        return totals[end];
    }

    /// <summary>Moves every chord to its best moment, at most 0.8 seconds from where it was.</summary>
    /// <param name="costs">How unlikely each number of frames is after each chord.</param>
    /// <param name="beat">What each frame loses for not being on the beat.</param>
    static double[] Adjust(Fits fits, double[] times, bool[] follows, Func<int, float[]> costs, float[]? beat = null)
    {
        int half = (int)Math.Round(0.8 * fits.PerSecond), size = Math.Min(2 * half + 1, fits.Frames);
        int[] chords = [.. Enumerable.Range(0, times.Length).Where(i => !double.IsNaN(times[i]))], froms = new int[chords.Length];
        var backs = new int[chords.Length][];
        float[] totals = [];
        for (int n = 0; n < chords.Length; n++)
        {
            int i = chords[n], start = froms[n] = Math.Clamp((int)Math.Round(times[i] * fits.PerSecond) - half, 0, fits.Frames - size);
            var (next, back, hit) = (new float[size], backs[n] = new int[size], fits.Hits(fits.Of[i], start, size));
            if (n > 0)
            {
                Array.Fill(next, Never);
                int before = froms[n - 1];
                float[]? sum = follows[i] ? fits.Sums(fits.Of[i - 1], before, start + size - before) : null, cost = follows[i] ? costs(i - 1) : null;
                for (int a = 0; a < size; a++)
                    for (int b = 0; b < size && before + b <= start + a; b++)
                    {
                        int d = start + a - before - b;
                        float here = totals[b];
                        if (cost is not null) here += sum![start + a - before] - sum[b] + cost[Math.Min(d, cost.Length - 1)] - (d == 0 ? Math.Max(hit[a], 0) : 0);
                        if (here > next[a]) (next[a], back[a]) = (here, b);
                    }
            }
            for (int a = 0; a < size; a++) next[a] += hit[a] + (beat?[start + a] ?? 0);
            totals = next;
        }
        double[] better = [.. times];
        for (int n = chords.Length - 1, a = Array.IndexOf(totals, totals.Max()); n >= 0; a = backs[n][a], n--) better[chords[n]] = (froms[n] + a) / fits.PerSecond;
        return better;
    }

    /// <summary>How unlikely each number of frames is after each kind of gap in the sheet, going by where the chords were found.</summary>
    static Dictionary<int, float[]> Learn(double[] times, bool[] follows, double[] gaps, double pace, double perSecond)
    {
        int most = (int)(Longest * perSecond);
        var costs = new Dictionary<int, float[]>();
        foreach (var kind in Enumerable.Range(0, gaps.Length).GroupBy(i => Kind(gaps[i])))
        {
            var seen = new double[most + 1];
            int all = 0;
            foreach (int i in kind) if (follows[i + 1]) { seen[Math.Clamp((int)Math.Round((times[i + 1] - times[i]) * perSecond), 0, most)]++; all++; }
            int[] used = [.. Enumerable.Range(0, most + 1).Where(d => seen[d] > 0)];
            double expected = Math.Max(0.02, kind.Key / 16.0 * pace) * perSecond;
            var cost = new float[most + 1];
            for (int d = 0; d <= most; d++)
            {
                double like = used.Sum(u => { double off = Math.Log(Math.Max(d, 0.5) / Math.Max(u, 0.5)) / 0.2; return seen[u] * Math.Exp(-off * off / 2); });
                double before = Math.Exp(-Math.Min(2 * Cap, 2 * Pace * Math.Pow(Math.Abs(Math.Log(Math.Max(d, 0.5) / expected)), 1.5)));
                cost[d] = (float)(0.8 * Math.Log((like + 2 * before) / (all + 2) + 0.1));
            }
            float top = cost.Max();
            for (int d = 0; d <= most; d++) cost[d] -= top;
            costs[kind.Key] = cost;
        }
        return costs;
    }

    /// <summary>The steady pulse behind a list of times, if there is one.</summary>
    /// <returns>Seconds from pulse to pulse, one of its moments, and how well the times fit: 1 when all are exactly on it.</returns>
    static (double Every, double At, double Fit) Pulse(double[] times)
    {
        double step = 0.2 / Math.Max(1, times.Max() - times.Min());
        (double Every, double At, double Fit) best = default;
        for (double f = 1 / 0.36; f <= 1 / 0.09; f += step) Try(f);
        double around = 1 / best.Every;
        for (int i = -20; i <= 20; i++) Try(around + i * step / 20);
        return best;

        void Try(double perSecond)
        {
            double x = 0, y = 0;
            foreach (double t in times)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * perSecond * t);
                x += cos;
                y += sin;
            }
            double fit = Math.Sqrt(x * x + y * y) / times.Length;
            if (fit > best.Fit) best = (1 / perSecond, Math.Atan2(y, x) / (2 * Math.PI * perSecond), fit);
        }
    }

    /// <summary>The seconds one step of the sheet takes: the middle one of many short parts, so a wrong part doesn't matter.</summary>
    internal static double StepOf(double[] times, bool[] follows, double[] starts, double otherwise)
    {
        var parts = new List<(double Step, double Weight)>();
        foreach (int length in new[] { 16, 8, 4, 1 })
        {
            int run = 0;
            for (int i = 1; i < times.Length; i++)
            {
                run = follows[i] ? run + 1 : 0;
                if (run >= length && starts[i] - starts[i - length] is > 0 and var steps && times[i] - times[i - length] is > 0 and var seconds) parts.Add((seconds / steps, steps));
            }
            if (parts.Count >= 8) break;
        }
        double half = parts.Sum(p => p.Weight) / 2;
        foreach (var (step, weight) in parts.OrderBy(p => p.Step)) if ((half -= weight) <= 0) return step;
        return otherwise;
    }
}
