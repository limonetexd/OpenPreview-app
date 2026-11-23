using System.Buffers.Binary;
using System.Text;

namespace PreviewCore.Metadata;

/// <summary>TIFF field types (TIFF 6.0 / EXIF 2.32).</summary>
public enum TiffType : ushort
{
    Byte = 1, Ascii = 2, Short = 3, Long = 4, Rational = 5, SByte = 6, Undefined = 7,
    SShort = 8, SLong = 9, SRational = 10, Float = 11, Double = 12, Ifd = 13,
}

/// <summary>One IFD entry as stored, with the absolute positions needed for in-place patching.</summary>
public sealed class TiffEntry
{
    public ushort Tag { get; init; }
    public TiffType Type { get; init; }
    public uint Count { get; init; }
    /// <summary>Value bytes in the blob's byte order.</summary>
    public byte[] Data { get; init; } = [];
    /// <summary>Offset of the 12-byte entry inside the blob (-1 for entries built in memory).</summary>
    public int EntryOffset { get; init; } = -1;
    /// <summary>Offset of the value bytes inside the blob (inline value or pointed-to data).</summary>
    public int ValueOffset { get; init; } = -1;
}

/// <summary>Image file directory with its sub-directories.</summary>
public sealed class TiffIfd
{
    public List<TiffEntry> Entries { get; } = [];
    /// <summary>Sub-IFDs by pointer tag (34665 EXIF, 34853 GPS, 40965 interoperability).</summary>
    public Dictionary<ushort, TiffIfd> SubIfds { get; } = [];
    /// <summary>Offset of the IFD (its entry count) inside the blob (-1 when built in memory).</summary>
    public int Offset { get; init; } = -1;
    /// <summary>Following IFD (IFD1 holds the EXIF thumbnail).</summary>
    public TiffIfd? Next { get; set; }

    public TiffEntry? this[ushort tag] => Entries.Find(e => e.Tag == tag);
}

/// <summary>
/// EXIF/TIFF structure: header ("II"/"MM", 42, IFD0 offset), IFD0 with EXIF/GPS/interop sub-IFDs, IFD1 (thumbnail).
/// Parsed from the payload of a JPEG APP1 "Exif\0\0" segment, a PNG eXIf chunk or a WebP/HEIF Exif item.
/// Writing either patches values in place (same size, nothing moves — keeps maker notes valid) or re-serialises a
/// clean structure (IFD0 + EXIF + GPS, no thumbnail).
/// </summary>
public sealed class ExifData
{
    public const ushort ExifIfdPointer = 34665, GpsIfdPointer = 34853, InteropIfdPointer = 40965;
    public const ushort ThumbnailOffsetTag = 513, ThumbnailLengthTag = 514;

    public bool BigEndian { get; init; }
    public TiffIfd Ifd0 { get; init; } = new();
    public byte[] Source { get; init; } = [];

    public TiffIfd? ExifIfd => Ifd0.SubIfds.GetValueOrDefault(ExifIfdPointer);
    public TiffIfd? GpsIfd => Ifd0.SubIfds.GetValueOrDefault(GpsIfdPointer);

    public static int TypeSize(TiffType t) => t switch
    {
        TiffType.Byte or TiffType.Ascii or TiffType.SByte or TiffType.Undefined => 1,
        TiffType.Short or TiffType.SShort => 2,
        TiffType.Long or TiffType.SLong or TiffType.Float or TiffType.Ifd => 4,
        TiffType.Rational or TiffType.SRational or TiffType.Double => 8,
        _ => 0,
    };

