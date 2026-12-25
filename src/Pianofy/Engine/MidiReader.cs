using System.IO;

namespace Pianofy.Engine;

/// <summary>Minimal Standard MIDI File reader: notes, loudness, sustain pedal and tempo changes. Drums are left out.</summary>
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
        // An RMI file is a MIDI file with something in front.
        int head = d.AsSpan(0, Math.Min(d.Length, 256)).IndexOf("MThd"u8);
        if (head < 0 || d.Length < head + 14) throw new InvalidDataException("This is not a MIDI file.");
        int tracks = (d[head + 10] << 8) | d[head + 11], division = (d[head + 12] << 8) | d[head + 13];
        if (division == 0) throw new InvalidDataException("This MIDI file has no timing information.");

        var raw = new List<(long On, long Off, int Pitch, int Velocity)>();
        var pedals = new List<(long Tick, int Channel, bool Down)>();
        var tempos = new List<(long Tick, int Micros)>();
        int p = head + 8 + Int32(d, head + 4), read = 0;
        while (p + 8 <= d.Length)
        {
            int length = Int32(d, p + 4), start = p + 8;
            bool isTrack = d.AsSpan(p, 4).SequenceEqual("MTrk"u8);
            if (length < 0 || length > d.Length - start)
            {
                if (read >= tracks && !isTrack) break; // Something else behind the music.
                throw new InvalidDataException("This MIDI file is damaged or incomplete.");
            }
            if (isTrack)
            {
                ReadTrack(d, start, start + length, raw, tempos, pedals);
                read++;
            }
            p = start + length;
        }

        var toSeconds = Clock(division, tempos);
        var notes = raw
            .GroupBy(n => (n.On, n.Pitch))
            .Select(g => (g.Key.On, Off: g.Max(n => n.Off), g.Key.Pitch, Velocity: g.Max(n => n.Velocity)))
            .OrderBy(n => n.On).ThenBy(n => n.Pitch)
            .Select(n => new Note(toSeconds(n.On), toSeconds(n.Off) - toSeconds(n.On), n.Pitch, n.Velocity))
            .ToArray();
        if (notes.Length == 0) throw new InvalidDataException("This MIDI file has no piano notes.");

        double lead = notes[0].Start;
        for (int i = 0; i < notes.Length; i++) notes[i] = notes[i] with { Start = notes[i].Start - lead };
        return new(title, path, true, notes, notes.Max(n => n.Start + n.Length), 0)
            { Pedal = Pedal(pedals, t => toSeconds(t) - lead) };
    }

    /// <summary>One pedal for every channel: down while any of them holds it.</summary>
    static PedalMove[] Pedal(List<(long Tick, int Channel, bool Down)> pedals, Func<long, double> time)
    {
        var held = new HashSet<int>();
        var moves = new List<PedalMove>();
        foreach (var (tick, channel, down) in pedals.OrderBy(p => p.Tick))
        {
            bool was = held.Count > 0;
            if (down) held.Add(channel); else held.Remove(channel);
            if (held.Count > 0 != was) moves.Add(new(time(tick), !was));
        }
        return [.. moves];
    }

    static void ReadTrack(byte[] d, int p, int end, List<(long, long, int, int)> notes, List<(long, int)> tempos, List<(long, int, bool)> pedals)
    {
        long tick = 0;
        int last = 0;
        var open = new Dictionary<int, Queue<(long Tick, int Velocity)>>();

        int VarInt()
        {
            int v = 0, b;
            do { b = d[p++]; v = ((v << 7) | (b & 0x7F)) & 0xFFFFFFF; } while ((b & 0x80) != 0); // At most 28 bits, so it never goes back.
            return v;
        }

        while (p < end)
        {
            tick += VarInt();
            // Without a status of its own, an event is of the same kind as the last note, pedal or other channel event.
            int status = (d[p] & 0x80) != 0 ? d[p++] : last;
            if (status < 0xF0) last = status;
            if (status == 0xFF)
            {
                int type = d[p++], length = VarInt();
                if (type == 0x51 && length == 3) tempos.Add((tick, (d[p] << 16) | (d[p + 1] << 8) | d[p + 2]));
                p += length;
                if (type == 0x2F) break;
                continue;
            }
            if (status is 0xF0 or 0xF7)
            {
                int length = VarInt(); // Moves p, so this can't be added to it in one go.
                p += length;
                continue;
            }

            int kind = status & 0xF0, channel = status & 0x0F;
            if (kind is 0xC0 or 0xD0) { p++; continue; }
            int a = d[p++], b = d[p++];
            if (kind == 0xB0 && a == 64 && channel != 9) pedals.Add((tick, channel, b >= 64));
            if (channel == 9 || kind is not (0x80 or 0x90)) continue;

            int id = (channel << 8) | a;
            if (kind == 0x90 && b > 0)
            {
                if (!open.TryGetValue(id, out var starts)) open[id] = starts = new();
                starts.Enqueue((tick, b));
            }
            else if (open.TryGetValue(id, out var starts) && starts.Count > 0)
            {
                var (on, velocity) = starts.Dequeue();
                notes.Add((on, tick, a, velocity));
            }
        }
        foreach (var (id, starts) in open)
            foreach (var (on, velocity) in starts) notes.Add((on, tick, id & 0xFF, velocity));
    }

    static Func<long, double> Clock(int division, List<(long Tick, int Micros)> tempos)
    {
        if ((division & 0x8000) != 0)
        {
            double perSecond = Math.Max(1, (256 - (division >> 8)) * (division & 0xFF));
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
}
