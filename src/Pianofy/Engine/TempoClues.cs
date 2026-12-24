using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Pianofy.Engine;

/// <summary>
/// Turns the start of a sheet into the numbers its tempo is judged by: how the hands move, how the harmony
/// changes, and what comes back after how many steps.
/// </summary>
/// <remarks>Each note is read once. Everything after that is counted 4, 16 or 64 chords at a time.</remarks>
static class TempoClues
{
    public const int Count = 43;
    /// <summary>Which clue is the logarithm of the chords per step.</summary>
    public const int PerStep = 1;
    /// <summary>Notes to read. More of the song hardly made guesses any better.</summary>
    public const int Most = 384;
    const int Room = Most + 16, Steps = 2048, Low = PianoLayout.Low;

    static ReadOnlySpan<byte> Lags => [1, 2, 4, 8, 16, 32];

    /// <returns>False when there are too few chords to go by.</returns>
    [SkipLocalsInit]
    public static bool Read(ReadOnlySpan<Note> notes, Span<float> clues)
    {
        // A chord is one number with a bit for each key, so its lowest and highest note take one instruction each.
        ref ulong chords = ref First(stackalloc ulong[Room]);
        ref int times = ref First(stackalloc int[Room]);
        nint at = -1;
        int last = -1;
        ulong chord = 0;
        var start = notes[..Math.Min(notes.Length, Most)];
        foreach (ref readonly var note in start)
        {
            int time = double.ConvertToIntegerNative<int>(note.Start * 4);
            nint fresh = time == last ? 0 : 1;
            at += fresh;
            chord = chord & (ulong)(fresh - 1) | 1UL << note.Pitch - Low;
            Unsafe.Add(ref chords, at) = chord;
            Unsafe.Add(ref times, at) = last = time;
        }
        nuint n = (nuint)(at + 1);
        float size = (float)start.Length / (int)n;
        n -= n % 16;
        while (n > 0 && (uint)HalfSteps(ref times, n) > Steps) n -= 16; // Unsigned, so a time too big to count is too long as well.
        if (n == 0) return false;
        float each = 1f / (int)n;

        // A row for each thing worth counting. The entry after the last repeats it, so nothing moves at the end.
        ref sbyte low = ref First(stackalloc sbyte[Room]), top = ref First(stackalloc sbyte[Room]), gap = ref First(stackalloc sbyte[Room]), row = ref First(stackalloc sbyte[Room]);
        for (nuint i = 0; i < n; i++)
        {
            ulong c = Unsafe.Add(ref chords, i);
            Unsafe.Add(ref low, i) = (sbyte)BitOperations.TrailingZeroCount(c);
            Unsafe.Add(ref top, i) = (sbyte)BitOperations.Log2(c);
        }
        Unsafe.Add(ref low, n) = Unsafe.Add(ref low, n - 1);
        Unsafe.Add(ref top, n) = Unsafe.Add(ref top, n - 1);
        Unsafe.Add(ref times, n) = Unsafe.Add(ref times, n - 1);
        for (nuint i = 0; i < n; i += 16)
            Vector128.NarrowWithSaturation(
                Vector128.NarrowWithSaturation(Next(ref times, i), Next(ref times, i + 4)),
                Vector128.NarrowWithSaturation(Next(ref times, i + 8), Next(ref times, i + 12))).StoreUnsafe(ref gap, i);
        Unsafe.Add(ref gap, n) = 0;

        float total = notes.Length / size;
        clues[0] = MathF.Log(total);
        clues[PerStep] = MathF.Log(total / Math.Max((float)(notes[^1].Start - notes[0].Start), 1));
        clues[2] = MathF.Log(size);
        clues[3] = Sum(ref low, n) * each;
        clues[4] = Sum(ref top, n) * each;
        Shares(ref gap, n, [4, 6, 8], clues[5..]);
        Shares(ref low, n, [54 - Low], clues[8..]);
        Shares(ref top, n, [61 - Low, 71 - Low], clues[9..]);
        Shares(ref Moves(ref gap, ref row, n), n, [0], clues[11..]);
        Shares(ref Moves(ref top, ref row, n), n, [0, 2, 11], clues[12..]);
        Shares(ref Moves(ref low, ref row, n), n, [0, 2, 11], clues[15..]);

        // Note names without their octave: how many a chord has, and how many are still there one to four chords later.
        ref ushort names = ref First(stackalloc ushort[Room]);
        Vector128<ushort> two = default, three = default;
        for (nuint i = 0; i < n; i += 8)
        {
            var v = Vector128.NarrowWithSaturation(
                Vector128.Narrow(Names(ref chords, i), Names(ref chords, i + 2)),
                Vector128.Narrow(Names(ref chords, i + 4), Names(ref chords, i + 6)));
            v.StoreUnsafe(ref names, i);
            v &= v - Vector128<ushort>.One; // Without the lowest name. What is left has at least two.
            two -= Vector128.GreaterThan(v, Vector128<ushort>.Zero);
            three -= Vector128.GreaterThan(v & v - Vector128<ushort>.One, Vector128<ushort>.Zero);
        }
        clues[18] = Vector128.Sum(two) * each;
        clues[19] = Vector128.Sum(three) * each;
        Kept(ref names, n, clues[20..25]);
        // The same for everything heard in 4, 16 and 64 chords in a row.
        nuint m = n / 4;
        for (int k = 25; k < 31; m /= 4, k += 2)
        {
            for (nuint i = 0; i < m; i++)
            {
                ulong four = Four(ref names, 4 * i);
                four |= four >> 32;
                Unsafe.Add(ref names, i) = (ushort)(four | four >> 16);
            }
            Kept(ref names, m, clues[k..(k + 2)]);
        }

        // A grid of half steps marking every chord (bit 7) and bass note (bit 6), and how often the marks come back.
        int first = times >> 1, length = HalfSteps(ref times, n), words = (length + 63) / 64;
        Span<byte> grid = stackalloc byte[Steps];
        grid[..(64 * words)].Clear();
        for (nuint i = 0; i < n; i += 16)
            (Vector128.LoadUnsafe(ref low, i) - Vector128.Create((sbyte)(55 - Low)) | Vector128.Create(sbyte.MinValue)).StoreUnsafe(ref row, i);
        for (nuint i = 0; i < n; i++) Unsafe.Add(ref First(grid), (Unsafe.Add(ref times, i) >> 1) - first) = (byte)Unsafe.Add(ref row, i);
        ref ulong chordsAt = ref First(stackalloc ulong[Steps / 64 + 1]), bassAt = ref First(stackalloc ulong[Steps / 64 + 1]);
        chordsAt = bassAt = 0;
        for (int w = 0; w < words; w++)
        {
            ulong c = 0, b = 0;
            for (int i = 0; i < 64; i += 16)
            {
                var marks = Vector128.LoadUnsafe(ref First(grid), (nuint)(64 * w + i));
                c |= (ulong)marks.ExtractMostSignificantBits() << i;
                b |= (ulong)(marks + marks).ExtractMostSignificantBits() << i;
            }
            Unsafe.Add(ref chordsAt, w + 1) = c;
            Unsafe.Add(ref bassAt, w + 1) = b;
        }
        Returns(ref chordsAt, words, length, clues[31..]);
        Returns(ref bassAt, words, length, clues[37..]);
        return true;
    }

