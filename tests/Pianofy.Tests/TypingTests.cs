using Pianofy.Engine;

namespace Pianofy.Tests;

/// <summary>What reaches a game, and what the game makes of it.</summary>
public class TypingTests
{
    public static readonly TheoryData<int> Rates = [30, 60, 120, 144, 240];
    static readonly Dictionary<ushort, char> Letters = new[] { ("1234567890", 0x02), ("qwertyuiop", 0x10), ("asdfghjkl", 0x1E), ("zxcvbnm", 0x2C) }
        .SelectMany(row => row.Item1.Select((key, i) => (Scan: (ushort)(row.Item2 + i), key))).ToDictionary(x => x.Scan, x => x.key);

    static Song Sheet(string text, bool spaced = false) => SheetParser.Parse("t", "t.txt", text, spaced);
    static Hit Note(double time, int pitch, double length = 0.2) => new(time, time + length, pitch);
    static Stroke[] Plan(IEnumerable<Hit> hits, int fps = 60, params PedalMove[] pedal) => Typing.Plan([.. hits.OrderBy(h => h.Time)], pedal, 1, fps);

    /// <summary>Everything sent to the keyboard while a song plays, with the moment it was sent.</summary>
    static (double Time, KeyMove Move)[] Send(Song song, PlaySettings s, double tick = 0.001)
    {
        var sent = new List<(double, KeyMove)>();
        double now = 0;
        var player = new Player(Keyboard(moves => { foreach (var m in moves) sent.Add((now, m)); }));
        player.Load(song, s);
        player.Play();
        while (player.State != PlayState.Stopped) { now += tick; player.Advance(tick); }
        return [.. sent];
    }

    /// <summary>A keyboard that types nowhere, and that no real key can disturb.</summary>
    static KeyboardOutput Keyboard(Action<IReadOnlyList<KeyMove>> send, Func<bool>? inFront = null, Func<bool>? shortcut = null) =>
        new(send, inFront ?? (() => true), shortcut ?? (() => false));

    /// <summary>
    /// A game that looks at the keyboard once per frame. Like Roblox and most others, it notices keys that are down now
    /// and were up the last time it looked, and reads them with the Shift and Ctrl it finds at that moment.
    /// </summary>
    static List<(double Time, int Pitch)> Hear((double Time, KeyMove Move)[] sent, int fps, double phase)
    {
        var pitches = Enumerable.Range(PianoLayout.Lowest, PianoLayout.Highest - PianoLayout.Lowest + 1).ToDictionary(PianoLayout.Typed);
        var heard = new List<(double, int)>();
        HashSet<ushort> now = [], before = [];
        int i = 0;
        for (double frame = phase / fps; frame < sent[^1].Time + 1; frame += 1.0 / fps)
        {
            for (; i < sent.Length && sent[i].Time <= frame; i++)
                if (sent[i].Move.Down) now.Add(sent[i].Move.Scan); else now.Remove(sent[i].Move.Scan);
            var held = now.Contains(KeyboardOutput.Control) ? Modifier.Control : now.Contains(KeyboardOutput.Shift) ? Modifier.Shift : Modifier.None;
            foreach (ushort scan in now.Except(before))
                if (Letters.TryGetValue(scan, out char key))
                    heard.Add((frame, pitches.TryGetValue((key, held), out int pitch) ? pitch : pitches[(key, Modifier.None)]));
            before = [.. now];
        }
        return heard;
    }

    // ---- a game hears every note ----
    [Theory, MemberData(nameof(Rates))]
    public void Every_note_arrives_whenever_the_game_looks(int fps)
    {
        // Mixed chords, fast repeats and a run through every key.
        var wanted = TestTune.Song.Notes.Select(n => n.Pitch).Order().ToArray();
        var sent = Send(TestTune.Song, new(TestTune.Slot, Strength: 0, Sustain: false, Fps: fps));
        for (double phase = 0; phase < 1; phase += 0.09)
            Assert.Equal(wanted, Hear(sent, fps, phase).Select(h => h.Pitch).Order());
    }

