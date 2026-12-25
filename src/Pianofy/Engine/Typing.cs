namespace Pianofy.Engine;

/// <summary>The key held along with a letter: Shift for sharps, Ctrl for the ends of an 88-key piano.</summary>
public enum Modifier { None, Shift, Control }

/// <summary>How a game gets to hear the sustain pedal. Some have none, and the others don't agree on what Space does.</summary>
public enum GamePedal
{
    /// <summary>Keys stay down while the pedal would be, which works in every game.</summary>
    Keys,
    /// <summary>Notes ring while Space is down.</summary>
    Space,
    /// <summary>Notes ring unless Space is down.</summary>
    SpaceLifts,
    None
}

/// <summary>What a game is sent at one moment: first the keys let go, then the loudness, then Space, Shift or Ctrl, then the keys pressed.</summary>
/// <param name="Time">In song units.</param>
/// <param name="Held">Shift or Ctrl from here on.</param>
/// <param name="Space">Whether the space bar is down from here on.</param>
/// <param name="Loudness">One of <see cref="Typing.LoudnessKeys"/> to tap with Alt, or 0 to leave the loudness as it is.</param>
public sealed record Stroke(double Time, string Up, Modifier Held, string Down, bool Space = false, char Loudness = '\0');

/// <summary>
/// Turns notes into key presses a game can neither miss nor mix up.
/// </summary>
/// <remarks>
/// Many games look at the keyboard once per frame. They miss a key that was down for less than a frame, hear one long
/// note when a key was up for less than a frame, and read every key pressed during a frame with the Shift they find at
/// its end. So a key stays down for a frame and up for a frame, and Shift only moves a full frame after the last key
/// went down. Games that read each key press in order are happy with that too.
/// </remarks>
static class Typing
{
    /// <summary>Seconds that are sure to contain one frame, with room for uneven frames and our own timer.</summary>
    public static double Frame(int fps) => 1.1 / fps + 0.0015;

    /// <summary>
    /// Tapped with Alt, these tell a game how loud all following notes are, from soft to loud in steps of 4 of 127.
    /// Visual Pianos reads them, and miditoqwerty, MIDI++ and nanoMIDIPlayer send them. The four blanks are r, k, l and z:
    /// with Alt those open or switch things in the software of graphics cards.
    /// </summary>
    public const string LoudnessKeys = "1234567890qwe tyuiopasdfghj   xc";
    /// <summary>As loud as pianos usually are when nothing says otherwise: 100 of 127.</summary>
    public const char UsualLoudness = 'g';
    /// <summary>The step a loudness from 1 to 127 belongs to.</summary>
    public static int LoudnessStep(double velocity) => Math.Clamp((int)Math.Ceiling(velocity / 4) - 1, 0, LoudnessKeys.Length - 1);

    sealed class Press
    {
        public double Wanted, Time, Until;
        public int Pitch;
        public char Key;
        public Modifier With;
        /// <summary>How much it matters that this one is in time: the tune most, then the bass.</summary>
        public int Weight;
        public int Velocity;
        public bool Dropped;
    }

    /// <summary>Everything that should sound at one moment, and the order its plain and shifted keys go down in.</summary>
    sealed record Moment(double Time, List<Press> Presses) { public Modifier[] Order = []; }

    /// <param name="loudness">Tells the game the loudness as well.</param>
    public static Stroke[] Plan(IReadOnlyList<Hit> hits, IReadOnlyList<PedalMove> pedal, double perSecond, int fps, GamePedal way = GamePedal.Keys, bool loudness = false)
    {
        double frame = Frame(fps) * perSecond;
        var moments = Moments(hits, way == GamePedal.Keys ? pedal : [], Math.Max(0.75 * frame, 0.015 * perSecond));
        Arrange(moments, frame, 0.003 * perSecond);
        var presses = Time(moments, frame);
        LetGo(presses, frame);
        return Strokes(presses, way is GamePedal.Space or GamePedal.SpaceLifts ? Space(pedal, frame, way == GamePedal.SpaceLifts) : [], frame, loudness);
    }

