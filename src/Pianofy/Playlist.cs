namespace Pianofy;

/// <summary>A named, ordered list of songs. It points at files, so removing a song here never deletes it.</summary>
public sealed class Playlist
{
    public string Name { get; set; } = "";
    public List<string> Songs { get; set; } = [];

    public int IndexOf(string path) => Songs.FindIndex(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <returns>False when the song was already there.</returns>
    public bool Add(string path)
    {
        if (IndexOf(path) >= 0) return false;
        Songs.Add(path);
        return true;
    }

    public void Remove(string path) { if (IndexOf(path) is >= 0 and var i) Songs.RemoveAt(i); }

    public void Rename(string from, string to)
    {
        if (IndexOf(from) is not (>= 0 and var i)) return;
        if (IndexOf(to) is var same && same >= 0 && same != i) Songs.RemoveAt(i); else Songs[i] = to;
    }

    /// <summary>Puts a song next to another one, or at the end when there is no other.</summary>
    public void Move(string path, string? beside, bool below)
    {
        if (beside is not null && beside.Equals(path, StringComparison.OrdinalIgnoreCase)) return;
        Remove(path);
        int at = beside is null ? -1 : IndexOf(beside);
        Songs.Insert(at < 0 ? Songs.Count : below ? at + 1 : at, path);
    }
}

/// <summary>What the song list shows: everything, favourites, or one playlist.</summary>
public sealed record Source(Playlist? Playlist = null, bool Favorites = false)
{
    public static readonly Source All = new();
}

public sealed record SourceRow(Source Source, string Name, string Icon, int Count);
