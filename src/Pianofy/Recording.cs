using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>A recording of a song, read with the decoders Windows has: MP3, M4A, WAV, FLAC and more, and the sound of a video.</summary>
/// <param name="Samples">One channel, <see cref="HeardKeys.Rate"/> times a second.</param>
sealed record Recording(string Name, float[] Samples)
{
    public static readonly string[] Types = [".mp3", ".m4a", ".wav", ".flac", ".wma", ".aac", ".ogg", ".opus", ".mp4", ".webm", ".mkv", ".mov"];
    public static bool Is(string path) => Types.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Longer than any song people have sheets for, and short enough to keep in memory.</summary>
    const int LongestMinutes = 30;

    public static Recording Read(string path)
    {
        try
        {
            using var file = new MediaFoundationReader(path);
            if (file.TotalTime.TotalMinutes > LongestMinutes) throw new InvalidDataException($"it is longer than {LongestMinutes} minutes.");
            return new(Path.GetFileName(path), Reduce(file.ToSampleProvider()));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("Windows can't play this kind of file.", e);
        }
    }

    static float[] Reduce(ISampleProvider sound)
    {
        var small = Reduced(sound);
        var samples = new List<float>();
        var part = new float[HeardKeys.Rate];
        for (int count; (count = small.Read(part, 0, part.Length)) > 0;) samples.AddRange(part.AsSpan(0, count));
        return [.. samples];
    }

    /// <summary>One channel with only what piano notes need.</summary>
    internal static ISampleProvider Reduced(ISampleProvider sound) => new WdlResamplingSampleProvider(new Mono(sound), HeardKeys.Rate);

    sealed class Mono(ISampleProvider from) : ISampleProvider
    {
        float[] all = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(from.WaveFormat.SampleRate, 1);
        public int Read(float[] into, int offset, int count)
        {
            int channels = from.WaveFormat.Channels;
            if (all.Length < count * channels) all = new float[count * channels];
            int read = from.Read(all, 0, count * channels) / channels;
            for (int i = 0; i < read; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++) sum += all[i * channels + c];
                into[offset + i] = sum / channels;
            }
            return read;
        }
    }

    /// <summary>How long the song itself is, without the silence before and after it.</summary>
    public double Seconds
    {
        get
        {
            const int Moment = HeardKeys.Rate / 20;
            var loud = Samples.Chunk(Moment).Select(part => Math.Sqrt(part.Average(x => (double)x * x))).ToArray();
            if (loud.Length == 0) return 0;
            // 40 dB below the loud parts is only noise, or the last bit of a fade.
            double silent = loud.Order().ElementAt((int)(0.9 * (loud.Length - 1))) / 100;
            int first = Array.FindIndex(loud, x => x > silent), last = Array.FindLastIndex(loud, x => x > silent);
            return first < 0 ? 0 : (last - first + 1) * Moment / (double)HeardKeys.Rate;
        }
    }
}

/// <summary>Listens to whatever this PC is playing, like a song in the browser. It is only kept in memory, and never saved.</summary>
sealed class Listener : IDisposable
{
    readonly WasapiLoopbackCapture sound = new();
    public IncomingSound Heard { get; }

    public Listener()
    {
        Heard = new(sound.WaveFormat);
        sound.DataAvailable += (_, e) => Heard.Add(e.Buffer, e.BytesRecorded);
        sound.StartRecording();
    }

    public void Dispose() => sound.Dispose();
}

/// <summary>Sound that is still coming in, with only what piano notes need.</summary>
sealed class IncomingSound
{
    readonly BufferedWaveProvider arrived;
    readonly ISampleProvider reduced;
    readonly float[] part = new float[HeardKeys.Rate];
    readonly List<float> samples = [];
    long lastSound = Environment.TickCount64;

    public IncomingSound(WaveFormat format)
    {
        arrived = new(format) { ReadFully = false, BufferDuration = TimeSpan.FromSeconds(10), DiscardOnBufferOverflow = true };
        reduced = Recording.Reduced(arrived.ToSampleProvider());
    }

    public void Add(byte[] bytes, int count)
    {
        arrived.AddSamples(bytes, 0, count);
        while (true)
        {
            // Asked for more than has arrived, it would fill up with silence.
            double ready = (double)arrived.BufferedBytes / arrived.WaveFormat.BlockAlign * HeardKeys.Rate / arrived.WaveFormat.SampleRate - 50;
            if (ready < 1) return;
            int read = reduced.Read(part, 0, (int)Math.Min(ready, part.Length));
            if (read == 0) return;
            if (part.AsSpan(0, read).ContainsAnyExceptInRange(-0.001f, 0.001f)) Volatile.Write(ref lastSound, Environment.TickCount64);
            lock (samples) samples.AddRange(part.AsSpan(0, read));
        }
    }

    public float[] Samples { get { lock (samples) return [.. samples]; } }
    public double Seconds { get { lock (samples) return samples.Count / (double)HeardKeys.Rate; } }
    /// <summary>Seconds since there was anything to hear.</summary>
    public double Quiet => (Environment.TickCount64 - Volatile.Read(ref lastSound)) / 1000.0;
}