    /// <summary>Joins notes too close together to be heard apart, so a frame can't split a chord in two.</summary>
    /// <param name="pedal">Keys stay down while it is. Empty to let go of each note by itself.</param>
    static List<Moment> Moments(IReadOnlyList<Hit> hits, IReadOnlyList<PedalMove> pedal, double together)
    {
        var moments = new List<Moment>();
        int move = 0;
        for (int from = 0, to; from < hits.Count; from = to)
        {
            int top = from, low = from;
            for (to = from; to < hits.Count && hits[to].Time - hits[from].Time < together; to++)
            {
                if (hits[to].Pitch > hits[top].Pitch) top = to;
                if (hits[to].Pitch < hits[low].Pitch) low = to;
            }
            var keys = new List<Press>(to - from);
            for (int i = from; i < to; i++)
            {
                var h = hits[i];
                // A note let go while the pedal is down rings until it comes up.
                double until = h.Release;
                while (move < pedal.Count && pedal[move].Time <= h.Time) move++;
                int lift = move;
                while (lift < pedal.Count && pedal[lift].Time <= until) lift++;
                if (lift > 0 && pedal[lift - 1].Down) until = lift < pedal.Count ? pedal[lift].Time : double.MaxValue;

                var (key, with) = PianoLayout.Typed(h.Pitch);
                var press = new Press { Wanted = hits[top].Time, Until = until, Pitch = h.Pitch, Key = key, With = with, Weight = i == top ? 10 : i == low ? 3 : 1, Velocity = h.Velocity };
                // Two notes on one key: a note and its own sharp, or the same note twice. The tune wins, then the bass, then the longer one.
                if (keys.Find(k => k.Key == key) is not { } same) keys.Add(press);
                else if (same.Pitch == press.Pitch) (same.Until, same.Weight) = (Math.Max(same.Until, until), Math.Max(same.Weight, press.Weight));
                else if (press.Weight > same.Weight || press.Weight == same.Weight && until > same.Until) keys[keys.IndexOf(same)] = press;
            }
            moments.Add(new(hits[top].Time, keys));
        }
        return moments;
    }

    /// <summary>
    /// Chooses whether plain or shifted keys go first in each chord. Every change of Shift costs a frame, so this finds
    /// the orders that keep the whole song closest to its timing, above all the tune.
    /// </summary>
    static void Arrange(List<Moment> moments, double frame, double change)
    {
        const int States = 3;
        var best = new (double Cost, double Last)[States];
        Array.Fill(best, (double.MaxValue, 0));
        best[0] = (0, double.MinValue);
        var steps = new (int From, Modifier[] Order)[moments.Count, States];
        for (int m = 0; m < moments.Count; m++)
        {
            var next = new (double Cost, double Last)[States];
            Array.Fill(next, (double.MaxValue, 0));
            var weights = new int[States];
            foreach (var p in moments[m].Presses) weights[(int)p.With] += p.Weight;
            foreach (var order in Orders(weights))
                for (int from = 0; from < States; from++)
                {
                    var (cost, last) = best[from];
                    if (cost == double.MaxValue) continue;
                    var state = (Modifier)from;
                    double time = moments[m].Time;
                    foreach (var with in order)
                    {
                        time = Math.Max(time, with == state ? last : last + frame);
                        cost += weights[(int)with] * (time - moments[m].Time) + (with == state ? 0 : change);
                        (state, last) = (with, time);
                    }
                    if (cost >= next[(int)state].Cost) continue;
                    next[(int)state] = (cost, last);
                    steps[m, (int)state] = (from, order);
                }
            best = next;
        }
        int end = Array.IndexOf(best, best.MinBy(b => b.Cost));
        for (int m = moments.Count - 1; m >= 0; m--) (end, moments[m].Order) = steps[m, end];
    }

    static readonly Modifier[][][] AllOrders = [.. Enumerable.Range(0, 8).Select(set => Permute([.. Enum.GetValues<Modifier>().Where(s => (set >> (int)s & 1) == 1)]).ToArray())];
    static Modifier[][] Orders(int[] weights) => AllOrders[(weights[0] > 0 ? 1 : 0) | (weights[1] > 0 ? 2 : 0) | (weights[2] > 0 ? 4 : 0)];
    static IEnumerable<Modifier[]> Permute(Modifier[] items) => items.Length < 2 ? [items]
        : items.SelectMany(first => Permute([.. items.Where(i => i != first)]).Select(rest => (Modifier[])[first, .. rest]));