    [Theory, MemberData(nameof(Rates))]
    public void Notes_arrive_on_time_and_chords_together(int fps)
    {
        var song = Sheet(string.Concat(Enumerable.Repeat("[9yIp] [ypd] o [IpG] ", 12)));
        var heard = Hear(Send(song, new(0.25, Strength: 0, Sustain: false, Fps: fps)), fps, 0.5);
        var times = heard.GroupBy(h => h.Pitch).ToDictionary(g => g.Key, g => g.Select(h => h.Time).ToArray());
        foreach (var note in song.Notes.GroupBy(n => n.Pitch))
            foreach (var (want, got) in note.Select(n => n.Start * 0.25).Zip(times[note.Key]))
                // Sharps wait for the frame after the plain keys. The game itself adds another by looking only then.
                Assert.InRange(got - want, -0.001, 2 * Typing.Frame(fps) + 0.002);
    }

    [Theory]
    [InlineData(30), InlineData(60)]
    public void A_game_slower_than_the_setting_plays_the_test_tune_wrong(int fps)
    {
        var sent = Send(TestTune.Song, new(TestTune.Slot, Strength: 0, Sustain: false, Fps: 240));
        Assert.NotEqual(TestTune.Song.Notes.Select(n => n.Pitch).Order(), Hear(sent, fps, 0.5).Select(h => h.Pitch).Order());
    }

    [Theory, MemberData(nameof(Rates))]
    public void Keys_stay_down_and_up_long_enough_to_be_seen(int fps)
    {
        double frame = 1.0 / fps;
        // As fast as sheets get, with a hand that wanders and slips, and keys held by the pedal.
        var song = Sheet(string.Concat(Enumerable.Repeat("{tTyYuiIo}[tT]t{ttt}[8wT] a", 20)), true);
        var sent = Send(song, new(0.3, Speed: 2, Feel: 1, Mistakes: 0.5, Fps: fps));
        var moved = new Dictionary<ushort, double>();
        double pressed = -1;
        foreach (var (time, move) in sent)
        {
            bool modifier = move.Scan is KeyboardOutput.Shift or KeyboardOutput.Control;
            if (modifier) Assert.True(time - pressed >= frame, $"Shift moved {time - pressed:0.0000} s after a key, at {time}");
            else if (moved.TryGetValue(move.Scan, out double last)) Assert.True(time - last >= frame * 0.98, $"{Letters[move.Scan]} moved after {time - last:0.0000} s, at {time}");
            if (!modifier) moved[move.Scan] = time;
            if (!modifier && move.Down) pressed = time;
        }
    }

    [Fact]
    public void Nothing_is_left_held()
    {
        var down = new HashSet<ushort>();
        foreach (var way in Enum.GetValues<GamePedal>())
        {
            foreach (var (_, move) in Send(Sheet("[tT] [8wt] S s {tTyY}", true), new(0.2, Pedal: way)))
                Assert.True(move.Down ? down.Add(move.Scan) : down.Remove(move.Scan));
            Assert.Empty(down);
        }
    }

    // ---- one key wanted twice ----
    [Fact]
    public void Two_notes_on_one_key_become_the_tune()
    {
        // s and S are the same key. On top is the tune, at the bottom the bass.
        Assert.Equal(["S"], Down(Plan([Note(0, 72), Note(0, 73)])));
        Assert.Equal(["s", "h"], Down(Plan([Note(0, 72), Note(0, 73), Note(0, 79)])).OrderBy(k => k == "h"));
        // In the middle the longer one is heard more.
        Assert.Contains("S", Down(Plan([Note(0, 60), Note(0, 72, 0.1), Note(0, 73, 0.4), Note(0, 79)])));

        static string[] Down(Stroke[] plan) => [.. plan.SelectMany(s => s.Down.Select(k => s.Held == Modifier.Shift ? char.ToUpperInvariant(k).ToString() : k.ToString()))];
    }

    [Theory, MemberData(nameof(Rates))]
    public void A_repeat_too_fast_for_the_game_rings_on(int fps)
    {
        double frame = Typing.Frame(fps);
        // There is no time to let go and press again, so the key simply stays down for both.
        var close = Plan([Note(0, 60, 0.1), Note(1.2 * frame, 60, 0.3)], fps);
        Assert.Single(close, s => s.Down == "t");
        Assert.Equal(1.2 * frame + 0.3, close.Single(s => s.Up == "t").Time, 6);
        // With time for it, each is struck, and the key is up for a frame in between.
        double again = Math.Max(2.2 * frame, 0.02);
        var apart = Plan([Note(0, 60, 1), Note(again, 60, 0.3)], fps);
        Assert.Equal([0, again], apart.Where(s => s.Down == "t").Select(s => s.Time));
        Assert.InRange(apart.First(s => s.Up == "t").Time, frame, again - frame);
    }

