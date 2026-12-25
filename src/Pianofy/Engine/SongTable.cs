using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Pianofy.Engine;

/// <summary>What is known about the recording of a song. Zero means unknown.</summary>
/// <param name="ByArtist">Found by its title and artist. Otherwise only the title matched, which is less certain.</param>
public readonly record struct SongFacts(double Seconds, double Bpm, bool ByArtist);

/// <summary>
/// The length and BPM of a million well-known songs, which help to guess the speed of a sheet from its title.
/// The table has no names in it, only a number made from each, and nothing is ever looked up online.
/// </summary>
/// <remarks>
/// Songs.bin holds where each of 65,536 lists ends, then for all songs the next 16 bits of their number, then their
/// lengths, then their BPM. One lookup in 3,000 finds a song that isn't there, so the notes always have a say too.
/// THIRD-PARTY.md says where the numbers come from.
/// </remarks>
public static partial class SongTable
{
    const int Lists = 65536, Songs = (Lists + 1) * 4;
    static readonly string Table = Path.Combine(AppContext.BaseDirectory, "Songs.bin");

    /// <summary>Looks a song up by its title and artist, then by its title alone.</summary>
    /// <returns>Null for a song that is not in the table, or if there is no table.</returns>
    public static SongFacts? Find(string title, string artist, string? table = null)
    {
        try
        {
            // Only a few bytes of it are read, so it takes no memory and no time when the app opens.
            using var file = File.OpenHandle(table ?? Table);
            return Find(file, title, artist);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static SongFacts? Find(SafeFileHandle table, string title, string artist)
    {
        // "Golden Hour (JVKE)" and "JVKE - Golden Hour" are common ways to name a sheet too.
        string inside = Brackets().Match(title).Groups[1].Value, plain = Extras().Replace(title, " ");
        foreach (string name in new[] { title, plain })
            foreach (string by in new[] { artist, inside })
                if (Look(table, Key(name, by)) is { } both) return both with { ByArtist = true };
        if (Look(table, Key(artist, title)) is { } swapped) return swapped with { ByArtist = true };
        return Look(table, Key(title, null)) ?? Look(table, Key(plain, null));
    }

    [GeneratedRegex(@"[(\[]([^()\[\]]+)[)\]]")]
    private static partial Regex Brackets();
    [GeneratedRegex(@"\b(piano|sheets?|roblox|virtual|easy|hard|tutorial|cover|full|version|arrangement|(main )?theme|ost|(op|ed|opening|ending) ?\d*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Extras();

    static SongFacts? Look(SafeFileHandle table, ulong? key)
    {
        if (key is not { } number) return null;
        int list = (int)(number >> 48), count = Read<int>(table, Lists * 4), from = Read<int>(table, list * 4), to = Read<int>(table, list * 4 + 4);
        if (to <= from) return null;
        var songs = new ushort[to - from];
        RandomAccess.Read(table, MemoryMarshal.AsBytes(songs.AsSpan()), Songs + from * 2);
        int at = Array.IndexOf(songs, (ushort)(number >> 32));
        if (at < 0) return null;
        long lengths = Songs + count * 2L, song = lengths + from + at;
        return new(FromCode(Read<byte>(table, song), 20, 0.0165), FromCode(Read<byte>(table, song + count), 40, 0.008), false);
    }

    static T Read<T>(SafeFileHandle table, long at) where T : unmanaged
    {
        T value = default;
        RandomAccess.Read(table, MemoryMarshal.AsBytes(new Span<T>(ref value)), at);
        return value;
    }

    /// <summary>One byte goes from 20 seconds to 22 minutes in steps of 1.65%, or from 40 to 305 BPM in steps of 0.8%.</summary>
    static double FromCode(byte code, double least, double step) => code == 0 ? 0 : least * Math.Exp((code - 1) * step);

    /// <summary>The number of a title and its artist, or of the title alone. Null if there is nothing to go by.</summary>
    static ulong? Key(string title, string? artist)
    {
        string name = Title(title), by = artist is null ? "" : Artist(artist);
        if (name.Length == 0 || artist is not null && by.Length == 0) return null;
        const ulong Prime = 1099511628211;
        ulong key = 14695981039346656037;
        foreach (char c in name) key = (key ^ c) * Prime;
        if (artist is not null) key = (key ^ '|') * Prime;
        foreach (char c in by) key = (key ^ c) * Prime;
        key ^= key >> 32;
        key *= 0xd6e8feb86659fd93;
        return key ^ key >> 32;
    }

    // The table was made with exactly these rules, so changing them means making it again.
    static readonly string[] Guests = [" feat. ", " feat ", " ft. ", " ft ", " featuring "];
    static readonly string[] Partners = [" & ", ", ", " x ", " vs. ", " vs ", " and ", " with ", " / ", "; ", " \u00D7 ", " + "];

    /// <summary>A title without accents, spaces, punctuation, guests or anything in brackets.</summary>
    static string Title(string title)
    {
        var kept = new StringBuilder();
        int deep = 0;
        foreach (char c in title)
            if (c is '(' or '[' or '\uFF08' or '\u3010') deep++;
            else if (c is ')' or ']' or '\uFF09' or '\u3011') deep = Math.Max(0, deep - 1);
            else if (deep == 0) kept.Append(c);
        string plain = Letters(Before(kept.ToString(), Guests));
        return plain.Length > 0 ? plain : Letters(title);
    }

    /// <summary>The first artist's letters in alphabetical order, so "Yonezu Kenshi" is "Kenshi Yonezu" and "blink-182" is "Blink 182".</summary>
    static string Artist(string artist)
    {
        string first = Before(Before(artist, Guests), Partners);
        if (first.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && first.Length > 6) first = first[4..];
        char[] letters = Letters(first).ToCharArray();
        Array.Sort(letters);
        return new(letters);
    }

    static string Before(string text, string[] words)
    {
        foreach (string word in words)
            if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) is > 0 and var at) text = text[..at];
        return text;
    }

    internal static string Letters(string text) => string.Concat(text.Normalize(NormalizationForm.FormKD).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