    /// <summary>Gives every key its time. A key struck again too soon for the game to notice waits a little, or is left out.</summary>
    static List<Press> Time(List<Moment> moments, double frame)
    {
        var presses = new List<Press>();
        var before = new Dictionary<char, Press>();
        double last = double.MinValue;
        var state = Modifier.None;
        foreach (var moment in moments)
            foreach (var with in moment.Order)
            {
                double time = Math.Max(moment.Time, with == state ? last : last + frame), latest = time;
                foreach (var p in moment.Presses.Where(p => p.With == with))
                {
                    p.Time = time;
                    if (before.TryGetValue(p.Key, out var old) && old.Time + 2 * frame > time)
                    {
                        if (old.Time + 1.5 * frame <= time) p.Time = old.Time + 2 * frame;
                        // Two in one: keep the longer, unless it is the same note, which just rings on.
                        else if (old.Pitch != p.Pitch && p.Until - p.Wanted > old.Until - old.Wanted) old.Dropped = true;
                        else
                        {
                            if (old.Pitch == p.Pitch) old.Until = Math.Max(old.Until, p.Until);
                            continue;
                        }
                    }
                    latest = Math.Max(latest, p.Time);
                    before[p.Key] = p;
                    presses.Add(p);
                }
                (state, last) = (with, latest);
            }
        // A key that had to wait can come after others of its chord, and Shift has to be right for the first of them.
        return [.. presses.Where(p => !p.Dropped).OrderBy(p => p.Time)];
    }

    /// <summary>
    /// Holds each key for at least a frame, and has it up for a frame before it is needed again. Where there is time, both
    /// get almost two, because frames are not always even.
    /// </summary>
    static void LetGo(List<Press> presses, double frame)
    {
        var next = new Dictionary<char, double>();
        for (int i = presses.Count - 1; i >= 0; i--)
        {
            var p = presses[i];
            p.Until = Math.Max(p.Until, p.Time + 1.75 * frame);
            if (next.TryGetValue(p.Key, out double again)) p.Until = Math.Min(p.Until, again - Math.Min((again - p.Time) / 2, 1.75 * frame));
            next[p.Key] = p.Time;
        }
    }

    /// <summary>When the space bar moves. Like any key it stays down for a frame and up for a frame, however quick the foot is.</summary>
    static IEnumerable<(double Time, bool Down)> Space(IReadOnlyList<PedalMove> pedal, double frame, bool lifts)
    {
        double last = double.MinValue;
        if (lifts) yield return (last = 0, true);
        bool ringing = false;
        foreach (var move in pedal)
        {
            if (move.Down == ringing) continue;
            ringing = move.Down;
            yield return (last = Math.Max(move.Time, last + frame), ringing != lifts);
        }
    }

    /// <summary>Loudness steps closer than this sound the same, so they are not worth a key press.</summary>
    const int Heard = 2;

    /// <summary>The loudness step that makes notes together as loud as they should be.</summary>
    static int Step(List<Press> notes) => LoudnessStep(Math.Sqrt(notes.Average(n => (double)n.Velocity * n.Velocity)));

    /// <summary>
    /// Splits notes struck together into a softer and a louder half, mostly the chord and the tune above it. More than two
    /// bring nothing: these carry 90 % of what the loudness has to say, and a single one 80 %.
    /// </summary>
    static List<Press>[] Split(List<Press> notes)
    {
        if (notes.Count < 2) return [notes];
        List<Press> sorted = [.. notes.OrderBy(n => n.Velocity)];
        double Spread(List<Press> some) { double middle = some.Average(n => n.Velocity); return some.Sum(n => (n.Velocity - middle) * (n.Velocity - middle)); }
        int at = Enumerable.Range(1, sorted.Count - 1).MinBy(i => Spread(sorted[..i]) + Spread(sorted[i..]));
        return Step(sorted[at..]) - Step(sorted[..at]) < Heard ? [notes] : [sorted[..at], sorted[at..]];
    }

    /// <summary>In the order they happen in when they fall on the same moment. The pedal lets go of the old notes, not of the new ones.</summary>
    enum Move { Up, Loudness, Space, Hold, Down }