    // ---- Shift ----
    [Fact]
    public void Shift_never_waits_for_a_held_key()
    {
        // A long plain note under a tune of sharps: it stays down while Shift comes and goes.
        var plan = Plan([Note(0, 48, 3), .. Enumerable.Range(1, 6).Select(i => Note(i * 0.4, i % 2 == 0 ? 61 : 60))]);
        Assert.Equal(3, plan.Single(s => s.Up.Contains('8')).Time, 6);
        Assert.Contains(plan, s => s.Held == Modifier.Shift);
        foreach (int i in Enumerable.Range(1, 6)) Assert.Contains(plan, s => s.Down == "t" && Math.Abs(s.Time - i * 0.4) < 1e-9);
    }

    [Fact]
    public void The_tune_of_a_mixed_chord_is_on_time()
    {
        // Whichever kind of key the tune needs goes first, and the rest a frame later.
        foreach (int top in new[] { 72, 73 })
        {
            var plan = Plan([Note(1, 60), Note(1, 61 + 3), Note(1, 66), Note(1, top)]);
            var (key, held) = PianoLayout.Typed(top);
            Assert.Equal(1, plan.Single(s => s.Down.Contains(key) && s.Held == held).Time, 9);
            Assert.All(plan.Where(s => s.Down != ""), s => Assert.InRange(s.Time, 1, 1 + Typing.Frame(60) + 1e-9));
        }
    }

    [Fact]
    public void Shift_stays_down_between_quick_sharps()
    {
        var plan = Plan(Enumerable.Range(0, 8).Select(i => Note(i * 0.06, 61 + i % 2 * 2)));
        Assert.Equal(2, plan.Zip(plan.Prepend(new(0, "", Modifier.None, "")), (a, b) => a.Held != b.Held).Count(x => x));
    }

    [Fact]
    public void The_ends_of_an_88_key_piano_are_typed_with_ctrl()
    {
        Assert.Equal(('1', Modifier.Control), PianoLayout.Typed(21));
        Assert.Equal(('t', Modifier.Control), PianoLayout.Typed(35));
        Assert.Equal(('y', Modifier.Control), PianoLayout.Typed(97));
        Assert.Equal(('j', Modifier.Control), PianoLayout.Typed(108));
        Assert.Equal(88, Enumerable.Range(21, 88).Select(PianoLayout.Typed).Distinct().Count());

        var song = new Song("m", "m.mid", true, [new(0, 0.3, 21, 90), new(0, 0.3, 61, 90), new(0.5, 0.3, 60, 90), new(0.5, 0.3, 108, 90)], 1, 0);
        foreach (int fps in new[] { 30, 60, 240 })
        {
            Assert.Equal([21, 60, 61, 108], Hear(Send(song, new(Fps: fps, Wide: true)), fps, 0.3).Select(h => h.Pitch).Order());
            Assert.DoesNotContain(Send(song, new(Fps: fps)), m => m.Move.Scan == KeyboardOutput.Control);
        }
    }

    // ---- the pedal ----
    [Theory, MemberData(nameof(Rates))]
    public void Keys_stay_down_while_the_pedal_is(int fps)
    {
        Hit[] hits = [Note(0, 60, 0.1), Note(0.5, 64, 0.1), Note(1, 67, 0.1), Note(2, 62, 0.1)];
        var plan = Plan(hits, fps, new(0.05, true), new(1.5, false), new(1.6, true), new(1.8, false));
        double Up(char key) => plan.Single(s => s.Up.Contains(key)).Time;
        Assert.All("tuo", key => Assert.Equal(1.5, Up(key), 9));
        // Let go after the pedal came up, so it ends by itself.
        Assert.InRange(Up('y'), 2.1 - 1e-9, 2.1 + 2 * Typing.Frame(fps));
    }

    [Theory, MemberData(nameof(Rates))]
    public void A_held_key_still_comes_up_before_it_is_struck_again(int fps)
    {
        double frame = Typing.Frame(fps);
        var plan = Plan([Note(0, 60, 0.1), Note(1, 60, 0.1)], fps, new PedalMove(0.05, true), new PedalMove(3, false));
        double up = plan.First(s => s.Up == "t").Time;
        Assert.InRange(1 - up, frame, 2 * frame);
        Assert.Equal(3, plan.Last(s => s.Up == "t").Time, 9);
    }

