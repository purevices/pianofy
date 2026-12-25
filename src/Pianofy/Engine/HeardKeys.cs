using System.Numerics;

namespace Pianofy.Engine;

/// <summary>What a recording sounds like: how loud each piano key is over time, and how suddenly it got louder.</summary>
public sealed class HeardKeys
{
    /// <summary>Samples a second. The highest note of a sheet is 2,093 Hz, so nothing useful is lost.</summary>
    public const int Rate = 11025;
    const int Low = 28, Count = 80; // E1 to B7, so the overtones of high notes are heard too.

    public int Frames { get; }
    public double PerSecond { get; }
    /// <summary>Whether this comes from notes that are known, and not from sound.</summary>
    public bool IsExact { get; private init; }
    // For each key and frame. Tone is how much it stands out from the keys around it, Hit how much more than just before.
    readonly float[][] tone, hit;

    /// <summary>Every string also sounds an octave, an octave and a fifth, and two octaves higher.</summary>
    static readonly (int Higher, float Tone, float Hit)[] Overtones = [(0, 1, 1), (12, 0.6f, 0.5f), (19, 0.35f, 0), (24, 0.25f, 0)];

    /// <summary>What each key counts for when looking for a chord.</summary>
    public readonly record struct Shape(float[] Tone, float[] Hit);

    HeardKeys(float[][] tone, float[][] hit, double perSecond)
    {
        (this.tone, this.hit, Frames, PerSecond) = (tone, hit, tone[0].Length, perSecond);
        var size = new float[Frames];
        foreach (var key in tone) for (int t = 0; t < Frames; t++) size[t] += key[t] * key[t];
        for (int t = 0; t < Frames; t++) size[t] = 1 / (MathF.Sqrt(size[t]) + 1); // Quiet moments count less.
        float even = (float)(1 / Math.Sqrt(hit.Sum(key => key.Sum(x => (double)x * x)) / Frames + 1e-9));
        foreach (var key in tone) for (int t = 0; t < Frames; t++) key[t] *= size[t];
        foreach (var key in hit) for (int t = 0; t < Frames; t++) key[t] *= even;
    }

    /// <param name="perSecond">How many times a second to listen.</param>
    /// <param name="tuning">How much higher than usual the recording is tuned, in semitones.</param>
    public static HeardKeys Of(float[] samples, int perSecond, double tuning = 0)
    {
        int hop = Rate / perSecond;
        double exact = Rate / (double)hop, shortest = perSecond < 20 ? 0.2 : 0.12;
        // Silence around it, so the first and last frames can look past the ends.
        var padded = new float[samples.Length + Rate];
        samples.CopyTo(padded, Rate / 2);
        var loud = new float[Count][];
        // 24 waves of a note tell it from its neighbours.
        Parallel.For(0, Count, key => loud[key] = Loudness(padded, Pitch(key + tuning), hop, Math.Clamp(24 / Pitch(key + tuning), shortest, 0.5)));

        // Everything is measured against the loud parts of the recording, on a scale like the ear's.
        int frames = loud[0].Length;
        var peak = Enumerable.Range(0, frames).Select(t => loud.Max(key => key[t])).Order().ToArray();
        float full = Math.Max(peak[(int)(0.9 * (frames - 1))], 1e-6f);
        Parallel.For(0, Count, key => { foreach (ref float x in loud[key].AsSpan()) x = MathF.Log(1 + 100 * x / full); });

        // A hit is compared with a moment before. One that every key around it has as well is a drum.
        int before = Math.Max(1, (int)Math.Round(0.04 * exact));
        var rise = loud.Select(key =>
        {
            var up = new float[frames];
            for (int t = before; t < frames - before; t++) up[t] = Math.Max(0, key[t + before] - key[t - before]);
            return up;
        }).ToArray();
        return new(StandOut(loud), StandOut(rise), exact);
    }

    /// <summary>The notes of a MIDI file, as if they were heard.</summary>
    public static HeardKeys Of(Song midi, int perSecond)
    {
        int frames = (int)((midi.Length + 1) * perSecond) + 1;
        float[][] Silence() => [.. Enumerable.Range(0, Count).Select(_ => new float[frames])];
        var (tone, hit) = (Silence(), Silence());
        foreach (var note in midi.Notes)
        {
            int from = (int)Math.Round(note.Start * perSecond), to = Math.Min(frames, Math.Max(from + 1, (int)Math.Round((note.Start + note.Length) * perSecond)));
            foreach (var over in Overtones)
            {
                int key = note.Pitch + over.Higher - Low;
                if (key is < 0 or >= Count) continue;
                // Strings fade, and a chord is often played a little apart.
                for (int t = from; t < to; t++) tone[key][t] = Math.Max(tone[key][t], 2 * over.Tone * MathF.Exp((from - t) / (1.5f * perSecond)));
                for (int off = -1; off <= 1; off++)
                    if (from + off >= 0 && from + off < frames) hit[key][from + off] = Math.Max(hit[key][from + off], off == 0 ? over.Hit : over.Hit / 2);
            }
        }
        return new(tone, hit, perSecond) { IsExact = true };
    }

    static double Pitch(double key) => 440 * Math.Pow(2, (Low + key - 69) / 12);

