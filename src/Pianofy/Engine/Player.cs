using System.Diagnostics;

namespace Pianofy.Engine;

public enum PlayState { Stopped, CountIn, Playing, Waiting, Paused }

public interface IOutput
{
    /// <summary>False while notes must not be sent, for example when the target window is not focused.</summary>
    bool Ready { get; }
}

/// <summary>Plays notes itself.</summary>
public interface ISound : IOutput
{
    /// <summary>Velocities are 1 to 127.</summary>
    void Press(IReadOnlyList<int> pitches, IReadOnlyList<int> velocities);
    void Release(IReadOnlyList<int> pitches);
    /// <summary>The sustain pedal.</summary>
    void Pedal(bool down);
}

/// <summary>Presses keys, for a game to play.</summary>
public interface ITyping : IOutput
{
    void Type(Stroke stroke);
}

/// <summary>
/// Plays a song against a clock rather than sleeping between notes, so timing errors never add up.
/// Position is kept in song units, which lets tempo, seeking and looping change mid-song.
/// </summary>
public sealed class Player : IDisposable
{
    readonly Lock gate = new();
    readonly AutoResetEvent wake = new(false);
    readonly Dictionary<int, double> held = [];
    readonly List<int> batch = [], velocities = [];
    bool pedal;
    Thread? thread;
    volatile bool disposed;

    IOutput output;
    Song? song;
    PlaySettings settings = new();
    double position, countIn;
    double? loopStart, loopEnd;
    int index;
    volatile PlayState state;

    // Only for typing: what to send, what is down, and the real seconds at which each key last moved.
    Stroke[] strokes = [];
    int stroke;
    readonly HashSet<char> typed = [];
    Modifier modifier;
    bool space;
    /// <summary>The loudness the game was last told, or 0 when it may have changed since.</summary>
    char told;
    double clock, pressed = double.MinValue, spaced = double.MinValue;
    readonly double[] moved = [.. Enumerable.Repeat(double.MinValue, 128)];

    public Player(IOutput output) => this.output = output;

    /// <summary>Raised on the playback thread when a song reaches its end.</summary>
    public event Action? Finished;
    /// <summary>Raised on the playback thread when output fails. Playback is paused first.</summary>
    public event Action<Exception>? Failed;

    public PlayState State => state;
    public double Position => Volatile.Read(ref position);
    public double CountInLeft => Volatile.Read(ref countIn);
    public Schedule Schedule { get; private set; } = Schedule.Empty;
    public Song? Song => song;
    public PlaySettings Settings => settings;
    public double? LoopStart => loopStart;
    public double? LoopEnd => loopEnd;
    public bool RepeatSong { get; set; }

    public void Load(Song? next, PlaySettings s)
    {
        lock (gate)
        {
            state = PlayState.Stopped;
            ReleaseAll();
            song = next;
            loopStart = loopEnd = null;
            settings = s;
            Plan();
            MoveTo(0);
        }
    }

    public void Apply(PlaySettings s)
    {
        lock (gate)
        {
            if (s == settings) return;
            settings = s;
            if (song is null) return;
            Plan();
            index = Schedule.IndexAt(position);
            stroke = StrokeAt(position);
            // Keys that are down belong to the old plan. Let go of those the new one would never come back to.
            LetGo([.. typed.Where(key => strokes.Skip(stroke).FirstOrDefault(s => s.Up.Contains(key) || s.Down.Contains(key))?.Up.Contains(key) != true)]);
        }
    }

    public void SetOutput(IOutput next, PlaySettings s)
    {
        lock (gate)
        {
            ReleaseAll();
            (output, settings) = (next, s);
            Plan();
            MoveTo(position);
        }
    }

    void Plan()
    {
        Schedule = song is null ? Schedule.Empty : Schedule.Build(song, settings);
        strokes = output is ITyping ? Typing.Plan(Schedule.Hits, Schedule.Pedal, settings.UnitsPerSecond, settings.Fps, settings.Pedal, settings.Loudness) : [];
    }

