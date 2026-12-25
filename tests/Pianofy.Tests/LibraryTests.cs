using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Pianofy;
using Pianofy.Engine;

namespace Pianofy.Tests;

/// <summary>Song files, wherever they came from and wherever they went.</summary>
public sealed class LibraryTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("pianofy").FullName;
    public void Dispose() => Directory.Delete(root, true);

    string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    static string Put(string folder, string name, string text) { string path = Path.Combine(folder, name); File.WriteAllText(path, text); return path; }

    [Fact]
    public void A_sheet_is_read_in_the_encoding_it_was_written_in()
    {
        const string text = "Déjà vu – für alle\r\n[adg] s d";
        string path = Path.Combine(root, "a.txt");
        // The last one is what Notepad and VP Autoplayer wrote on a western Windows.
        foreach (var encoding in new[] { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, CodePagesEncodingProvider.Instance.GetEncoding(0) ?? CodePagesEncodingProvider.Instance.GetEncoding(1252)! })
        {
            // Other code pages than the western one have no é.
            string sent = encoding.GetString(encoding.GetBytes(text));
            File.WriteAllText(path, text, encoding);
            Assert.Equal(sent, Library.ReadText(path));
        }
        File.WriteAllBytes(path, []);
        Assert.Equal("", Library.ReadText(path));
    }

    [Fact]
    public void Saving_a_songs_settings_keeps_its_special_letters()
    {
        string path = Path.Combine(root, "a.txt");
        var old = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        if (CodePagesEncodingProvider.Instance.GetEncoding(0) is { CodePage: not 1252 }) return;
        File.WriteAllText(path, "# Café – déjà vu\r\na s d f", old);
        string text = Library.ReadText(path);
        string updated = Library.WritePrefs(path, text, new() { Bpm = 90 }, new())!;
        Assert.Contains("# Café – déjà vu", updated);
        Assert.Equal(updated, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(90, 2)]
    [InlineData(100, 2)] // What every sheet starts with, but here somebody chose it.
    [InlineData(100, 2.00001)] // The same once it is saved.
    [InlineData(100.5, 2)]
    public void A_tempo_someone_typed_is_not_guessed_over(double bpm, double perBeat)
    {
        var meta = new JsonObject { ["timing"] = "spaced" };
        Library.PutTempo(meta, new() { Bpm = bpm, PerBeat = perBeat });
        var prefs = Library.ReadPrefs("", SheetParser.WithMeta("a s d f", meta), new());
        Assert.True(prefs is { Auto: null, Untuned: false });
        Assert.Equal((bpm, Math.Round(perBeat, 4)), (prefs.Bpm, prefs.PerBeat));
        Assert.Contains(FormattableString.Invariant($"\"bpm\":{bpm},"), meta.ToJsonString()); // VP Autoplayer expects whole numbers without a dot.
    }

    static AppSettings Named(string folder, params string[] songs) => new()
    {
        Folder = folder,
        Favorites = new([songs[0]], StringComparer.OrdinalIgnoreCase),
        Playlists = [new() { Name = "Evening", Songs = [.. songs] }],
        LastSong = songs[^1],
    };

    [Fact]
    public void Songs_keep_their_playlists_when_the_folder_moves()
    {
        string old = Folder("Documents"), now = Folder("OneDrive");
        var settings = Named(old, Put(old, "One.txt", "a s d"), Put(old, "Two - Someone.txt", "f g h"), Put(old, "Three.mid", "MThd"));
        settings.Midi[settings.Playlists[0].Songs[2]] = new() { Transpose = 3 };
        foreach (string file in Directory.GetFiles(old)) File.Move(file, Path.Combine(now, Path.GetFileName(file)));

        // Nothing was noted down about them, so their names have to do.
        var moved = Library.Relink(settings, Library.Scan(now));
        Assert.Equal(3, moved.Count);
        Assert.Equal(["One.txt", "Two - Someone.txt", "Three.mid"], settings.Playlists[0].Songs.Select(Path.GetFileName));
        Assert.All(settings.Playlists[0].Songs, path => Assert.True(File.Exists(path)));
        Assert.Contains(Path.Combine(now, "ONE.TXT"), settings.Favorites);
        Assert.Equal(3, settings.Midi[Path.Combine(now, "Three.mid")].Transpose);
        Assert.Equal(Path.Combine(now, "Three.mid"), settings.LastSong);
        Assert.Empty(Library.Relink(settings, Library.Scan(now)));
    }

    [Fact]
    public void Songs_keep_their_playlists_when_they_are_renamed()
    {
        string folder = Folder("Songs");
        string first = Put(folder, "One.txt", "#META {\"bpm\": 90}\na s d f g"), second = Put(folder, "Two.mid", "MThd not really"), gone = Put(folder, "Gone.txt", "z x c");
        Put(folder, "Other.txt", "a s d");
        var settings = Named(folder, first, second, gone);
        Library.Mark(settings);
        Assert.Equal(3, settings.Marks.Count);

        // New names, new settings in the first line, and one song that really was deleted.
        File.Delete(first);
        File.Delete(gone);
        string renamed = Put(folder, "Uno.txt", "#META {\"bpm\": 120, \"speed\": 0.8}\r\na s d f g\r\n"), midi = Path.Combine(folder, "Dos.mid");
        File.Move(second, midi);
        Library.Relink(settings, Library.Scan(folder));
        Assert.Equal([renamed, midi, gone], settings.Playlists[0].Songs);
        Assert.Equal([renamed], settings.Favorites);
        Assert.Equal(new[] { gone, midi, renamed }.Order(), settings.Marks.Keys.Order());

        // It comes back when the file does, and what nobody names any more is forgotten.
        Put(folder, "Gone.txt", "z x c");
        Assert.Empty(Library.Relink(settings, Library.Scan(folder)));
        settings.Playlists.Clear();
        settings.LastSong = null;
        Library.Mark(settings);
        Assert.Equal([renamed], settings.Marks.Keys);
    }

    [Fact]
    public void Empty_sheets_are_not_mistaken_for_each_other()
    {
        string folder = Folder("Songs");
        string blank = Put(folder, "Blank.txt", "#META {\"bpm\": 90}\n");
        var settings = Named(folder, blank);
        Library.Mark(settings);
        File.Delete(blank);
        Put(folder, "Also blank.txt", "");
        Assert.Empty(Library.Relink(settings, Library.Scan(folder)));
    }

    [Fact]
    public void Renaming_only_the_case_keeps_a_song_in_its_playlist()
    {
        var list = new Playlist { Songs = [@"C:\a.txt", @"C:\b.txt", @"C:\c.txt"] };
        list.Rename(@"C:\b.txt", @"C:\B.txt");
        Assert.Equal([@"C:\a.txt", @"C:\B.txt", @"C:\c.txt"], list.Songs);
        // Onto one that is in the list already, which must not appear twice.
        list.Rename(@"C:\a.txt", @"C:\c.txt");
        Assert.Equal([@"C:\B.txt", @"C:\c.txt"], list.Songs);
        list.Rename(@"C:\nowhere.txt", @"C:\d.txt");
        Assert.Equal(2, list.Songs.Count);
    }

    static TargetWindow Browser(int handle, string page, string process = "chrome") => new(handle, page + " - Google Chrome", process);

    [Fact]
    public void The_right_browser_window_is_found_again()
    {
        const string before = "Virtual Piano | Play Piano Online - Google Chrome";
        TargetWindow chat = Browser(1, "Chat with a friend"), piano = Browser(2, "Clair de Lune | Virtual Piano"), news = Browser(3, "News");
        // The title changed with the song, and the chat was used last.
        Assert.Equal(piano, TargetWindow.Again([chat, news, piano], "chrome", before));
        // One that still has the same title comes first.
        var same = new TargetWindow(4, before, "chrome");
        Assert.Equal(same, TargetWindow.Again([piano, chat, same], "chrome", before));
        // No page looks like it, so none gets notes typed into it.
        Assert.Null(TargetWindow.Again([chat, news], "chrome", before));
        // With a single window there is no doubt, and games never change their title.
        Assert.Equal(news, TargetWindow.Again([news, new(5, "Virtual Piano", "firefox")], "chrome", before));
        Assert.Equal(6, TargetWindow.Again([new(6, "Roblox", "RobloxPlayerBeta"), new(7, "Roblox", "RobloxPlayerBeta")], "RobloxPlayerBeta", "Roblox")!.Handle);
        Assert.Null(TargetWindow.Again([], "chrome", before));
    }

    [Theory]
    [InlineData("and 3 more pages")]
    [InlineData("und 3 weitere Seiten")]
    public void Edges_page_count_is_not_part_of_the_title(string count)
    {
        TargetWindow video = new(1, $"A video {count} - Personal - Microsoft Edge", "msedge"), piano = new(2, "Virtual Piano - Personal - Microsoft Edge", "msedge");
        Assert.Equal(piano, TargetWindow.Again([video, piano], "msedge", $"Virtual Piano {count} - Personal - Microsoft Edge"));
        Assert.Null(TargetWindow.Again([video, new(3, "Mail - Personal - Microsoft Edge", "msedge")], "msedge", $"Virtual Piano {count} - Personal - Microsoft Edge"));
    }
}
