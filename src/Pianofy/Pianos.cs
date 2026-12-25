using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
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

/// <summary>A line in the list of sounds.</summary>
/// <param name="Size">How much there is to download first, or null when the piano is on this PC.</param>
public sealed record PianoChoice(string Name, string? Size) { public override string ToString() => Name; }

/// <summary>The sounds to choose from: every SoundFont in the Sounds folder, the pianos that can be downloaded, then the one built into Windows.</summary>
public static class Pianos
{
    public const string BuiltIn = "Windows piano";
    const string Grand = "Grand piano", Hall = "Grand piano in a concert hall";
    static readonly string[] First = [Grand, "Soft piano", "Upright piano", "Electric piano"];
    static string Folder => Path.Combine(AppContext.BaseDirectory, "Sounds");
    /// <summary>Not next to the app, so an update leaves them alone and the app in a zip finds them too.</summary>
    internal static string Downloads => Path.Combine(AppSettings.LocalFolder, "Pianos");

    // They have a release of their own, so its address stays the same for every version of the app.
    const string Address = "https://github.com/purevices/pianofy/releases/download/pianos-1/";
    static readonly (string Name, long Bytes, string Hash)[] Online =
    [
        ("Grand piano", 39346243, "dbd98bef3b4d7d663a81c877599133444e0c6918fd9a638b5924de2661aef85c"),
        ("Soft piano", 20542588, "c64a24a483bdb2d0dbe7588f558efa5ab155589c66d080b388067b55e1da45c3"),
        ("Upright piano", 30776632, "2b1551aa93f80ff694d84470c3e121acab4e0b4101a345aa1e7c71526d40a9f3"),
        ("Electric piano", 28966988, "b4170fa59dd7fb94be8e5b1b5cd0787fc8352293277bf21a337cf79a356b5060"),
        ("Classic grand piano", 26210923, "b4223636d2a11bb0c83b7cd2f6675d1a4d3840ba8448924a338605e19aa5c405"),
        ("Living room piano", 9136402, "9b7d15e724393a2a98767d47f7cd3bc25d7d3dbc2d67041669f506d58dcb5da3"),
        ("Honky-tonk piano", 4463995, "40cb171e1b6d39fa5766830162e6063533a1eebb4d356a2f3583d29d5b94631e"),
    ];

    /// <summary>The file with this piano, or null when it has to be downloaded first.</summary>
    static string? FileOf(string name, string? folder, string? downloads)
    {
        if (name == Hall) name = Grand;
        return new[] { Path.Combine(folder ?? Folder, name + ".sf2"), Path.Combine(folder ?? Folder, name + PackedFont.Extension), Path.Combine(downloads ?? Downloads, name + PackedFont.Extension) }
            .FirstOrDefault(File.Exists);
    }

    public static bool IsHere(string name) => name == BuiltIn || FileOf(name, null, null) is not null;

    public static List<PianoChoice> Choices(string? folder = null, string? downloads = null)
    {
        var names = Names(folder, downloads);
        foreach (var (name, _, _) in Online) if (!names.Contains(name)) names.Add(name);
        names.Remove(BuiltIn);
        return [.. names.OrderBy(Place).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .Select(n => new PianoChoice(n, FileOf(n, folder, downloads) is null ? $"{Online.First(o => o.Name == n).Bytes / 1e6:0} MB" : null)), new(BuiltIn, null)];
    }

    static int Place(string name) => name == Hall ? 1 : Array.IndexOf(First, name) is >= 0 and int at ? 2 * at : 2 * First.Length;

    /// <summary>Downloads one of our own pianos. It only counts once it is complete and exactly the file we published.</summary>
    /// <param name="progress">Told how much has arrived, from 0 to 1.</param>
    public static async Task Get(string name, Action<double> progress, CancellationToken stop, string? address = null, string? downloads = null)
    {
        var (_, bytes, hash) = Online.First(o => o.Name == name);
        string folder = downloads ?? Downloads, file = Path.Combine(folder, name + PackedFont.Extension), part = $"{file}.{Guid.NewGuid():N}.part";
        Directory.CreateDirectory(folder);
        foreach (string old in Directory.EnumerateFiles(folder, "*.part")) try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            using var web = new HttpClient();
            patience.CancelAfter(Patience);
            using (var answer = await web.GetAsync((address ?? Address) + name.Replace(' ', '-') + PackedFont.Extension, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false))
            {
                answer.EnsureSuccessStatusCode();
                using var from = await answer.Content.ReadAsStreamAsync(patience.Token).ConfigureAwait(false);
                using var into = File.Create(part);
                using var check = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 17];
                long done = 0;
                for (int count; (count = await from.ReadAsync(buffer, patience.Token).ConfigureAwait(false)) > 0;)
                {
                    patience.CancelAfter(Patience); // Slow is fine, silence is not.
                    if ((done += count) > bytes) break;
                    check.AppendData(buffer, 0, count);
                    await into.WriteAsync(buffer.AsMemory(0, count), patience.Token).ConfigureAwait(false);
                    progress((double)done / bytes);
                }
                if (done != bytes || Convert.ToHexStringLower(check.GetHashAndReset()) != hash) throw new InvalidDataException("The download was damaged. Try again.");
            }
            File.Move(part, file, true);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("The connection was lost. Try again."); }
        catch (HttpRequestException e) { throw new IOException("Check your internet connection and try again.", e); }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>The pianos on this PC.</summary>
    public static List<string> Names(string? folder = null, string? downloads = null)
    {
        folder ??= Folder;
        var names = new[] { folder, downloads ?? Downloads }.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d))
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".sf2" or PackedFont.Extension).Select(f => Path.GetFileNameWithoutExtension(f)!)
            .Where(n => n != BuiltIn && n != Hall).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Contains(Grand)) names.Add(Hall);
        return [.. names.OrderBy(Place).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase), BuiltIn];
    }

    public static IPiano Create(string name, string? folder = null) => name == BuiltIn ? new SynthOutput()
        : new SampledPiano(FileOf(name, folder, null) ?? "", name == Hall ? 127 : 30);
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
        if (synth is null)
        {
            Load();
            // The piano before this one and the packed file are no longer needed, and they can be hundreds of megabytes.
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        }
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
        SoundFont font;
        if (path.EndsWith(PackedFont.Extension, StringComparison.OrdinalIgnoreCase))
            using (var unpacked = PackedFont.Unpack(File.ReadAllBytes(path))) font = new(unpacked);
        else font = new(path);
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
