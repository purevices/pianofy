using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pianofy.Engine;

/// <summary>Reads Virtual Piano text sheets, including the "#META {json}" header used by VP Autoplayer.</summary>
public static class SheetParser
{
    /// <param name="spaced">
    /// False: every note, chord and | takes one slot (VP Autoplayer timing).
    /// True: follows Virtual Piano's rules, where a space, a | and an empty line each add a longer pause,
    /// and [a s d] is a quick run. The rules give no numbers, so the pause lengths below are our choice.
    /// </param>
    /// <param name="bpm">The song's main tempo. A "#BPM 90" line changes tempo from there on, relative to this.</param>
    const double Touching = 0.5, Space = 0.5, Bar = 1, Paragraph = 2, Run = 0.25;

    public static Song Parse(string title, string path, string text, bool spaced, double bpm = 120)
    {
        var notes = new List<Note>();
        double pos = 0, scale = 1;
        bool changes = false;
        int skipped = 0, last = 0;
        bool space = false, paragraph = false, started = false;

        void Add(char c, double length)
        {
            if (PianoLayout.PitchFor(c) is int p) notes.Add(new(pos, length, p));
            else skipped++;
        }

        // Adds the pause owed since the previous token, and lets the notes before it ring through a space.
        void Token()
        {
            if (spaced && started && space)
            {
                for (int n = last; n < notes.Count; n++) notes[n] = notes[n] with { Length = notes[n].Length + Space * scale };
                pos += (Space + (paragraph ? Paragraph : 0)) * scale;
            }
            last = notes.Count;
            started = true;
            space = paragraph = false;
        }

        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith('#'))
            {
                if (TempoLine(line) is double tempo) { scale = bpm / tempo; changes = true; }
                continue;
            }
            space = true;
            if (string.IsNullOrWhiteSpace(line)) paragraph = true;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (char.IsWhiteSpace(c)) { space = true; continue; }
                if (c == ']') continue;
                if (c == '|') { Token(); pos += Bar * scale; continue; }

                if (c != '[')
                {
                    Token();
                    double step = scale * (spaced ? Touching : 1);
                    Add(c, step);
                    pos += step;
                    continue;
                }

                int end = line.IndexOf(']', i);
                if (end < 0) end = line.Length;
                string inner = line[(i + 1)..end].Trim();
                i = end;
                if (inner.Length == 0) continue;
                Token();

                if (spaced && inner.Any(char.IsWhiteSpace))
                {
                    foreach (char n in inner.Where(n => !char.IsWhiteSpace(n))) { Add(n, scale); pos += Run * scale; }
                }
                else
                {
                    double step = scale * (spaced ? Touching : 1);
                    foreach (char n in inner.Where(n => !char.IsWhiteSpace(n)).Distinct()) Add(n, step);
                    pos += step;
                }
            }
        }
        return new(title, path, false, [.. notes], pos, skipped, changes);
    }

    static double? TempoLine(string line)
    {
        string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && parts[0].Equals("#BPM", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double bpm)
            && bpm is >= 1 and <= 2000 ? bpm : null;
    }

    public static JsonObject ReadMeta(string text)
    {
        var (start, length) = FindMeta(text);
        if (start < 0) return [];
        try
        {
            string json = text.Substring(start, length).Trim()["#META".Length..];
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException) { return []; }
    }

    public static string Body(string text)
    {
        var (start, length) = FindMeta(text);
        return start < 0 ? text : text.Remove(start, length).TrimStart('\r', '\n');
    }

    public static string WithMeta(string body, JsonObject meta) =>
        "#META " + meta.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
        + Environment.NewLine + body;

    static (int Start, int Length) FindMeta(string text)
    {
        int start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        if (string.CompareOrdinal(text, start, "#META", 0, 5) != 0) return (-1, 0);
        int end = text.IndexOf('\n', start);
        return (start, (end < 0 ? text.Length : end) - start);
    }
}
