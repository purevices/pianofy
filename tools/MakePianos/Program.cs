// Turns piano recordings into the SF2 files Pianofy plays. Needs ffmpeg.
//   dotnet run --project tools/MakePianos -- <salamander|soft|upright|electric> <unpacked folder> <output.sf2>
//   dotnet run --project tools/MakePianos -- pack <input.sf2> <output.piano>
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

if (args[0] == "pack")
{
    // The small file that Pianofy ships or downloads. Unpacking it here proves that nothing was lost.
    byte[] whole = File.ReadAllBytes(args[1]), small = Pianofy.Engine.PackedFont.Pack(whole);
    using var back = new MemoryStream();
    Pianofy.Engine.PackedFont.Unpack(small).CopyTo(back);
    if (!back.ToArray().AsSpan().SequenceEqual(whole)) throw new InvalidDataException("Packing lost something.");
    File.WriteAllBytes(args[2], small);
    Console.WriteLine($"{whole.Length / 1e6:0.0} MB to {small.Length / 1e6:0.0} MB");
    return;
}

const int Low = 36, High = 96; // Pianofy's 61 keys.
var (kind, folder, output) = (args[0], args[1], args[2]);
var zones = new List<Zone>();

if (kind == "salamander")
{
    // The project tuned and levelled each key by hand, so its map is followed key by key.
    int[] layers = [3, 6, 9, 11, 14], tops = [44, 60, 75, 95, 127];
    string map = Directory.GetFiles(Path.Combine(folder, "sfz_minimum"), "*flat*.sfz").Single();
    double tune = 0;
    foreach (string line in File.ReadLines(map))
    {
        if (line.StartsWith("<group>")) tune = Number(line, "tune");
        var m = Regex.Match(line, @"^<region> sample=\.\.\\(\S+v(\d\d)\.flac)");
        int layer = m.Success ? Array.IndexOf(layers, int.Parse(m.Groups[2].Value)) : -1, key = (int)Number(line, "lokey");
        if (layer < 0 || key is < Low or > High) continue;
        zones.Add(new(Path.Combine(folder, m.Groups[1].Value.Replace('\\', '/')), layer, key, key,
            layer == 0 ? 1 : tops[layer - 1] + 1, tops[layer], (int)Number(line, "pitch_keycenter"), tune, Number(line, "volume")));
    }
}
else if (kind == "soft") Mapped(Path.Combine(folder, "UC", "B"), @"_(?<note>[A-G]#?)(?<octave>-?\d)_vl(?<layer>\d)\.flac$", [63, 127]);
else if (kind == "upright") Mapped(folder, @"Player_vl(?<layer>\d)_rr1_(?<note>[A-G]#?)(?<octave>-?\d)\.wav$", [78, 127]);
else if (kind == "electric") Mapped(Path.Combine(folder, "jRhodes3d-st"), @"A_(?<midi>\d{3})__.*_(?<layer>\d)-ST\.flac$", [42, 72, 94, 112, 127], reversed: true);
else throw new ArgumentException("Unknown piano: " + kind);

// Spreads recordings over the keys nearest to them.
void Mapped(string dir, string pattern, int[] tops, bool reversed = false)
{
    var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => (File: f, M: Regex.Match(f, pattern))).Where(f => f.M.Success)
        .Select(f =>
        {
            int layer = int.Parse(f.M.Groups["layer"].Value) - 1;
            int root = f.M.Groups["midi"].Success ? int.Parse(f.M.Groups["midi"].Value)
                : Array.IndexOf(["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"], f.M.Groups["note"].Value) + 12 * (int.Parse(f.M.Groups["octave"].Value) + 2);
            return (f.File, Layer: reversed ? tops.Length - 1 - layer : layer, Root: root);
        }).ToArray();
    // Some layers skip some notes, so every key picks from the layers its nearest note has.
    int[] roots = [.. files.Select(f => f.Root).Distinct().Order()];
    foreach (int root in roots)
    {
        int at = Array.IndexOf(roots, root);
        int lo = at == 0 ? 0 : (roots[at - 1] + root) / 2 + 1, hi = at == roots.Length - 1 ? 127 : (root + roots[at + 1]) / 2;
        if (hi < Low || lo > High) continue;
        var have = files.Where(f => f.Root == root).OrderBy(f => f.Layer).ToArray();
        for (int i = 0; i < have.Length; i++)
            zones.Add(new(have[i].File, have[i].Layer, Math.Max(lo, Low), Math.Min(hi, High), i == 0 ? 1 : tops[have[i - 1].Layer] + 1,
                i == have.Length - 1 ? 127 : tops[have[i].Layer], root, 0, 0));
    }
}

static double Number(string line, string name) =>
    Regex.Match(line, name + @"=([-+]?[\d.]+)") is { Success: true } m ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

if (zones.Count == 0) throw new InvalidOperationException("No recordings found in " + folder);

