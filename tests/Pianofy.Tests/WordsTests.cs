using Pianofy.Engine;
using Xunit;

namespace Pianofy.Tests;

/// <summary>What gets copied along with a sheet: it must not be played, and real notes must not be taken for it.</summary>
public class WordsTests
{
    const string Notes = "[6p] 0 e t | u p\na s d [fh]";
    static Song Sheet(string text, string path = "") => SheetParser.Parse(Library.Split(path).Name, path, text, false);

    [Theory]
    [InlineData("Verse 1")]
    [InlineData("[Verse]")]
    [InlineData("(Chorus)")]
    [InlineData("Chorus x2")]
    [InlineData("CHORUS (2x):")]
    [InlineData("Pre-Chorus")]
    [InlineData("2nd verse")]
    [InlineData("--- Bridge ---")]
    [InlineData("Intro:")]
    [InlineData("Part B")]
    [InlineData("(repeat 2x)")]
    [InlineData("Repeat 2 times")]
    [InlineData("Intermediate")]
    [InlineData("LENGTH: 2:44")]
    [InlineData("LEVEL: 6   LENGTH: 0:32")]
    [InlineData("Duration: 2m 45s")]
    [InlineData("120 bpm")]
    [InlineData("Tempo: Andante")]
    [InlineData("\u2669 = 96")]
    [InlineData("Artist: JVKE")]
    [InlineData("Key = C major")]
    [InlineData("Arranged by someone")]
    [InlineData("by Ludwig van Beethoven")]
    [InlineData("https://virtualpiano.net/music-sheet/golden-hour-jvke/")]
    [InlineData("Transposition: +4")]
    public void Words_on_a_line_are_not_played(string line)
    {
        var plain = Sheet(Notes);
        Assert.Equal(plain.Notes, Sheet(line + "\n" + Notes).Notes);
        Assert.Equal(plain.Notes, Sheet(Notes.Replace("\n", "\n" + line + "\r\n")).Notes);
        // Nor do they leave an empty line behind, which would be a pause.
        Assert.Equal(SheetParser.Parse("", "", Notes, true).Notes, SheetParser.Parse("", "", Notes + "\n" + line, true).Notes);
        Assert.Equal(SheetParser.Parse("", "", Notes, true).Notes, SheetParser.Parse("", "", Notes.Replace("\n", "\n" + line + "\n"), true).Notes);
    }

    [Theory]
    [InlineData("Intro: a s d", "a s d")]
    [InlineData("Verse 2: [as] d", "[as] d")]
    [InlineData("RH: f g", "f g")]
    [InlineData("Left hand: 1 5", "1 5")]
    [InlineData("[Chorus] h j", "h j")]
    [InlineData("k l (x2)", "k l")]
    public void Notes_next_to_words_are_still_played(string line, string notes) => Assert.Equal(Sheet(notes).Notes, Sheet(line).Notes);

    [Fact]
    public void The_songs_own_name_is_not_played()
    {
        const string path = "C:\\songs\\Golden Hour - JVKE.txt";
        foreach (string line in new[] { "Golden Hour - JVKE", "golden hour", "Golden Hour (JVKE)", "JVKE", "GOLDEN HOUR - by someone", "Golden Hour\nJVKE" })
            Assert.Equal(Sheet(Notes).Notes, Sheet(line + "\n" + Notes, path).Notes);
        // A sheet called "asd" can still have these notes.
        Assert.Equal(3 + 12, Sheet("a s d\n" + Notes, "asd.txt").Notes.Length);
    }

    [Theory]
    [InlineData("s o l o")]
    [InlineData("p a r t")]
    [InlineData("[as] d r o p")]
    [InlineData("x2")]
    [InlineData("[x2] a")]
    [InlineData("rarararara ara")]
    [InlineData("usuisuy yauiauy yau iauy")]
    [InlineData("TOT$QTQ%WY* TOT*")]
    [InlineData("6 0 e t 6 0 e t")]
    [InlineData("level")]
    public void Notes_are_not_taken_for_words(string line)
    {
        Assert.Equal(line.Count(c => PianoLayout.PitchFor(c) is not null), Sheet(line).Notes.Length);
        Assert.Null(PastedSheet.Read(line + "\n" + Notes));
    }

