using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Pianofy.Engine;

/// <summary>
/// A SoundFont in less than half the space, with every bit kept. Each sample is guessed from the ones before it, as FLAC does it,
/// and only what the guess missed is stored. Parts can be unpacked beside each other, so a piano opens almost as fast as before.
/// </summary>
public static class PackedFont
{
    /// <summary>Files of this kind sit next to the SoundFonts.</summary>
    public const string Extension = ".piano";
    static ReadOnlySpan<byte> Magic => "PIANOFY1"u8;
    // A part is unpacked on its own. Its frames each have their own way of guessing.
    const int Part = 1 << 16, Frame = 4096, Group = 128, Most = 32, Precision = 15, Escape = 24;
    const int HeadSize = 8 + 4 * 4;

    // Layout: magic, bytes before the samples, samples, bytes after them, parts; then the parts' sizes, both ends, and the parts.

    public static byte[] Pack(byte[] font)
    {
        var (start, count) = FindSamples(font);
        var samples = MemoryMarshal.Cast<byte, short>(font.AsSpan(start, count * 2)).ToArray();
        var parts = new byte[(count + Part - 1) / Part][];
        Parallel.For(0, parts.Length, i => parts[i] = PackPart(samples.AsSpan(i * Part, Math.Min(Part, count - i * Part))));
        int end = start + count * 2;
        using var file = new MemoryStream();
        using var write = new BinaryWriter(file);
        write.Write(Magic);
        foreach (int x in (int[])[start, count, font.Length - end, parts.Length, .. parts.Select(p => p.Length)]) write.Write(x);
        write.Write(font.AsSpan(0, start));
        write.Write(font.AsSpan(end));
        foreach (var part in parts) write.Write(part);
        return file.ToArray();
    }

    /// <summary>Gives back the SoundFont exactly as it was, a piece at a time, so it is never in memory twice.</summary>
    /// <exception cref="InvalidDataException">The file is damaged or something else. Reading the stream can tell that too.</exception>
    public static Stream Unpack(byte[] file) => new Unpacked(file);

    sealed class Unpacked : Stream
    {
        const int Ahead = 64; // Parts unpacked together, 8 MB.
        readonly byte[] file;
        readonly int start, count, after, head;
        readonly int[] from;
        readonly byte[] piece = new byte[Ahead * Part * 2];
        int pieceAt, pieceLength, next;
        long position;
        bool begun, ended;

        public Unpacked(byte[] file)
        {
            this.file = file;
            if (file.Length < HeadSize || !file.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("This is not a packed piano.");
            int Number(int at) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(8 + 4 * at));
            (start, count, after) = (Number(0), Number(1), Number(2));
            int parts = Number(3);
            head = HeadSize + 4 * parts;
            if (start < 0 || count < 0 || after < 0 || parts != (count + Part - 1L) / Part || (long)head + start + after > file.Length)
                throw new InvalidDataException("This piano is damaged.");
            from = new int[parts + 1];
            from[0] = head + start + after;
            for (int i = 0; i < parts; i++)
            {
                int size = Number(4 + i);
                if (size < 0 || size > file.Length - from[i]) throw new InvalidDataException("This piano is damaged.");
                from[i + 1] = from[i] + size;
            }
            if (from[parts] != file.Length) throw new InvalidDataException("This piano is damaged.");
        }

        /// <summary>Fills all of it if it can, because the SoundFont reader asks for the recordings once and takes what it gets.</summary>
        public override int Read(Span<byte> into)
        {
            int done = 0;
            while (done < into.Length && (pieceAt < pieceLength || NextPiece()))
            {
                int length = Math.Min(into.Length - done, pieceLength - pieceAt);
                piece.AsSpan(pieceAt, length).CopyTo(into[done..]);
                pieceAt += length;
                position += length;
                done += length;
            }
            return done;
        }

        bool NextPiece()
        {
            pieceAt = 0;
            if (!begun) { begun = true; return Plain(head, start); }
            if (next < from.Length - 1)
            {
                int first = next, parts = Math.Min(Ahead, from.Length - 1 - first);
                int Samples(int part) => Math.Min(Part, count - part * Part);
                try
                {
                    Parallel.For(0, parts, i => UnpackPart(file.AsSpan(from[first + i], from[first + i + 1] - from[first + i]),
                        MemoryMarshal.Cast<byte, short>(piece.AsSpan(i * Part * 2, Samples(first + i) * 2))));
                }
                catch (AggregateException e) { throw new InvalidDataException("This piano is damaged.", e); }
                next += parts;
                pieceLength = ((parts - 1) * Part + Samples(next - 1)) * 2;
                return true;
            }
            if (ended) { pieceLength = 0; return false; }
            ended = true;
            return Plain(head + start, after);
        }

