using System.IO;

namespace Pianofy.Engine;

/// <summary>Minimal Standard MIDI File reader: notes and tempo changes only. Drums are left out.</summary>
public static class MidiReader
{
    public static Song Read(string title, string path, byte[] data)
    {
        try { return Parse(title, path, data); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("This MIDI file is damaged or incomplete.", e);
        }
    }

    static Song Parse(string title, string path, byte[] d)
    {
        if (d.Length < 14 || !Tag(d, 0, "MThd")) throw new InvalidDataException("This is not a MIDI file.");
        int division = (d[12] << 8) | d[13];
        if (division == 0) throw new InvalidDataException("This MIDI file has no timing information.");

        var raw = new List<(long On, long Off, int Pitch)>();
        var tempos = new List<(long Tick, int Micros)>();
        int p = 8 + Int32(d, 4);
        while (p + 8 <= d.Length)
        {
            int length = Int32(d, p + 4), start = p + 8;
            if (length < 0 || start + length > d.Length) throw new InvalidDataException("This MIDI file is damaged or incomplete.");
            if (Tag(d, p, "MTrk")) ReadTrack(d, start, start + length, raw, tempos);
            p = start + length;
        }

        var toSeconds = Clock(division, tempos);
        var notes = raw
            .GroupBy(n => (n.On, n.Pitch))
            .Select(g => (g.Key.On, Off: g.Max(n => n.Off), g.Key.Pitch))
            .OrderBy(n => n.On).ThenBy(n => n.Pitch)
            .Select(n => new Note(toSeconds(n.On), toSeconds(n.Off) - toSeconds(n.On), n.Pitch))
            .ToArray();
        if (notes.Length == 0) throw new InvalidDataException("This MIDI file has no piano notes.");

        double lead = notes[0].Start;
        for (int i = 0; i < notes.Length; i++) notes[i] = notes[i] with { Start = notes[i].Start - lead };
        return new(title, path, true, notes, notes.Max(n => n.Start + n.Length), 0);
    }

    static void ReadTrack(byte[] d, int p, int end, List<(long, long, int)> notes, List<(long, int)> tempos)
    {
        long tick = 0;
        int status = 0;
        var open = new Dictionary<int, Queue<long>>();

        int VarInt()
        {
            int v = 0, b;
            do { b = d[p++]; v = (v << 7) | (b & 0x7F); } while ((b & 0x80) != 0);
            return v;
        }

        while (p < end)
        {
            tick += VarInt();
            if ((d[p] & 0x80) != 0) status = d[p++];
            if (status == 0xFF)
            {
                int type = d[p++], length = VarInt();
                if (type == 0x51 && length == 3) tempos.Add((tick, (d[p] << 16) | (d[p + 1] << 8) | d[p + 2]));
                p += length;
                if (type == 0x2F) break;
                continue;
            }
            if (status is 0xF0 or 0xF7) { p += VarInt(); continue; }

            int kind = status & 0xF0, channel = status & 0x0F;
            if (kind is 0xC0 or 0xD0) { p++; continue; }
            int a = d[p++], b = d[p++];
            if (channel == 9 || kind is not (0x80 or 0x90)) continue;

            int id = (channel << 8) | a;
            if (kind == 0x90 && b > 0)
            {
                if (!open.TryGetValue(id, out var starts)) open[id] = starts = new();
                starts.Enqueue(tick);
            }
            else if (open.TryGetValue(id, out var starts) && starts.Count > 0)
                notes.Add((starts.Dequeue(), tick, a));
        }
        foreach (var (id, starts) in open)
            foreach (long on in starts) notes.Add((on, tick, id & 0xFF));
    }

    static Func<long, double> Clock(int division, List<(long Tick, int Micros)> tempos)
    {
        if ((division & 0x8000) != 0)
        {
            double perSecond = (256 - (division >> 8)) * (division & 0xFF);
            return t => t / perSecond;
        }
        var map = new List<(long Tick, double Seconds, double PerTick)> { (0, 0, 0.5 / division) };
        foreach (var (tick, micros) in tempos.OrderBy(t => t.Tick))
        {
            var last = map[^1];
            map.Add((tick, last.Seconds + (tick - last.Tick) * last.PerTick, micros / 1e6 / division));
        }
        return t =>
        {
            int lo = 0, hi = map.Count - 1;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (map[mid].Tick <= t) lo = mid; else hi = mid - 1; }
            return map[lo].Seconds + (t - map[lo].Tick) * map[lo].PerTick;
        };
    }

    static int Int32(byte[] d, int p) => (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];
    static bool Tag(byte[] d, int p, string tag) => tag.Select((c, i) => d[p + i] == c).All(x => x);
}
