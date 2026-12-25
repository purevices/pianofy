using System.IO;
using Pianofy.Engine;

namespace Pianofy.Tests;

/// <summary>How fast a sheet goes: from taps, from what is known about the recording, and from what the sheet says.</summary>
public class TempoTests
{
    static readonly string Body = string.Concat(Enumerable.Repeat("[8to] t u o p o u t ", 60));
    static Song Sheet(string text, bool spaced = false, string path = "") => SheetParser.Parse("", path, text, spaced);
    static double[] Chords(Song song) => [.. song.Notes.Select(n => n.Start).Distinct()];

    /// <summary>Taps along from one of the chords, up to 25 milliseconds too early or too late.</summary>
    static Tapped? TapAlong(TapTempo tempo, Song song, double seconds, int from, int count, double at = 10)
    {
        double[] chords = Chords(song);
        var random = new Random(3);
        Tapped? last = null;
        for (int i = from; i < from + count; i++) last = tempo.Tap(at + chords[i] * seconds + 0.05 * (random.NextDouble() - 0.5), chords);
        return last;
    }

    // Two bars with pauses, a run, then a slow part. No two places in it have the same rhythm for long.
    const string Rhythm = "[8t] u o | p s\n[6e] t | ui o p\n\n[5w] ryo | y - - r w\n[4q] | e | tu | [80] o ps d f | g f d\n\nas d - f | g h - - j k | l";

    [Theory]
    [InlineData(true, 0, 6)]
    [InlineData(true, 0, 16)]
    [InlineData(true, 9, 12)]
    [InlineData(true, 14, 20)]
    [InlineData(false, 0, 16)]
    [InlineData(false, 11, 16)]
    public void Taps_follow_the_pauses_of_the_sheet(bool spaced, int from, int count)
    {
        var tapped = TapAlong(new(), Sheet(Rhythm, spaced), 0.31, from, count)!.Value;
        Assert.InRange(tapped.Seconds, 0.31 * 0.96, 0.31 * 1.04);
        Assert.Equal(from == 0, tapped.FromStart);
    }

    [Fact]
    public void Taps_on_a_sheet_without_a_rhythm_average_out()
    {
        var song = Sheet(Body);
        Assert.InRange(TapAlong(new(), song, 0.3, 0, 32)!.Value.Seconds, 0.297, 0.303);
        // The real song has a rhythm, so the taps are much less even than the sheet is.
        var tempo = new TapTempo();
        Tapped? last = null;
        for (int i = 0; i < 32; i++) last = tempo.Tap(i * 0.3 + (i % 4 == 3 ? 0.1 : 0), Chords(song));
        Assert.InRange(last!.Value.Seconds, 0.29, 0.31);
        Assert.True(last.Value.Near > TapAlong(new(), song, 0.3, 0, 32)!.Value.Near);
    }

    [Fact]
    public void Taps_start_over_after_a_pause()
    {
        var song = Sheet(Body);
        var tempo = new TapTempo();
        Assert.Null(TapAlong(tempo, song, 0.3, 0, TapTempo.Needed - 1));
        Assert.NotNull(TapAlong(tempo, song, 0.3, TapTempo.Needed - 1, 1));
        Assert.Null(tempo.Tap(60, Chords(song)));
        Assert.Equal(1, tempo.Count);
        Assert.InRange(TapAlong(tempo, song, 0.5, 0, 16, at: 90)!.Value.Seconds, 0.49, 0.51);
        Assert.Null(new TapTempo().Tap(1, []));
    }

    [Fact]
    public void Taps_and_a_typed_bpm_find_the_exact_beat()
    {
        var song = Sheet(Body);
        // Two notes to a beat at 97 BPM, tapped 3% too fast.
        var tapped = TapAlong(new(), song, 60 / 97.0 / 2 * 0.97, 0, 16)!.Value;
        Assert.Equal((97, 2), Library.Tapped(song, new(), tapped, 97));
        // Without the BPM, the speed is what was tapped.
        var (bpm, perBeat) = Library.Tapped(song, new(), tapped, 0);
        Assert.InRange(bpm * perBeat, 97 * 2 * 0.95, 97 * 2 * 1.1);
        // Too few notes for a guess: only the taps count, and the BPM stays.
        var few = Sheet("t u | o p - s | d");
        Assert.InRange(Library.Tapped(few, new(), TapAlong(new(), few, 0.4, 0, 6)!.Value, 0).PerBeat, 60 / 0.4 / 100 * 0.95, 60 / 0.4 / 100 * 1.05);
    }

