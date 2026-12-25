using System.IO;
using NAudio.Wave;
using Pianofy.Engine;

namespace Pianofy.Tests;

/// <summary>Finding a sheet in a recording. The recordings are made here, by a very simple piano.</summary>
public class MatchTests
{
    const int Rate = HeardKeys.Rate;

    static string Starter(string name)
    {
        var assembly = typeof(Library).Assembly;
        using var text = new StreamReader(assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().First(n => n.StartsWith("Sheets/" + name)))!);
        return text.ReadToEnd();
    }

    /// <summary>The first chords of a song that comes with Pianofy.</summary>
    static Song Sheet(string name, int chords)
    {
        var song = SheetParser.Parse(name, "", Starter(name), true);
        double end = song.Notes.Select(n => n.Start).Distinct().Order().ElementAt(chords);
        return song with { Notes = [.. song.Notes.Where(n => n.Start < end)], Length = end };
    }

    static double[] Starts(Song song) => [.. song.Notes.Select(n => n.Start).Distinct().Order()];

    /// <summary>When someone plays each chord: on a steady beat, but with waits that the sheet doesn't show.</summary>
    static double[] Play(Song sheet, double pulse, int seed = 1)
    {
        var random = new Random(seed);
        var starts = Starts(sheet);
        var times = new double[starts.Length];
        times[0] = 0.7;
        for (int i = 1; i < times.Length; i++) times[i] = times[i - 1] + pulse * (starts[i] - starts[i - 1] <= 0.5 ? 1 : random.Next(4) == 0 ? 3 : 2);
        return times;
    }

    static float[] Record(Song sheet, double[] times, double higher)
    {
        var starts = Starts(sheet);
        var sound = new float[(int)((times[^1] + 2) * Rate)];
        foreach (var note in sheet.Notes)
        {
            int from = (int)(times[Array.BinarySearch(starts, note.Start)] * Rate), length = Rate;
            double turn = 2 * Math.PI * 440 * Math.Pow(2, (note.Pitch + higher - 69) / 12) / Rate;
            for (int overtone = 1; overtone <= 5 && overtone * turn < 3; overtone++)
                for (int t = 0; t < length && from + t < sound.Length; t++)
                    sound[from + t] += (float)(0.1 / overtone * Math.Min(1, t / 40.0) * Math.Exp(-3.0 * overtone * t / Rate) * Math.Sin(overtone * turn * t));
        }
        // A drum on every fourth pulse, and some hiss.
        var random = new Random(5);
        for (int t = 0; t < sound.Length; t++) sound[t] += (float)((random.NextDouble() - 0.5) * (0.01 + 0.4 * Math.Exp(-(t % (Rate / 2)) / 200.0)));
        return sound;
    }

    static SheetMatch? Find(Song sheet, float[] sound, double step)
    {
        double tuning = HeardKeys.TuningOf(sound);
        return SheetMatch.Find(sheet, step, often => HeardKeys.Of(sound, often, tuning));
    }

    static double Near(double[] times, double[] real, double seconds) => times.Zip(real).Count(t => Math.Abs(t.First - t.Second) <= seconds) / (double)real.Length;

    [Fact]
    public void Finds_a_sheet_in_a_recording_with_another_key_speed_and_tuning()
    {
        var sheet = Sheet("Fur Elise", 150);
        var real = Play(sheet, 0.15);
        // The first idea of the speed is twice too slow.
        var sound = Record(sheet, real, higher: 3.4);
        var match = Find(sheet, sound, 0.6)!;
        Assert.True(match.IsClear);
        // Listening right on the keys, so between the notes, it hears much less.
        Assert.InRange(SheetMatch.Find(sheet, 0.6, often => HeardKeys.Of(sound, often))!.Lead, 0, 0.9 * match.Lead);
        Assert.Equal(3, match.Shift);
        Assert.InRange(match.Beat, 0.149, 0.151);
        Assert.InRange(match.Found, 0.99, 1);
        Assert.InRange(Near(match.Times, real, 0.03), 0.95, 1);

        // Played back with that rhythm, every wait is the one in the recording.
        var waits = Rhythm.Of(sheet, match);
        var played = Rhythm.Apply(sheet, Rhythm.Write(sheet, waits, 120, 2))!;
        var got = Starts(played).Select(s => s * match.Step).ToArray();
        Assert.InRange(Near(got[1..].Zip(got, (b, a) => b - a).ToArray(), real[1..].Zip(real, (b, a) => b - a).ToArray(), 0.03), 0.93, 1);
    }

    [Fact]
    public void Knows_when_it_is_another_song()
    {
        var (sheet, other) = (Sheet("Fur Elise", 150), Sheet("Moonlight", 200));
        Assert.False(Find(sheet, Record(other, Play(other, 0.15), 0), 0.3)!.IsSame);
        Assert.False(Find(sheet, new float[20 * Rate], 0.3)?.IsSame ?? false);
        Assert.Null(Find(sheet, [], 0.3));
        Assert.Null(Find(Sheet("Fur Elise", 5), Record(other, Play(other, 0.15), 0), 0.3));
    }

    [Fact]
    public void Hearing_a_part_is_enough()
    {
        var sheet = Sheet("Moonlight", 400);
        var real = Play(sheet, 0.2);
        // Half a minute from the middle.
        double from = real[120] - 0.3;
        var match = Find(sheet, Record(sheet, real, 0)[(int)(from * Rate)..(int)((from + 30) * Rate)], 0.3)!;
        Assert.True(match.IsClear);
        Assert.InRange(match.Found, 0.05, 0.8);
        int[] heard = [.. Enumerable.Range(0, real.Length).Where(i => real[i] > from + 1 && real[i] < from + 29)];
        Assert.InRange(Near([.. heard.Select(i => match.Times[i] + from)], [.. heard.Select(i => real[i])], 0.05), 0.85, 1);
        // The whole sheet gets a rhythm at that speed.
        var played = Rhythm.Apply(sheet, Rhythm.Write(sheet, Rhythm.Of(sheet, match), 120, 2))!;
        Assert.InRange(played.Length * match.Step / (real[^1] - real[0]), 0.85, 1.15);
    }

    [Fact]
    public void Finds_a_sheet_in_a_midi_file()
    {
        var sheet = Sheet("Fur Elise", 200);
        var (starts, real) = (Starts(sheet), Play(sheet, 0.13));
        var midi = new Song("", "", true, [.. sheet.Notes.Select(n => new Note(real[Array.BinarySearch(starts, n.Start)], 0.2, n.Pitch - 5, 80))], real[^1] + 1, 0);
        var match = SheetMatch.Find(sheet, 0.4, often => HeardKeys.Of(midi, often))!;
        Assert.True(match.IsClear);
        Assert.Equal(-5, match.Shift);
        Assert.InRange(match.Beat, 0.129, 0.131);
        Assert.InRange(Near(match.Times, real, 0.02), 0.97, 1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.3)]
    [InlineData(-0.42)]
    public void Hears_how_a_recording_is_tuned(double higher)
    {
        var sheet = Sheet("Moonlight", 60);
        Assert.InRange(HeardKeys.TuningOf(Record(sheet, Play(sheet, 0.2), higher)), higher - 0.03, higher + 0.03);
        Assert.InRange(HeardKeys.TuningOf(new float[100]), -0.51, 0.51); // Nothing to go by, but no crash.
    }

    [Theory]
    [InlineData(0.125, 0.25, 120, 2)] // Sixteenths at 120.
    [InlineData(0.25, 0.25, 120, 2)] // Eighths.
    [InlineData(0.2307, 0.2307, 130, 2)]
    [InlineData(0.4, 0.3, 75, 2.667)]
    public void Counts_the_pulse_as_a_usual_bpm(double pulse, double step, double bpm, double perBeat)
    {
        var tempo = Library.Matched(Sheet("Fur Elise", 20) with { Path = "" }, new([0], [false], 0, step, pulse, 20));
        Assert.Equal(bpm, tempo.Bpm);
        Assert.Equal(perBeat, tempo.PerBeat, 0.01);
        Assert.Equal(step, 60 / (tempo.Bpm * tempo.PerBeat), 1e-6); // Whatever the BPM, the speed is exact.
    }

    [Fact]
    public void Counts_the_pulse_the_way_the_song_is_known()
    {
        // Clocks has 131 BPM and is played in threes: 153 ms is a third of a beat there, not a quarter of one.
        var song = Sheet("Fur Elise", 20) with { Path = @"C:\Clocks - Coldplay.txt" };
        Assert.InRange(Library.Matched(song, new([0], [false], 0, 0.3, 60 / 131.0 / 3, 20)).Bpm, 130.9, 131.1);
        // Without a steady beat the BPM is only a way to count, but the speed is still exact.
        var (bpm, perBeat) = Library.Matched(song, new([0], [false], 0, 0.31, 0, 20));
        Assert.Equal(0.31, 60 / (bpm * perBeat), 1e-6);
    }

    [Fact]
    public void A_rhythm_moves_every_note_and_its_end()
    {
        var sheet = SheetParser.Parse("", "", "t [yo] | u\np", true);
        var starts = Starts(sheet);
        // Half as long, then twice as long, then the same.
        int[] waits = [(int)((starts[1] - starts[0]) * 50), (int)((starts[2] - starts[1]) * 200), (int)((starts[3] - starts[2]) * 100)];
        var played = Rhythm.Apply(sheet, Rhythm.Write(sheet, waits, 120, 2))!;
        Assert.True(played.IsRecorded);
        Assert.Equal(sheet.Notes.Select(n => n.Pitch), played.Notes.Select(n => n.Pitch));
        var now = Starts(played);
        for (int i = 0; i < waits.Length; i++) Assert.Equal(waits[i] / 100.0, now[i + 1] - now[i], 1e-9);
        Assert.Equal(sheet.Notes[0].Length / 2, played.Notes[0].Length, 1e-9);
        Assert.Equal(sheet.Notes[1].Length * 2, played.Notes[1].Length, 1e-9);
        Assert.Equal(sheet.Notes[^1].Length, played.Notes[^1].Length, 1e-9);
        // The real rhythm already has its breaths and its slowing down.
        Assert.Equal(played.Length, Schedule.Build(played, new(UnitSeconds: 0.3)).Length, 1e-9);
    }

    [Fact]
    public void A_rhythm_only_fits_the_notes_it_was_made_for()
    {
        var sheet = SheetParser.Parse("", "", "t y u [op]", true);
        string saved = Rhythm.Write(sheet, [100, 20000, 0], 120, 2);
        Assert.Equal([0.0, 1, 201, 201, 201], Rhythm.Apply(sheet, saved)!.Notes.Select(n => n.Start));
        // Spaces and lines don't matter, notes and chords do.
        Assert.NotNull(Rhythm.Apply(SheetParser.Parse("", "", "t\ny | u    [op]", true), saved));
        foreach (string other in new[] { "t y i [op]", "t y u o p", "t y u [op] a", "[ty] u [op]", "" })
            Assert.Null(Rhythm.Apply(SheetParser.Parse("", "", other, true), saved));
        foreach (string broken in new[] { "", "x", "12345678 120 2 !!", saved[..^4], saved + "AAAA", saved[..15] + "/////w==", saved.Replace(" 120 ", " fast "), saved.Replace(" 2 ", " 0 ") })
            Assert.Null(Rhythm.Apply(sheet, broken));
    }

    [Fact]
    public void Chords_found_at_the_same_moment_stay_apart()
    {
        var sheet = SheetParser.Parse("", "", "t y u i o", true);
        var match = new SheetMatch([1, 1, 1.4, double.NaN, 2], [false, true, true, false, false], 0, 0.4, 0, 20);
        int[] waits = Rhythm.Of(sheet, match);
        Assert.Equal(12, waits[0], 1.0); // 50 ms
        Assert.Equal(88, waits[1], 1.0); // The one after them is where it was.
        Assert.Equal([100, 100], waits[2..]); // Not heard, so as the sheet has it.
    }

    [Fact]
    public void The_rhythm_is_saved_with_the_sheet_until_its_notes_change()
    {
        string folder = Directory.CreateTempSubdirectory("pianofy").FullName, path = Path.Combine(folder, "Song.txt"), text = "t y u [op] a s d f";
        try
        {
            File.WriteAllText(path, text);
            var settings = new AppSettings();
            var prefs = Library.ReadPrefs(path, text, settings);
            var sheet = Library.Read(path, text, prefs);
            prefs.Rhythm = Rhythm.Write(sheet, [100, 150, 50, 100, 300, 100, 100], 96.5, 2.6667);
            (prefs.Spaced, prefs.Recorded, prefs.Auto) = (true, true, null);
            string saved = Library.WritePrefs(path, text, prefs, settings)!;
            Assert.Contains("\"timing\":\"recorded\"", saved.Replace(" ", ""));

            var again = Library.ReadPrefs(path, saved, settings);
            Assert.True(again is { Recorded: true, Spaced: true, Auto: null });
            var song = Library.Read(path, saved, again);
            Assert.Equal([0, 1, 2.5, 3, 4, 7, 8, 9], Starts(song).Select(x => Math.Round(x, 6)));

            // Back to how it is typed, and it still lasts as long. The rhythm is kept for later.
            again.Recorded = false;
            var typed = Library.Read(path, saved, again);
            Library.Respace(typed, again, 20);
            Assert.Equal(20, typed.Length * again.SlotSeconds, 1e-9);
            string spaced = Library.WritePrefs(path, saved, again, settings)!;
            var plain = Library.ReadPrefs(path, spaced, settings);
            Assert.True(plain is { Recorded: false, Spaced: true, Rhythm: not null });
            Assert.False(Library.Read(path, spaced, plain).IsRecorded);

            // Then someone tries a guess and wants the recording back: it comes with its own speed.
            (plain.Bpm, plain.PerBeat, plain.Auto, plain.Recorded) = (140, 4, "Pop", true);
            Library.Respace(Library.Read(path, spaced, plain), plain, 20);
            Assert.Equal((96.5, 2.6667, null), (plain.Bpm, plain.PerBeat, plain.Auto));

            // Another note: the rhythm is for a sheet that is gone.
            var edited = Library.ReadPrefs(path, saved.Replace("a s d f", "a s d g"), settings);
            Assert.True(edited is { Recorded: false, Spaced: true, Rhythm: null });
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_sheet_is_read_again_whenever_its_rhythm_changes()
    {
        const string text = "a s d f\na s d f";
        var sheet = SheetParser.Parse("", "", text, true);
        string first = Rhythm.Write(sheet, [100, 150, 50, 100, 300, 100, 100], 120, 2), second = Rhythm.Write(sheet, [100, 100, 100, 100, 200, 100, 100], 120, 2);
        SongPrefs even = new(), spaced = new() { Spaced = true }, one = new() { Spaced = true, Recorded = true, Rhythm = first }, two = new() { Spaced = true, Recorded = true, Rhythm = second },
            kept = new() { Spaced = true, Rhythm = first };
        SongPrefs[] all = [even, spaced, one, two];
        foreach (var before in all)
            foreach (var after in all)
                Assert.Equal(before != after, Library.IsStale(Library.Read("", text, before), after));
        // A rhythm that is only kept for later changes nothing. Neither does the speed.
        Assert.False(Library.IsStale(Library.Read("", text, spaced), kept));
        Assert.False(Library.IsStale(Library.Read("", text, one), new() { Spaced = true, Recorded = true, Rhythm = first, Bpm = 77 }));
        // The BPM moves the notes of a sheet that changes it halfway.
        Assert.True(Library.IsStale(Library.Read("", "a s\n#BPM 90\nd f", even), even));
    }

    [Fact]
    public void Reads_a_recording_and_leaves_out_the_silence()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".wav");
        try
        {
            // 3 seconds of a tone, 1 before and 2 after of next to nothing, in stereo.
            using (var file = new WaveFileWriter(path, new WaveFormat(48000, 16, 2)))
                for (int t = 0; t < 6 * 48000; t++)
                {
                    float x = (float)((t is >= 48000 and < 4 * 48000 ? 0.5 : 0.0002) * Math.Sin(2 * Math.PI * 440 * t / 48000));
                    file.WriteSample(x);
                    file.WriteSample(x);
                }
            var recording = Recording.Read(path);
            Assert.InRange(recording.Samples.Length / (double)Rate, 5.9, 6.6);
            Assert.InRange(recording.Seconds, 2.9, 3.15);
            Assert.InRange(recording.Samples.AsSpan(2 * Rate, Rate).ToArray().Max(), 0.45, 0.55);
            Assert.Equal(0, new Recording("", new float[Rate]).Seconds);

            File.WriteAllText(path, "This is not a sound.");
            Assert.Throws<InvalidDataException>(() => Recording.Read(path));
        }
        finally { File.Delete(path); }
        Assert.True(Recording.Is(@"C:\Song.MP3"));
        Assert.False(Recording.Is(@"C:\Song.mid"));
        Assert.False(Recording.Is(@"C:\Song.txt"));
    }

    [Theory]
    [InlineData(48000, 2)]
    [InlineData(44100, 2)]
    [InlineData(96000, 6)]
    public void Sound_that_comes_in_bit_by_bit_has_no_gaps(int rate, int channels)
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
        var heard = new IncomingSound(format);
        var random = new Random(3);
        int sent = 0;
        while (sent < 5 * rate)
        {
            // Windows sends about 10 ms at a time, but not always.
            int count = random.Next(1, rate / 20);
            var samples = new float[count * channels];
            for (int i = 0; i < samples.Length; i++) samples[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * (sent + i / channels) / rate));
            var bytes = new byte[samples.Length * 4];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            heard.Add(bytes, bytes.Length);
            sent += count;
        }
        Assert.InRange(heard.Seconds, sent / (double)rate - 0.05, sent / (double)rate);
        Assert.InRange(heard.Quiet, 0, 5);
        // A gap or a click would add other tones: what is left after taking the 440 Hz tone out is next to nothing.
        var got = heard.Samples.AsSpan(Rate / 2, 4 * Rate).ToArray();
        var (x, y) = (0.0, 0.0);
        for (int t = 0; t < got.Length; t++) { x += got[t] * Math.Cos(2 * Math.PI * 440 * t / Rate); y += got[t] * Math.Sin(2 * Math.PI * 440 * t / Rate); }
        double tone = 2 * (x * x + y * y) / got.Length, all = got.Sum(v => (double)v * v);
        Assert.InRange(tone / all, 0.999, 1.001);
    }
}
