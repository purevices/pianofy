using System.Text.RegularExpressions;

namespace Pianofy.Engine;

/// <summary>
/// Splits text copied from a song page into the sheet and the details around it,
/// such as "LEVEL: 6 LENGTH: 0:32", which would otherwise be played as notes.
/// </summary>
public sealed partial record PastedSheet(string Sheet, string? Length, string? Bpm, string? Transposition, string? Title)
{
    [GeneratedRegex("""
        (?<![\w#"])(?:
          (?:(?:target|song)\s+)?length\s*[:=]?\s*(?<length>\d{1,2}:\d{2}(?::\d{2})?)
        | (?:tempo|bpm)\s*[:=]?\s*(?<bpm>\d{2,3})(?:\s*bpm)?
        | transpos(?:ition|e)\s*[:=]?\s*(?<transpose>[+\-\u2212]?\d{1,2})
        | (?:difficulty\s+)?level\s*[:=]?\s*\d{1,2}
        )(?!\w)
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Details();

    [GeneratedRegex(@"^\s*(difficulty|super easy|very easy|easy|beginner|intermediate|advanced|hard|expert)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Difficulty();

    [GeneratedRegex(@"target\s+length", RegexOptions.IgnoreCase)]
    private static partial Regex SongPage();
    [GeneratedRegex(@"play\s+this\s+song|note\s+labels", RegexOptions.IgnoreCase)]
    private static partial Regex PageButtons();
    [GeneratedRegex(@"\A\s*type(?:[^\S\n]*\n\s*|[^\S\n]+)[^\n]+(?:\n|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex SongType();

    /// <summary>Returns null when there are no details to take out.</summary>
    public static PastedSheet? Read(string text)
    {
        if (SheetParser.ReadMeta(text).Count > 0) return null;
        string clean = SheetParser.WithoutLegend(text, out string? title);
        bool legend = clean.Length < text.Replace("\r\n", "\n").Length;
        if (legend) text = clean;
        // A song page has its details, then the notes, then buttons and tags.
        var page = SongPage().Match(text);
        if (page.Success && PageButtons().Match(text, page.Index) is { Success: true } buttons) text = text[..buttons.Index];
        var found = Details().Matches(text);
        if (found.Count == 0) return legend ? new(Tidy(text), null, null, null, title) : null;

        string? Value(string name) => found.Select(m => m.Groups[name]).FirstOrDefault(g => g.Success)?.Value;

        // Pages put the title and details on one side of the notes. Chords and pauses show which side is the sheet.
        string before = text[..found[0].Index], after = text[(found[^1].Index + found[^1].Length)..];
        string sheet, rest = "";
        if (page.Success && after.Trim().Length > 0)
            (sheet, rest) = (before.Contains("type", StringComparison.OrdinalIgnoreCase) ? after : SongType().Replace(after, ""), before);
        else if (IsSheet(before) && !IsSheet(after)) (sheet, rest) = (before, after);
        else if (IsSheet(after) && !IsSheet(before)) (sheet, rest) = (after, before);
        else sheet = Details().Replace(text, "");

        var names = Lines(rest).Take(2).ToArray();
        return new(Tidy(sheet), Value("length"), Value("bpm"),
            Value("transpose")?.Replace('\u2212', '-'), names.Length == 0 ? title : string.Join(" - ", names));
    }

    /// <summary>Drops page words and extra blank lines, but keeps one blank line: it is a pause.</summary>
    static string Tidy(string sheet)
    {
        string text = string.Join('\n', sheet.Split('\n').Select(l => l.Trim()).Where(l => !Difficulty().IsMatch(l))).Trim();
        return Regex.Replace(text, "\n{3,}", "\n\n").Replace("\n", Environment.NewLine);
    }

    /// <summary>Tells copied notes from ordinary text, whose letters are nearly all piano keys too.</summary>
    public static bool LooksLikeSheet(string text)
    {
        string sheet = Read(text)?.Sheet ?? SheetParser.Body(text);
        var song = SheetParser.Parse("", "", sheet, false);
        if (song.Notes.Length < 16 || song.Skipped * 20 > song.Notes.Length) return false;
        var words = sheet.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return sheet.Count(c => c == '[') >= 3 || words.Average(w => w.Length) < 2.5;
    }

    static bool IsSheet(string text) => text.Contains('[') || text.Contains('|');
    static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !Difficulty().IsMatch(l));
}
