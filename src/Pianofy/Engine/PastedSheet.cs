using System.Text.RegularExpressions;

namespace Pianofy.Engine;

/// <summary>
/// Splits text copied from a song page into the sheet and the details around it,
/// such as "LEVEL: 6 LENGTH: 0:32", which would otherwise be played as notes.
/// </summary>
public sealed partial record PastedSheet(string Sheet, string? Length, string? Bpm, string? Transposition, string? Title)
{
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
        string all = text.Replace("\r\n", "\n");
        text = SheetParser.WithoutLegend(all, out string? title);
        // A song page has its details, then the notes, then buttons and tags.
        var page = SongPage().Match(text);
        if (page.Success && PageButtons().Match(text, page.Index) is { Success: true } buttons) text = text[..buttons.Index];
        title ??= SheetWords.Name(text);
        var found = SheetWords.Details().Matches(text);
        string? Value(string name) => found.Select(m => m.Groups[name]).FirstOrDefault(g => g.Success)?.Value;

        string sheet = text, rest = "";
        if (found.Count > 0)
        {
            // Pages put the title and details on one side of the notes. Chords and pauses show which side is the sheet.
            string before = text[..found[0].Index], after = text[(found[^1].Index + found[^1].Length)..];
            if (page.Success && after.Trim().Length > 0)
                (sheet, rest) = (before.Contains("type", StringComparison.OrdinalIgnoreCase) ? after : SongType().Replace(after, ""), before);
            else if (IsSheet(before) && !IsSheet(after)) (sheet, rest) = (before, after);
            else if (IsSheet(after) && !IsSheet(before)) (sheet, rest) = (after, before);
        }
        // Section names stay in, to find your way around. They are not played.
        sheet = SheetWords.Without(sheet, sections: false);
        var names = Lines(SheetWords.Without(rest)).Take(2).ToList();
        while (names.Count < 2 && sheet.TrimStart().Split('\n', 2) is [var first, var others] && SheetWords.IsTitle(first, others))
        {
            names.Add(first.Trim());
            sheet = others;
        }
        if (title is null && names.Count > 0) title = string.Join(" - ", names);
        if (sheet == all && title is null) return null;
        return new(Tidy(sheet), found.Select(SheetWords.Length).FirstOrDefault(l => l is not null), Value("bpm"), Value("transpose")?.Replace('\u2212', '-'), title);
    }

    /// <summary>Drops page words and extra blank lines, but keeps one blank line: it is a pause.</summary>
    static string Tidy(string sheet)
    {
        string text = string.Join('\n', sheet.Split('\n').Select(l => l.Trim()).Where(l => !SheetWords.Difficulty().IsMatch(l))).Trim();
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
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !SheetWords.Difficulty().IsMatch(l));
}
