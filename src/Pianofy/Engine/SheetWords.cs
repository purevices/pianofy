using System.Text;
using System.Text.RegularExpressions;

namespace Pianofy.Engine;

/// <summary>
/// Finds the words that get copied along with a sheet, such as its length, "Verse 1", credits and links.
/// Nearly every letter is a piano key, so any word that stays in is played as notes.
/// </summary>
public static partial class SheetWords
{
    // None of these words is a chord as people write them, from low to high.
    const string Section = "(?:(?:(?:pre|post)[ -]?)?chorus|verse|intro(?:duction)?|outro|bridge|refrain|interlude|instrumental|hook|solo|coda|finale|ending|break(?:down)?|build[ -]?up|drop|melody|theme|part|section)";
    const string Number = @"(?:\s*(?:\#?\d{1,2}|[ivx]{1,4}|[a-d]))?";
    const string Times = @"(?:x\s*\d{1,2}|\d{1,2}\s*x|repeat(?:ed)?(?:\s*x?\s*\d{1,2}(?:\s*(?:x|times))?)?)";
    const string Labels = "(?:song|title|name|song (?:title|name)|piece|artist|singer|band|composer|arrange(?:r|ment)|transcriber|author|credits?|source|link|website|youtube|genre|type|style|difficulty|level"
        + "|key(?: signature)?|time(?: signature)?|scale|tempo|bpm|speed|length|duration|transpos(?:e|ition)|octaves?|sustain|pedal|instrument|notes?|info|tags?|category|album|year|anime|movie|film|game|show)";
    const string Makers = "(?:(?:composed|written|performed|sung|played|arranged|transcribed|made|uploaded|covered|music|song|sheets?(?: music)?) by)";

