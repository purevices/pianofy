namespace Pianofy.Engine;

/// <summary>A kind of music and the BPM it is usually counted at.</summary>
/// <param name="Faster">How much faster it is played than the notes alone suggest: 0.05 is 5%.</param>
/// <remarks>
/// Faster was measured, except for K-pop and J-pop, which are estimates. It is small because the notes already say
/// most of what the genre would.
/// </remarks>
public sealed record Genre(string Name, int Slowest, int Usual, int Fastest, double Faster = 0)
{
    public static readonly Genre[] All =
    [
        new(Automatic, 60, 105, 175),
        new("Pop", 90, 120, 140, -0.01),
        new("K-pop", 95, 130, 175, 0.06),
        new("J-pop and anime", 90, 140, 185, 0.08),
        new("Ballad", 55, 70, 90, -0.06),
        new("R&B and soul", 65, 88, 110, -0.02),
        new("Hip-hop", 65, 90, 110),
        new("Rock", 100, 125, 160, -0.05),
        new("Jazz and bossa nova", 70, 110, 170, -0.04),
        new("Lo-fi", 65, 80, 95, -0.01),
        new("Dance", 100, 125, 150, 0.02),
        new("Film and game music", 60, 95, 140, 0.08),
        new("Classical", 40, 80, 140, -0.03),
    ];
    public const string Automatic = "Automatic";
    public static Genre Named(string name) => All.FirstOrDefault(g => g.Name == name) ?? All[0];

    internal readonly double Low = Math.Log(Slowest), Middle = Math.Log(Usual), High = Math.Log(Fastest);
}

