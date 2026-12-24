using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Pianofy.Engine;

/// <summary>A kind of music and the BPM it is usually counted at.</summary>
/// <param name="Faster">How much faster it is played than the notes alone suggest: 0.05 is 5%.</param>
/// <remarks>
/// Faster was measured, except for K-pop and J-pop, which are estimates. It is small because the notes already say
/// most of what the genre would: even a far bigger model gained only 0.3 points from knowing it.
/// </remarks>
public sealed record Genre(string Name, int Slowest, int Usual, int Fastest, double Faster = 0)
{
    public static readonly Genre[] All =
    [
        new(Automatic, 60, 105, 175),
        new("Pop", 90, 120, 140, -0.02),
        new("K-pop", 95, 130, 175, 0.06),
        new("J-pop and anime", 90, 140, 185, 0.08),
        new("Ballad", 55, 70, 90, -0.07),
        new("R&B and soul", 65, 88, 110, -0.02),
        new("Hip-hop", 65, 90, 110),
        new("Rock", 100, 125, 160, -0.04),
        new("Jazz and bossa nova", 70, 110, 170, -0.05),
        new("Lo-fi", 65, 80, 95, -0.06),
        new("Dance", 100, 125, 150, 0.04),
        new("Film and game music", 60, 95, 140, 0.09),
        new("Classical", 40, 80, 140, 0.03),
    ];
    public const string Automatic = "Automatic";
    public static Genre Named(string name) => All.FirstOrDefault(g => g.Name == name) ?? All[0];

    internal readonly double Low = Math.Log(Slowest), Middle = Math.Log(Usual), High = Math.Log(Fastest);
}