    [Fact]
    public void Sustain_can_be_turned_off()
    {
        double Longest(bool sustain) => Schedule.Build(Sheet("8 t u o 8 t u o", true), new(0.4, Sustain: sustain)) is var s
            ? Typing.Plan(s.Hits, s.Pedal, 1 / 0.4, 60).Where(x => x.Up.Contains('8')).Min(x => x.Time) * 0.4 : 0;
        Assert.InRange(Longest(false), 0.3, 0.4);
        Assert.True(Longest(true) > 1.2);
    }

    [Theory, MemberData(nameof(Rates))]
    public void The_space_bar_can_be_the_pedal(int fps)
    {
        var song = Sheet(string.Concat(Enumerable.Repeat("[8wt] u [oT] - [5wr] y [oI] - {tyuio}", 6)), true);
        var plain = Schedule.Build(song, new(0.4, Fps: fps));
        Assert.True(plain.Pedal.Count > 20);
        foreach (var way in new[] { GamePedal.Space, GamePedal.SpaceLifts })
        {
            var sent = Send(song, new(0.4, Fps: fps, Pedal: way));
            // The notes still arrive, and are let go when they end rather than when the pedal comes up.
            Assert.Equal(song.Notes.Select(n => n.Pitch).Order(), Hear(sent, fps, 0.4).Select(h => h.Pitch).Order());
            Assert.True(sent.Count(m => m.Move.Scan == KeyboardOutput.Space && m.Move.Down) > 10);

            // Whenever the game looks, the pedal is where it was a moment ago.
            HashSet<ushort> down = [];
            int i = 0;
            for (double frame = 0.4 / fps; frame < plain.Length * 0.4; frame += 1.0 / fps)
            {
                for (; i < sent.Length && sent[i].Time <= frame; i++)
                    if (sent[i].Move.Down) down.Add(sent[i].Move.Scan); else down.Remove(sent[i].Move.Scan);
                bool rings = down.Contains(KeyboardOutput.Space) != (way == GamePedal.SpaceLifts), wanted = plain.PedalAt((frame - 0.003) / 0.4);
                if (plain.PedalAt((frame + 0.001) / 0.4) == wanted) Assert.Equal(wanted, rings);
            }
        }
    }

    [Fact]
    public void A_quick_foot_is_slowed_down_until_the_game_can_see_it()
    {
        PedalMove[] quick = [new(0.1, true), new(0.5, false), new(0.505, true), new(0.506, false), new(0.507, true), new(0.9, false)];
        double frame = Typing.Frame(60);
        foreach (var way in new[] { GamePedal.Space, GamePedal.SpaceLifts })
        {
            var plan = Typing.Plan([Note(0, 60, 1)], quick, 1, 60, way);
            var moves = plan.Zip(plan.Prepend(new(0, "", Modifier.None, "")), (now, before) => (now.Time, now.Space, Moved: now.Space != before.Space)).Where(m => m.Moved).ToArray();
            Assert.Equal(way == GamePedal.Space ? 6 : 7, moves.Length);
            Assert.All(moves.Zip(moves.Skip(1), (a, b) => b.Time - a.Time), gap => Assert.True(gap >= frame - 1e-9));
            Assert.Equal(0.9, moves[^1].Time, 9);
            Assert.Equal(way == GamePedal.SpaceLifts, moves[^1].Space);
        }
    }

    [Fact]
    public void The_pedal_comes_up_after_the_old_keys_and_before_the_new_ones()
    {
        var calls = new List<KeyMove[]>();
        var keys = Keyboard(m => calls.Add([.. m]));
        keys.Type(new(0, "", Modifier.None, "t", true));
        keys.Type(new(1, "t", Modifier.Shift, "y", false));
        Assert.Equal([new(KeyboardOutput.Space, true), new(0x14, true)], calls[0]);
        Assert.Equal([new(0x14, false), new(KeyboardOutput.Space, false), new(KeyboardOutput.Shift, true), new(0x15, true)], calls[1]);
    }

    [Fact]
    public void Space_is_never_touched_unless_it_is_the_pedal()
    {
        var song = Sheet("[8wt] u [oT] - [5wr] y [oI] -", true);
        foreach (var way in new[] { GamePedal.Keys, GamePedal.None })
            Assert.DoesNotContain(Send(song, new(0.4, Pedal: way)), m => m.Move.Scan == KeyboardOutput.Space);
        // Where notes ring by themselves, it stays down through a song without a pedal.
        var dry = Send(song, new(0.4, Sustain: false, Pedal: GamePedal.SpaceLifts)).Where(m => m.Move.Scan == KeyboardOutput.Space).ToArray();
        Assert.Equal([true, false], dry.Select(m => m.Move.Down));
        Assert.True(dry[0].Time < 0.01 && dry[1].Time > 2.9);
    }