    public void Play(double countInSeconds = 0)
    {
        lock (gate)
        {
            if (song is null || song.Notes.Length == 0) return;
            if (position >= Schedule.Length) MoveTo(0);
            countIn = countInSeconds;
            state = countInSeconds > 0 ? PlayState.CountIn : PlayState.Playing;
        }
        wake.Set();
    }

    public void Pause()
    {
        lock (gate)
        {
            if (state == PlayState.Stopped) return;
            state = PlayState.Paused;
            ReleaseAll();
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            state = PlayState.Stopped;
            ReleaseAll();
            MoveTo(loopStart ?? 0);
        }
    }

    public void Seek(double units)
    {
        lock (gate)
        {
            if (song is null) return;
            ReleaseAll();
            MoveTo(Math.Clamp(units, 0, Schedule.Length));
        }
    }

    public void SetLoop(double? start, double? end)
    {
        lock (gate) { loopStart = start; loopEnd = end; }
    }

    /// <summary>Starts the real-time playback thread. Tests call Advance directly instead.</summary>
    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Playback" };
        thread.Start();
    }

    void Run()
    {
        long last = Stopwatch.GetTimestamp();
        while (!disposed)
        {
            if (state is PlayState.Stopped or PlayState.Paused)
            {
                Native.PreciseTiming(false);
                wake.WaitOne();
                Native.PreciseTiming(true);
                last = Stopwatch.GetTimestamp();
                continue;
            }
            Thread.Sleep(1);
            long now = Stopwatch.GetTimestamp();
            // A long stall (sleep, debugger) should not dump a burst of late notes.
            double elapsed = Math.Min(Stopwatch.GetElapsedTime(last, now).TotalSeconds, 0.1);
            last = now;
            try { Advance(elapsed); }
            catch (Exception e)
            {
                lock (gate) { state = PlayState.Paused; held.Clear(); batch.Clear(); velocities.Clear(); typed.Clear(); (pedal, modifier, space, told) = (false, Modifier.None, false, '\0'); }
                Failed?.Invoke(e);
            }
        }
    }

    public void Advance(double seconds)
    {
        bool finished = false;
        lock (gate)
        {
            if (song is null) return;
            clock += seconds;
            if (state == PlayState.CountIn)
            {
                countIn = Math.Max(0, countIn - seconds);
                if (countIn == 0) state = PlayState.Playing;
                return;
            }
            if (state is not (PlayState.Playing or PlayState.Waiting)) return;
            if (!output.Ready)
            {
                ReleaseAll();
                state = PlayState.Waiting;
                return;
            }
            state = PlayState.Playing;

            double to = position + seconds * settings.UnitsPerSecond;
            bool looping = loopStart is not null && loopEnd is not null && position < loopEnd;
            double end = looping ? loopEnd!.Value : Schedule.Length;
            bool atEnd = to >= end;
            if (atEnd) to = end;

            if (output is ITyping keys) Type(keys, to, atEnd);
            else if (output is ISound sound) Sound(sound, to, atEnd);
            Volatile.Write(ref position, to);

            if (atEnd)
            {
                ReleaseAll();
                if (looping) MoveTo(loopStart!.Value);
                else if (RepeatSong) MoveTo(0);
                else { state = PlayState.Stopped; MoveTo(0); finished = true; }
            }
        }
        if (finished) Finished?.Invoke();
    }

    // ---- playing sounds ----
    void Sound(ISound sound, double to, bool atEnd)
    {
        bool down = Schedule.PedalAt(to);
        if (down != pedal) sound.Pedal(pedal = down);
        ReleaseDue(sound, to);
        // Hits exactly on the end belong to the next pass of a loop.
        for (; index < Schedule.Hits.Count && (atEnd ? Schedule.Hits[index].Time < to : Schedule.Hits[index].Time <= to); index++)
        {
            var hit = Schedule.Hits[index];
            if (held.Remove(hit.Pitch))
            {
                Flush(sound);
                sound.Release([hit.Pitch]);
            }
            held[hit.Pitch] = hit.Release;
            batch.Add(hit.Pitch);
            velocities.Add(hit.Velocity);
        }
        Flush(sound);
    }

    void Flush(ISound sound)
    {
        if (batch.Count == 0) return;
        sound.Press(batch, velocities);
        batch.Clear();
        velocities.Clear();
    }

    void ReleaseDue(ISound sound, double time)
    {
        int[] due = [.. held.Where(h => h.Value <= time).Select(h => h.Key)];
        if (due.Length == 0) return;
        foreach (int pitch in due) held.Remove(pitch);
        sound.Release(due);
    }

    // ---- typing ----
    void Type(ITyping keys, double to, bool atEnd)
    {
        double frame = 0.9 * Typing.Frame(settings.Fps);
        for (; stroke < strokes.Length && (atEnd ? strokes[stroke].Time < to : strokes[stroke].Time <= to); stroke++)
        {
            var next = strokes[stroke];
            // After a hiccup several strokes are late at once. Sent together the game would mix them up, so the rest wait.
            if (next.Held != modifier && clock - pressed < frame || next.Space != space && clock - spaced < frame
                || next.Up.Any(TooSoon) || next.Down.Any(TooSoon)) break;
            Send(keys, next);
        }
        bool TooSoon(char key) => clock - moved[key] < frame;
    }

    void Send(ITyping keys, Stroke next)
    {
        // After a jump, a key may be let go that was never pressed.
        string up = string.Concat(next.Up.Where(typed.Remove));
        foreach (char key in up) moved[key] = clock;
        // After a jump or a pause the loudness has to be told again. A key that holds a note is let be, and so is a held Shift.
        char loud = next.Loudness != '\0' || told != '\0' || next.Down == "" ? next.Loudness : LoudnessBefore(stroke);
        if (loud != '\0')
        {
            if (typed.Contains(loud) || next.Held != Modifier.None && next.Held == modifier) loud = '\0';
            told = loud;
        }
        foreach (char key in next.Down) { typed.Add(key); pressed = moved[key] = clock; }
        bool changes = up.Length > 0 || next.Down.Length > 0 || next.Held != modifier || next.Space != space || loud != '\0';
        if (next.Space != space) spaced = clock;
        (modifier, space) = (next.Held, next.Space);
        if (changes) keys.Type(next with { Up = up, Loudness = loud });
    }

    char LoudnessBefore(int at)
    {
        if (settings.Loudness) while (--at >= 0) if (strokes[at].Loudness != '\0') return strokes[at].Loudness;
        return '\0';
    }

    void LetGo(char[] keys)
    {
        if (keys.Length > 0 && output is ITyping typing) Send(typing, new(position, new(keys), modifier, "", space));
    }

    int StrokeAt(double time)
    {
        int lo = 0, hi = strokes.Length;
        while (lo < hi) { int mid = (lo + hi) / 2; if (strokes[mid].Time < time) lo = mid + 1; else hi = mid; }
        return lo;
    }

    // ---- both ----
    void ReleaseAll()
    {
        if (output is ITyping keys)
        {
            // Whoever goes on by hand should not be left with the last soft chord. Another window must not get these keys.
            char usual = told != '\0' && output.Ready ? Typing.UsualLoudness : '\0';
            if (typed.Count > 0 || modifier != Modifier.None || space || usual != '\0') Send(keys, new(position, string.Concat(typed), Modifier.None, "", Loudness: usual));
            // Space says how things are, not that something happens, so nobody has to see it come up here.
            spaced = double.MinValue;
            told = '\0';
        }
        else if (output is ISound sound)
        {
            if (pedal) sound.Pedal(pedal = false);
            if (held.Count == 0) return;
            int[] pitches = [.. held.Keys];
            held.Clear();
            sound.Release(pitches);
        }
    }

    void MoveTo(double units)
    {
        Volatile.Write(ref position, units);
        index = Schedule.IndexAt(units);
        stroke = StrokeAt(units);
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
        wake.Set();
        thread?.Join(500);
    }
}