    static Stroke[] Strokes(List<Press> presses, IEnumerable<(double Time, bool Down)> pedal, double frame, bool loudness)
    {
        // Notes struck at the same time can be in two groups of different loudness, one right after the other.
        var moves = new List<(double Time, int Group, Move What, char Key, Modifier Held, bool Down)>(3 * presses.Count);
        foreach (var (time, down) in pedal) moves.Add((time, 0, Move.Space, ' ', Modifier.None, down));
        void Hold(double time, Modifier held) => moves.Add((time, 0, Move.Hold, '\0', held, false));
        double last = double.MinValue;
        var state = Modifier.None;
        // The loudness the game knows, and until when each key is busy holding a note.
        int told = -1;
        var busy = new Dictionary<char, double>();
        void Tell(double time, int group, int step)
        {
            // A key that holds a note is no use, so one beside it has to do.
            if (told >= 0 && Math.Abs(step - told) < Heard) return;
            foreach (int near in (int[])[step, step + 1, step - 1, step + 2, step - 2])
            {
                if (near < 0 || near >= LoudnessKeys.Length || LoudnessKeys[near] is var key && (key == ' ' || busy.GetValueOrDefault(key) > time)) continue;
                moves.Add((time, group, Move.Loudness, key, Modifier.None, true));
                told = near;
                return;
            }
        }
        for (int from = 0, to; from < presses.Count; from = to)
        {
            var p = presses[from];
            for (to = from + 1; to < presses.Count && presses[to].Time == p.Time && presses[to].With == p.With; to++) { }
            // Shift stays down for all of its keys, so only plain ones can come in two groups.
            var together = presses[from..to];
            List<Press>[] groups = loudness && p.With == Modifier.None ? Split(together) : [together];
            // First the one closest to the loudness the game has now, which saves telling it.
            if (groups.Length > 1 && Math.Abs(Step(groups[0]) - told) > Math.Abs(Step(groups[1]) - told)) Array.Reverse(groups);
            double free = p.With == Modifier.None ? p.Time : double.MaxValue;
            // Shift is not tapped between quick sharps. Otherwise it moves as long after the last key as there is time for,
            // and up to a frame before the next one.
            if (p.With != state || p.Time - last > 5 * frame)
            {
                double change = p.Time - Math.Clamp(p.Time - last - 1.5 * frame, 0, frame);
                if (state != Modifier.None) Hold(Math.Min(change, last + 2 * frame), Modifier.None);
                if (p.With != Modifier.None) Hold(free = Math.Max(change, 0), p.With);
                state = p.With;
            }
            for (int g = 0; g < groups.Length; g++)
            {
                // Before Shift goes down, never while it is: together with Alt that switches the keyboard's language.
                if (loudness && free < double.MaxValue) Tell(free, g, Step(groups[g]));
                foreach (var q in groups[g])
                {
                    moves.Add((q.Time, g, Move.Down, q.Key, q.With, true));
                    if (q.Until < double.MaxValue) moves.Add((q.Until, 0, Move.Up, q.Key, q.With, false));
                    busy[q.Key] = q.Until;
                }
            }
            last = Math.Max(last, p.Time);
        }
        if (state != Modifier.None) Hold(last + 2 * frame, Modifier.None);

        var strokes = new List<Stroke>();
        var held = Modifier.None;
        bool space = false;
        var sorted = moves.OrderBy(m => m.Time).ThenBy(m => m.Group).ThenBy(m => m.What).ToArray();
        for (int from = 0, to; from < sorted.Length; from = to)
        {
            string up = "", down = "";
            char loud = '\0';
            for (to = from; to < sorted.Length && sorted[to].Time == sorted[from].Time && sorted[to].Group == sorted[from].Group; to++)
                switch (sorted[to].What)
                {
                    case Move.Up: up += sorted[to].Key; break;
                    case Move.Loudness: loud = sorted[to].Key; break;
                    case Move.Space: space = sorted[to].Down; break;
                    case Move.Hold: held = sorted[to].Held; break;
                    default: down += sorted[to].Key; break;
                }
            strokes.Add(new(sorted[from].Time, up, held, down, space, loud));
        }
        return [.. strokes];
    }
}