    /// <summary>The length, tempo and other details. No sheet has a : or = in its notes.</summary>
    [GeneratedRegex("""
        (?<![\w"])(?:
          (?:(?:target|song|total|full|track|play(?:ing|back)?|recommended|running|run)\s+)?(?:length|duration|time|runtime)\s*[:=]?\s*
            (?: (?<length>\d{1,2}:\d{2}(?::\d{2})?)
              | (?<minutes>\d{1,2})[^\S\n]*m(?:in(?:ute)?s?)?\b\.?,?(?:[^\S\n]*(?:and[^\S\n]*)?(?<seconds>\d{1,2})[^\S\n]*s(?:ec(?:ond)?s?)?\b\.?)?
              | (?<minutes>\d{1,2})m(?<seconds>\d{1,2})s
              | (?<seconds>\d{2,3})[^\S\n]*s(?:ec(?:ond)?s?)?\b\.?)
        | (?<bpm>\d{2,3}(?:\.\d+)?)[^\S\n]*bpm
        | (?:\u2669|quarter(?:[^\S\n]note)?)[^\S\n]*=[^\S\n]*(?<bpm>\d{2,3}(?:\.\d+)?)
        | (?:tempo|bpm)(?:[^\S\n]*\((?:bpm|tempo)\))?[^\S\n]*[:=]?[^\S\n]*(?:\u2669[^\S\n]*=|~)?[^\S\n]*(?<bpm>\d{2,3}(?:\.\d+)?)(?:[^\S\n]*bpm)?
        | ^[^\S\r\n]*(?:tempo|bpm)[^\S\r\n]*\r?\n[^\S\r\n]*(?<bpm>\d{2,3})[^\S\r\n]*(?=\r?$)
        | transpos(?:ition|e)\s*[:=]?\s*(?<transpose>[+\-\u2212]?\d{1,2})
        | (?:difficulty\s+)?level\s*[:=]?\s*\d{1,2}
        )(?!\w)
        (?<!^[^\S\n]*\#[^\n]*)  # A "#BPM 90" line changes the tempo from there on.
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.Multiline)]
    public static partial Regex Details();

    [GeneratedRegex(@"^\s*(difficulty|super easy|very easy|easy|beginner|intermediate|advanced|hard|expert)\s*$", RegexOptions.IgnoreCase)]
    public static partial Regex Difficulty();

    /// <summary>A line with nothing but a section name: "Verse 1", "[Chorus x2]", "2nd verse:", "(repeat 2x)".</summary>
    [GeneratedRegex(@"^[\s\[({<*~_=-]*(?:(?:\d{1,2}(?:st|nd|rd|th)\s+)?" + Section + Number + @"(?:\s*[(\[]?\s*" + Times + @")?|\(\s*" + Times + @"|repeat\b[\sx\d]*(?:times)?)[\s\])}>*~_=:.-]*$", RegexOptions.IgnoreCase)]
    private static partial Regex OnlySection();

    /// <summary>A section or a hand with its notes on the same line: "Intro: a s d", "RH: f g", "[Chorus] h j", "k l (x2)".</summary>
    [GeneratedRegex(@"^\s*(?:" + Section + Number + @"(?:\s*[(\[]?\s*" + Times + @"\s*[)\]]?)?|(?:left|right)(?:\s+hand)?|[LR]\.?H\.?)\s*:|\[\s*" + Section + Number + @"(?:\s*" + Times + @")?\s*\]|\(\s*" + Times + @"\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex BeforeNotes();

    /// <summary>A line about the sheet: "Artist: JVKE", "Sheet by Someone", "by Toby Fox".</summary>
    [GeneratedRegex(@"^\s*(?:(?:" + Labels + "|" + Makers + @")\s*[:=].*|" + Makers + @"\s+\S.*|by(?:\s+(?-i:\p{Lu}\p{Ll}[\p{L}'.-]+|van|von|de|and|&)){2,}\s*)$", RegexOptions.IgnoreCase)]
    private static partial Regex About();

    [GeneratedRegex(@"(?:https?://|www\.)\S+|\b[\w-]+\.(?:com|net|org)\b\S*", RegexOptions.IgnoreCase)]
    private static partial Regex Links();

    [GeneratedRegex(@"^[^\S\n]*(?:song (?:title|name)|title|song|name|piece)[^\S\n]*[:=]\s*(?<name>[^\n]*\S)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Titles();
    [GeneratedRegex(@"^[^\S\n]*(?:(?:artist|singer|band|composer|(?:composed|written|performed|sung|music|song) by)[^\S\n]*[:=]\s*|(?:composed|written|performed|sung|music|song) by\s+)(?<name>[^\n]*\S)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Artists();

    /// <summary>The title and artist, if the text says which they are.</summary>
    public static string? Name(string text) =>
        Titles().Match(text) is not { Success: true } title ? null
        : Artists().Match(text) is { Success: true } artist ? $"{title.Groups["name"]} - {artist.Groups["name"]}"
        : title.Groups["name"].Value;

    /// <summary>The length in minutes and seconds, however it was written.</summary>
    public static string? Length(Match details)
    {
        if (details.Groups["length"] is { Success: true } clock) return clock.Value;
        int Whole(string name) => details.Groups[name] is { Success: true } g ? int.Parse(g.Value) : 0;
        int seconds = Whole("minutes") * 60 + Whole("seconds");
        return seconds == 0 ? null : $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>Marks where words were taken out.</summary>
    public const string Gone = "\u0001";

    /// <summary>Takes out the marks, and every line that has nothing else: an empty line is a pause.</summary>
    public static string Tidy(IEnumerable<string> lines) =>
        string.Join('\n', lines.Where(l => !l.Contains(Gone) || l.Any(c => char.IsLetterOrDigit(c) || c is '|' or '[')).Select(l => l.Replace(Gone, "")));

    /// <summary>The sheet without its words.</summary>
    /// <param name="sections">Take out section names as well.</param>
    /// <param name="names">What the song is called, so that its name on one of the first lines is not played either.</param>
    public static string Without(string text, bool sections = true, params string[] names)
    {
        text = Details().Replace(text, m => string.Join('\n', Enumerable.Repeat(Gone, m.Value.Count(c => c == '\n') + 1)));
        string[] titles = [.. names.SelectMany(n => n.Split(" - ").Append(n)).Select(Words).Where(n => n.Length > 2)];
        int first = 3;
        return Tidy(text.Split('\n').Select(line =>
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) return line;
            bool name = first-- > 0 && titles.Length > 0 && (titles.Contains(Words(line)) || titles.Contains(Words(line.Split([" - ", " \u2013 ", "("], 0)[0])));
            return name || Difficulty().IsMatch(line) || About().IsMatch(line) || sections && OnlySection().IsMatch(line) ? Gone
                : Links().Replace(sections ? BeforeNotes().Replace(line, Gone) : line, Gone);
        }));
    }

    /// <summary>The words with one space between them. Notes with spaces between them are never the same as a word.</summary>
    static string Words(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(SongTable.Letters).Where(w => w.Length > 0));

    /// <summary>Whether the first line above the notes is a title: a song the table knows, or words that this sheet's notes don't look like.</summary>
    public static bool IsTitle(string line, string sheet)
    {
        line = line.Trim();
        if (line.Length is < 3 or > 80 || line.IndexOfAny(['[', '|', '{', '#']) >= 0) return false;
        string[] words = [.. line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsLetter))];
        if (words.Length == 0) return false;
        int dash = line.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && SongTable.Find(line[..dash], line[(dash + 3)..]) is { ByArtist: true }) return true;
        // Notes run together are short, and mix capitals, digits and signs in a way words don't.
        bool Word(string w) => SongTable.Letters(w) is var l && l.Length >= 3 && l.IndexOfAny(['a', 'e', 'i', 'o', 'u', 'y']) >= 0 && !w.Any(c => char.IsDigit(c) || "@$%^*".Contains(c)) && (w.ToUpperInvariant() == w || !w.Skip(1).Any(char.IsUpper));
        // The artist may be on the next line.
        string[] lines = sheet.Split('\n');
        string[] notes = string.Join(' ', lines.Skip(lines.Length > 1 ? 1 : 0)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Count(Word) * 3 >= words.Length * 2 && words.Average(w => w.Length) >= 3.5
            && notes.Count(n => n.Length > 2 && n[0] != '[' && Word(n)) * 20 < notes.Length
            && (words.Count(w => char.IsUpper(w[0])) * 2 >= words.Length || words.Length > 1 && SongTable.Find(line, "") is not null);
    }
}
