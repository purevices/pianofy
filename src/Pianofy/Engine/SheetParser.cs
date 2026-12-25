using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pianofy.Engine;

/// <summary>Reads Virtual Piano text sheets, including the "#META {json}" header used by VP Autoplayer.</summary>
public static partial class SheetParser
{
    // How long notes and pauses are in a spaced sheet, in steps.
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
            return SheetWords.Gone;
        });
        title = found;
        return SheetWords.Tidy(text.Split('\n'));
    }

    /// <param name="spaced">
    /// False: every note, chord and | takes one slot (VP Autoplayer timing).
    /// True: follows Virtual Piano's rules, where a space, a | and an empty line each add a longer pause,
    /// and [a s d] is a quick run. The rules give no numbers, so the lengths above are our choice.
    /// </param>
    /// <remarks>Either way, {asd} plays at double speed and each - is a silent note.</remarks>
    /// <param name="bpm">The song's main tempo. A "#BPM 90" line changes tempo from there on, relative to this.</param>
    public static Song Parse(string title, string path, string text, bool spaced, double bpm = 120)
    {
        var notes = new List<Note>();
        double pos = 0, scale = 1;
        bool changes = false;
        int skipped = 0, last = 0, missing = 0;
        var unknown = new List<char>();
        bool space = false, paragraph = false, started = false;

        void Add(char c, double length)
        {
            if (PianoLayout.PitchFor(c) is int p) notes.Add(new(pos, length, p));
            else
            {
                skipped++;
                if (unknown.Count < 10 && !unknown.Contains(c)) unknown.Add(c);
            }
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

        foreach (var line in SheetWords.Without(WithoutLegend(text, out _), names: [title, Path.GetFileNameWithoutExtension(path)]).Split('\n'))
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

                var (from, end, paired) = Chord(line, i);
                if (end < 0)
                {
                    Token();
                    Add(c, fast ? scale : step);
                    pos += step;
                    continue;
                }

                if (!paired) missing++;
                string inner = line[from..end].Trim();
                i = end < line.Length && line[end] == ']' ? end : end - 1;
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
        // Let the final note or chord of a spaced sheet ring out instead of cutting off after half a step.
        if (spaced && notes.Count > 0)
        {
            double tailStart = notes[^1].Start, minTail = 1.5 * scale;
            for (int n = notes.Count - 1; n >= 0 && notes[n].Start == tailStart; n--)
            {
                double len = Math.Max(notes[n].Length, minTail);
                notes[n] = notes[n] with { Length = len };
                pos = Math.Max(pos, notes[n].Start + len);
            }
        }
        return new(title, path, false, [.. notes], pos, skipped, changes)
        {
            IsSpaced = spaced,
            MissingBrackets = missing,
            UnknownChars = unknown.Count > 0 ? string.Join(" ", unknown) : "",
        };
    }

    /// <summary>
    /// Where the notes of a chord are, if one starts here. When one of its brackets was forgotten, it is the notes that touch
    /// the other one, and not the rest of the line.
    /// </summary>
    /// <returns>An end of -1 when no chord starts here.</returns>
    static (int From, int End, bool Paired) Chord(string line, int at)
    {
        bool opened = line[at] == '[';
        if (opened && line.IndexOfAny(['[', ']'], at + 1) is >= 0 and var next && line[next] == ']') return (at + 1, next, true);
        // "as df]" is a note, then another, then a chord. Only the start of a word can start one.
        if (!opened && at > 0 && !char.IsWhiteSpace(line[at - 1]) && line[at - 1] is not (']' or '|' or '}')) return (at, -1, true);
        int from = opened ? at + 1 : at, end = from;
        while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] is not ('[' or ']' or '|' or '{' or '}' or '-')) end++;
        return opened ? (from, end, false) : (from, end < line.Length && line[end] == ']' && end > from + 1 ? end : -1, false);
    }

    // "#BPM 90", and the ways people write it: "#BPM: 90", "#bpm=90", "# Tempo 90 BPM".
    [GeneratedRegex(@"^\s*#\s*(?:bpm|tempo)\s*[:=]?\s*(\d+(?:\.\d+)?)\s*(?:bpm)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TempoText();

    static double? TempoLine(string line) =>
        TempoText().Match(line) is { Success: true } m && double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is >= 1 and <= 2000 and var bpm ? bpm : null;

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
