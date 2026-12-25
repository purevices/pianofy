using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;
using Pianofy.Engine;

namespace Pianofy;

public sealed class SongEntry(string path, bool favorite) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string Name { get; } = Library.Split(path).Name;
    public string Artist { get; } = Library.Split(path).Artist;
    public bool IsMidi { get; } = Library.IsMidi(path);

    bool favorite = favorite;
    public bool Favorite
    {
        get => favorite;
        set { favorite = value; PropertyChanged?.Invoke(this, new(nameof(Favorite))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Name;
}

/// <summary>What is stored with a song: in the #META header for sheets, in settings for MIDI.</summary>
public sealed class SongPrefs
{
    // Real sheets run at about 0.2 to 0.4 seconds per step. These start in the middle.
    public const double DefaultBpm = 100, DefaultPerBeat = 2;
    public double Bpm { get; set; } = DefaultBpm;
    public double PerBeat { get; set; } = DefaultPerBeat;
    public double Speed { get; set; } = 1;
    public int Transpose { get; set; }
    public bool Spaced { get; set; }
    /// <summary>The rhythm of a real recording of this sheet, if one was found, and whether it is played with that.</summary>
    public string? Rhythm { get; set; }
    public bool Recorded { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The genre the tempo is worked out for whenever the sheet is opened, or null if someone set the tempo.</summary>
    public string? Auto { get; set; }
    /// <summary>The length and BPM written in the text of the sheet, like "LENGTH: 2:44", or 0.</summary>
    public (double Seconds, double Bpm) Said { get; set; }
    /// <summary>Nobody has given this sheet a tempo yet.</summary>
    public bool Untuned { get; set; }
    public double SlotSeconds => 60 / (Bpm * PerBeat);

    public SongPrefs Copy() => (SongPrefs)MemberwiseClone();
}

static class Library
{
    public static bool IsMidi(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mid" or ".midi";

    /// <summary>Files named "Title - Artist" with or without .txt. A dot in the artist is not an extension.</summary>
    public static bool IsSong(string path) =>
        IsMidi(path) || Path.GetExtension(path).ToLowerInvariant() is ".txt" or "";

    public static (string Name, string Artist) Split(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? (name[..dash].Trim(), name[(dash + 3)..].Trim()) : (name, "");
    }

    /// <summary>Matches all search words in any order, ignoring accents and letter case.</summary>
    public static bool MatchesSearch(SongEntry entry, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string haystack = FoldAccents(entry.Name + " " + entry.Artist);
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => haystack.Contains(FoldAccents(word), StringComparison.OrdinalIgnoreCase));
    }

    static string FoldAccents(string text)
    {
        string formD = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (char c in formD)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static void DeleteToRecycleBin(string path)
    {
        if (File.Exists(path))
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    public static void ShowInFolder(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
    }

    public static List<string> Scan(string folder) => Directory.Exists(folder)
        ? [.. Directory.EnumerateFiles(folder)
            .Where(f => IsSong(f) && !File.GetAttributes(f).HasFlag(FileAttributes.Hidden))
            .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)]
        : [];

    public static void AddStarterSongs(string folder)
    {
        Directory.CreateDirectory(folder);
        var assembly = typeof(Library).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Sheets/")))
        {
            string path = Path.Combine(folder, name["Sheets/".Length..]);
            if (File.Exists(path)) continue;
            using var from = assembly.GetManifestResourceStream(name)!;
            using var to = File.Create(path);
            from.CopyTo(to);
        }
    }

    /// <summary>Copies a song in under a free name and returns its new path.</summary>
    public static string Import(string file, string folder)
    {
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), Path.GetFullPath(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return file;
        string name = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
        string path = Path.Combine(folder, name + ext);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} ({i}){ext}");
        File.Copy(file, path);
        return path;
    }

    static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>Reads a sheet. One that isn't in UTF-8 is in the code page of the Windows it was written on.</summary>
    public static string ReadText(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        try { return Decode(Strict); }
        catch (DecoderFallbackException) { return Decode(CodePagesEncodingProvider.Instance.GetEncoding(0) ?? CodePagesEncodingProvider.Instance.GetEncoding(1252)!); }
        string Decode(Encoding encoding) => new StreamReader(new MemoryStream(bytes), encoding).ReadToEnd();
    }

    // ---- songs that were moved or renamed outside the app ----
    /// <summary>Notes down what is in the songs that playlists, favourites and settings name, so Relink knows them again.</summary>
    public static void Mark(AppSettings settings)
    {
        var named = Named(settings).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string gone in settings.Marks.Keys.Where(path => !named.Contains(path)).ToList()) settings.Marks.Remove(gone);
        foreach (string path in named)
        {
            if (!File.Exists(path)) continue;
            long written = File.GetLastWriteTimeUtc(path).Ticks;
            if (settings.Marks.GetValueOrDefault(path)?.Written != written && NotesOf(path) is { } notes) settings.Marks[path] = new(written, notes);
        }
    }

    /// <summary>
    /// Looks for the songs that are not where the settings say: by their name when the folder moved, and by their notes
    /// when they were renamed. Returns the old and new paths of the ones it found.
    /// </summary>
    public static Dictionary<string, string> Relink(AppSettings settings, IReadOnlyList<string> files)
    {
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] gone = [.. Named(settings).Distinct(StringComparer.OrdinalIgnoreCase).Where(path => !File.Exists(path))];
        if (gone.Length == 0 || files.Count == 0) return moved;
        var named = files.ToLookup(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        ILookup<string?, string>? notes = null;
        foreach (string path in gone)
        {
            string? found = named[Path.GetFileName(path)].FirstOrDefault();
            if (found is null && settings.Marks.GetValueOrDefault(path) is { } mark) found = (notes ??= files.ToLookup(NotesOf))[mark.Notes].FirstOrDefault();
            if (found is not null) moved[path] = found;
        }
        foreach (var (from, to) in moved) settings.Renamed(from, to);
        return moved;
    }

    static IEnumerable<string> Named(AppSettings settings) => [.. settings.Playlists.SelectMany(p => p.Songs), .. settings.Favorites, .. settings.Midi.Keys, .. settings.LastSong is { } last ? [last] : (string[])[]];

    /// <summary>A short code for the notes of a song. Its name, place and settings are not in it. Null when it can't be read or is empty.</summary>
    static string? NotesOf(string path)
    {
        try
        {
            byte[] notes = IsMidi(path) ? File.ReadAllBytes(path) : Encoding.UTF8.GetBytes(SheetParser.Body(ReadText(path)).Trim());
            return notes.Length == 0 ? null : Convert.ToHexString(SHA256.HashData(notes), 0, 8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static Song Read(string path, string? text, SongPrefs prefs)
    {
        if (text is null) return MidiReader.Read(Split(path).Name, path, File.ReadAllBytes(path));
        var song = SheetParser.Parse(Split(path).Name, path, text, prefs.Spaced || prefs.Recorded, prefs.Bpm);
        return prefs is { Recorded: true, Rhythm: { } rhythm } ? Rhythm.Apply(song, rhythm) ?? song : song;
    }

    /// <summary>Whether a sheet has to be read again after its settings changed, because its notes would be in other places.</summary>
    public static bool IsStale(Song song, SongPrefs prefs) => song.ChangesTempo
        || song.IsSpaced != (prefs.Spaced || prefs.Recorded) || song.Rhythm != (prefs.Recorded ? prefs.Rhythm : null);

    public static SongPrefs ReadPrefs(string path, string? text, AppSettings settings)
    {
        if (text is null)
        {
            var m = settings.Midi.GetValueOrDefault(path) ?? new();
            return new() { Transpose = m.Transpose, Speed = Math.Clamp(m.Speed, 0.25, 2), Note = m.Note };
        }
        var meta = SheetParser.ReadMeta(text);
        double bpm = Number(meta, "bpm") ?? SongPrefs.DefaultBpm, per = Number(meta, "subdiv") ?? SongPrefs.DefaultPerBeat;
        // Older versions saved the starting tempo along with other settings, so that counts as untuned too.
        string? auto = Text(meta, "auto");
        bool untuned = auto is null && (Number(meta, "bpm") is null && Number(meta, "subdiv") is null || bpm == SongPrefs.DefaultBpm && per == SongPrefs.DefaultPerBeat);
        auto = untuned ? Genre.Automatic : auto == HandSet ? null : auto;
        var said = auto == Genre.Automatic ? PastedSheet.Read(SheetParser.Body(text)) : null;
        // The notes may have been edited since they were matched with a recording.
        string? rhythm = Text(meta, "rhythm");
        if (rhythm is not null && Rhythm.Apply(SheetParser.Parse(Split(path).Name, path, text, true), rhythm) is null) rhythm = null;
        return new()
        {
            Untuned = untuned,
            Said = (MainWindow.ParseClock(said?.Length ?? "") ?? 0, double.Parse(said?.Bpm ?? "0", CultureInfo.InvariantCulture)),
            Auto = auto,
            Bpm = bpm is >= 1 and <= 2000 ? bpm : SongPrefs.DefaultBpm,
            PerBeat = per is >= 0.05 and <= 64 ? per : SongPrefs.DefaultPerBeat,
            Transpose = Math.Clamp((int)(Number(meta, "transpose") ?? 0), -24, 24),
            Speed = Math.Clamp(Number(meta, "speed") ?? 1, 0.25, 2),
            // A sheet nobody has tuned yet follows the site's rules. Ones with a header were tuned with even timing.
            Spaced = meta.Count == 0 || Text(meta, "timing") is "spaced" or Recording,
            Rhythm = rhythm,
            Recorded = rhythm is not null && Text(meta, "timing") == Recording,
            Note = Text(meta, "note") ?? "",
        };
    }

    const string HandSet = "off", Recording = "recorded";

    /// <summary>What is known about the recording of a song, going by its file name.</summary>
    public static SongFacts? Known(string path)
    {
        var (name, artist) = Split(path);
        return SongTable.Find(name, artist);
    }

    /// <summary>Works out the tempo of a sheet that is on automatic. Returns false if it is not, or there is too little to go by.</summary>
    public static bool AutoTempo(Song song, SongPrefs prefs)
    {
        if (prefs.Auto is null || Tempo(song, prefs, prefs.Auto) is not var (bpm, perBeat, _)) return false;
        (prefs.Bpm, prefs.PerBeat) = (bpm, Math.Clamp(perBeat, 0.05, 64));
        // A speed chosen to make up for the wrong tempo would now be wrong itself.
        if (prefs.Untuned) prefs.Speed = 1;
        prefs.Untuned = false;
        return true;
    }

    /// <summary>The tempo as one kind of music, and how likely it is to be right. Null when there is too little to go by.</summary>
    /// <remarks>Automatic also goes by what is known about the recording, and most of all by what the sheet itself says.</remarks>
    public static (double Bpm, double PerBeat, double Sure)? Tempo(Song song, SongPrefs prefs, string genre)
    {
        var guess = TempoGuess.Of(song);
        if (genre != Genre.Automatic)
        {
            if (guess is null) return null;
            var (usual, beat) = guess.Value.As(Genre.Named(genre));
            return (usual, beat, guess.Value.Sure);
        }
        var (seconds, written) = prefs.Said;
        if (song.Notes.Length == 0 || guess is null && seconds <= 0 && (written <= 0 || song.ChangesTempo)) return null;
        var known = Known(song.Path);
        // Where the slots are in a sheet with #BPM lines depends on its BPM, so that one stays.
        double bpm = written > 0 && !song.ChangesTempo ? written : prefs.Bpm, perBeat = SongPrefs.DefaultPerBeat, sure = 0;
        if (guess is { } notes)
        {
            if (written > 0) (_, perBeat, sure) = notes.With((known ?? default) with { Bpm = written }, typed: true);
            else if (known is { } facts) (bpm, perBeat, sure) = notes.With(facts);
            else { var (usual, beat) = notes.As(Genre.Named(genre)); (bpm, perBeat, sure) = (usual, beat, notes.Sure); }
        }
        return seconds > 0 ? (bpm, song.Length * 60 / (bpm * seconds), 1) : (bpm, perBeat, sure);
    }

    /// <summary>The tempo that fits someone's taps, the notes, and what is known about the recording.</summary>
    /// <param name="bpm">The song's real BPM if someone typed it in, or 0.</param>
    public static (double Bpm, double PerBeat) Tapped(Song song, SongPrefs prefs, Tapped taps, double bpm)
    {
        if (TempoGuess.Of(song) is not { } guess) return (prefs.Bpm, Math.Clamp(60 / (prefs.Bpm * taps.Seconds), 0.05, 64));
        var known = Known(song.Path) ?? default;
        var (shown, perBeat, _) = guess.With(bpm > 0 ? known with { Bpm = bpm } : known, bpm > 0, taps);
        return (shown, Math.Clamp(perBeat, 0.05, 64));
    }

    /// <summary>The tempo of a sheet that was matched with a recording, so only how to count it is a question.</summary>
    public static (double Bpm, double PerBeat) Matched(Song song, SheetMatch match)
    {
        var known = Known(song.Path) ?? default;
        double bpm = 0;
        if (match.Beat > 0)
        {
            // The pulse can be a quarter of a beat, or half, or a third. The song's usual BPM settles it, or else the range most songs are in.
            double[] counts = [.. new[] { 1, 2, 3, 4, 6, 8 }.Select(n => 60 / (match.Beat * n))];
            bpm = known.Bpm > 0 ? counts.FirstOrDefault(c => Math.Abs(c / known.Bpm - 1) < 0.04) : 0;
            if (bpm == 0) bpm = counts.Where((_, i) => i is not (2 or 4)).FirstOrDefault(c => c is >= 70 and < 140);
            if (Math.Abs(bpm - Math.Round(bpm)) < 0.15) bpm = Math.Round(bpm);
        }
        if (bpm == 0) bpm = TempoGuess.Of(song) is { } guess ? guess.With(known, tapped: new(match.Step, 0.01, false)).Bpm : SongPrefs.DefaultBpm;
        bpm = Math.Round(bpm, 2);
        return (bpm, Math.Clamp(60 / (bpm * match.Step), 0.05, 64));
    }

    /// <summary>
    /// Sets the tempo of a sheet whose spacing was changed. A recording comes with its own, and a guess is made again.
    /// Otherwise the rhythm changes, but the song should still last as long.
    /// </summary>
    /// <param name="seconds">How long it lasted.</param>
    public static void Respace(Song song, SongPrefs prefs, double seconds)
    {
        if (prefs is { Recorded: true, Rhythm: { } rhythm } && Rhythm.Tempo(rhythm) is var (bpm, perBeat)) (prefs.Bpm, prefs.PerBeat, prefs.Auto) = (bpm, perBeat, null);
        else if (!AutoTempo(song, prefs) && seconds > 0) prefs.PerBeat = Math.Clamp(song.Length * 60 / (prefs.Bpm * seconds), 0.05, 64);
    }

    /// <summary>Saves preferences and returns the sheet's new text, or null for MIDI.</summary>
    public static string? WritePrefs(string path, string? text, SongPrefs prefs, AppSettings settings)
    {
        if (text is null)
        {
            settings.Midi[path] = new() { Transpose = prefs.Transpose, Speed = prefs.Speed, Note = prefs.Note };
            settings.Save();
            return null;
        }
        // Re-read the file from disk before updating #META so external edits aren't overwritten.
        string diskText = File.Exists(path) ? ReadText(path) : text;
        var meta = SheetParser.ReadMeta(diskText);
        PutTempo(meta, prefs);
        meta["note"] = prefs.Note;
        if (prefs.Transpose != 0) meta["transpose"] = prefs.Transpose; else meta.Remove("transpose");
        if (prefs.Speed != 1) meta["speed"] = prefs.Speed; else meta.Remove("speed");
        if (prefs.Recorded) meta["timing"] = Recording; else if (prefs.Spaced) meta["timing"] = "spaced"; else meta.Remove("timing");
        if (prefs.Rhythm is not null) meta["rhythm"] = prefs.Rhythm; else meta.Remove("rhythm");
        string updated = SheetParser.WithMeta(SheetParser.Body(diskText), meta);
        SafeFile.Write(path, updated);
        return updated;
    }

    /// <summary>Puts the tempo in a sheet's header, and whether it was worked out or somebody chose it.</summary>
    public static void PutTempo(JsonObject meta, SongPrefs prefs)
    {
        double perBeat = Math.Round(prefs.PerBeat, 4);
        (meta["bpm"], meta["subdiv"]) = (prefs.Bpm, perBeat);
        if (prefs.Auto is not null) meta["auto"] = prefs.Auto;
        // This is what every sheet starts with, so it has to say that somebody meant it.
        else if (prefs.Bpm == SongPrefs.DefaultBpm && perBeat == SongPrefs.DefaultPerBeat) meta["auto"] = HandSet;
        else meta.Remove("auto");
    }

    static double? Number(JsonObject meta, string key) =>
        meta[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;
    static string? Text(JsonObject meta, string key) =>
        meta[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}