    // ---- soft and loud ----
    /// <summary>A game that takes every key press in order, and the loudness from Alt and a key. That is how miditoqwerty and MIDI++ use Visual Pianos.</summary>
    static List<(double Time, int Pitch, int Step)> HearLoudness((double Time, KeyMove Move)[] sent)
    {
        var pitches = Enumerable.Range(PianoLayout.Lowest, PianoLayout.Highest - PianoLayout.Lowest + 1).ToDictionary(PianoLayout.Typed);
        var heard = new List<(double, int, int)>();
        HashSet<ushort> down = [];
        int step = -1;
        foreach (var (time, move) in sent)
        {
            if (!move.Down) { down.Remove(move.Scan); continue; }
            Assert.True(down.Add(move.Scan));
            if (down.Contains(KeyboardOutput.Alt))
            {
                // Alt with Shift switches the keyboard's language, with Ctrl it is AltGr, and with Space it opens the window's menu.
                Assert.DoesNotContain(down, k => k is KeyboardOutput.Shift or KeyboardOutput.Control or KeyboardOutput.Space && move.Scan == KeyboardOutput.Space);
                if (move.Scan != KeyboardOutput.Alt) step = Typing.LoudnessKeys.IndexOf(Letters[move.Scan]);
                Assert.True(step != -1 || move.Scan == KeyboardOutput.Alt);
                continue;
            }
            var held = down.Contains(KeyboardOutput.Control) ? Modifier.Control : down.Contains(KeyboardOutput.Shift) ? Modifier.Shift : Modifier.None;
            if (Letters.TryGetValue(move.Scan, out char key)) heard.Add((time, pitches[(key, held)], step));
        }
        Assert.Empty(down);
        return heard;
    }

    static Song Loud(params (double Time, int Pitch, int Velocity)[] notes) =>
        new("m", "m.mid", true, [.. notes.Select(n => new Note(n.Time, 0.2, n.Pitch, n.Velocity))], notes.Max(n => n.Time) + 0.5, 0);

    [Theory, MemberData(nameof(Rates))]
    public void A_game_hears_soft_and_loud(int fps)
    {
        var random = new Random(4);
        var song = Loud([.. Enumerable.Range(0, 200).SelectMany(i => { int v = 20 + random.Next(100); return new[] { (i * 0.3, 48 + random.Next(12), v), (i * 0.3, 62 + random.Next(20), v) }; })]);
        var heard = HearLoudness(Send(song, new(Fps: fps, Loudness: true)));
        Assert.Equal(song.Notes.Length, heard.Count);
        var wanted = song.Notes.GroupBy(n => n.Start).ToDictionary(g => Math.Round(g.Key / 0.3), g => Typing.LoudnessStep(g.First().Velocity));
        // One step off is never sent, and two more happen when the key for it is busy or left out on purpose.
        Assert.All(heard, h => Assert.InRange(h.Step - wanted[Math.Round(h.Time / 0.3)], -2, 2));
        Assert.True(heard.Count(h => h.Step == wanted[Math.Round(h.Time / 0.3)]) > 0.6 * heard.Count);
    }

    [Theory, MemberData(nameof(Rates))]
    public void Telling_the_loudness_changes_no_note(int fps)
    {
        var song = Sheet(string.Concat(Enumerable.Repeat("[8wt] u [oT] - [5wr] y [oI] - {tTyYu} ", 8)), true);
        foreach (var way in Enum.GetValues<GamePedal>())
        {
            var plain = Send(song, new(0.35, Fps: fps, Pedal: way));
            var loud = Send(song, new(0.35, Fps: fps, Pedal: way, Loudness: true));
            Assert.True(loud.Length > plain.Length + 40);
            // A game that looks once per frame never even sees it.
            Assert.Equal(Hear(plain, fps, 0.4).Order(), Hear(loud, fps, 0.4).Order());
            Assert.Equal(HearLoudness(plain).Select(h => (h.Time, h.Pitch)).Order(), HearLoudness(loud).Select(h => (h.Time, h.Pitch)).Order());
            Assert.DoesNotContain(plain, m => m.Move.Scan == KeyboardOutput.Alt);
        }
    }