    [Fact]
    public void A_typed_bpm_settles_the_speed_if_the_rhythm_is_exact()
    {
        // The same notes three times: in bars of eight steps, with gaps somebody typed by feel, and with the same gap everywhere.
        var random = new Random(5);
        var (exact, loose, even) = (Timed(i => i % 5 is 1 or 2 ? 1 : 2), Timed(_ => random.Next(1, 4)), Timed(_ => 2));
        double[] bpms = [.. Enumerable.Range(0, 12).Select(i => 62.0 + 9 * i)];
        Assert.All(bpms, bpm => Assert.Equal(0, PerBeat(exact, bpm) % 1));
        // Without an exact rhythm, a beat needn't be a whole number of steps.
        Assert.Contains(bpms, bpm => PerBeat(loose, bpm) % 1 != 0);
        Assert.Contains(bpms, bpm => PerBeat(even, bpm) % 1 != 0);

        static double PerBeat(Song song, double bpm) => TempoGuess.Of(song)!.Value.With(new(0, bpm, false), typed: true).PerBeat;
        static Song Timed(Func<int, double> gap)
        {
            double[] starts = new double[480];
            for (int i = 1; i < starts.Length; i++) starts[i] = starts[i - 1] + gap(i - 1);
            return new("", "", false, [.. Sheet(Body).Notes.Select(n => n with { Start = starts[(int)n.Start] })], starts[^1] + 1, 0);
        }
    }

    [Theory]
    [InlineData("Golden Hour", "JVKE")]
    [InlineData("golden hour", "jvke")]
    [InlineData("Golden Hour (Piano Version)", "JVKE")]
    [InlineData("Golden Hour (JVKE)", "")]
    [InlineData("JVKE", "Golden Hour")]
    [InlineData("Golden Hour piano sheet", "JVKE")]
    [InlineData("Golden Hour", "JVKE feat. Someone")]
    public void Finds_a_song_however_its_name_is_written(string title, string artist)
    {
        var song = SongTable.Find(title, artist)!.Value;
        Assert.True(song.ByArtist);
        Assert.InRange(song.Seconds, 200, 218); // 3:29
    }

    [Theory]
    [InlineData("Clocks", "Coldplay", 307, 131)]
    [InlineData("Someone Like You", "Adele", 285, 67.5)]
    [InlineData("Bohemian Rhapsody", "Queen", 355, 72)]
    [InlineData("Viva la Vida", "Coldplay", 242, 138)]
    [InlineData("Comptine d'un autre été, l'après-midi", "Yann Tiersen", 140, 100)]
    public void Knows_how_long_and_how_fast_well_known_songs_are(string title, string artist, double seconds, double bpm)
    {
        var song = SongTable.Find(title, artist)!.Value;
        Assert.InRange(song.Seconds, seconds * 0.95, seconds * 1.05);
        // Half or double the usual BPM is as good.
        Assert.Contains(new[] { 0.5, 1, 2 }, times => Math.Abs(song.Bpm / (bpm * times) - 1) < 0.04);
    }

    [Fact]
    public void Finds_a_song_by_its_title_alone_but_makes_nothing_up()
    {
        Assert.False(SongTable.Find("Megalovania", "")!.Value.ByArtist);
        Assert.False(SongTable.Find("Megalovania", "My little brother")!.Value.ByArtist);
        Assert.Null(SongTable.Find("qzxv kkjq wwpq", "zzkq"));
        Assert.Null(SongTable.Find("", ""));
        Assert.Null(SongTable.Find("- - -", "!"));
        Assert.Null(SongTable.Find("Golden Hour", "JVKE", Path.Combine(AppContext.BaseDirectory, "no such file.bin")));
    }