    /// <summary>How much higher than usual a recording is tuned, in semitones: whatever puts the most sound right on the keys.</summary>
    /// <remarks>Old records, live recordings and sped-up songs are often between two keys.</remarks>
    public static double TuningOf(float[] samples)
    {
        const int Tries = 10, Looks = 80;
        const double Listen = 0.4;
        // Short moments spread over the recording are enough.
        int length = (int)(Listen * Rate), looks = Math.Clamp(samples.Length / length, 1, Looks);
        var padded = new float[looks * length + Rate];
        for (int i = 0; i < looks; i++)
        {
            int from = (int)((samples.Length - length) * (i + 0.5) / looks);
            if (from >= 0) samples.AsSpan(from, length).CopyTo(padded.AsSpan(Rate / 2 + i * length));
        }
        var total = new double[Tries];
        Parallel.For(0, Tries * 40, n =>
        {
            var loud = Loudness(padded, Pitch(17 + n / Tries + (n % Tries - Tries / 2) / (double)Tries), length, Listen, length / 2);
            double sum = loud.Sum(x => (double)x * x);
            lock (total) total[n % Tries] += sum;
        });
        int best = Array.IndexOf(total, total.Max());
        double left = total[(best + Tries - 1) % Tries], right = total[(best + 1) % Tries], bend = left - 2 * total[best] + right;
        return (best - Tries / 2 + (bend < 0 ? 0.5 * (left - right) / bend : 0)) / Tries;
    }

    /// <summary>How loud one pitch is in every frame: the recording is compared with a short piece of a pure tone.</summary>
    static float[] Loudness(float[] padded, double pitch, int hop, double seconds, int start = 0)
    {
        int length = ((int)(seconds * Rate) + 7) / 8 * 8;
        var (across, up) = (new float[length], new float[length]);
        for (int i = 0; i < length; i++)
        {
            double fade = (1 - Math.Cos(2 * Math.PI * (i + 0.5) / length)) / length;
            across[i] = (float)(fade * Math.Cos(2 * Math.PI * pitch * i / Rate));
            up[i] = (float)(fade * Math.Sin(2 * Math.PI * pitch * i / Rate));
        }
        var loud = new float[(padded.Length - Rate) / hop + 1];
        for (int t = 0; t < loud.Length; t++)
        {
            var part = padded.AsSpan(Math.Min(Rate / 2 + start + t * hop - length / 2, padded.Length - length), length);
            float x = Dot(part, across), y = Dot(part, up);
            loud[t] = MathF.Sqrt(x * x + y * y);
        }
        return loud;
    }

    /// <summary>How much each key is above the average of the keys up to six semitones away.</summary>
    static float[][] StandOut(float[][] keys)
    {
        int frames = keys[0].Length;
        var above = new float[Count][];
        Parallel.For(0, Count, key =>
        {
            int from = Math.Max(0, key - 6), to = Math.Min(Count - 1, key + 6);
            var sum = new float[frames];
            for (int k = from; k <= to; k++) Add(sum, keys[k], 1f / (to - from + 1));
            for (int t = 0; t < frames; t++) sum[t] = Math.Max(0, keys[key][t] - sum[t]);
            above[key] = sum;
        });
        return above;
    }

    /// <param name="shift">Semitones from the chord up to the recording.</param>
    public static Shape ShapeOf(int[] pitches, int shift)
    {
        var shape = new Shape(new float[Count], new float[Count]);
        foreach (int pitch in pitches)
            foreach (var over in Overtones)
            {
                Put(shape.Tone, pitch + over.Higher, over.Tone);
                Put(shape.Hit, pitch + over.Higher, over.Hit);
            }
        foreach (var keys in new[] { shape.Tone, shape.Hit })
        {
            float size = MathF.Sqrt(keys.Sum(x => x * x)) + 1e-9f;
            for (int key = 0; key < Count; key++) keys[key] /= size;
        }
        return shape;

        void Put(float[] into, int pitch, float much)
        {
            int key = pitch + shift - Low;
            if (key is >= 0 and < Count) into[key] = Math.Max(into[key], much);
        }
    }

    /// <summary>How well keys fit some frames. About 0 where the chord isn't played.</summary>
    public void Tones(float[] keys, int from, Span<float> into) => Sum(tone, keys, from, into);
    public void Hits(float[] keys, int from, Span<float> into) => Sum(hit, keys, from, into);

    static void Sum(float[][] heard, float[] keys, int from, Span<float> into)
    {
        into.Clear();
        for (int key = 0; key < Count; key++) if (keys[key] > 0) Add(into, heard[key].AsSpan(from, into.Length), keys[key]);
    }

    static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        for (int i = 0; i <= b.Length - Vector<float>.Count; i += Vector<float>.Count) sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        return Vector.Sum(sum);
    }

    static void Add(Span<float> to, ReadOnlySpan<float> from, float times)
    {
        var by = new Vector<float>(times);
        int i = 0;
        for (; i <= to.Length - Vector<float>.Count; i += Vector<float>.Count) (new Vector<float>(to[i..]) + by * new Vector<float>(from[i..])).CopyTo(to[i..]);
        for (; i < to.Length; i++) to[i] += times * from[i];
    }
}
