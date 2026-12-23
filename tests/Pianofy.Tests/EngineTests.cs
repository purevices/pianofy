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

    [Fact]
    public void Paste_keeps_paragraph_breaks() =>
        Assert.Equal("a s" + Environment.NewLine + Environment.NewLine + "d f", PastedSheet.Read("TARGET LENGTH 0:30\na s\n\n\n\nd f\nPLAY THIS SONG")!.Sheet);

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
        Assert.Equal([new Note(0, 0.5, 60), new Note(0.5, 1, 64)], song.Notes);
        Assert.Throws<InvalidDataException>(() => MidiReader.Read("m", "m.mid", file[..^6]));
    }
}