    [Theory]
    [InlineData("LENGTH: 2:44", "2:44")]
    [InlineData("Duration: 2m 45s", "2:45")]
    [InlineData("duration 2m45s", "2:45")]
    [InlineData("Song length = 3 minutes and 5 seconds", "3:05")]
    [InlineData("Playing time: 4 min.", "4:00")]
    [InlineData("Runtime: 95 sec", "1:35")]
    [InlineData("Total Time: 1:02:03", "1:02:03")]
    public void Reads_the_length_however_it_is_written(string line, string length) => Assert.Equal(length, PastedSheet.Read(line + "\n" + Notes)!.Length);

    [Theory]
    [InlineData("Tempo: 120", "120")]
    [InlineData("BPM=96", "96")]
    [InlineData("Tempo (BPM): 88", "88")]
    [InlineData("bpm ~ 140", "140")]
    [InlineData("\u2669 = 72", "72")]
    [InlineData("Tempo: \u2669 = 72", "72")]
    [InlineData("Quarter note = 100", "100")]
    [InlineData("Speed: 105 BPM", "105")]
    [InlineData("127.5 bpm", "127.5")]
    public void Reads_the_bpm_however_it_is_written(string line, string bpm) => Assert.Equal(bpm, PastedSheet.Read(line + "\n" + Notes)!.Bpm);

    [Theory]
    [InlineData("#BPM 60")]
    [InlineData("#BPM: 60")]
    [InlineData("#bpm=60")]
    [InlineData("# BPM 60")]
    [InlineData("#Tempo: 60 bpm")]
    [InlineData("  #BPM60")]
    public void Reads_every_kind_of_tempo_line(string line)
    {
        var song = SheetParser.Parse("", "", "a\n" + line + "\ns d", false, 120);
        Assert.True(song.ChangesTempo);
        Assert.Equal([0, 1, 3], song.Notes.Select(n => n.Start));
    }

    [Theory]
    [InlineData("Title: Golden Hour\nArtist: JVKE\n" + Notes, "Golden Hour - JVKE")]
    [InlineData("Song name: Golden Hour\n" + Notes, "Golden Hour")]
    [InlineData("Golden Hour - JVKE\n" + Notes, "Golden Hour - JVKE")]
    [InlineData("golden hour\nLENGTH: 3:29\n" + Notes, "golden hour")]
    [InlineData("Golden Hour\nJVKE\nTempo: 94\na s d f g h", "Golden Hour - JVKE")]
    public void Finds_the_title(string text, string title)
    {
        var p = PastedSheet.Read(text)!;
        Assert.Equal(title, p.Title);
        Assert.DoesNotContain("olden", p.Sheet);
        Assert.Null(PastedSheet.Read(p.Sheet)); // The Paste window reads again whatever it gets back.
    }

    [Fact]
    public void Section_names_stay_in_the_text()
    {
        var p = PastedSheet.Read("LENGTH: 1:00\nIntro\n[as] d f\n\nChorus x2\ng h j")!;
        Assert.Equal("Intro|[as] d f||Chorus x2|g h j", p.Sheet.Replace(Environment.NewLine, "|"));
        Assert.Equal(7, Sheet(p.Sheet).Notes.Length);
    }

    [Fact]
    public void An_imported_sheet_plays_as_long_as_it_says()
    {
        string body = string.Concat(Enumerable.Repeat("[8to] t u o p o u t ", 60));
        (SongPrefs Prefs, double Seconds) Open(string text)
        {
            var prefs = Library.ReadPrefs("", text, new());
            var song = Library.Read("", text, prefs);
            Assert.True(Library.AutoTempo(song, prefs));
            Assert.Equal(600, song.Notes.Length);
            return (prefs, song.Length * prefs.SlotSeconds);
        }
        Assert.Equal(164, Open("LENGTH: 2:44\n" + body).Seconds, 3);
        Assert.Equal(97, Open("Tempo: 97\n" + body).Prefs.Bpm);
        var both = Open("Duration: 2m 44s\nBPM: 97\n" + body);
        Assert.Equal((97, 164), (both.Prefs.Bpm, Math.Round(both.Seconds, 3)));
        Assert.Equal(0, Library.ReadPrefs("", body, new()).Said.Seconds);
    }
}