/// <summary>
/// The likely speed of a text sheet, which has notes and gaps but no tempo. TempoClues measures the notes, and a
/// small neural network turns that into how fast the chords go and how many steps make a beat.
/// </summary>
/// <remarks>
/// It learned from piano pieces with known tempos, listed in THIRD-PARTY.md. Of the songs it had never seen, it plays
/// 59% within a quarter of the real speed. Far bigger models, even put together, did no better, so the notes don't say much more.
/// </remarks>
public readonly struct TempoGuess
{
    // The clues and answers are padded with zeros to fill whole vectors.
    const int Clues = 44, Cells = 48, Answers = 12;
    const double Pull = 2.2, Outside = 60;
    static readonly float[] learned = Load();
    static readonly int[] beats = [1, 2, 3, 4, 6, 8, 12];
    static readonly double[] logBeats = [0, Math.Log(2), Math.Log(3), Math.Log(4), Math.Log(6), Math.Log(8), Math.Log(12)];
    [InlineArray(Answers)] struct Numbers { float first; }

    readonly double steps; // The logarithm of the steps a minute.
    readonly Numbers answers; // Chords a second, how sure that is, then how well each number of steps per beat fits.

    /// <summary>Null for a song with its own timing, or too few notes to go by.</summary>
    public static TempoGuess? Of(Song song)
    {
        if (song.IsMidi || song.ChangesTempo) return null;
        Span<float> clues = stackalloc float[Clues];
        return TempoClues.Read(song.Notes, clues) ? new(clues) : null;
    }

    internal TempoGuess(ReadOnlySpan<float> clues)
    {
        ref float numbers = ref MemoryMarshal.GetArrayDataReference(learned), clue = ref MemoryMarshal.GetReference(clues);
        ref float x = ref MemoryMarshal.GetReference(stackalloc float[Clues]), cells = ref MemoryMarshal.GetReference(stackalloc float[Cells]);
        // Each clue is compared with the usual one. A strange sheet can only pull so far.
        var (most, least) = (Vector128.Create(4f), Vector128.Create(-4f));
        for (nuint i = 0; i < Clues; i += 4)
        {
            var apart = (Vector128.LoadUnsafe(ref clue, i) - Vector128.LoadUnsafe(ref numbers, i)) * Vector128.LoadUnsafe(ref numbers, Clues + i);
            apart = Vector128.ConditionalSelect(Vector128.GreaterThan(apart, most), most, apart);
            Vector128.ConditionalSelect(Vector128.LessThan(apart, least), least, apart).StoreUnsafe(ref x, i);
        }
        Layer(ref x, Clues, ref Unsafe.Add(ref numbers, 2 * Clues), ref cells, Cells);
        for (nuint i = 0; i < Cells; i += 4)
        {
            var cell = Vector128.LoadUnsafe(ref cells, i);
            (cell & Vector128.GreaterThan(cell, Vector128<float>.Zero)).StoreUnsafe(ref cells, i);
        }
        Layer(ref cells, Cells, ref Unsafe.Add(ref numbers, 2 * Clues + (1 + Clues) * Cells), ref answers[0], Answers);
        steps = answers[0] - clues[TempoClues.PerStep] + Math.Log(60);
    }

    /// <summary>The tempo to play this as one kind of music. The BPM is always in that genre's range.</summary>
    /// <returns>PerBeat is how many steps of the sheet make one beat.</returns>
    public (int Bpm, double PerBeat) As(Genre genre)
    {
        double top = double.MinValue, bpm = 0;
        int beat = 0;
        for (int i = 0; i < beats.Length; i++)
        {
            double exact = steps + genre.Faster - logBeats[i], near = Math.Clamp(exact, genre.Low, genre.High), off = Pull * (exact - genre.Middle);
            double score = answers[2 + i] - off * off / 2 - Outside * Math.Abs(exact - near);
            if (score > top) (top, bpm, beat) = (score, near, beats[i]);
        }
        return ((int)Math.Round(Math.Exp(bpm)), beat);
    }

    /// <summary>The steps per beat that go with a known BPM.</summary>
    public double PerBeatAt(double bpm)
    {
        double top = double.MinValue, given = Math.Log(bpm), sure = 2 * Math.Log(1 + Math.Exp(answers[1]));
        int beat = 0;
        for (int i = 0; i < beats.Length; i++)
        {
            double score = answers[2 + i] - sure * Math.Abs(given + logBeats[i] - steps);
            if (score > top) (top, beat) = (score, beats[i]);
        }
        return beat;
    }

    /// <summary>Each output is its bias plus every input times a weight. The first row of numbers is the bias, then comes a row for each input.</summary>
    static void Layer(ref float inputs, nuint from, ref float numbers, ref float outputs, nuint to)
    {
        for (nuint o = 0; o < to; o += 12)
        {
            ref float row = ref Unsafe.Add(ref numbers, o);
            Vector128<float> a = Vector128.LoadUnsafe(ref row), b = Vector128.LoadUnsafe(ref row, 4), c = Vector128.LoadUnsafe(ref row, 8);
            for (nuint i = 0; i < from; i += 2)
            {
                ref float one = ref Unsafe.Add(ref row, to);
                row = ref Unsafe.Add(ref one, to);
                Vector128<float> x = Vector128.Create(Unsafe.Add(ref inputs, i)), y = Vector128.Create(Unsafe.Add(ref inputs, i + 1));
                a += x * Vector128.LoadUnsafe(ref one) + y * Vector128.LoadUnsafe(ref row);
                b += x * Vector128.LoadUnsafe(ref one, 4) + y * Vector128.LoadUnsafe(ref row, 4);
                c += x * Vector128.LoadUnsafe(ref one, 8) + y * Vector128.LoadUnsafe(ref row, 8);
            }
            a.StoreUnsafe(ref outputs, o);
            b.StoreUnsafe(ref outputs, o + 4);
            c.StoreUnsafe(ref outputs, o + 8);
        }
    }

    static float[] Load()
    {
        using var file = typeof(TempoGuess).Assembly.GetManifestResourceStream("tempo.bin")!;
        var numbers = new float[file.Length / sizeof(float)];
        file.ReadExactly(MemoryMarshal.AsBytes(numbers.AsSpan()));
        return numbers;
    }
}
