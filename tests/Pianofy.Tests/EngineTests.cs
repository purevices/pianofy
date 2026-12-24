using System.IO;
using Pianofy.Engine;

namespace Pianofy.Tests;

public class EngineTests
{
    sealed class Recorder : IOutput
    {
        public bool Ready { get; set; } = true;
        public List<string> Log { get; } = [];
        public HashSet<int> Down { get; } = [];
        public void Press(IReadOnlyList<int> p) { foreach (int x in p) Assert.True(Down.Add(x)); Log.Add("+" + Names(p)); }
        public void Release(IReadOnlyList<int> p) { foreach (int x in p) Assert.True(Down.Remove(x)); Log.Add("-" + Names(p)); }
        static string Names(IReadOnlyList<int> p) => string.Concat(p.Select(PianoLayout.KeyFor));
        public string Pressed => string.Join(" ", Log.Where(l => l[0] == '+').Select(l => l[1..]));
    }

    static Song Sheet(string text, bool spaced = false) => SheetParser.Parse("t", "t.txt", text, spaced);

    static (Player, Recorder) Playing(string text, PlaySettings? s = null)
    {
        var output = new Recorder();
        var player = new Player(output);
        player.Load(Sheet(text), s ?? new());
        player.Play();
        return (player, output);
    }

    static void Run(Player p, double seconds) { for (int i = 0; i < Math.Round(seconds / 0.005); i++) p.Advance(0.005); }

    [Fact]
    public void Layout_has_61_keys_and_shift_matches_the_black_keys()
    {
        Assert.Equal(61, PianoLayout.Keys.Length);
        Assert.Equal(60, PianoLayout.PitchFor('t'));
        for (int p = PianoLayout.Low; p <= PianoLayout.High; p++)
            Assert.Equal(PianoLayout.IsSharp(p), PianoLayout.PhysicalKey(p) != PianoLayout.KeyFor(p));
    }

    [Fact]
    public void Flat_sheet_gives_every_token_one_slot()
    {
        var s = Sheet("#META {\"bpm\": 90}\r\nas [d f]|\n[6p");
        Assert.Equal([0, 1, 2, 2, 4, 4], s.Notes.Select(n => n.Start));
        Assert.Equal(5, s.Length);
    }

    [Fact]
    public void Characters_that_are_not_piano_keys_keep_their_slot()
    {
        var s = Sheet("a # b");
        Assert.Equal([0, 2], s.Notes.Select(n => n.Start));
        Assert.Equal(1, s.Skipped);
    }

    [Fact]
    public void Spaced_sheet_plays_touching_notes_faster()
    {
        var s = Sheet("as d [f g]h", true);
        Assert.Equal([0, 0.5, 1.5, 2.5, 2.75, 3], s.Notes.Select(n => n.Start));
    }

    [Fact]
    public void Paste_with_the_song_card_below_the_notes()
    {
        var p = PastedSheet.Read("[9Qe] p pp a[e0(]\r\nSS|[rE0]aap a\r\nLEVEL: 6   LENGTH: 0:32\r\nINTERMEDIATE\r\nFOOL\r\nVarious\r\n")!;
        Assert.Equal("[9Qe] p pp a[e0(]" + Environment.NewLine + "SS|[rE0]aap a", p.Sheet);
        Assert.Equal(("0:32", "FOOL - Various"), (p.Length, p.Title));
    }

    [Fact]
    public void Paste_with_the_details_above_the_notes()
    {
        var p = PastedSheet.Read("Lux Aeterna\nExpert\nTarget Length\n02:43\nTempo\n70\nTransposition: \u22124\n[6p] 0 | e")!;
        Assert.Equal(new PastedSheet("[6p] 0 | e", "02:43", "70", "-4", "Lux Aeterna"), p);
    }

    [Theory]
    [InlineData("DIFFICULTY LEVEL\n1\nSUPER EASY\nTYPE\nINDIE\nTARGET LENGTH\n0:30\n\na a a s a o\n\nPLAY THIS SONG\nNOTE LABELS\nOFF\nSAD\nINDIE\nMEME")]
    [InlineData("DIFFICULTY LEVEL 1 SUPER EASY\nTARGET LENGTH 0:30\nTYPE INDIE\na a a s a o\nPLAY THIS SONG")]
    [InlineData("Difficulty Level 1 Super Easy Type Indie Target Length 0:30 a a a s a o Play This Song Note Labels Off")]
    [InlineData("TARGET LENGTH\r\n0:30\r\na a a s a o")]
    public void Paste_from_a_song_page_without_chords(string text)
    {
        var p = PastedSheet.Read(text)!;
        Assert.Equal(("a a a s a o", "0:30"), (p.Sheet, p.Length));
    }

