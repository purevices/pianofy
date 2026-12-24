using System.IO;
using MeltySynth;
using NAudio.Wave;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>A piano heard through the speakers.</summary>
public interface IPiano : IOutput, IDisposable
{
    /// <summary>Starts loading in the background, because it can take seconds.</summary>
    void Open();
}

/// <summary>The sounds to choose from: every SoundFont in the Sounds folder, then the one built into Windows.</summary>
public static class Pianos
{
    public const string BuiltIn = "Windows piano";
    const string Grand = "Grand piano", Hall = "Grand piano in a concert hall";
    static readonly string[] First = [Grand, "Soft piano", "Upright piano", "Electric piano"];
    static string Folder => Path.Combine(AppContext.BaseDirectory, "Sounds");

    public static List<string> Names(string? folder = null)
    {
        folder ??= Folder;
        var names = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.sf2").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => n != BuiltIn && n != Hall)
                .OrderBy(n => Array.IndexOf(First, n) is >= 0 and int at ? at : First.Length).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList()
            : [];
        if (names.Contains(Grand)) names.Insert(1, Hall);
        return [.. names, BuiltIn];
    }

    public static IPiano Create(string name, string? folder = null) => name == BuiltIn ? new SynthOutput()
        : new SampledPiano(Path.Combine(folder ?? Folder, (name == Hall ? Grand : name) + ".sf2"), name == Hall ? 127 : 30);
}

/// <summary>Plays recordings of a real piano from a SoundFont.</summary>
public sealed class SampledPiano(string path, int reverb) : IPiano, ISampleProvider
{
    const int Rate = 44100;
    readonly object gate = new();
    Task? opening;
    Synthesizer? synth;
    WaveOutEvent? speakers;
    float gain = 1;
    volatile bool stopped, disposed;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    public void Open() => opening ??= Task.Run(() =>
    {
        if (synth is null) Load();
        // Small buffers, so notes start within 10 ms of each other's true spacing.
        var device = new WaveOutEvent { DesiredLatency = 60, NumberOfBuffers = 6 };
        try
        {
            device.PlaybackStopped += (_, _) => stopped = true;
            device.Init(this);
            stopped = false;
            device.Play();
        }
        catch { device.Dispose(); throw; }
        speakers = device;
        if (disposed) device.Dispose();
    });

    /// <summary>Reads the recordings and evens out the volume, since some pianos are recorded much quieter.</summary>
    public void Load()
    {
        var font = new SoundFont(path);
        var piano = new Synthesizer(font, new SynthesizerSettings(Rate) { MaximumPolyphony = 256 });
        var preset = font.Presets.OrderBy(p => p.BankNumber).ThenBy(p => p.PatchNumber).First();
        piano.ProcessMidiMessage(0, 0xB0, 0, preset.BankNumber);
        piano.ProcessMidiMessage(0, 0xC0, preset.PatchNumber, 0);
        piano.ProcessMidiMessage(0, 0xB0, 91, reverb);
        piano.ProcessMidiMessage(0, 0xB0, 93, 0); // No chorus.

        var test = new float[Rate];
        foreach (int pitch in new[] { 48, 64, 67, 72 }) piano.NoteOn(0, pitch, Expression.Even);
        piano.RenderInterleaved(test);
        gain = 0.7f / Math.Max(test.Max(Math.Abs), 0.001f);
        piano.NoteOffAll(true);
        piano.RenderInterleaved(test); // Lets the echo of the test chord die away unheard.
        piano.RenderInterleaved(test);
        synth = piano;
    }

    public bool Ready
    {
        get
        {
            if (stopped && opening is { IsCompleted: true })
            {
                // Headphones unplugged, for example. Start again on whatever is there now.
                speakers?.Dispose();
                speakers = null;
                opening = null;
                stopped = false;
            }
            Open();
            if (!opening!.IsCompleted) return false;
            if (opening.IsCompletedSuccessfully) return true;
            var error = opening.Exception!.InnerException;
            opening = null; // Try again the next time Play is pressed.
            throw new InvalidOperationException(synth is null ? "Couldn't load this piano sound. Choose another one." : "Couldn't open your speakers.", error);
        }
    }

    public void Press(IReadOnlyList<int> pitches)
    {
        Press(pitches, [.. pitches.Select(_ => Expression.Even)]);
    }

    public void Press(IReadOnlyList<int> pitches, IReadOnlyList<int> velocities)
    {
        lock (gate) for (int i = 0; i < pitches.Count; i++) synth!.NoteOn(0, pitches[i], velocities[i]);
    }

    public void Pedal(bool down)
    {
        lock (gate) synth!.ProcessMidiMessage(0, 0xB0, 64, down ? 127 : 0);
    }

    public void Release(IReadOnlyList<int> pitches)
    {
        lock (gate) foreach (int p in pitches) synth!.NoteOff(0, p);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var part = buffer.AsSpan(offset, count);
        lock (gate) synth!.RenderInterleaved(part);
        foreach (ref float x in part)
        {
            x *= gain;
            // Big chords are rounded off instead of crackling.
            float over = Math.Abs(x) - 0.8f;
            if (over > 0) x = MathF.Sign(x) * (0.8f + 0.2f * MathF.Tanh(over / 0.2f));
        }
        return count;
    }

    public void Dispose()
    {
        disposed = true;
        speakers?.Dispose();
    }
}
