using System.Diagnostics;

namespace Pianofy.Engine;

public enum PlayState { Stopped, CountIn, Playing, Waiting, Paused }

public interface IOutput
{
    /// <summary>False while notes must not be sent, for example when the target window is not focused.</summary>
    bool Ready { get; }
    void Press(IReadOnlyList<int> pitches);
    void Release(IReadOnlyList<int> pitches);
    /// <summary>Velocities are 1 to 127. Outputs that can only press keys ignore them.</summary>
    void Press(IReadOnlyList<int> pitches, IReadOnlyList<int> velocities) => Press(pitches);
    /// <summary>The sustain pedal.</summary>
    void Pedal(bool down) { }
}

/// <summary>
/// Plays a song against a clock rather than sleeping between notes, so timing errors never add up.
/// Position is kept in song units, which lets tempo, seeking and looping change mid-song.
/// </summary>
public sealed class Player : IDisposable
{
    readonly Lock gate = new();
    readonly AutoResetEvent wake = new(false);
    readonly Dictionary<char, (int Pitch, double Release)> held = [];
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
            Schedule = next is null ? Schedule.Empty : Schedule.Build(next, s);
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
            Schedule = Schedule.Build(song, s);
            index = Schedule.IndexAt(position);
        }
    }

    public void SetOutput(IOutput next)
    {
        lock (gate) { ReleaseAll(); output = next; }
    }

    public void Play(double countInSeconds = 0)
    {
        lock (gate)
        {
            if (song is null || song.Notes.Length == 0) return;
            if (position >= song.Length) MoveTo(0);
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
            MoveTo(Math.Clamp(units, 0, song.Length));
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
                wake.WaitOne();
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
                lock (gate) { state = PlayState.Paused; held.Clear(); batch.Clear(); velocities.Clear(); pedal = false; }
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
            double end = looping ? loopEnd!.Value : song.Length;
            bool atEnd = to >= end;
            if (atEnd) to = end;

            SetPedal(Schedule.PedalAt(to));
            ReleaseDue(to);
            // Hits exactly on the end belong to the next pass of a loop.
            while (index < Schedule.Hits.Count &&
                   (atEnd ? Schedule.Hits[index].Time < to : Schedule.Hits[index].Time <= to))
                Queue(Schedule.Hits[index++]);
            Flush();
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

    void Queue(Hit hit)
    {
        char key = PianoLayout.PhysicalKey(hit.Pitch);
        if (held.Remove(key, out var old))
        {
            Flush();
            output.Release([old.Pitch]);
        }
        held[key] = (hit.Pitch, hit.Release);
        batch.Add(hit.Pitch);
        velocities.Add(hit.Velocity);
    }

    void Flush()
    {
        if (batch.Count == 0) return;
        output.Press(batch, velocities);
        batch.Clear();
        velocities.Clear();
    }

    void ReleaseDue(double time)
    {
        var due = held.Where(h => h.Value.Release <= time).ToArray();
        if (due.Length == 0) return;
        foreach (var h in due) held.Remove(h.Key);
        output.Release([.. due.Select(h => h.Value.Pitch)]);
    }

    void SetPedal(bool down)
    {
        if (pedal == down) return;
        pedal = down;
        output.Pedal(down);
    }

    void ReleaseAll()
    {
        SetPedal(false);
        if (held.Count == 0) return;
        int[] pitches = [.. held.Values.Select(h => h.Pitch)];
        held.Clear();
        output.Release(pitches);
    }

    void MoveTo(double units)
    {
        Volatile.Write(ref position, units);
        index = Schedule.IndexAt(units);
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
        wake.Set();
        thread?.Join(500);
    }
}