    [Theory]
    [InlineData("[6p] 0 e t | u p")]
    [InlineData("as\n#BPM 60\nd|f")]
    [InlineData("#META {\"bpm\": 90, \"note\": \"Transposition: 4\"}\nas|d")]
    public void Paste_without_details_is_left_alone(string text) => Assert.Null(PastedSheet.Read(text));

    [Fact]
    public void Taps_average_out_and_start_over_after_a_pause()
    {
        var t = new TapTempo();
        double? step = null;
        for (int i = 0; i < 16; i++) step = t.Tap(10 + i * 0.3 + (i % 2 == 0 ? 0.02 : -0.02));
        Assert.InRange(step!.Value, 0.297, 0.303);
        Assert.Null(t.Tap(60));
        Assert.Equal(1, t.Count);
    }

    [Fact]
    public void Bpm_lines_change_tempo_partway()
    {
        var s = SheetParser.Parse("t", "t", "as\n#BPM 60\nd|f\n#bpm 240\ng\n#BPM x\nh", false, 120);
        Assert.Equal([0, 1, 2, 6, 8, 8.5], s.Notes.Select(n => n.Start));
        Assert.Equal(9, s.Length);
        Assert.True(s.ChangesTempo);
        Assert.False(Sheet("#META {\"bpm\": 90}\nas").ChangesTempo);
    }

    [Fact]
    public void Spaced_pauses_grow_in_the_order_virtual_piano_describes()
    {
        string[] sheets = ["ad", "a d", "a|d", "a| d", "a | d", "a| |d"];
        double[] gaps = [.. sheets.Select(t => Sheet(t, true).Notes[1].Start)];
        Assert.Equal(gaps.Order().Distinct(), gaps);
        Assert.Equal(Sheet("a d", true).Notes, Sheet("a\r\nd", true).Notes);
        Assert.True(Sheet("a\r\n\r\nd", true).Notes[1].Start > Sheet("a | d", true).Notes[1].Start);
        Assert.Equal(0, Sheet("\n\n  a", true).Notes[0].Start);
    }

    const string Legend = "How to Play Lover Girl:\n\nabc = Play in sequence\n\n[abc] = Play simultaneously (Chord)\n\n{abc} = Play fast sequence\n\n- / -- = Pause\n\n";

    [Fact]
    public void Braces_are_fast_and_dashes_are_pauses()
    {
        double[] Starts(string text, bool spaced) => [.. Sheet(text, spaced).Notes.Select(n => n.Start)];
        Assert.Equal([0, 0.5, 1, 1.25, 1.5, 1.75], Starts("as{dfg}h", true));
        Assert.Equal([0, 1, 1.5, 2, 3], Starts("a{sd}fg", false));
        Assert.Equal(Starts("{asd} f", true), Starts("{a s d} f", true));
        Assert.Equal([0, 0.25, 0.25, 0.5], Starts("{a[sd]f}", true));
        // A dash takes the time of the note it stands in for.
        Assert.Equal([0, 1], Starts("a-d", true));
        Assert.Equal([0, 1.5], Starts("a--d", true));
        Assert.Equal([0, 2], Starts("a - d", true));
        Assert.Equal([0, 3], Starts("a--d", false));
        Assert.Equal(Starts("a--d", true), Starts("a\u2014d", true));
        Assert.Equal(0, Sheet("{as} - -- \u2014 d", true).Skipped);
        // A brace nobody closed changes nothing.
        Assert.Equal(Starts("asd", true), Starts("{asd", true));
    }

    [Theory]
    [InlineData(Legend + "[as] d-f {gh}")]
    [InlineData("[as] d-f {gh}\n\n" + Legend)]
    [InlineData("How to Play Lover Girl: abc = Play in sequence [abc] = Play simultaneously (Chord) {abc} = Play fast sequence - / -- = Pause [as] d-f {gh}")]
    public void Paste_drops_the_explanation_of_the_symbols(string text)
    {
        var p = PastedSheet.Read(text.Replace("\n", "\r\n"))!;
        Assert.Equal(("[as] d-f {gh}", "Lover Girl"), (p.Sheet, p.Title));
        // Files saved with it still in there play the same.
        Assert.Equal(Sheet("[as] d-f {gh}", false).Notes, Sheet(text, false).Notes);
    }