// ---- recordings ----
var sounds = zones.Select(z => z.File).Distinct().AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Max(2, Environment.ProcessorCount / 2))
    .Select(f => Sound.Read(f, zones.First(z => z.File == f))).ToArray();
// Each layer is brought to the same level, keeping its own balance between keys: how loud a note is comes from
// its velocity, so the layers only change the tone and there is no jump between them.
var level = sounds.GroupBy(s => s.Layer).ToDictionary(g => g.Key, g => g.Select(s => s.Level).Order().ElementAt(g.Count() / 2));
foreach (var s in sounds) s.Gain = 1 / level[s.Layer];
// Players never hit every key equally hard. Outliers are moved onto the average of the keys around them.
// Salamander's makers already did this.
if (kind != "salamander")
{
    var balance = sounds.Select(s => (s.Root, Db: 20 * Math.Log10(s.Level * s.Gain))).ToArray();
    foreach (var s in sounds)
    {
        var near = balance.Where(b => Math.Abs(b.Root - s.Root) <= 7).Select(b => (b.Db, Weight: 8.0 - Math.Abs(b.Root - s.Root))).ToArray();
        s.Gain = Math.Pow(10, near.Sum(n => n.Db * n.Weight) / near.Sum(n => n.Weight) / 20) / s.Level;
    }
}
double loudest = sounds.Max(s => s.Peak * s.Gain);
foreach (var s in sounds) s.Gain *= 0.89 / loudest;
double most = zones.Max(z => z.Volume);

// ---- SF2 ----
string title = Path.GetFileNameWithoutExtension(output);
var pcm = new MemoryStream();
var shdr = new Records();
foreach (var s in sounds)
{
    s.Index = shdr.Count;
    for (int side = 0; side < 2; side++)
    {
        uint start = (uint)(pcm.Length / 2);
        var bytes = new byte[(s.Frames + 46) * 2]; // The format asks for 46 silent samples after each sound.
        for (int i = 0; i < s.Frames; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), (short)Math.Clamp(Math.Round(s.Data[i * 2 + side] * s.Gain * 32767), -32768, 32767));
        pcm.Write(bytes);
        shdr.Add(w => { Name(w, $"{Path.GetFileNameWithoutExtension(s.File)[^Math.Min(17, Path.GetFileNameWithoutExtension(s.File).Length)..]}{"LR"[side]}");
            w.Write(start); w.Write(start + (uint)s.Frames); w.Write(start); w.Write(start + (uint)s.Frames); w.Write((uint)Sound.Rate);
            w.Write((byte)s.Root); w.Write((sbyte)0); w.Write((ushort)(s.Index + 1 - side)); w.Write((ushort)(side == 0 ? 4 : 2)); });
    }
}
shdr.Add(w => { Name(w, "EOS"); w.Write(new byte[26]); });

Records ibag = new(), igen = new(), phdr = new(), pbag = new(), pgen = new(), inst = new();
void Gen(int op, int value) => igen.Add(w => { w.Write((ushort)op); w.Write((ushort)(short)value); });
foreach (var z in zones.OrderBy(z => z.LowKey).ThenBy(z => z.LowVelocity))
    for (int side = 0; side < 2; side++)
    {
        int first = igen.Count;
        ibag.Add(w => { w.Write((ushort)first); w.Write((ushort)0); });
        Gen(43, z.LowKey | z.HighKey << 8);
        Gen(44, z.LowVelocity | z.HighVelocity << 8);
        Gen(17, side == 0 ? -500 : 500);
        // Dampers: slower on the thick bass strings, and none at all on the top keys.
        double release = z.LowKey >= 90 ? 4 : 0.75 - 0.35 * (z.LowKey - Low) / (High - Low);
        Gen(38, (int)Math.Round(1200 * Math.Log2(release)));
        if (most - z.Volume > 0.01) Gen(48, (int)Math.Round((most - z.Volume) * 10 / 0.4)); // Players apply 0.4 of this.
        if (z.Tune != 0) Gen(52, (int)Math.Round(z.Tune));
        Gen(58, z.Root);
        Gen(53, sounds.First(s => s.File == z.File).Index + side);
    }
int zoneCount = ibag.Count, genCount = igen.Count;
ibag.Add(w => { w.Write((ushort)genCount); w.Write((ushort)0); });
Gen(0, 0);
inst.Add(w => { Name(w, title); w.Write((ushort)0); });
inst.Add(w => { Name(w, "EOI"); w.Write((ushort)zoneCount); });
pgen.Add(w => { w.Write((ushort)41); w.Write((ushort)0); });
pgen.Add(w => w.Write(0));
pbag.Add(w => w.Write(0));
pbag.Add(w => { w.Write((ushort)1); w.Write((ushort)0); });
phdr.Add(w => { Name(w, title); w.Write(new byte[6]); w.Write(new byte[12]); });
phdr.Add(w => { Name(w, "EOP"); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)1); w.Write(new byte[12]); });
Records Empty() { var r = new Records(); r.Add(w => w.Write(new byte[10])); return r; }