    [Fact]
    public void The_tune_is_louder_than_its_chord()
    {
        // Two chords, each a soft bass and middle under a loud tune. Struck at the same moment, but told apart.
        var song = Loud((0, 48, 50), (0, 60, 52), (0, 72, 100), (1, 50, 50), (1, 62, 52), (1, 74, 100));
        foreach (int fps in new[] { 30, 60, 240 })
        {
            var sent = Send(song, new(Fps: fps, Loudness: true));
            var heard = HearLoudness(sent);
            Assert.All(heard, h => Assert.InRange(h.Step - Typing.LoudnessStep(h.Pitch >= 72 ? 100 : 51), -1, 1));
            Assert.All(heard.GroupBy(h => Math.Round(h.Time)), chord => Assert.Single(chord.Select(h => h.Time).Distinct()));
            // The second chord starts with the tune, because that is the loudness the game still has.
            Assert.Equal([48, 60, 72, 74, 50, 62], heard.Select(h => h.Pitch));
            // Three times for the song, and once more at the end to leave the game as it was.
            Assert.Equal(4, sent.Count(m => m.Move.Down && m.Move.Scan == KeyboardOutput.Alt));
        }
    }

    [Theory, MemberData(nameof(Rates))]
    public void A_key_that_waits_does_not_keep_Shift_down(int fps)
    {
        // Two sharps, then b and m. b was struck as a sharp just before and has to wait, but Shift must be up for m already.
        double frame = Typing.Frame(fps);
        for (double at = 1; at < 3; at += 0.05)
        {
            var plan = Plan([Note(0, 94, 0.05), Note(0.8 * frame, 92, 0.05), Note(at * frame, 93, 0.05), Note(at * frame, 96, 0.05)], fps);
            Assert.Equal(Modifier.None, plan.Single(s => s.Down.Contains('m')).Held);
        }
    }

    [Fact]
    public void The_loudness_keys_are_the_ones_games_know()
    {
        Assert.Equal(32, Typing.LoudnessKeys.Length);
        Assert.Equal(('1', '1', '2', 'q', 'c'), (Key(1), Key(4), Key(5), Key(44), Key(127)));
        // NVIDIA's software listens to Alt with Z, AMD's to Alt with R, K and L.
        var tapped = new HashSet<char>();
        for (int v = 1; v < 128; v++)
        {
            char key = Typing.Plan([new(0, 0.2, 60, v)], [], 1, 60, loudness: true).Single(s => s.Loudness != '\0').Loudness;
            Assert.InRange(Typing.LoudnessKeys.IndexOf(key) - Typing.LoudnessStep(v), -1, 2);
            tapped.Add(key);
        }
        Assert.Equal("1234567890qwetyuiopasdfghjxc".Order(), tapped.Order());
        static char Key(int velocity) => Typing.LoudnessKeys[Typing.LoudnessStep(velocity)];
    }

    [Fact]
    public void Alt_is_let_go_at_once()
    {
        // Were it down for a moment longer, a player pressing F4 to pause would close the game.
        var calls = new List<KeyMove[]>();
        var keys = Keyboard(m => calls.Add([.. m]));
        keys.Type(new(0, "", Modifier.Shift, "t", false));
        keys.Type(new(1, "t", Modifier.None, "y", true, 'p'));
        Assert.Equal([new(0x14, false), new(KeyboardOutput.Shift, false), new(KeyboardOutput.Alt, true), new(0x19, true), new(0x19, false), new(KeyboardOutput.Alt, false),
            new(KeyboardOutput.Space, true), new(0x15, true)], calls[1]);
    }