    [Fact]
    public void Knowing_the_recordings_length_makes_the_guess_better_and_surer()
    {
        var guess = TempoGuess.Of(Sheet(Body))!.Value;
        var (bpm, perBeat) = guess.As(Genre.Named(Genre.Automatic));
        double seconds = 480 * 60 / (bpm * perBeat);
        double Speed((double Bpm, double PerBeat, double Sure) tempo) => tempo.Bpm * tempo.PerBeat / (bpm * perBeat);

        // A recording that lasts nearly as long as the guess says: play it that long.
        var near = guess.With(new(seconds / 1.12, 0, true));
        Assert.InRange(Speed(near), 1.08, 1.2);
        Assert.True(near.Sure > guess.With(default).Sure + 0.1);
        // One that lasts five times as long is of the whole song. This is only a part of it.
        Assert.InRange(Speed(guess.With(new(seconds * 5, 0, true))), 0.8, 1.25);
        // The BPM shown is the real one, or half or double it.
        var shown = guess.With(new(0, 88, true)).Bpm;
        Assert.Contains(shown, new double[] { 44, 88, 176 });
        // A length that was typed in is always kept, and so is the BPM.
        Assert.Equal(88.5, guess.With(new(seconds, 88.5, true), typed: true).Bpm);
        foreach (var known in new SongFacts[] { default, new(seconds, 0, false), new(seconds * 3, 120, true), new(20, 40, false), new(1300, 300, true) })
            Assert.InRange(guess.With(known).Sure, 0, 1);
    }

    [Fact]
    public void A_sheets_own_words_beat_every_guess()
    {
        var song = Sheet(Body, path: "Golden Hour - JVKE.txt");
        var known = Library.Tempo(song, new(), Genre.Automatic)!.Value;
        Assert.InRange(known.Bpm, 45, 190);
        var said = Library.Tempo(song, new() { Said = (164, 0) }, Genre.Automatic)!.Value;
        Assert.Equal((164, 1), (Math.Round(song.Length * 60 / (said.Bpm * said.PerBeat), 6), said.Sure));
        // A chosen kind of music goes by the notes alone.
        Assert.NotEqual(1, Library.Tempo(song, new() { Said = (164, 0) }, "Ballad")!.Value.Sure);
        // Too short to guess from, but the length is known.
        Assert.Null(Library.Tempo(Sheet("t y u"), new(), Genre.Automatic));
        Assert.Null(Library.Tempo(Sheet("|"), new() { Said = (164, 88) }, Genre.Automatic));
        Assert.Equal((100, 1.8), Library.Tempo(Sheet("t y u"), new() { Said = (1, 0) }, Genre.Automatic) is var (bpm, perBeat, _) ? (bpm, perBeat) : default);
        Assert.Equal(88, Library.Tempo(Sheet("t y u"), new() { Said = (0, 88) }, Genre.Automatic)!.Value.Bpm);
        // The slots of a sheet with #BPM lines depend on its BPM, so only the length can be set.
        Assert.Null(Library.Tempo(Sheet("#BPM 90\nt y u"), new() { Said = (0, 88) }, Genre.Automatic));
        Assert.Equal(100, Library.Tempo(Sheet("#BPM 90\nt y u"), new() { Said = (3, 88) }, Genre.Automatic)!.Value.Bpm);
    }

    [Fact]
    public void What_the_sheet_says_still_counts_after_saving()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pianofy test {Guid.NewGuid():N}.txt"), text = "LENGTH: 2:44\n" + Body;
        File.WriteAllText(path, text);
        try
        {
            foreach (int again in new[] { 1, 2 })
            {
                var prefs = Library.ReadPrefs(path, text, new());
                var song = Library.Read(path, text, prefs);
                Assert.True(Library.AutoTempo(song, prefs));
                Assert.Equal(164, song.Length * prefs.SlotSeconds, 3);
                prefs.Transpose = again;
                text = Library.WritePrefs(path, text, prefs, new())!;
            }
        }
        finally { File.Delete(path); }
    }
}
