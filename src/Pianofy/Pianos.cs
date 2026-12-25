using System.IO;
using MeltySynth;
using NAudio.Wave;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>A piano heard through the speakers.</summary>
public interface IPiano : ISound, IDisposable
{
    /// <summary>Starts loading in the background, because it can take seconds.</summary>
    void Open();
    /// <summary>Output volume from 0 (silent) to 1 (full).</summary>
    double Volume { get; set; }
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
    // Each piano is listened to at these notes while it loads. The levels are those of our grand, in decibels next to its middle.
    static readonly int[] Tones = [36, 48, 60, 72, 84, 96];
    static readonly double[] Balance = [0, 0, 0, 0, -2, -7];
    const double Loudness = -23.8, MostHelp = 9;

    /// <summary>What each pitch's velocity is multiplied by, so the tune is not lost on a piano with weak high notes.</summary>
    readonly double[] touch = new double[128];
    readonly object gate = new();
    Task? opening;
    Synthesizer? synth;
    WaveOutEvent? speakers;
    float gain = 1;
    volatile float volume = 1;
    volatile bool stopped, disposed;

    public double Volume
    {
        get => volume;
        set => volume = (float)Math.Clamp(value, 0, 1);
    }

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

    /// <summary>Reads the recordings and evens out their volume, since every piano was recorded differently.</summary>
    public void Load()
    {
        var font = new SoundFont(path);
        var piano = new Synthesizer(font, new SynthesizerSettings(Rate) { MaximumPolyphony = 256 });
        var preset = font.Presets.OrderBy(p => p.BankNumber).ThenBy(p => p.PatchNumber).First();
        piano.ProcessMidiMessage(0, 0xB0, 0, preset.BankNumber);
        piano.ProcessMidiMessage(0, 0xC0, preset.PatchNumber, 0);
        piano.ProcessMidiMessage(0, 0xB0, 91, 0); // No echo yet, or it would last into the first song.
        piano.ProcessMidiMessage(0, 0xB0, 93, 0); // No chorus.

        var half = new float[Rate];
        double[] level = [.. Tones.Select(pitch =>
        {
            piano.NoteOn(0, pitch, Expression.Even);
            piano.RenderInterleaved(half);
            piano.NoteOffAll(true);
            return 10 * Math.Log10(half.Average(x => (double)x * x) + 1e-9);
        })];
        double middle = level[1..4].Average();
        gain = (float)Math.Pow(10, (Loudness - middle) / 20);
        for (int pitch = 0; pitch < touch.Length; pitch++)
        {
            double at = Math.Clamp((pitch - Tones[0]) / 12.0, 0, Tones.Length - 1);
            int i = Math.Min((int)at, Tones.Length - 2);
            double Missing(int tone) => Math.Clamp(Balance[tone] - (level[tone] - middle), -MostHelp, MostHelp);
            // SoundFonts get 12 decibels louder every time the velocity doubles.
            touch[pitch] = Math.Pow(10, (Missing(i) + (at - i) * (Missing(i + 1) - Missing(i))) / 40);
        }
        piano.ProcessMidiMessage(0, 0xB0, 91, reverb);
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

    public void Press(IReadOnlyList<int> pitches, IReadOnlyList<int> velocities)
    {
        lock (gate) for (int i = 0; i < pitches.Count; i++) synth!.NoteOn(0, pitches[i], Math.Clamp((int)Math.Round(velocities[i] * touch[pitches[i]]), 1, 127));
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
        float scale = gain * volume;
        foreach (ref float x in part)
        {
            x *= scale;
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
