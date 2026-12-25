using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using Pianofy.Engine;

namespace Pianofy.Tests;

public class PianoTests
{
    /// <summary>The outside of a SoundFont, with these recordings in it.</summary>
    static byte[] Font(short[] samples)
    {
        using var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write("RIFF"u8); w.Write(0); w.Write("sfbk"u8);
        w.Write("LIST"u8); w.Write(16); w.Write("INFO"u8); w.Write("INAM"u8); w.Write(4); w.Write("abc\0"u8);
        w.Write("LIST"u8); w.Write(12 + samples.Length * 2); w.Write("sdta"u8); w.Write("smpl"u8); w.Write(samples.Length * 2);
        w.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        w.Write("LIST"u8); w.Write(4); w.Write("pdta"u8);
        return file.ToArray();
    }

    static byte[] Unpack(byte[] packed)
    {
        using var back = new MemoryStream();
        PackedFont.Unpack(packed).CopyTo(back);
        return back.ToArray();
    }

    static short[] Make(string kind, int count)
    {
        var random = new Random(1);
        return [.. Enumerable.Range(0, count).Select(i => (short)(kind switch
        {
            "silence" => 0,
            "noise" => random.Next(-32768, 32768),
            "edges" => i / 3 % 2 == 0 ? 32767 : -32768,
            "clicks" => i % 5000 == 77 ? -32768 : 0,
            _ => 20000 * Math.Exp(-i / 40000.0) * Math.Sin(i * 0.05) + random.Next(-3, 4),
        }))];
    }

    [Theory]
    [InlineData("tone", 300_000), InlineData("tone", 65_536), InlineData("tone", 1), InlineData("tone", 4_100), InlineData("tone", 0)]
    [InlineData("noise", 70_001), InlineData("edges", 70_000), InlineData("clicks", 70_000), InlineData("silence", 70_000)]
    [InlineData("tone", 64 * 65_536 + 5)]
    public void Packing_keeps_every_bit(string kind, int count)
    {
        var font = Font(Make(kind, count));
        Assert.Equal(font, Unpack(PackedFont.Pack(font)));
    }

    /// <summary>The smallest SoundFont that makes a sound: one looped wave on every key.</summary>
    static byte[] Playable()
    {
        var wave = Make("tone", 64 * 65_536 * 2 + 5); // Unpacked in more than one piece.
        var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        void Chunk(string id, byte[] data) { w.Write(System.Text.Encoding.ASCII.GetBytes(id)); w.Write(data.Length); w.Write(data); }
        static byte[] Bytes(Action<BinaryWriter> fill) { var m = new MemoryStream(); var b = new BinaryWriter(m); fill(b); b.Flush(); return m.ToArray(); }
        static byte[] Name(string n) => [.. System.Text.Encoding.ASCII.GetBytes(n.PadRight(20, '\0'))];
        static byte[] List(string kind, params (string Id, byte[] Data)[] chunks) => Bytes(b =>
        {
            b.Write(System.Text.Encoding.ASCII.GetBytes(kind));
            foreach (var (id, data) in chunks) { b.Write(System.Text.Encoding.ASCII.GetBytes(id)); b.Write(data.Length); b.Write(data); }
        });
        var info = List("INFO", ("ifil", [2, 0, 1, 0]), ("isng", "EMU8000\0"u8.ToArray()), ("INAM", "Test\0\0"u8.ToArray()));
        var data = List("sdta", ("smpl", MemoryMarshal.AsBytes(wave.AsSpan()).ToArray()));
        var setup = List("pdta",
            ("phdr", Bytes(b => { foreach (ushort bag in (ushort[])[0, 1]) { b.Write(Name("P")); b.Write((ushort)0); b.Write((ushort)0); b.Write(bag); b.Write(new byte[12]); } })),
            ("pbag", Bytes(b => { foreach (ushort g in (ushort[])[0, 1]) { b.Write(g); b.Write((ushort)0); } })), ("pmod", new byte[10]),
            ("pgen", Bytes(b => { b.Write((ushort)41); b.Write((ushort)0); b.Write(0); })),
            ("inst", Bytes(b => { foreach (ushort bag in (ushort[])[0, 1]) { b.Write(Name("I")); b.Write(bag); } })),
            ("ibag", Bytes(b => { foreach (ushort g in (ushort[])[0, 1]) { b.Write(g); b.Write((ushort)0); } })), ("imod", new byte[10]),
            ("igen", Bytes(b => { b.Write((ushort)53); b.Write((ushort)0); b.Write(0); })),
            ("shdr", Bytes(b =>
            {
                b.Write(Name("S")); foreach (int x in (int[])[0, wave.Length - 50, 100, wave.Length - 100, 44100]) b.Write(x); b.Write((byte)60); b.Write((byte)0); b.Write((ushort)0); b.Write((ushort)1);
                b.Write(Name("EOS")); b.Write(new byte[26]);
            })));
        w.Write("RIFF"u8); w.Write(4 + 24 + info.Length + data.Length + setup.Length); w.Write("sfbk"u8);
        Chunk("LIST", info); Chunk("LIST", data); Chunk("LIST", setup);
        return file.ToArray();
    }