    [Fact]
    public void Paste_with_an_explanation_and_a_length()
    {
        var p = PastedSheet.Read("LENGTH: 2:44\n" + Legend + "[as] d-f {gh}")!;
        Assert.Equal(("[as] d-f {gh}", "2:44", "Lover Girl"), (p.Sheet, p.Length, p.Title));
        Assert.Null(PastedSheet.Read(p.Sheet));
    }

    [Fact]
    public void Paste_keeps_paragraph_breaks() =>
        Assert.Equal("a s" + Environment.NewLine + Environment.NewLine + "d f", PastedSheet.Read("TARGET LENGTH 0:30\na s\n\n\n\nd f\nPLAY THIS SONG")!.Sheet);

    [Theory]
    [InlineData("[6p] 0 e t u p [3a] 0 W u O a [6s] 0 e u f D f D", true)]
    [InlineData("a a a a s a o a a a a a a d a a a a s a o", true)]
    [InlineData("DIFFICULTY LEVEL\n1\nTARGET LENGTH\n0:30\na a a a s a o a a a a a a d a a a a\nPLAY THIS SONG", true)]
    [InlineData("hey are you coming over tonight or should we just meet there", false)]
    [InlineData("https://playpianosheets.com/sheets/sofia", false)]
    [InlineData("", false)]
    public void Tells_copied_sheets_from_other_text(string text, bool sheet) => Assert.Equal(sheet, PastedSheet.LooksLikeSheet(text));