        bool Plain(int at, int length)
        {
            if (length > piece.Length) throw new InvalidDataException("This piano is damaged.");
            file.AsSpan(at, length).CopyTo(piece);
            pieceLength = length;
            return true;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => start + count * 2L + after;
        /// <summary>Only goes forward, which is all that reading a SoundFont needs.</summary>
        public override long Position
        {
            get => position;
            set
            {
                if (value < position) throw new NotSupportedException();
                while (position < value)
                {
                    if (pieceAt == pieceLength && !NextPiece()) throw new InvalidDataException("This piano is damaged.");
                    int length = (int)Math.Min(value - position, pieceLength - pieceAt);
                    pieceAt += length;
                    position += length;
                }
            }
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position + offset, _ => Length + offset };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    static (int Start, int Count) FindSamples(byte[] font)
    {
        // RIFF, size, sfbk, then chunks. The samples are the smpl chunk in the list called sdta.
        for (int at = 12; at + 8 <= font.Length;)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(font.AsSpan(at + 4));
            if (font.AsSpan(at, 4).SequenceEqual("smpl"u8)) return (at + 8, size / 2);
            at += font.AsSpan(at, 4).SequenceEqual("LIST"u8) ? 12 : 8 + size + (size & 1);
        }
        throw new InvalidDataException("There are no recordings in this SoundFont.");
    }

    // ---- one part ----
    static byte[] PackPart(ReadOnlySpan<short> samples)
    {
        // The guess looks back up to 32 samples, so there is silence in front of the first one.
        var padded = new short[Most + samples.Length];
        samples.CopyTo(padded.AsSpan(Most));
        var bits = new Writer();
        var missed = new uint[Frame];
        for (int at = 0; at < samples.Length; at += Frame)
        {
            int length = Math.Min(Frame, samples.Length - at);
            var (coefficients, order, shift) = Best(padded.AsSpan(at, Most + length));
            bits.Write((uint)order / 8, 3);
            if (order > 0)
            {
                bits.Write((uint)shift, 4);
                for (int i = Most - order; i < Most; i++) bits.Write((uint)coefficients[i] & 0xFFFF, 16);
            }
            for (int i = 0; i < length; i++)
            {
                int miss = padded[at + Most + i] - Guess(ref padded[at + i], ref coefficients[0], order, shift);
                missed[i] = (uint)(miss << 1 ^ miss >> 31);
            }
            for (int g = 0; g < length; g += Group)
            {
                var group = missed.AsSpan(g, Math.Min(Group, length - g));
                int low = LowBits(group);
                bits.Write((uint)low, 5);
                foreach (uint x in group)
                {
                    uint high = x >> low;
                    if (high < Escape) { bits.Write(1, (int)high + 1); bits.Write(x & (1u << low) - 1, low); }
                    else { bits.Write(1, Escape + 1); bits.Write(x, 32); }
                }
            }
        }
        return bits.Done();
    }

    static void UnpackPart(ReadOnlySpan<byte> data, Span<short> samples)
    {
        var padded = new short[Most + samples.Length];
        var coefficients = new short[Most];
        var bits = new Reader(data);
        for (int at = 0; at < samples.Length; at += Frame)
        {
            int length = Math.Min(Frame, samples.Length - at), order = (int)bits.Read(3) * 8, shift = 0;
            if (order > Most) throw new InvalidDataException("This piano is damaged.");
            if (order > 0)
            {
                shift = (int)bits.Read(4);
                Array.Clear(coefficients);
                for (int i = Most - order; i < Most; i++) coefficients[i] = (short)bits.Read(16);
            }
            for (int g = 0; g < length; g += Group)
            {
                int low = (int)bits.Read(5);
                for (int i = at + g, end = at + Math.Min(length, g + Group); i < end; i++)
                {
                    uint high = (uint)bits.Zeros();
                    uint x = high < Escape ? high << low | bits.Read(low) : bits.Read(16) << 16 | bits.Read(16);
                    int miss = (int)(x >> 1) ^ -(int)(x & 1);
                    padded[Most + i] = (short)(miss + Guess(ref padded[i], ref coefficients[0], order, shift));
                }
            }
        }
        padded.AsSpan(Most).CopyTo(samples);
    }

    /// <summary>Sums may run over 32 bits, but packing and unpacking do so alike, and that is all that counts.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Guess(ref short before, ref short coefficients, int order, int shift)
    {
        if (order == 0) return 0;
        int sum = 0;
        if (Sse2.IsSupported)
        {
            var total = Vector128<int>.Zero;
            for (int i = Most - order; i < Most; i += 8)
                total += Sse2.MultiplyAddAdjacent(Vector128.LoadUnsafe(ref before, (nuint)i), Vector128.LoadUnsafe(ref coefficients, (nuint)i));
            sum = Vector128.Sum(total);
        }
        else for (int i = Most - order; i < Most; i++) sum += Unsafe.Add(ref before, i) * Unsafe.Add(ref coefficients, i);
        return sum >> shift;
    }

