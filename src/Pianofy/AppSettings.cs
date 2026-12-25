using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Input;

namespace Pianofy;

public enum RepeatMode { Off, One, All }

public sealed record Shortcut(Key Key, ModifierKeys Modifiers = ModifierKeys.None)
{
    public override string ToString()
    {
        string text = "";
        if (Modifiers.HasFlag(ModifierKeys.Control)) text += "Ctrl+";
        if (Modifiers.HasFlag(ModifierKeys.Alt)) text += "Alt+";
        if (Modifiers.HasFlag(ModifierKeys.Shift)) text += "Shift+";
        return text + Key;
    }

    /// <summary>Plain typing keys are refused: Pianofy types those itself and would trigger its own shortcut.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSafe =>
        Key is (>= Key.F1 and <= Key.F24) or Key.Insert or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Pause
        || Modifiers.HasFlag(ModifierKeys.Control) || Modifiers.HasFlag(ModifierKeys.Alt);
}

/// <summary>Per-song choices for MIDI files, which have no header of their own.</summary>
public sealed class MidiPrefs
{
    public int Transpose { get; set; }
    public double Speed { get; set; } = 1;
    public string Note { get; set; } = "";
}

/// <summary>When a song was last written to, and a short code for its notes.</summary>
public sealed record SongMark(long Written, string Notes);

public sealed class AppSettings
{
    /// <summary>Set PIANOFY_HOME to keep settings and songs in one folder of your choice.</summary>
    static readonly string? Home = Environment.GetEnvironmentVariable("PIANOFY_HOME");
    /// <summary>For big files that belong to this PC only.</summary>
    public static string LocalFolder => Home ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pianofy");
    static readonly string FilePath = Path.Combine(
        Home ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pianofy"), "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    /// <summary>The same for every Pianofy that uses these settings.</summary>
    public static readonly string Id = "Pianofy." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FilePath.ToLowerInvariant())), 0, 8);

    public string Folder { get; set; } = DefaultFolder;
    public string? LastSong { get; set; }
    public HashSet<string> Favorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Playlist> Playlists { get; set; } = [];
    public Dictionary<string, MidiPrefs> Midi { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What was in the songs named above, to find them again when they are moved or renamed.</summary>
    public Dictionary<string, SongMark> Marks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double Feel { get; set; } = 0.25;
    public double Mistakes { get; set; }
    public double Hold { get; set; } = 0.9;
    /// <summary>How much soft and loud, breath and slowing at the end a song gets: 0 is none, 1 is usual.</summary>
    public double Strength { get; set; } = 1;
    public double Volume { get; set; } = 1.0;
    public bool Muted { get; set; }
    public bool SendKeys { get; set; }
    /// <summary>The chosen piano, or null for the best one there is.</summary>
    public string? Sound { get; set; }
    public string? TargetTitle { get; set; }
    public string? TargetProcess { get; set; }
    public bool RequireFocus { get; set; } = true;
    public int CountIn { get; set; } = 3;
    /// <summary>Frames per second of the game. Everything about how keys are pressed follows from it.</summary>
    public int Fps { get; set; } = 60;
    /// <summary>What the sustain pedal is in the game.</summary>
    public Engine.GamePedal Pedal { get; set; }
    /// <summary>Uses all 88 keys, for games that have them.</summary>
    public bool Wide { get; set; }
    /// <summary>Tells the game how loud each chord is, for games that take that from Alt and a key.</summary>
    public bool Loudness { get; set; }
    // What versions up to 1.2 called two of these. Only ever read, so a new file doesn't have them.
    public bool Expressive { set { if (!value) Strength = 0; } }
    public int ShiftMs { set { if (value > 20) Fps = 30; } }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public RepeatMode Repeat { get; set; }
    public bool Dark { get; set; } = true;
    public bool OnTop { get; set; }
    public Shortcut PlayKey { get; set; } = new(Key.F4);
    public Shortcut StopKey { get; set; } = new(Key.F6);
    public Shortcut SlowerKey { get; set; } = new(Key.F7);
    public Shortcut FasterKey { get; set; } = new(Key.F8);
    public Shortcut PreviousKey { get; set; } = new(Key.F9);
    public Shortcut NextKey { get; set; } = new(Key.F10);

    const string SongFolder = "Pianofy Songs";
    public static string DefaultFolder => Path.Combine(
        Home ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), SongFolder);

    public static string? LoadWarning { get; private set; }
    public static string CrashLogPath => Path.Combine(Path.GetDirectoryName(FilePath)!, "crash.log");

    public static AppSettings Load()
    {
        LoadWarning = null;
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
                // Deserialising replaces the comparers, and Windows paths ignore case.
                s.Favorites = new(s.Favorites, StringComparer.OrdinalIgnoreCase);
                s.Midi = new(s.Midi, StringComparer.OrdinalIgnoreCase);
                s.Marks = new(s.Marks, StringComparer.OrdinalIgnoreCase);
                s.Folder = WhereNow(s.Folder);
                return s;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Keep the unreadable file for the user and start fresh.
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            LoadWarning = "Settings couldn't be read, so defaults were loaded. The old file was saved as settings.json.bad.";
        }
        return new();
    }

    /// <summary>Windows moves the Documents folder when OneDrive starts to back it up, and the songs go along.</summary>
    static string WhereNow(string folder) => Path.GetFileName(folder) == SongFolder && !Directory.Exists(folder)
        && folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase) ? DefaultFolder : folder;

    /// <summary>Everything kept about a song goes with it to its new place.</summary>
    public void Renamed(string from, string to)
    {
        if (Favorites.Remove(from)) Favorites.Add(to);
        foreach (var list in Playlists) list.Rename(from, to);
        if (Midi.Remove(from, out var midi)) Midi[to] = midi;
        if (Marks.Remove(from, out var mark)) Marks[to] = mark;
        if (from.Equals(LastSong, StringComparison.OrdinalIgnoreCase)) LastSong = to;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        SafeFile.Write(FilePath, JsonSerializer.Serialize(this, Json));
    }
}

static class SafeFile
{
    /// <summary>Writes beside the file and swaps it in, so a crash cannot leave half a song.</summary>
    public static void Write(string path, string text)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }
}