    /// <summary>Parses an EXIF/TIFF blob; returns null when the header is invalid. Damaged directories are skipped, not fatal.</summary>
    public static ExifData? Parse(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < 8) return null;
        bool big;
        if (blob[0] == 'I' && blob[1] == 'I') big = false;
        else if (blob[0] == 'M' && blob[1] == 'M') big = true;
        else return null;
        if (U16(blob, 2, big) != 42) return null;
        var data = blob.ToArray();
        var visited = new HashSet<int>();
        var ifd0 = ReadIfd(data, (int)U32(data, 4, big), big, visited, 0, out int next) ?? new TiffIfd();
        // Top-level chain: IFD1 is the EXIF thumbnail; in a TIFF file every IFD is one page.
        var current = ifd0;
        for (int guard = 0; next != 0 && guard < 65536; guard++)
        {
            var ifd = ReadIfd(data, next, big, visited, 0, out next);
            if (ifd == null) break;
            current.Next = ifd;
            current = ifd;
        }
        return new ExifData { BigEndian = big, Ifd0 = ifd0, Source = data };
    }

    /// <summary>IFD0 and every following top-level IFD (TIFF pages; IFD1 = thumbnail in EXIF blobs).</summary>
    public IEnumerable<TiffIfd> Chain
    {
        get
        {
            for (var ifd = Ifd0; ifd != null; ifd = ifd.Next) yield return ifd;
        }
    }

    private static TiffIfd? ReadIfd(byte[] d, int offset, bool big, HashSet<int> visited, int depth, out int next)
    {
        next = 0;
        if (offset < 8 || offset + 2 > d.Length || depth > 4 || !visited.Add(offset)) return null;
        int n = U16(d, offset, big);
        if (n > 1000 || offset + 2 + n * 12 > d.Length) return null;
        var ifd = new TiffIfd { Offset = offset };
        for (int i = 0; i < n; i++)
        {
            int e = offset + 2 + i * 12;
            ushort tag = U16(d, e, big);
            var type = (TiffType)U16(d, e + 2, big);
            uint count = U32(d, e + 4, big);
            int size = TypeSize(type);
            if (size == 0) continue;
            long total = (long)size * count;
            if (total > d.Length) continue;
            int valueOffset = total <= 4 ? e + 8 : (int)U32(d, e + 8, big);
            if (valueOffset < 0 || valueOffset + total > d.Length) continue;
            var entry = new TiffEntry
            {
                Tag = tag, Type = type, Count = count, EntryOffset = e, ValueOffset = valueOffset,
                Data = d.AsSpan(valueOffset, (int)total).ToArray(),
            };
            if ((tag == ExifIfdPointer || tag == GpsIfdPointer || tag == InteropIfdPointer) && count == 1
                && (type == TiffType.Long || type == TiffType.Ifd))
            {
                var sub = ReadIfd(d, (int)U32(d, valueOffset, big), big, visited, depth + 1, out _);
                if (sub != null) ifd.SubIfds[tag] = sub;
                continue;   // pointer entries are rebuilt from SubIfds when serialising
            }
            ifd.Entries.Add(entry);
        }
        int nextAt = offset + 2 + n * 12;
        if (nextAt + 4 <= d.Length) next = (int)Math.Min(U32(d, nextAt, big), int.MaxValue);
        return ifd;
    }

    // MARK: Byte-order helpers

    public static ushort U16(ReadOnlySpan<byte> d, int o, bool big) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(d[o..]) : BinaryPrimitives.ReadUInt16LittleEndian(d[o..]);

    public static uint U32(ReadOnlySpan<byte> d, int o, bool big) =>
        big ? BinaryPrimitives.ReadUInt32BigEndian(d[o..]) : BinaryPrimitives.ReadUInt32LittleEndian(d[o..]);

    private static void W16(Span<byte> d, int o, ushort v, bool big)
    {
        if (big) BinaryPrimitives.WriteUInt16BigEndian(d[o..], v); else BinaryPrimitives.WriteUInt16LittleEndian(d[o..], v);
    }

    private static void W32(Span<byte> d, int o, uint v, bool big)
    {
        if (big) BinaryPrimitives.WriteUInt32BigEndian(d[o..], v); else BinaryPrimitives.WriteUInt32LittleEndian(d[o..], v);
    }

    // MARK: Values

    /// <summary>Decoded entry value: string (ASCII), byte[] (BYTE/UNDEFINED), or one number / array of numbers;
    /// RATIONAL/SRATIONAL become doubles.</summary>
    public object? Value(TiffEntry e) => DecodeValue(e, BigEndian);

    public static object? DecodeValue(TiffEntry e, bool big)
    {
        var d = e.Data;
        int n = (int)e.Count;
        switch (e.Type)
        {
            case TiffType.Ascii:
                return Encoding.UTF8.GetString(d).TrimEnd('\0', ' ');
            case TiffType.Byte:
            case TiffType.Undefined:
                return d;
            case TiffType.SByte:
                return n == 1 ? (int)(sbyte)d[0] : d.Select(b => (int)(sbyte)b).ToArray();
            case TiffType.Short:
            {
                var v = new int[n];
                for (int i = 0; i < n; i++) v[i] = U16(d, i * 2, big);
                return n == 1 ? v[0] : v;
            }
            case TiffType.SShort:
            {
                var v = new int[n];
                for (int i = 0; i < n; i++) v[i] = (short)U16(d, i * 2, big);
                return n == 1 ? v[0] : v;
            }
            case TiffType.Long:
            case TiffType.Ifd:
            {
                var v = new long[n];
                for (int i = 0; i < n; i++) v[i] = U32(d, i * 4, big);
                return n == 1 ? v[0] : v;
            }
            case TiffType.SLong:
            {
                var v = new long[n];
                for (int i = 0; i < n; i++) v[i] = (int)U32(d, i * 4, big);
                return n == 1 ? v[0] : v;
            }
            case TiffType.Rational:
            case TiffType.SRational:
            {
                var v = new double[n];
                for (int i = 0; i < n; i++)
                {
                    uint num = U32(d, i * 8, big), den = U32(d, i * 8 + 4, big);
                    double value = e.Type == TiffType.Rational ? (den == 0 ? 0 : (double)num / den) : (den == 0 ? 0 : (double)(int)num / (int)den);
                    v[i] = value;
                }
                return n == 1 ? v[0] : v;
            }
            case TiffType.Float:
            {
                var v = new double[n];
                for (int i = 0; i < n; i++) v[i] = BitConverter.Int32BitsToSingle((int)U32(d, i * 4, big));
                return n == 1 ? v[0] : v;
            }
            case TiffType.Double:
            {
                var v = new double[n];
                for (int i = 0; i < n; i++)
                {
                    ulong bits = big ? BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(i * 8)) : BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(i * 8));
                    v[i] = BitConverter.Int64BitsToDouble((long)bits);
                }
                return n == 1 ? v[0] : v;
            }
            default:
                return null;
        }
    }

    // MARK: In-place edits (blob size unchanged; returns the patched copy, or null when the edit needs re-serialising)

    /// <summary>Sets a SHORT tag of IFD0 in place (used for Orientation). Null when the tag is absent or not a SHORT.</summary>
    public byte[]? WithShortInPlace(ushort tag, ushort value) => WithShortInPlace(tag, value, allIfds: false);

    /// <summary>Same, for IFD0 only or for every top-level IFD (TIFF pages); null when any of them lacks the SHORT tag.</summary>
    public byte[]? WithShortInPlace(ushort tag, ushort value, bool allIfds)
    {
        var copy = (byte[])Source.Clone();
        foreach (var ifd in allIfds ? Chain : new[] { Ifd0 })
        {
            var e = ifd[tag];
            if (e is not { Type: TiffType.Short, Count: 1 }) return null;
            W16(copy, e.ValueOffset, value, BigEndian);
        }
        return copy;
    }

    /// <summary>
    /// Removes all GPS data in place: every GPS value byte is zeroed and the GPS directory is emptied (entry count 0,
    /// entries zeroed). The pointer stays (now to an empty directory), so nothing else moves. Covers every top-level
    /// IFD (each TIFF page can have its own GPS directory). Returns the original bytes when there is no GPS directory.
    /// </summary>
    public byte[] WithoutGpsInPlace()
    {
        var copy = (byte[])Source.Clone();
        foreach (var ifd in Chain)
        {
            if (ifd.SubIfds.GetValueOrDefault(GpsIfdPointer) is not { } gps) continue;
            foreach (var e in gps.Entries)
            {
                if (e.ValueOffset >= 0) copy.AsSpan(e.ValueOffset, e.Data.Length).Clear();
            }
            int n = U16(copy, gps.Offset, BigEndian);
            copy.AsSpan(gps.Offset + 2, n * 12).Clear();
            W16(copy, gps.Offset, 0, BigEndian);
            if (gps.Offset + 2 + n * 12 + 4 <= copy.Length) W32(copy, gps.Offset + 2 + n * 12, 0, BigEndian);
        }
        return copy;
    }

    /// <summary>True when any top-level IFD has a non-empty GPS directory.</summary>
    public bool HasGps => Chain.Any(i => i.SubIfds.GetValueOrDefault(GpsIfdPointer) is { Entries.Count: > 0 });

    // MARK: Adding tags to a TIFF file

    /// <summary>
    /// Adds the entries and sub-IFDs (EXIF, GPS) of <paramref name="extra"/> to page <paramref name="page"/> of a TIFF
    /// file without moving anything: the page's directory is written again at the end of the file with the extra
    /// entries, and the pointer to it is updated. Tags the page already has are kept as they are. Null when the file
    /// or page can't be parsed.
    /// </summary>
    public static byte[]? AddingTags(byte[] tiff, int page, TiffIfd extra)
    {
        if (Parse(tiff) is not { } file) return null;
        var chain = file.Chain.ToList();
        if (page < 0 || page >= chain.Count || chain[page].Offset < 0) return null;
        bool big = file.BigEndian;
        int dir = chain[page].Offset;
        int n = U16(tiff, dir, big);
        if (dir + 2 + n * 12 + 4 > tiff.Length) return null;
        var records = new List<(ushort Tag, byte[] Raw)>();
        for (int i = 0; i < n; i++)
        {
            var raw = tiff.AsSpan(dir + 2 + i * 12, 12).ToArray();
            records.Add((U16(raw, 0, big), raw));
        }
        uint next = U32(tiff, dir + 2 + n * 12, big);
        var have = records.Select(r => r.Tag).ToHashSet();
        var buf = new List<byte>(tiff.Length + 4096);
        buf.AddRange(tiff);
        foreach (var e in extra.Entries)
        {
            if (have.Contains(e.Tag) || e.Tag is ExifIfdPointer or GpsIfdPointer or InteropIfdPointer) continue;
            var raw = new byte[12];
            W16(raw, 0, e.Tag, big);
            W16(raw, 2, (ushort)e.Type, big);
            W32(raw, 4, e.Count, big);
            if (e.Data.Length <= 4)
            {
                e.Data.CopyTo(raw, 8);
            }
            else
            {
                if (buf.Count % 2 == 1) buf.Add(0);
                W32(raw, 8, (uint)buf.Count, big);
                buf.AddRange(e.Data);
            }
            records.Add((e.Tag, raw));
            have.Add(e.Tag);
        }
        foreach (var (tag, sub) in extra.SubIfds.OrderBy(kv => kv.Key))
        {
            if (have.Contains(tag) || (sub.Entries.Count == 0 && sub.SubIfds.Count == 0)) continue;
            if (buf.Count % 2 == 1) buf.Add(0);
            var raw = new byte[12];
            W16(raw, 0, tag, big);
            W16(raw, 2, (ushort)TiffType.Long, big);
            W32(raw, 4, 1, big);
            W32(raw, 8, (uint)buf.Count, big);
            WriteIfd(buf, sub, big);
            records.Add((tag, raw));
        }
        if (buf.Count % 2 == 1) buf.Add(0);
        int newDir = buf.Count;
        AddU16(buf, (ushort)records.Count, big);
        foreach (var (_, raw) in records.OrderBy(r => r.Tag)) buf.AddRange(raw);
        AddU32(buf, next, big);
        var output = buf.ToArray();
        if (page == 0)
        {
            W32(output, 4, (uint)newDir, big);
        }
        else
        {
            int prev = chain[page - 1].Offset;
            W32(output, prev + 2 + U16(output, prev, big) * 12, (uint)newDir, big);
        }
        return output;
    }

    // MARK: Serialising

    /// <summary>
    /// Clean re-serialisation of IFD0 (+ EXIF, GPS and interoperability sub-IFDs). The thumbnail IFD is dropped
    /// (it would show the unedited image). Entries are written sorted by tag, as TIFF requires.
    /// </summary>
    public static byte[] Serialize(TiffIfd ifd0, bool bigEndian = false)
    {
        var buf = new List<byte>(1024);
        buf.AddRange(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
        AddU16(buf, 42, bigEndian);
        AddU32(buf, 8, bigEndian);
        WriteIfd(buf, ifd0, bigEndian);
        return buf.ToArray();
    }

    private static void WriteIfd(List<byte> buf, TiffIfd ifd, bool big)
    {
        // Layout: [count][entries][next=0][out-of-line values][sub-IFDs...]
        var entries = ifd.Entries.Where(e => e.Tag is not (ExifIfdPointer or GpsIfdPointer or InteropIfdPointer)).ToList();
        var subs = ifd.SubIfds.Where(kv => kv.Value.Entries.Count > 0 || kv.Value.SubIfds.Count > 0).OrderBy(kv => kv.Key).ToList();
        var all = entries.Select(e => (e.Tag, Entry: (TiffEntry?)e, Sub: (TiffIfd?)null))
            .Concat(subs.Select(kv => (Tag: kv.Key, Entry: (TiffEntry?)null, Sub: (TiffIfd?)kv.Value)))
            .OrderBy(x => x.Tag).ToList();
        int start = buf.Count;
        int count = all.Count;
        AddU16(buf, (ushort)count, big);
        int entriesStart = buf.Count;
        buf.AddRange(new byte[count * 12]);
        AddU32(buf, 0, big);   // no next IFD
        var patches = new List<(int At, TiffIfd Sub)>();
        for (int i = 0; i < count; i++)
        {
            var (tag, entry, sub) = all[i];
            int e = entriesStart + i * 12;
            var span = new byte[12];
            if (sub != null)
            {
                W16(span, 0, tag, big);
                W16(span, 2, (ushort)TiffType.Long, big);
                W32(span, 4, 1, big);
                patches.Add((e + 8, sub));
            }
            else
            {
                var en = entry!;
                W16(span, 0, en.Tag, big);
                W16(span, 2, (ushort)en.Type, big);
                W32(span, 4, en.Count, big);
                if (en.Data.Length <= 4)
                {
                    en.Data.CopyTo(span, 8);
                }
                else
                {
                    if (buf.Count % 2 == 1) buf.Add(0);   // word alignment
                    W32(span, 8, (uint)buf.Count, big);
                    buf.AddRange(en.Data);
                }
            }
            for (int k = 0; k < 12; k++) buf[e + k] = span[k];
        }
        foreach (var (at, sub) in patches)
        {
            if (buf.Count % 2 == 1) buf.Add(0);
            var off = new byte[4];
            W32(off, 0, (uint)buf.Count, big);
            for (int k = 0; k < 4; k++) buf[at + k] = off[k];
            WriteIfd(buf, sub, big);
        }
        _ = start;
    }

    private static void AddU16(List<byte> buf, ushort v, bool big)
    {
        Span<byte> t = stackalloc byte[2];
        W16(t, 0, v, big);
        buf.Add(t[0]); buf.Add(t[1]);
    }

    private static void AddU32(List<byte> buf, uint v, bool big)
    {
        Span<byte> t = stackalloc byte[4];
        W32(t, 0, v, big);
        buf.Add(t[0]); buf.Add(t[1]); buf.Add(t[2]); buf.Add(t[3]);
    }

    // MARK: Building entries (in-memory, little-endian unless stated)

    public static TiffEntry Ascii(ushort tag, string s, bool big = false)
    {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        return new TiffEntry { Tag = tag, Type = TiffType.Ascii, Count = (uint)bytes.Length, Data = bytes };
    }

    public static TiffEntry Shorts(ushort tag, ReadOnlySpan<int> values, bool big = false)
    {
        var d = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++) W16(d, i * 2, (ushort)values[i], big);
        return new TiffEntry { Tag = tag, Type = TiffType.Short, Count = (uint)values.Length, Data = d };
    }

    public static TiffEntry Longs(ushort tag, ReadOnlySpan<long> values, bool big = false)
    {
        var d = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++) W32(d, i * 4, (uint)values[i], big);
        return new TiffEntry { Tag = tag, Type = TiffType.Long, Count = (uint)values.Length, Data = d };
    }

    public static TiffEntry Bytes(ushort tag, TiffType type, byte[] values) =>
        new() { Tag = tag, Type = type, Count = (uint)values.Length, Data = values };

    public static TiffEntry Rationals(ushort tag, ReadOnlySpan<double> values, bool signed = false, bool big = false)
    {
        var d = new byte[values.Length * 8];
        for (int i = 0; i < values.Length; i++)
        {
            var (num, den) = signed ? ToSRational(values[i]) : ToRational(values[i]);
            W32(d, i * 8, num, big);
            W32(d, i * 8 + 4, den, big);
        }
        return new TiffEntry { Tag = tag, Type = signed ? TiffType.SRational : TiffType.Rational, Count = (uint)values.Length, Data = d };
    }

    /// <summary>Closest fraction with a denominator up to 1 000 000 (continued fractions); exact for integers.</summary>
    public static (uint Num, uint Den) ToRational(double v)
    {
        if (!(v > 0)) return (0, 1);
        if (v >= uint.MaxValue) return (uint.MaxValue, 1);
        if (v == Math.Floor(v)) return ((uint)v, 1);
        long h0 = 0, h1 = 1, k0 = 1, k1 = 0;
        double x = v;
        for (int i = 0; i < 32; i++)
        {
            long a = (long)Math.Floor(x);
            long h2 = a * h1 + h0, k2 = a * k1 + k0;
            if (k2 > 1_000_000 || h2 > uint.MaxValue) break;
            (h0, h1, k0, k1) = (h1, h2, k1, k2);
            double frac = x - a;
            if (frac < 1e-12 || Math.Abs((double)h1 / k1 - v) < 1e-12) break;
            x = 1 / frac;
        }
        return ((uint)h1, (uint)Math.Max(k1, 1));
    }

    public static (uint Num, uint Den) ToSRational(double v)
    {
        var (n, d) = ToRational(Math.Abs(v));
        int sn = (int)Math.Min(n, int.MaxValue), sd = (int)Math.Min(d, int.MaxValue);
        return ((uint)(v < 0 ? -sn : sn), (uint)sd);
    }
}