byte[] info = List("INFO", ("ifil", [2, 0, 1, 0]), ("isng", Text("EMU8000")), ("INAM", Text(title)),
    ("ICMT", Text("Converted for Pianofy: trimmed, levelled, some layers left out. See CREDITS.txt.")));
byte[] pdta = List("pdta", ("phdr", phdr.Bytes), ("pbag", pbag.Bytes), ("pmod", Empty().Bytes), ("pgen", pgen.Bytes),
    ("inst", inst.Bytes), ("ibag", ibag.Bytes), ("imod", Empty().Bytes), ("igen", igen.Bytes), ("shdr", shdr.Bytes));
using (var file = new BinaryWriter(File.Create(output)))
{
    uint sound = (uint)pcm.Length;
    file.Write("RIFF"u8); file.Write((uint)(4 + info.Length + 20 + sound + pdta.Length)); file.Write("sfbk"u8);
    file.Write(info);
    file.Write("LIST"u8); file.Write(12 + sound); file.Write("sdta"u8); file.Write("smpl"u8); file.Write(sound);
    file.Flush();
    pcm.Position = 0; pcm.CopyTo(file.BaseStream);
    file.Write(pdta);
}
Console.WriteLine($"{title}: {sounds.Length} recordings, {zones.Count} zones, {new FileInfo(output).Length >> 20} MB. Layer levels before evening: "
    + string.Join(", ", level.OrderBy(l => l.Key).Select(l => $"{20 * Math.Log10(l.Value):0.0} dB")));

static byte[] Text(string s) { var b = Encoding.ASCII.GetBytes(s + "\0"); return b.Length % 2 == 0 ? b : [.. b, 0]; }
static void Name(BinaryWriter w, string s) { var b = new byte[20]; Encoding.ASCII.GetBytes(s[..Math.Min(19, s.Length)]).CopyTo(b, 0); w.Write(b); }
static byte[] List(string type, params (string Id, byte[] Data)[] parts)
{
    var m = new MemoryStream();
    var w = new BinaryWriter(m);
    w.Write("LIST"u8); w.Write(4 + parts.Sum(p => 8 + p.Data.Length)); w.Write(Encoding.ASCII.GetBytes(type));
    foreach (var (id, data) in parts) { w.Write(Encoding.ASCII.GetBytes(id)); w.Write(data.Length); w.Write(data); }
    return m.ToArray();
}

record Zone(string File, int Layer, int LowKey, int HighKey, int LowVelocity, int HighVelocity, int Root, double Tune, double Volume);

sealed class Records
{
    readonly MemoryStream stream = new();
    public int Count { get; private set; }
    public byte[] Bytes => stream.ToArray();
    public void Add(Action<BinaryWriter> write) { using var w = new BinaryWriter(stream, Encoding.ASCII, true); write(w); Count++; }
}

sealed class Sound
{
    public const int Rate = 44100;
    public required string File;
    public required float[] Data;
    public int Frames, Layer, Root, Index;
    public double Peak, Level, Gain;

    public static Sound Read(string file, Zone zone)
    {
        var start = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string a in new[] { "-v", "error", "-i", file, "-f", "f32le", "-ac", "2", "-ar", Rate.ToString(), "-" }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var raw = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(raw);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidDataException("ffmpeg couldn't read " + file);
        var all = new float[raw.Length / 4];
        Buffer.BlockCopy(raw.ToArray(), 0, all, 0, all.Length * 4);

        // Cut the wait before the hammer lands, so every note answers at the same moment.
        float peak = all.Max(Math.Abs);
        int from = Math.Max(0, Array.FindIndex(all, x => Math.Abs(x) > peak * 0.1f) / 2 - Rate / 250);
        // Cut the end once it is too quiet to hear, after 16 seconds at most.
        int to = all.Length / 2, step = Rate / 10;
        while (to - step > from + Rate && Loud(all, to - step, step) < peak * 0.0006) to -= step;
        int frames = Math.Min(to - from, 16 * Rate);
        var data = all[(from * 2)..((from + frames) * 2)];
        int fadeIn = Rate / 1000, fadeOut = Math.Min(Rate, frames / 4);
        for (int i = 0; i < frames; i++)
        {
            float g = Math.Min(1f, Math.Min((i + 1f) / fadeIn, (frames - i) / (float)fadeOut));
            data[i * 2] *= g;
            data[i * 2 + 1] *= g;
        }
        return new() { File = file, Data = data, Frames = frames, Layer = zone.Layer, Root = zone.Root, Peak = peak, Level = Loud(data, 0, Math.Min(frames, Rate / 2)) };
    }

    static double Loud(float[] d, int from, int frames)
    {
        double sum = 0;
        for (int i = from * 2; i < (from + frames) * 2; i++) sum += d[i] * d[i];
        return Math.Sqrt(sum / (frames * 2));
    }
}