    static int HalfSteps(ref int times, nuint n) => (Unsafe.Add(ref times, n - 1) >> 1) - (times >> 1) + 1;

    static ref T First<T>(Span<T> row) => ref MemoryMarshal.GetReference(row);

    static Vector128<int> Next(ref int times, nuint i) => Vector128.LoadUnsafe(ref times, i + 1) - Vector128.LoadUnsafe(ref times, i);

    static float Sum(ref sbyte row, nuint n)
    {
        var sum = Vector128<short>.Zero;
        for (nuint i = 0; i < n; i += 16)
        {
            var v = Vector128.LoadUnsafe(ref row, i);
            sum += Vector128.WidenLower(v) + Vector128.WidenUpper(v);
        }
        return Vector128.Sum(sum);
    }

    /// <summary>The share of a row above each limit.</summary>
    static void Shares(ref sbyte row, nuint n, ReadOnlySpan<sbyte> limits, Span<float> shares)
    {
        for (int k = 0; k < limits.Length; k++)
        {
            var limit = Vector128.Create(limits[k]);
            var over = Vector128<sbyte>.Zero; // At most 24 rounds, so the counts fit.
            for (nuint i = 0; i < n; i += 16) over -= Vector128.GreaterThan(Vector128.LoadUnsafe(ref row, i), limit);
            shares[k] = (float)Vector128.Sum(Vector128.WidenLower(over) + Vector128.WidenUpper(over)) / (int)n;
        }
    }

    /// <summary>How far each value is from the one after it.</summary>
    static ref sbyte Moves(ref sbyte row, ref sbyte moves, nuint n)
    {
        for (nuint i = 0; i < n; i += 16)
            Vector128.Abs(Vector128.LoadUnsafe(ref row, i + 1) - Vector128.LoadUnsafe(ref row, i)).StoreUnsafe(ref moves, i);
        return ref moves;
    }

    static Vector128<ulong> Names(ref ulong chords, nuint i)
    {
        var c = Vector128.LoadUnsafe(ref chords, i);
        c |= c >>> 48;
        c |= c >>> 24;
        return (c | c >>> 12) & Vector128.Create(0xFFFUL);
    }

    static ulong Four(ref ushort names, nuint i) => Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref names, i)));

    /// <summary>How many names an entry has, then what share of them is heard again one to four entries later.</summary>
    static void Kept(ref ushort names, nuint n, Span<float> kept)
    {
        Vector128<ushort>.Zero.StoreUnsafe(ref names, n); // Nothing comes after the end.
        int all = 0, one = 0, two = 0, three = 0, four = 0;
        for (nuint i = 0; i < n; i += 4)
        {
            ulong now = Four(ref names, i);
            all += BitOperations.PopCount(now);
            one += BitOperations.PopCount(now & Four(ref names, i + 1));
            two += BitOperations.PopCount(now & Four(ref names, i + 2));
            three += BitOperations.PopCount(now & Four(ref names, i + 3));
            four += BitOperations.PopCount(now & Four(ref names, i + 4));
        }
        float share = 1f / Math.Max(all, 1);
        kept[0] = (float)all / Math.Max((int)n, 1);
        kept[1] = one * share;
        if (kept.Length == 2) return;
        kept[2] = two * share;
        kept[3] = three * share;
        kept[4] = four * share;
    }

    /// <summary>How often marks come back after each lag, from 0 for what chance would give to 1 for always.</summary>
    static void Returns(ref ulong marks, int words, float length, Span<float> returns)
    {
        int all = 0;
        for (int w = 1; w <= words; w++) all += BitOperations.PopCount(Unsafe.Add(ref marks, w));
        float chance = all * all / length;
        for (int k = 0; k < Lags.Length; k++)
        {
            int lag = Lags[k], again = 0;
            for (int w = 1; w <= words; w++)
                again += BitOperations.PopCount(Unsafe.Add(ref marks, w) & (Unsafe.Add(ref marks, w) << lag | Unsafe.Add(ref marks, w - 1) >> 64 - lag));
            returns[k] = all > chance ? (again - chance) / (all - chance) : 0;
        }
    }
}
