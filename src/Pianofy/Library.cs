using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public string Note { get; set; } = "";
    /// <summary>The genre the tempo is worked out for whenever the sheet is opened, or null if someone set the tempo.</summary>
    public string? Auto { get; set; }
    /// <summary>Nobody has given this sheet a tempo yet.</summary>
    public bool Untuned { get; set; }
    public double SlotSeconds => 60 / (Bpm * PerBeat);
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

    public static Song Read(string path, string? text, SongPrefs prefs) => text is null
        ? MidiReader.Read(Split(path).Name, path, File.ReadAllBytes(path))
        : SheetParser.Parse(Split(path).Name, path, text, prefs.Spaced, prefs.Bpm);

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
        return new()
        {
            Untuned = untuned,
            Auto = untuned ? Genre.Automatic : auto == HandSet ? null : auto,
            Bpm = bpm is >= 1 and <= 2000 ? bpm : SongPrefs.DefaultBpm,
            PerBeat = per is >= 0.05 and <= 64 ? per : SongPrefs.DefaultPerBeat,
            Transpose = Math.Clamp((int)(Number(meta, "transpose") ?? 0), -24, 24),
            Speed = Math.Clamp(Number(meta, "speed") ?? 1, 0.25, 2),
            // A sheet nobody has tuned yet follows the site's rules. Ones with a header were tuned with even timing.
            Spaced = meta.Count == 0 || Text(meta, "timing") == "spaced",
            Note = Text(meta, "note") ?? "",
        };
    }

    const string HandSet = "off";

    /// <summary>Works out the tempo of a sheet that is on automatic. Returns false if it is not, or there is too little to go by.</summary>
    public static bool AutoTempo(Song song, SongPrefs prefs)
    {
        if (prefs.Auto is null || TempoGuess.Of(song) is not { } guess) return false;
        (prefs.Bpm, prefs.PerBeat) = guess.As(Genre.Named(prefs.Auto));
        // A speed chosen to make up for the wrong tempo would now be wrong itself.
        if (prefs.Untuned) prefs.Speed = 1;
        prefs.Untuned = false;
        return true;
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
        var meta = SheetParser.ReadMeta(text);
        meta["bpm"] = prefs.Bpm == Math.Floor(prefs.Bpm) ? (int)prefs.Bpm : prefs.Bpm; // VP Autoplayer expects whole BPM.
        meta["subdiv"] = Math.Round(prefs.PerBeat, 4);
        meta["note"] = prefs.Note;
        if (prefs.Transpose != 0) meta["transpose"] = prefs.Transpose; else meta.Remove("transpose");
        if (prefs.Speed != 1) meta["speed"] = prefs.Speed; else meta.Remove("speed");
        if (prefs.Spaced) meta["timing"] = "spaced"; else meta.Remove("timing");
        if (prefs.Auto is not null) meta["auto"] = prefs.Auto;
        else if (prefs is { Bpm: SongPrefs.DefaultBpm, PerBeat: SongPrefs.DefaultPerBeat }) meta["auto"] = HandSet;
        else meta.Remove("auto");
        string updated = SheetParser.WithMeta(SheetParser.Body(text), meta);
        SafeFile.Write(path, updated);
        return updated;
    }

    static double? Number(JsonObject meta, string key) =>
        meta[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;
    static string? Text(JsonObject meta, string key) =>
        meta[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}
