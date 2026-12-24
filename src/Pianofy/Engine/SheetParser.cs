using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pianofy.Engine;

/// <summary>Reads Virtual Piano text sheets, including the "#META {json}" header used by VP Autoplayer.</summary>
public static partial class SheetParser
{
    /// <param name="spaced">
    /// False: every note, chord and | takes one slot (VP Autoplayer timing).
    /// True: follows Virtual Piano's rules, where a space, a | and an empty line each add a longer pause,
    /// and [a s d] is a quick run. The rules give no numbers, so the pause lengths below are our choice.
    /// </param>
    /// <remarks>Either way, {asd} plays at double speed and each - is a silent note.</remarks>
    /// <param name="bpm">The song's main tempo. A "#BPM 90" line changes tempo from there on, relative to this.</param>
    const double Touching = 0.5, Space = 0.5, Bar = 1, Paragraph = 2, Run = 0.25;

    // The key some sites print above a sheet: "How to Play Lover Girl:", "[abc] = Play simultaneously (Chord)".
    // Its letters would be played. No sheet uses "=" for anything else.
    [GeneratedRegex("""
          how\s+to\s+play\b[^\S\n]*(?<title>[^\n:]*):
        | ^[^\S\n]*how\s+to\s+play\b[^\S\n]*(?<title>[^\n:]*)$
        | (?:\[abc\]|\{abc\}|\babc\b|-+(?:\s*/\s*-+)*|\|)\s*=\s*(?:play\s+(?:in\s+sequence|simultaneously|(?:a\s+)?fast\s+sequence)|(?:long\s+|short\s+)?pause)(?:\s*\(\w+\))?
        | ^[^\S\n]*[^\s=\#][^\n=]{0,20}=[^\S\n]*[a-z][^\n]*$
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.Multiline)]
    private static partial Regex Legend();

    /// <summary>Takes out the explanation of the symbols, and returns the song title if it named one.</summary>
    public static string WithoutLegend(string text, out string? title)
    {
        string? found = null;
        text = Legend().Replace(text.Replace("\r\n", "\n"), m =>
        {
            if (m.Groups["title"].Value.Trim() is { Length: > 0 } t) found ??= t;
            return "";
        });
        title = found;
        return text;
    }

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

        foreach (var line in WithoutLegend(text, out _).Split('\n'))
        {
            if (line.TrimStart().StartsWith('#'))
            {
                if (TempoLine(line) is double tempo) { scale = bpm / tempo; changes = true; }
                continue;
            }
            space = true;
            if (string.IsNullOrWhiteSpace(line)) paragraph = true;
            bool fast = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '{') { fast = line.IndexOf('}', i) > 0; continue; }
                if (c == '}') { fast = false; continue; }
                if (char.IsWhiteSpace(c)) { if (!fast) space = true; continue; }
                double step = scale * (spaced ? Touching : 1) * (fast ? 0.5 : 1);
                // Word processors turn -- into one long dash.
                if (c is '-' or '\u2013' or '\u2014') { Token(); pos += c == '\u2014' ? 2 * step : step; continue; }
                if (c == ']') continue;
                if (c == '|') { Token(); pos += Bar * scale; continue; }

                if (c != '[')
                {
                    Token();
                    Add(c, fast ? scale : step);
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
                    foreach (char n in inner.Where(n => !char.IsWhiteSpace(n)).Distinct()) Add(n, fast ? scale : step);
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