    static int LowBits(ReadOnlySpan<uint> group)
    {
        (int best, long least) = (0, long.MaxValue);
        for (int low = 0; low < 20; low++)
        {
            long size = 0;
            foreach (uint x in group) size += x >> low < Escape ? (x >> low) + 1 + low : Escape + 33;
            if (size < least) (best, least) = (low, size);
        }
        return best;
    }

    /// <summary>The guess with the smallest misses, by the Levinson-Durbin method. The first 32 samples only come before the frame.</summary>
    static (short[] Coefficients, int Order, int Shift) Best(ReadOnlySpan<short> samples)
    {
        var none = (new short[Most], 0, 0);
        int n = samples.Length;
        if (n < 2 * Most + 64) return none;
        var x = new double[n];
        for (int i = 0; i < n; i++)
        {
            // Both ends fade in and out, or their edges would count as sound.
            double edge = Math.Min(1, Math.Min(i + 0.5, n - i - 0.5) / (n * 0.1));
            x[i] = samples[i] * (0.5 - 0.5 * Math.Cos(Math.PI * edge));
        }
        var similar = new double[Most + 1];
        for (int lag = 0; lag <= Most; lag++) for (int i = lag; i < n; i++) similar[lag] += x[i] * x[i - lag];
        if (similar[0] <= 0) return none;
        similar[0] *= 1 + 1e-9;

        var a = new double[Most + 1];
        double error = similar[0], least = 0.5 * n * Math.Log2(similar[0] / n + 0.1);
        (double[] A, int Order) best = ([], 0);
        for (int order = 1; order <= Most; order++)
        {
            double k = similar[order];
            for (int i = 1; i < order; i++) k -= a[i] * similar[order - i];
            k /= error;
            var old = (double[])a.Clone();
            a[order] = k;
            for (int i = 1; i < order; i++) a[i] = old[i] - k * old[order - i];
            error *= 1 - k * k;
            if (!(error > 0)) break;
            double size = 0.5 * n * Math.Log2(error / n + 0.1) + 16 * order;
            if (order % 8 == 0 && size < least) (least, best) = (size, ([.. a], order));
        }
        if (best.Order == 0) return none;
        double top = best.A.Max(Math.Abs);
        int shift = Math.Clamp(Precision - 1 - (int)Math.Floor(Math.Log2(top)) - 1, 0, 15);
        var whole = new short[Most];
        double left = 0; // What rounding took from one goes to the next.
        for (int i = 1; i <= best.Order; i++)
        {
            double exact = best.A[i] * (1 << shift) + left;
            int rounded = (int)Math.Clamp(Math.Round(exact), short.MinValue, short.MaxValue);
            left = exact - rounded;
            whole[Most - i] = (short)rounded;
        }
        return (whole, best.Order, shift);
    }

    // ---- bits, highest first ----
    sealed class Writer
    {
        readonly List<byte> bytes = [];
        ulong held;
        int count;

        public void Write(uint value, int bits)
        {
            held = held << bits | value;
            for (count += bits; count >= 8; count -= 8) bytes.Add((byte)(held >> count - 8));
        }

        public byte[] Done() { if (count > 0) Write(0, 8 - count); return [.. bytes]; }
    }

    ref struct Reader(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> data = data;
        ulong held; // The next bit is the highest one.
        int count, at;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Fill()
        {
            if (at + 8 <= data.Length)
            {
                held |= BinaryPrimitives.ReadUInt64BigEndian(data[at..]) >> count;
                int more = 63 - count >> 3;
                at += more;
                count += more * 8;
            }
            else for (; count <= 56; count += 8) held |= (ulong)(at < data.Length ? data[at++] : Past()) << 56 - count;
        }

        // A few empty bytes after the end are fine, more mean that the file is damaged.
        int extra;
        byte Past() => ++extra > 16 ? throw new InvalidDataException("This piano is damaged.") : (byte)0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Read(int bits)
        {
            if (count < bits) Fill();
            uint value = (uint)(held >> 1 >> 63 - bits);
            held <<= bits;
            count -= bits;
            return value;
        }

        /// <summary>How many zeros come before the next one, which is taken too.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Zeros()
        {
            if (count <= Escape) Fill();
            int zeros = BitOperations.LeadingZeroCount(held);
            if (zeros > Escape) throw new InvalidDataException("This piano is damaged.");
            held <<= zeros + 1;
            count -= zeros + 1;
            return zeros;
        }
    }
}