    [Fact]
    public void A_packed_piano_sounds_exactly_like_the_unpacked_one()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var font = Playable();
            File.WriteAllBytes(Path.Combine(dir, "a.sf2"), font);
            File.WriteAllBytes(Path.Combine(dir, "a.piano"), PackedFont.Pack(font));
            Assert.Equal(font, Unpack(PackedFont.Pack(font)));
            float[] Play(string file)
            {
                using var piano = new SampledPiano(Path.Combine(dir, file), 30);
                piano.Load();
                piano.Press([60, 64], [80, 90]);
                var heard = new float[44100];
                piano.Read(heard, 0, heard.Length);
                return heard;
            }
            var plain = Play("a.sf2");
            Assert.Contains(plain, x => Math.Abs(x) > 0.01);
            Assert.Equal(plain, Play("a.piano"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Packing_saves_more_than_half()
    {
        var font = Font(Make("tone", 300_000));
        Assert.InRange(PackedFont.Pack(font).Length, 1, font.Length / 2);
    }

    [Fact]
    public void A_damaged_piano_says_so_or_still_unpacks_to_something()
    {
        var packed = PackedFont.Pack(Font(Make("tone", 100_000)));
        Assert.Throws<InvalidDataException>(() => Unpack([]));
        Assert.Throws<InvalidDataException>(() => Unpack(packed[..^100]));
        Assert.Throws<InvalidDataException>(() => Unpack([.. "RIFF"u8, .. packed[4..]]));
        var random = new Random(2);
        for (int i = 0; i < 300; i++)
        {
            var bad = (byte[])packed.Clone();
            bad[random.Next(i < 100 ? 60 : bad.Length)] ^= (byte)random.Next(1, 256);
            try { Unpack(bad); } catch (InvalidDataException) { }
        }
    }

    [Fact]
    public void Pianos_that_are_not_here_show_their_size()
    {
        string dir = Directory.CreateTempSubdirectory().FullName, downloads = Path.Combine(dir, "got");
        try
        {
            Directory.CreateDirectory(downloads);
            File.WriteAllText(Path.Combine(dir, "Grand piano.piano"), "");
            File.WriteAllText(Path.Combine(dir, "Upright piano.sf2"), "");
            File.WriteAllText(Path.Combine(dir, "Mine.sf2"), "");
            File.WriteAllText(Path.Combine(downloads, "Soft piano.piano"), "");
            File.WriteAllText(Path.Combine(downloads, "Electric piano.piano.part"), "");
            var choices = Pianos.Choices(dir, downloads);
            Assert.Equal(["Grand piano", "Grand piano in a concert hall", "Soft piano", "Upright piano", "Electric piano",
                "Classic grand piano", "Honky-tonk piano", "Living room piano", "Mine", Pianos.BuiltIn], choices.Select(c => c.Name));
            Assert.Equal(["Electric piano 29 MB", "Classic grand piano 26 MB", "Honky-tonk piano 4 MB", "Living room piano 9 MB"],
                choices.Where(c => c.Size is not null).Select(c => $"{c.Name} {c.Size}"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(200, 4_463_995)] // The right size, but not our file.
    [InlineData(200, 10), InlineData(200, 5_000_000), InlineData(404, 0)]
    public async Task A_bad_download_leaves_nothing_behind(int code, int size)
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        var random = Random.Shared.Next(20000, 60000);
        using var server = new HttpListener();
        server.Prefixes.Add($"http://localhost:{random}/");
        server.Start();
        string? asked = null;
        var serving = Task.Run(async () =>
        {
            var call = await server.GetContextAsync();
            asked = call.Request.Url!.AbsolutePath;
            call.Response.StatusCode = code;
            try { await call.Response.OutputStream.WriteAsync(new byte[size]); call.Response.Close(); } catch (HttpListenerException) { }
        });
        try
        {
            var error = await Record.ExceptionAsync(() => Pianos.Get("Honky-tonk piano", _ => { }, default, $"http://localhost:{random}/", dir));
            Assert.True(error is IOException or InvalidDataException, error?.ToString());
            Assert.Equal("/Honky-tonk-piano.piano", asked);
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { server.Stop(); Directory.Delete(dir, true); }
        await serving;
    }
}
