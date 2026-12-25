using Pianofy.Engine;

namespace Pianofy.Tests;

/// <summary>Music that reaches past the ends of the keyboard, or asks for more fingers than anyone has.</summary>
public class ArrangerTests
{
    static Song Midi(params (double Start, int Pitch)[] notes) => new("m", "m.mid", true, [.. notes.OrderBy(n => n).Select(n => new Note(n.Start, 0.4, n.Pitch, 90))], notes.Max(n => n.Start) + 0.4, 0);
    static int[] Pitches(Song song, int transpose = 0) => [.. Arranger.Fit(song, transpose).OrderBy(n => n.Start).ThenBy(n => n.Pitch).Select(n => n.Pitch)];
    static (double, int)[] Line(params int[] pitches) => [.. pitches.Select((p, i) => (i * 0.25, p))];

    [Fact]
    public void Music_that_fits_is_left_alone()
    {
        var song = SheetParser.Parse("t", "t.txt", "[1mq] ! [tyuiopas] B", false);
        Assert.Equal(song.Notes, Arranger.Fit(song, 0));
    }

    [Fact]
    public void A_tune_that_runs_off_the_top_comes_down_as_a_whole()
    {
        // Up to E7 and back. Moving single notes would turn the scale into zigzags.
        int[] tune = [84, 86, 88, 89, 91, 93, 95, 96, 98, 100, 98, 96, 95, 93, 91, 89, 88, 86, 84];
        int[] moved = Pitches(Midi(Line(tune)));
        Assert.Equal(tune.Select(p => p - 12), moved);
    }

    [Fact]
    public void A_line_changes_octave_at_a_rest_and_not_in_the_middle()
    {
        int[] low = [72, 74, 76, 77, 79, 77, 76, 74], high = [96, 98, 100, 101, 103, 101, 100, 98];
        // The same tune, a rest, then two octaves higher.
        var song = Midi([.. Line(low), .. high.Select((p, i) => (5 + i * 0.25, p))]);
        Assert.Equal([.. low, .. high.Select(p => p - 12)], Pitches(song));
    }

    [Fact]
    public void Low_octaves_lose_the_note_that_does_not_exist_and_keep_the_other()
    {
        // The left hand plays octaves from C1. The upper note of each is on the keyboard already.
        var song = Midi([.. Enumerable.Range(0, 8).SelectMany(i => new[] { (i * 0.5, 24 + i), (i * 0.5, 36 + i), (i * 0.5, 72) })]);
        Assert.Equal(Enumerable.Range(0, 8).SelectMany(i => new[] { 36 + i, 72 }), Pitches(song));
    }

    [Fact]
    public void Only_midi_files_have_crowded_chords_thinned()
    {
        int[] crowd = [36, 40, 43, 48, 52, 55, 60, 64, 67, 72, 76, 79];
        int[] kept = Pitches(Midi([.. crowd.Select(p => (0.0, p))]));
        Assert.Equal(8, kept.Length);
        Assert.Equal((36, 79), (kept[0], kept[^1]));
        // Nothing disappears from the harmony, only from its doublings.
        Assert.Equal([0, 4, 7], kept.Select(p => p % 12).Distinct().Order());
        Assert.Equal(12, Arranger.Fit(SheetParser.Parse("t", "t.txt", "[" + string.Concat(crowd.Select(PianoLayout.KeyFor)) + "]", false), 0).Length);
    }

    [Fact]
    public void Whatever_comes_in_the_tune_and_the_bass_come_out_on_the_keyboard()
    {
        var random = new Random(4);
        for (int i = 0; i < 300; i++)
        {
            var song = Midi([.. Enumerable.Range(0, random.Next(1, 80)).SelectMany(at => Enumerable.Range(0, random.Next(1, 14)).Select(_ => (at * 0.2, random.Next(9, 120)))).Distinct()]);
            foreach (var (low, high) in new[] { (PianoLayout.Low, PianoLayout.High), (PianoLayout.Lowest, PianoLayout.Highest) })
            {
                int by = random.Next(-5, 6);
                var fitted = Arranger.Fit(song, by, low, high);
                Assert.All(fitted, n => Assert.InRange(n.Pitch, low, high));
                Assert.Equal(song.Notes.Select(n => n.Start).Distinct(), fitted.Select(n => n.Start).Distinct());
                Assert.Equal(fitted.Length, fitted.DistinctBy(n => (n.Start, n.Pitch)).Count());
                int[] Tune(IEnumerable<Note> notes, int up) => [.. notes.GroupBy(n => n.Start).Select(g => (g.Max(n => n.Pitch) + up + 120) % 12)];
                Assert.Equal(Tune(song.Notes, by), Tune(fitted, 0));
            }
        }
    }

    [Fact]
    public void Transposing_keeps_a_tune_in_tune()
    {
        int[] tune = [84, 86, 88, 89, 91, 93, 95, 96, 95, 93, 91];
        foreach (int by in new[] { 1, 5, 11 })
        {
            int[] moved = Pitches(Midi(Line(tune)), by);
            Assert.Equal(tune.Zip(tune.Skip(1), (a, b) => b - a), moved.Zip(moved.Skip(1), (a, b) => b - a));
        }
    }
}