/// <summary>
/// The likely speed of a text sheet, which has notes and gaps but no tempo. <see cref="TempoNet"/> says how likely the
/// notes make each speed, and this weighs that against what else is known: the recording, taps, and the kind of music.
/// </summary>
/// <remarks>
/// The networks learned from the piano music listed in THIRD-PARTY.md. They were tested on 6,731 songs they had never
/// seen, written the way people type sheets, mostly without any rhythm. From the notes alone, 61% come within a quarter
/// of the real speed. If the table knows title and artist, it is 76%. Pianofy 1.2, with one small network on the clues
/// alone, got 52% and 57%.
/// </remarks>
public readonly struct TempoGuess
{
    const double Pull = 2.2, Outside = 60;
    // The speeds that are compared go from 0.3 to 25 chords a second, as logarithms.
    const int Points = 148;
    const double Slowest = -1.204, Step = 0.03, Spread = 4.5;
    static readonly int[] beats = [1, 2, 3, 4, 6, 8, 12];
    static readonly double[] logBeats = [0, Math.Log(2), Math.Log(3), Math.Log(4), Math.Log(6), Math.Log(8), Math.Log(12)];

    // What the networks say: how likely each speed is, then how well each number of steps per beat fits.
    readonly float[] heard;
    // How many chords the sheet has and how exact its rhythm is, then two logarithms: the chords per step, and the best
    // guess in steps a minute.
    readonly double chords, exact, perStep, steps;

    /// <summary>Null for a song with its own timing, or too few notes to go by.</summary>
    public static TempoGuess? Of(Song song)
    {
        if (last is { } same && ReferenceEquals(same.Item1, song)) return same.Item2;
        TempoGuess? guess = null;
        if (!song.IsMidi && !song.ChangesTempo && TempoNet.Read(song.Notes, out int chords, out double steps, out double exact) is { } heard)
            guess = new(heard, chords, steps, exact);
        last = new(song, guess);
        return guess;
    }
    static Tuple<Song, TempoGuess?>? last; // The tempo menu asks about the same song a dozen times.

    TempoGuess(float[] heard, int chords, double steps, double exact)
    {
        (this.heard, this.chords, this.exact, perStep) = (heard, chords, exact, Math.Log(chords / steps));
        (double speed, Sure) = Weigh(default, Weights.ByTitle, null);
        this.steps = StepsAt(speed);
    }

    /// <summary>
    /// How likely the speed is to be right, from 0 to 1. Checked on songs it had never seen: of the guesses
    /// it called 64% likely, 74% were right.
    /// </summary>
    public double Sure { get; }

    double StepsAt(double speed) => speed + Math.Log(60) - perStep;
    /// <remarks>Songs start with fewer notes than they go on with, so a sheet goes a little faster than its first notes do.</remarks>
    double SpeedOf(Tapped taps) => perStep - Math.Log(taps.Seconds) + (taps.FromStart ? 0.4 * taps.Near : 0);

    /// <summary>How likely the notes make a speed, as a logarithm. Between two speeds the networks know, it is in between.</summary>
    double Heard(double speed)
    {
        double at = Math.Clamp((speed - TempoNet.Slowest) / TempoNet.Step, 0, TempoNet.Speeds - 1.001);
        int i = (int)at;
        return heard[i] * (i + 1 - at) + heard[i + 1] * (at - i);
    }

    double Fits(int beat) => heard[TempoNet.Speeds + beat];

    /// <summary>The tempo to play this as one kind of music. The BPM is always in that genre's range.</summary>
    /// <returns>PerBeat is how many steps of the sheet make one beat.</returns>
    public (int Bpm, double PerBeat) As(Genre genre) => As(genre, steps);

    (int Bpm, double PerBeat) As(Genre genre, double steps)
    {
        double top = double.MinValue, bpm = 0;
        int beat = 0;
        for (int i = 0; i < beats.Length; i++)
        {
            double exact = steps + genre.Faster - logBeats[i], near = Math.Clamp(exact, genre.Low, genre.High), off = Pull * (exact - genre.Middle);
            double score = Fits(i) - off * off / 2 - Outside * Math.Abs(exact - near);
            if (score > top) (top, bpm, beat) = (score, near, beats[i]);
        }
        return ((int)Math.Round(Math.Exp(bpm)), beat);
    }

    /// <summary>
    /// How to weigh the notes against what is known about the recording. Fitted to 48 sheets that
    /// people really typed and 1,091 songs, all found by title and artist, and to 60 and 2,211 found by title alone. The
    /// songs were made into sheets, and all of them together count like 100 typed ones. Only they have exact rhythms, so
    /// what those are worth is from them alone: fitted to half of them and tested on the others.
    /// </summary>
    /// <param name="Half">Logarithms: how often the real BPM is half or double the one in the table.</param>
    /// <param name="Tempo">
    /// How likely a whole number of steps makes one beat of the real BPM, for a loose and for an exact rhythm, and how closely.
    /// </param>
    /// <param name="Exact">How likely the sheet lasts exactly as long as the recording, and how closely.</param>
    /// <param name="Rough">The same for roughly as long.</param>
    /// <param name="Part">How likely it is only a part of the song, so played faster than its length suggests.</param>
    /// <param name="Faster">Recordings have a little silence at both ends, so the notes go this much faster.</param>
    sealed record Weights(double Half, double Double, (double Loose, double Exact, double Near) Tempo,
        (double Likely, double Near) Exact, (double Likely, double Near) Rough, double Part, double Faster)
    {
        public static readonly Weights
            ByArtist = new(-0.19, -0.3, (0.078, 0.3, 0.0452), (0.117, 0.0412), (0.104, 0.2224), 0.153, 0.0277),
            ByTitle = new(-0.53, -0.63, (0.056, 0.15, 0.038), (0.07, 0.058), (0.128, 0.2821), 0.13, 0.0381);
    }

    /// <summary>The tempo when more is known than the notes.</summary>
    /// <remarks>
    /// Of the songs the networks had never seen but the table knows by title and artist, this gets 48% within a tenth of
    /// the real speed, where the notes alone get 37%. With 16 taps as well, spaced sheets get 52%.
    /// </remarks>
    /// <param name="typed">
    /// The BPM is not from the table but was typed in, so it is right. If the rhythm is exact, that settles the speed.
    /// Otherwise it says little, because most people type spaces by feel: a beat then isn't a whole number of steps.
    /// </param>
    public (double Bpm, double PerBeat, double Sure) With(SongFacts known, bool typed = false, Tapped? tapped = null)
    {
        var w = known.ByArtist ? Weights.ByArtist : Weights.ByTitle;
        if (typed) w = w with { Half = double.NegativeInfinity, Double = double.NegativeInfinity, Tempo = (0.08, 0.95, w.Tempo.Near) };
        var (speed, sure) = Weigh(known, w, tapped);
        // Taps are more exact than the rest, as long as that agrees with them. Only a BPM typed in is better still.
        if (!typed && tapped is { } t && Math.Abs(speed - SpeedOf(t)) < 0.06) speed = SpeedOf(t);
        if (known.Bpm <= 0) { var (usual, per) = As(Genre.All[0], StepsAt(speed)); return (usual, per, sure); }

        // Show the song's own BPM, or half or double it, with a whole number of steps per beat if one fits.
        double real = typed ? known.Bpm : Math.Round(known.Bpm), each = Math.Exp(StepsAt(speed)) / real, most = 0;
        var shown = (Bpm: real, PerBeat: Math.Round(each, 2));
        for (int b = 0; b < beats.Length; b++)
            foreach (var (octave, chance) in new[] { (1, 1), (0.5, Math.Exp(w.Half)), (2, Math.Exp(w.Double)) })
                if (Math.Abs(Math.Log(each / (beats[b] * octave))) < 0.05 && Math.Exp(Fits(b)) * chance is var likely && likely > most) (most, shown) = (likely, (real * octave, beats[b]));
        return (shown.Bpm, shown.PerBeat, sure);
    }

    /// <summary>The best speed, as a logarithm of chords a second, and how likely it is to be right.</summary>
    /// <remarks>How likely each speed is: what the notes say, times what the BPM says, times what the length and the taps say.</remarks>
    (double Speed, double Sure) Weigh(SongFacts known, Weights w, Tapped? tapped)
    {
        double bpm = Math.Log(Math.Max(known.Bpm, 1)) - Math.Log(60) + perStep, whole = Math.Log(chords / Math.Max(known.Seconds, 1)) + w.Faster;
        var (tap, near) = tapped is { } t ? (SpeedOf(t), t.Near) : (0, 0);
        Span<double> beat = stackalloc double[beats.Length], likely = stackalloc double[Points];
        double all = 0, top = heard.Take(TempoNet.Speeds).Max();
        for (int b = 0; b < beats.Length; b++) all += beat[b] = Math.Exp(Fits(b));
        foreach (ref double b in beat) b /= all;
        double octaves = 1 + Math.Exp(w.Half) + Math.Exp(w.Double), counts = w.Tempo.Loose + (w.Tempo.Exact - w.Tempo.Loose) * exact;

        all = 0;
        for (int i = 0; i < Points; i++) all += likely[i] = Math.Exp(Heard(Slowest + i * Step) - top) * Step;
        for (int i = 0; i < Points; i++)
        {
            double at = Slowest + i * Step, chance = 0.995 * likely[i] / all + 0.005 / Spread;
            if (known.Bpm > 0)
            {
                double fits = 0;
                for (int b = 0; b < beats.Length; b++)
                    fits += beat[b] * (Bell(at - bpm - logBeats[b], w.Tempo.Near) + Math.Exp(w.Half) * Bell(at - bpm - logBeats[b] + Math.Log(2), w.Tempo.Near)
                        + Math.Exp(w.Double) * Bell(at - bpm - logBeats[b] - Math.Log(2), w.Tempo.Near)) / octaves;
                chance *= counts * Spread * fits + 1 - counts;
            }
            if (known.Seconds > 0)
            {
                double off = at - whole;
                double part = Math.Exp(-Math.Max(off, 0)) / (1 + Math.Exp(-off / 0.05));
                chance *= Spread * (w.Exact.Likely * Bell(off, w.Exact.Near) + w.Rough.Likely * Bell(off, w.Rough.Near) + w.Part * part) + 1 - w.Exact.Likely - w.Rough.Likely - w.Part;
            }
            if (tapped is not null) chance *= 0.95 * Spread * Math.Exp(-Math.Abs(at - tap) / near) / (2 * near) + 0.05;
            likely[i] = chance;
        }

        // The speed with the most around it. A high but narrow peak alone is rarely right.
        int best = 0;
        top = 0;
        for (int i = 0; i < Points; i++)
        {
            double around = 0;
            for (int k = Math.Max(0, i - 20); k <= Math.Min(Points - 1, i + 20); k++) around += likely[k] * Math.Exp(-(i - k) * (i - k) / 90.0);
            if (around > top) (top, best) = (around, i);
        }
        double speed = 0;
        for (int k = Math.Max(0, best - 2); k <= Math.Min(Points - 1, best + 2); k++) speed += likely[k] * (Slowest + k * Step);
        speed /= Sum(likely, best, 2);
        return (speed, Sum(likely, best, 7) / Sum(likely, 0, Points));

        static double Bell(double off, double near) => Math.Exp(-off * off / (2 * near * near)) / (near * 2.5066);
        static double Sum(Span<double> of, int middle, int around)
        {
            double sum = 0;
            for (int i = Math.Max(0, middle - around); i <= Math.Min(of.Length - 1, middle + around); i++) sum += of[i];
            return sum;
        }
    }
}