    [Fact]
    public void The_loudness_is_told_again_after_a_pause_or_a_jump()
    {
        var sent = new List<(double, KeyMove)>();
        double now = 0;
        var player = new Player(Keyboard(moves => { foreach (var m in moves) sent.Add((now, m)); }));
        void Run(double seconds) { for (double end = now + seconds; now < end;) { now += 0.001; player.Advance(0.001); } }
        // Soft for ten seconds, then loud. With only two kinds of loudness a file counts as flat, so the last note has a third.
        player.Load(Loud([.. Enumerable.Range(0, 40).Select(i => (i * 0.5, 60 + i % 5 * 2 - (i % 5 > 2 ? 1 : 0), i < 20 ? 40 : i < 39 ? 100 : 70))]), new(Loudness: true));
        player.Play();
        Run(3.2);
        player.Pause();
        Run(1);
        int before = sent.Count;
        player.Play();
        Run(1);
        Assert.Equal(KeyboardOutput.Alt, sent[before].Item2.Scan);
        player.Seek(15.1);
        Run(2);
        player.Seek(1.1);
        Run(2);
        player.Stop();
        var steps = HearLoudness([.. sent]).Select(h => h.Step).ToArray();
        Assert.All(steps[..9], s => Assert.Equal(Typing.LoudnessStep(40), s));
        Assert.Equal([Typing.LoudnessStep(100), Typing.LoudnessStep(40)], steps[9..].Distinct());
    }

    [Fact]
    public void The_game_is_left_at_its_usual_loudness()
    {
        Assert.Equal(Typing.UsualLoudness, Typing.LoudnessKeys[Typing.LoudnessStep(100)]);
        var calls = new List<KeyMove[]>();
        bool ready = true;
        var player = new Player(Keyboard(m => calls.Add([.. m]), () => ready));
        var song = Loud((0, 60, 30), (0.5, 62, 40), (1, 64, 50));
        KeyMove[] usual = [new(KeyboardOutput.Alt, true), new(0x22, true), new(0x22, false), new(KeyboardOutput.Alt, false)];
        void Play(double seconds) { player.Play(); for (double t = 0; t < seconds && player.State != PlayState.Stopped; t += 0.001) player.Advance(0.001); }

        player.Load(song, new(Loudness: true));
        Play(9);
        Assert.Equal(usual, calls[^1][^4..]);
        Play(0.6);
        player.Pause();
        Assert.Equal(usual, calls[^1][^4..]);
        // With another window in front, it only gets the keys let go.
        Play(0.5);
        Assert.Contains(calls[^1], m => m.Down && m.Scan != KeyboardOutput.Alt);
        ready = false;
        player.Advance(0.001);
        Assert.Equal(PlayState.Waiting, player.State);
        Assert.All(calls[^1], m => Assert.False(m.Down));
        // And without loudness, Alt stays out of it altogether.
        ready = true;
        player.Load(song, new());
        calls.Clear();
        Play(9);
        Assert.DoesNotContain(calls.SelectMany(c => c), m => m.Scan == KeyboardOutput.Alt);
    }

    [Fact]
    public void The_test_tune_ends_with_a_run_from_soft_to_loud()
    {
        var steps = HearLoudness(Send(TestTune.Song, TestTune.Settings(60, loudness: true))).Select(h => h.Step).ToArray();
        Assert.Single(steps[..^20].Distinct());
        Assert.Equal(steps[^20..].Order(), steps[^20..]);
        Assert.True(steps[^1] - steps[^20] > 20);
        // Without loudness it is the tune it always was.
        Assert.All(HearLoudness(Send(TestTune.Song, TestTune.Settings(60))), h => Assert.Equal(-1, h.Step));
    }

    // ---- getting there ----
    [Fact]
    public void Late_strokes_are_spread_out_again()
    {
        // The computer hangs for a tenth of a second in the middle of a fast run.
        var sent = new List<(double, KeyMove)>();
        double now = 0;
        var player = new Player(Keyboard(moves => { foreach (var m in moves) sent.Add((now, m)); }));
        var song = Sheet("{tTyYuiIoOpPasSdDfgGhH}", true);
        player.Load(song, new(0.24, Strength: 0));
        player.Play();
        for (int i = 0; player.State != PlayState.Stopped; i++) { double step = i == 300 ? 0.1 : 0.001; now += step; player.Advance(step); }
        for (double phase = 0; phase < 1; phase += 0.1)
            Assert.Equal(song.Notes.Select(n => n.Pitch).Order(), Hear([.. sent], 60, phase).Select(h => h.Pitch).Order());
    }

    [Fact]
    public void Keys_go_out_together_as_scan_codes()
    {
        var calls = new List<KeyMove[]>();
        var keys = Keyboard(m => calls.Add([.. m]));
        keys.Type(new(0, "", Modifier.Shift, "ta"));
        keys.Type(new(1, "t", Modifier.None, "z"));
        keys.Type(new(2, "", Modifier.None, ""));
        Assert.Equal(2, calls.Count);
        Assert.Equal([new(KeyboardOutput.Shift, true), new(0x14, true), new(0x1E, true)], calls[0]);
        Assert.Equal([new(0x14, false), new(KeyboardOutput.Shift, false), new(0x2C, true)], calls[1]);
    }