    [Fact]
    public void Lists_the_grand_first_and_the_windows_sound_last()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.Equal([Pianos.BuiltIn], Pianos.Names(Path.Combine(dir, "missing")));
            foreach (string n in new[] { "Upright piano", "Grand piano", "Celesta", "Soft piano" }) File.WriteAllText(Path.Combine(dir, n + ".sf2"), "");
            Assert.Equal(["Grand piano", "Grand piano in a concert hall", "Soft piano", "Upright piano", "Celesta", Pianos.BuiltIn], Pianos.Names(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Playlist_keeps_order_and_ignores_duplicates()
    {
        var p = new Playlist();
        Assert.True(p.Add("a") && p.Add("b") && p.Add("c"));
        Assert.False(p.Add("B"));
        p.Move("c", "a", false);
        Assert.Equal(["c", "a", "b"], p.Songs);
        p.Move("c", "a", true);
        p.Move("a", null, false);
        p.Move("b", "b", true);
        Assert.Equal(["c", "b", "a"], p.Songs);
        p.Remove("C");
        Assert.Equal(["b", "a"], p.Songs);
    }

    [Fact]
    public void Meta_round_trips_and_keeps_unknown_fields()
    {
        string text = "#META {\"bpm\": 40, \"note\": \"Transposition: 4\", \"extra\": 1}\r\nf D f";
        var meta = SheetParser.ReadMeta(text);
        meta["bpm"] = 55;
        string saved = SheetParser.WithMeta(SheetParser.Body(text), meta);
        Assert.Equal(55, (int)SheetParser.ReadMeta(saved)["bpm"]!);
        Assert.Equal(1, (int)SheetParser.ReadMeta(saved)["extra"]!);
        Assert.Equal("f D f", SheetParser.Body(saved));
        Assert.Empty(SheetParser.ReadMeta("#META {broken\nf"));
    }

    [Fact]
    public void Plays_in_order_and_leaves_nothing_held()
    {
        var (p, o) = Playing("a [sf] a a");
        bool finished = false;
        p.Finished += () => finished = true;
        Run(p, 4.1);
        Assert.Equal("a sf a a", o.Pressed);
        Assert.Empty(o.Down);
        Assert.True(finished);
        Assert.Equal(PlayState.Stopped, p.State);
    }

    [Fact]
    public void A_chord_using_one_key_twice_presses_it_twice()
    {
        var (p, o) = Playing("[sS]");
        Run(p, 1.1);
        Assert.Equal(["+s", "-s", "+S", "-S"], o.Log);
    }

    [Fact]
    public void Losing_focus_releases_keys_and_holds_position()
    {
        var (p, o) = Playing("a s d");
        Run(p, 0.5);
        o.Ready = false;
        Run(p, 5);
        Assert.Equal(PlayState.Waiting, p.State);
        Assert.Empty(o.Down);
        Assert.InRange(p.Position, 0.45, 0.55);
        o.Ready = true;
        Run(p, 2.6);
        Assert.Equal("a s d", o.Pressed);
    }

    [Fact]
    public void Tempo_change_keeps_position()
    {
        var (p, o) = Playing("a s d f");
        Run(p, 1.5);
        p.Apply(p.Settings with { Speed = 2 });
        Run(p, 1);
        Assert.InRange(p.Position, 3.4, 3.6);
        Assert.Equal("a s d f", o.Pressed);
    }

    [Fact]
    public void Loop_repeats_the_section_only()
    {
        var (p, o) = Playing("a s d f");
        p.SetLoop(1, 3);
        Run(p, 6.5);
        Assert.Equal("a s d s d s", string.Join(" ", o.Pressed.Split(' ').Take(6)));
        Assert.DoesNotContain("f", o.Pressed);
    }

    [Fact]
    public void Seek_pause_and_stop()
    {
        var (p, o) = Playing("a s d f");
        p.Seek(2);
        Run(p, 0.1);
        p.Pause();
        Assert.Empty(o.Down);
        Run(p, 1);
        Assert.Equal("d", o.Pressed);
        p.Stop();
        Assert.Equal(0, p.Position);
    }

    [Fact]
    public void Feel_stays_in_order_and_does_not_accumulate()
    {
        var song = Sheet(string.Concat(Enumerable.Repeat("asdfghjk", 200)));
        var hits = Schedule.Build(song, new(UnitSeconds: 0.1, Feel: 1)).Hits;
        Assert.Equal(song.Notes.Select(n => n.Pitch), hits.Select(h => h.Pitch));
        Assert.All(hits.Zip(song.Notes), x => Assert.InRange(x.First.Time - x.Second.Start, -0.34, 0.34));
    }

    [Fact]
    public void Transpose_folds_notes_back_onto_the_keyboard()
    {
        var hits = Schedule.Build(Sheet("1 m"), new(Transpose: -1)).Hits;
        Assert.Equal([47, 95], hits.Select(h => h.Pitch));
    }

    static byte[] Midi(params byte[] track) => [ .. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96, .. "MTrk"u8, 0, 0, 0, (byte)(track.Length + 4), .. track, 0, 0xFF, 0x2F, 0 ];

    [Fact]
    public void Midi_keeps_its_own_loudness_and_pedal()
    {
        var song = MidiReader.Read("m", "m.mid", Midi(
            96, 0x90, 60, 30,  0, 0xB0, 64, 127,       // starts half a second in, pedal down
            96, 0x80, 60, 0,   0, 0x90, 64, 70,  0, 0xB1, 64, 100,
            96, 0xB0, 64, 0,   0, 0x80, 64, 0,         // the other channel still holds the pedal
            96, 0xB1, 64, 10,  0, 0x90, 67, 120,  96, 0x80, 67, 0));
        Assert.Equal([new(0, true), new(1.5, false)], song.Pedal);
        var s = Schedule.Build(song, new());
        Assert.Equal([30, 70, 120], s.Hits.Select(h => h.Velocity));
        Assert.True(s.PedalAt(1.4));
        Assert.False(s.PedalAt(1.6));
        var plain = Schedule.Build(song, new(Expressive: false));
        Assert.Single(plain.Hits.Select(h => h.Velocity).Distinct());
        Assert.Empty(plain.Pedal);
        // Every note the same means nobody recorded any feeling, so it gets some.
        var flat = MidiReader.Read("m", "m.mid", Midi(0, 0x90, 48, 100, 0, 60, 100, 0, 72, 100, 96, 48, 0, 0, 60, 0, 0, 72, 0));
        Assert.True(Schedule.Build(flat, new()).Hits.Select(h => h.Velocity).Distinct().Count() > 1);
    }

    [Fact]
    public void Sheets_bring_out_the_tune_without_moving_any_note()
    {
        var song = Sheet(string.Concat(Enumerable.Repeat("[80wtu] [80wto] [80wts] ", 30)), true);
        PlaySettings slow = new(UnitSeconds: 0.4);
        var hits = Schedule.Build(song, slow).Hits;
        foreach (var chord in hits.GroupBy(h => h.Time))
        {
            var by = chord.OrderBy(h => h.Pitch).ToArray();
            Assert.All(by[..^1], h => Assert.True(by[^1].Velocity > h.Velocity + 5));
        }
        Assert.All(hits, h => Assert.InRange(h.Velocity, 35, 105));
        Assert.Equal(Schedule.Build(song, slow with { Expressive = false }).Hits.Select(h => (h.Time, h.Release, h.Pitch)), hits.Select(h => (h.Time, h.Release, h.Pitch)));
    }

    [Fact]
    public void Pedal_changes_with_the_harmony_and_stays_out_of_fast_runs()
    {
        PedalMove[] Pedal(string text, double unit) => [.. Schedule.Build(Sheet(text, true), new(UnitSeconds: unit)).Pedal];
        // C major broken up, then G major: down, changed once, up at the end.
        var moves = Pedal("8 t u o 8 t u o 5 w r y", 0.4);
        Assert.Equal([true, false, true, false], moves.Select(m => m.Down));
        Assert.Equal(8, moves[1].Time);
        Assert.True(moves[2].Time > 8);
        Assert.Empty(Pedal("{tyuiopasdf}", 0.4).SkipLast(2));
    }

    [Fact]
    public void Tempo_guess_stays_in_the_genres_range_and_slower_music_plays_slower()
    {
        // Four beats to a bar, two notes to a beat, with a low chord on each bar.
        var guess = TempoGuess.Of(Sheet(string.Concat(Enumerable.Repeat("[8to] t u o p o u t ", 60))))!.Value;
        double Speed(string genre) { var (bpm, perBeat) = guess.As(Genre.Named(genre)); return bpm * perBeat; }
        Assert.All(Genre.All, g => Assert.InRange(guess.As(g).Bpm, g.Slowest, g.Fastest));
        Assert.True(Speed("Ballad") < Speed("Pop"));
        Assert.True(Speed("Lo-fi") < Speed("Dance"));
    }

    [Fact]
    public void Tempo_guess_needs_sixteen_chords()
    {
        Assert.Null(TempoGuess.Of(Sheet("")));
        Assert.Null(TempoGuess.Of(Sheet("[tyu][opa] t y u i o p a s d f g h j")));
        Assert.NotNull(TempoGuess.Of(Sheet("[tyu][opa] t y u i o p a s d f g h j k")));
        Assert.Null(TempoGuess.Of(Sheet("#BPM 90\nt y u i o p a s d f g h j k t y u i")));
    }

    [Theory]
    [InlineData("Fur Elise", 131, 2)]
    [InlineData("Moonlight Sonata", 71, 3)]
    [InlineData("Stille Nacht", 97, 2)]
    public void Tempo_guess_says_what_the_trained_network_does(string sheet, int bpm, double perBeat)
    {
        var assembly = typeof(Song).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n => n.StartsWith("Sheets/" + sheet)))!);
        Assert.Equal((bpm, perBeat), TempoGuess.Of(Sheet(reader.ReadToEnd()))!.Value.As(Genre.Named(Genre.Automatic)));
    }

    [Fact]
    public void Fast_clues_match_the_plain_way_of_counting()
    {
        var random = new Random(1);
        for (int sheet = 0; sheet < 3000; sheet++)
        {
            // From too short to longer than is read, from dense runs to pauses of minutes.
            var notes = new List<Note>();
            int count = random.Next(random.Next(2) == 0 ? 60 : 1500), longest = 1 << random.Next(1, 12);
            for (double at = random.Next(3); notes.Count < count; at += (1 + (random.Next(4) == 0 ? random.Next(longest) : random.Next(6))) / 4.0)
                for (int n = random.Next(1, 7) * random.Next(1, 3) / 2; n >= 0; n--)
                    notes.Add(new(at, 1, random.Next(PianoLayout.Low, PianoLayout.High + 1)));
            var fast = new float[TempoClues.Count];
            bool enough = TempoClues.Read(notes.ToArray(), fast);
            var plain = PlainClues(notes);
            Assert.Equal(plain is not null, enough);
            for (int i = 0; enough && i < fast.Length; i++)
                Assert.True(Math.Abs(plain![i] - fast[i]) < 1e-4, $"Sheet {sheet}, clue {i}: {plain[i]} but {fast[i]}");
        }
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(31, true)]
    public void Reading_stops_before_a_pause_too_long_to_count(int before, bool enough)
    {
        Note[] notes = [.. Enumerable.Range(0, before + 1).Select(i => new Note(i < before ? i : 1e12, 1, 60))];
        Assert.Equal(enough, TempoClues.Read(notes, new float[TempoClues.Count]));
    }

    /// <summary>What TempoClues counts, written to be read rather than to be fast.</summary>
    static double[]? PlainClues(List<Note> notes)
    {
        var chords = notes.Take(TempoClues.Most).GroupBy(x => (int)(x.Start * 4)).Select(g => (Time: g.Key, Low: g.Min(x => x.Pitch), Top: g.Max(x => x.Pitch), Names: g.Select(x => x.Pitch % 12).ToHashSet())).ToArray();
        double size = (double)Math.Min(notes.Count, TempoClues.Most) / chords.Length;
        int Half(int i) => chords[i].Time / 2 - chords[0].Time / 2;
        int n = chords.Length / 16 * 16;
        while (n > 0 && Half(n - 1) >= 2048) n -= 16;
        if (n == 0) return null;
        chords = chords[..n];

        double Share(IEnumerable<int> values, int limit) => (double)values.Count(v => v > limit) / n;
        // Nothing moves after the last chord.
        int[] Moves(int[] row) => [.. row.Zip(row.Skip(1).Append(row[^1]), (a, b) => Math.Abs(b - a))];
        int[] low = [.. chords.Select(c => c.Low)], top = [.. chords.Select(c => c.Top)];
        int[] gaps = [.. chords.Zip(chords.Skip(1), (a, b) => Math.Min(b.Time - a.Time, 127)), 0];
        double[] Kept(HashSet<int>[] sets, int lags)
        {
            double all = sets.Sum(s => s.Count);
            return [all / Math.Max(sets.Length, 1), .. Enumerable.Range(1, lags).Select(lag => sets.Zip(sets.Skip(lag), (a, b) => a.Count(b.Contains)).Sum() / Math.Max(all, 1))];
        }
        double[] Together(int each) => Kept([.. Enumerable.Range(0, n / each).Select(i => chords.Skip(i * each).Take(each).SelectMany(c => c.Names).ToHashSet())], 1);
        double[] Returns(Func<int, bool> marked)
        {
            // The later of two chords in the same half step decides.
            var marks = chords.Select((_, i) => i).GroupBy(Half).Where(g => marked(g.Last())).Select(g => g.Key).ToHashSet();
            double all = marks.Count, chance = all * all / (Half(n - 1) + 1);
            return [.. new[] { 1, 2, 4, 8, 16, 32 }.Select(lag => all > chance ? (marks.Count(m => marks.Contains(m - lag)) - chance) / (all - chance) : 0)];
        }

        double total = notes.Count / size;
        return
        [
            Math.Log(total), Math.Log(total / Math.Max(notes[^1].Start - notes[0].Start, 1)), Math.Log(size),
            low.Average() - PianoLayout.Low, top.Average() - PianoLayout.Low,
            Share(gaps, 4), Share(gaps, 6), Share(gaps, 8), Share(low, 54), Share(top, 61), Share(top, 71),
            Share(Moves([.. gaps, 0])[..n], 0),
            .. new[] { 0, 2, 11 }.Select(limit => Share(Moves(top), limit)), .. new[] { 0, 2, 11 }.Select(limit => Share(Moves(low), limit)),
            Share(chords.Select(c => c.Names.Count), 1), Share(chords.Select(c => c.Names.Count), 2),
            .. Kept([.. chords.Select(c => c.Names)], 4), .. Together(4), .. Together(16), .. Together(64),
            .. Returns(_ => true), .. Returns(i => low[i] < 55),
        ];
    }

    [Fact]
    public void Tempo_is_automatic_until_someone_sets_it()
    {
        string body = string.Concat(Enumerable.Repeat("[8to] t u o p o u t ", 60));
        (SongPrefs, bool) Open(string text)
        {
            var prefs = Library.ReadPrefs("", text, new());
            return (prefs, Library.AutoTempo(Library.Read("", text, prefs), prefs));
        }
        var (fresh, worked) = Open(body);
        Assert.True(worked);
        Assert.NotEqual((100, 2), (fresh.Bpm, fresh.PerBeat));
        // The starting tempo saved by older versions, with a speed that made up for it.
        var (old, _) = Open("#META {\"bpm\":100,\"subdiv\":2,\"speed\":1.5}\n" + body);
        Assert.Equal((Genre.Automatic, 1.0), (old.Auto, old.Speed));
        // A speed chosen on top of an automatic tempo is kept.
        var (ballad, _) = Open("#META {\"bpm\":70,\"subdiv\":2,\"speed\":1.5,\"auto\":\"Ballad\"}\n" + body);
        Assert.Equal(("Ballad", 1.5), (ballad.Auto, ballad.Speed));
        Assert.InRange(ballad.Bpm, 55, 90);

        foreach (string set in new[] { "\"bpm\":110,\"subdiv\":1", "\"bpm\":100,\"subdiv\":4", "\"bpm\":100,\"subdiv\":2,\"auto\":\"off\"" })
            Assert.False(Open("#META {" + set + "}\n" + body).Item2);
        Assert.False(Open("#BPM 90\n" + body).Item2);
        Assert.False(Open("t y u").Item2);
    }

    [Fact]
    public void Typed_starting_tempo_is_not_mistaken_for_an_untuned_sheet()
    {
        string path = Path.GetTempFileName();
        try
        {
            string text = Library.WritePrefs(path, "t y u i", new() { Auto = null }, new())!;
            Assert.Null(Library.ReadPrefs(path, text, new()).Auto);
            text = Library.WritePrefs(path, text, new() { Auto = "Pop" }, new())!;
            Assert.Equal("Pop", Library.ReadPrefs(path, text, new()).Auto);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Known_bpm_finds_the_beat_that_goes_with_it()
    {
        var guess = TempoGuess.Of(Sheet(string.Concat(Enumerable.Repeat("[8to] t u o p o u t ", 60))))!.Value;
        Assert.True(guess.PerBeatAt(60) > guess.PerBeatAt(200.5));
    }

    sealed class PedalRecorder : IOutput
    {
        public List<string> Log { get; } = [];
        public bool Ready => true;
        public void Press(IReadOnlyList<int> p) => Log.Add("wrong");
        public void Press(IReadOnlyList<int> p, IReadOnlyList<int> v) { Assert.Equal(p.Count, v.Count); Log.Add("press"); }
        public void Release(IReadOnlyList<int> p) { }
        public void Pedal(bool down) => Log.Add(down ? "down" : "up");
    }

    [Fact]
    public void Player_lifts_the_pedal_when_paused_and_presses_it_again()
    {
        var o = new PedalRecorder();
        var p = new Player(o);
        p.Load(Sheet("8 t u o", true), new(UnitSeconds: 0.4));
        p.Play();
        Run(p, 0.2);
        Assert.Equal(["press", "down"], o.Log);
        p.Pause();
        Assert.Equal("up", o.Log[^1]);
        p.Play();
        Run(p, 0.01);
        Assert.Equal("down", o.Log[^1]);
        Run(p, 5);
        Assert.Equal("up", o.Log[^1]);
        Assert.Equal(4, o.Log.Count(l => l == "press"));
    }

    [Fact]
    public void Midi_reads_tempo_changes_running_status_and_skips_drums()
    {
        byte[] track = [
            0, 0xFF, 0x51, 3, 0x07, 0xA1, 0x20,        // 500000 us per beat
            0, 0x90, 60, 100,  0, 0x99, 35, 100,       // C4, and a drum
            96, 0x90, 60, 0,   0, 64, 100,             // off, then E4 by running status
            0, 0xFF, 0x51, 3, 0x0F, 0x42, 0x40,        // 1000000 us per beat
            96, 0x80, 64, 0,   0, 0xFF, 0x2F, 0 ];
        byte[] file = [ .. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96, .. "MTrk"u8, 0, 0, 0, (byte)track.Length, .. track ];
        var song = MidiReader.Read("m", "m.mid", file);
        Assert.Equal([new Note(0, 0.5, 60, 100), new Note(0.5, 1, 64, 100)], song.Notes);
        Assert.Throws<InvalidDataException>(() => MidiReader.Read("m", "m.mid", file[..^6]));
    }
}
