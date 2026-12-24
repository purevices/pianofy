using System.IO;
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

public sealed class AppSettings
{
    /// <summary>Set PIANOFY_HOME to keep settings and songs in one folder of your choice.</summary>
    static readonly string? Home = Environment.GetEnvironmentVariable("PIANOFY_HOME");
    static readonly string FilePath = Path.Combine(
        Home ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pianofy"), "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Folder { get; set; } = DefaultFolder;
    public string? LastSong { get; set; }
    public HashSet<string> Favorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Playlist> Playlists { get; set; } = [];
    public Dictionary<string, MidiPrefs> Midi { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double Feel { get; set; } = 0.25;
    public double Mistakes { get; set; }
    public double Hold { get; set; } = 0.9;
    public bool Expressive { get; set; } = true;
    public bool SendKeys { get; set; }
    /// <summary>The chosen piano, or null for the best one there is.</summary>
    public string? Sound { get; set; }
    public string? TargetTitle { get; set; }
    public string? TargetProcess { get; set; }
    public bool RequireFocus { get; set; } = true;
    public int CountIn { get; set; } = 3;
    public int ShiftMs { get; set; } = 8;
    public RepeatMode Repeat { get; set; }
    public bool Dark { get; set; } = true;
    public bool OnTop { get; set; }
    public Shortcut PlayKey { get; set; } = new(Key.F4);
    public Shortcut StopKey { get; set; } = new(Key.F6);
    public Shortcut SlowerKey { get; set; } = new(Key.F7);
    public Shortcut FasterKey { get; set; } = new(Key.F8);
    public Shortcut PreviousKey { get; set; } = new(Key.F9);
    public Shortcut NextKey { get; set; } = new(Key.F10);

    public static string DefaultFolder => Path.Combine(
        Home ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pianofy Songs");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
                // Deserialising replaces the comparers, and Windows paths ignore case.
                s.Favorites = new(s.Favorites, StringComparer.OrdinalIgnoreCase);
                s.Midi = new(s.Midi, StringComparer.OrdinalIgnoreCase);
                return s;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Keep the unreadable file for the user and start fresh.
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return new();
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