    [Fact]
    public void Keys_let_go_behind_another_window_are_let_go_again_in_the_game()
    {
        bool ready = true;
        var calls = new List<KeyMove[]>();
        var keys = Keyboard(m => calls.Add([.. m]), () => ready);
        keys.Type(new(0, "", Modifier.Shift, "t"));
        ready = false;
        keys.Type(new(1, "t", Modifier.None, ""));
        ready = true;
        keys.Type(new(2, "", Modifier.None, "y"));
        Assert.Equal([new(0x14, false), new(KeyboardOutput.Shift, false), new(0x15, true)], calls[^1].OrderBy(m => m.Down).ThenBy(m => m.Scan));
        keys.Type(new(3, "y", Modifier.None, ""));
        Assert.Equal([new KeyMove(0x15, false)], calls[^1]);
    }

    [Fact]
    public void Notes_wait_while_someone_presses_a_shortcut()
    {
        // Ctrl+Tab in the middle of a long note: a "w" in between would be Ctrl+W and close the tab.
        bool ctrl = false;
        var sent = new List<KeyMove>();
        var player = new Player(Keyboard(m => sent.AddRange(m), shortcut: () => ctrl));
        void Run(double seconds) { for (double t = 0; t < seconds; t += 0.001) player.Advance(0.001); }
        player.Load(Sheet("[8w] w w w w w w w", true), new(0.2));
        player.Play();
        Run(0.5);
        Assert.True(sent.Count(m => m.Down) > sent.Count(m => !m.Down));
        ctrl = true;
        int before = sent.Count;
        Run(1);
        Assert.Equal(PlayState.Waiting, player.State);
        Assert.NotEmpty(sent[before..]);
        Assert.All(sent[before..], m => Assert.False(m.Down));
        // It goes on where it stopped, without losing a note.
        ctrl = false;
        Run(3);
        Assert.Equal(PlayState.Stopped, player.State);
        Assert.Equal(8, sent.Count(m => m.Down && m.Scan == 0x11));
    }

    [Fact]
    public void Its_own_Ctrl_is_no_shortcut()
    {
        // The ends of an 88-key piano need Ctrl. Windows may notice a moment later that it came up again.
        double now = 0, moved = double.MinValue;
        bool down = false;
        var player = new Player(Keyboard(moves => { foreach (var m in moves) if (m.Scan == KeyboardOutput.Control) (down, moved) = (m.Down, now); }, shortcut: () => down || now - moved < 0.01));
        player.Load(new("", "", false, [.. Enumerable.Range(0, 40).Select(i => new Note(i, 1, i % 3 == 0 ? PianoLayout.Highest : 60 + i % 12))], 40, 0), new(0.2, Wide: true));
        player.Play();
        while (player.State != PlayState.Stopped)
        {
            now += 0.001;
            player.Advance(0.001);
            Assert.NotEqual(PlayState.Waiting, player.State);
        }
        Assert.True(moved > 7);
    }

    [Fact]
    public void Changing_a_setting_in_the_middle_leaves_no_key_behind()
    {
        var down = new HashSet<ushort>();
        var player = new Player(Keyboard(moves => { foreach (var m in moves) Assert.True(m.Down ? down.Add(m.Scan) : down.Remove(m.Scan)); }));
        player.Load(Sheet(string.Concat(Enumerable.Repeat("[8tT] u [5wY] o ", 20)), true), new(0.2));
        player.Play();
        var random = new Random(3);
        PlaySettings[] choices = [new(0.2), new(0.2, Speed: 1.5), new(0.2, Transpose: 3), new(0.2, Sustain: false), new(0.2, Fps: 30), new(0.2, Fps: 240, Feel: 1), new(0.2, Pedal: GamePedal.Space), new(0.2, Pedal: GamePedal.SpaceLifts), new(0.2, Loudness: true), new(0.2, Loudness: true, Transpose: 1)];
        for (int i = 0; i < 4000 && player.State != PlayState.Stopped; i++)
        {
            player.Advance(0.002);
            if (i % 37 == 0) player.Apply(choices[random.Next(choices.Length)]);
            if (i % 211 == 0) player.Seek(random.NextDouble() * player.Song!.Length);
        }
        player.Stop();
        Assert.Empty(down);
    }
}
