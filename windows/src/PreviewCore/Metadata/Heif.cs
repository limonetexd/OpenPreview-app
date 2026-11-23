using System.Buffers.Binary;
using System.Text;

namespace PreviewCore.Metadata;

/// <summary>
/// The parts of an ISO base media file (HEIF/HEIC/AVIF, ISO/IEC 23008-12) needed for metadata: where the EXIF and
/// XMP items are stored, and the bit depth of the primary image. Only reads; edits are done in place on the returned
/// ranges, so no box offsets change.
/// </summary>
public sealed class HeifFile
{
    /// <summary>One item: id, four-character type, MIME content type (for "mime" items), extents as file ranges.</summary>
    public sealed record Item(uint Id, string Type, string? ContentType, IReadOnlyList<(long Offset, long Length)> Extents);

    public IReadOnlyList<Item> Items { get; private init; } = [];
    public uint PrimaryItem { get; private init; }
    /// <summary>Bits per channel of the primary image ('pixi' property), when declared.</summary>
    public int? BitsPerChannel { get; private init; }

    /// <summary>File range of each EXIF item's TIFF data (after the 4-byte header offset and its "Exif\0\0" prefix).</summary>
    public IEnumerable<(int Offset, int Length)> ExifBlobs(ReadOnlySpan<byte> data)
    {
        var result = new List<(int, int)>();
        foreach (var item in Items)
        {
            if (item.Type != "Exif" || item.Extents is not [var (off, len)] || len < 4 || off + len > data.Length) continue;
            long skip = BinaryPrimitives.ReadUInt32BigEndian(data[(int)off..]);
            if (4 + skip >= len) continue;
            result.Add(((int)(off + 4 + skip), (int)(len - 4 - skip)));
        }
        return result;
    }

    /// <summary>File range of each XMP packet (a "mime" item of type application/rdf+xml).</summary>
    public IEnumerable<(int Offset, int Length)> XmpPackets(int fileLength) =>
        Items.Where(i => i.Type == "mime" && i.ContentType == "application/rdf+xml" && i.Extents is [var (o, l)] && o + l <= fileLength)
            .Select(i => ((int)i.Extents[0].Offset, (int)i.Extents[0].Length)).ToList();

    public static HeifFile? Parse(byte[] data)
    {
        try
        {
            foreach (var (type, start, end) in Boxes(data, 0, data.Length))
            {
                if (type == "meta") return ParseMeta(data, start + 4, end);   // full box: skip version and flags
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // truncated or inconsistent box: no metadata
        }
        return null;
    }

    /// <summary>Child boxes in [start, end): type, payload start, payload end.</summary>
    private static IEnumerable<(string Type, int Start, int End)> Boxes(byte[] d, int start, int end)
    {
        int i = start;
        while (i + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(i));
            string type = Encoding.ASCII.GetString(d, i + 4, 4);
            int header = 8;
            if (size == 1)
            {
                if (i + 16 > end) yield break;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(i + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - i;
            }
            if (size < header || i + size > end) yield break;
            yield return (type, i + header, (int)(i + size));
            i += (int)size;
        }
    }

    private static HeifFile ParseMeta(byte[] d, int start, int end)
    {
        uint primary = 0;
        var infos = new List<(uint Id, string Type, string? Content)>();
        var locations = new Dictionary<uint, List<(long, long)>>();
        int idat = -1;
        var properties = new List<(string Type, int Start, int End)>();
        var associations = new Dictionary<uint, List<int>>();
        foreach (var (type, s, e) in Boxes(d, start, end))
        {
            switch (type)
            {
                case "pitm":
                    primary = d[s] == 0 ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(s + 4)) : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(s + 4));
                    break;
                case "iinf":
                {
                    int p = s + 4 + (d[s] == 0 ? 2 : 4);
                    foreach (var (t, ps, pe) in Boxes(d, p, e))
                        if (t == "infe" && Infe(d, ps, pe) is { } info) infos.Add(info);
                    break;
                }
                case "iloc":
                    Iloc(d, s, e, locations);
                    break;
                case "idat":
                    idat = s;
                    break;
                case "iprp":
                    foreach (var (t, ps, pe) in Boxes(d, s, e))
                    {
                        if (t == "ipco") properties.AddRange(Boxes(d, ps, pe));
                        else if (t == "ipma") Ipma(d, ps, pe, associations);
                    }
                    break;
            }
        }
        var items = new List<Item>();
        foreach (var (id, type, content) in infos)
        {
            var extents = locations.GetValueOrDefault(id) ?? [];
            // construction method 1 (offsets inside idat) is encoded as negative offsets by Iloc
            var resolved = extents.Select(x => x.Item1 < 0 ? (idat < 0 ? -1 : idat + (-x.Item1 - 1), x.Item2) : x).ToList();
            if (resolved.All(x => x.Item1 >= 0)) items.Add(new Item(id, type, content, resolved));
        }
        int? bits = null;
        foreach (int index in associations.GetValueOrDefault(primary) ?? [])
        {
            if (index < 1 || index > properties.Count) continue;
            var (t, ps, pe) = properties[index - 1];
            if (t == "pixi" && pe - ps >= 6 && d[ps + 4] > 0) bits = d[ps + 5];
        }
        return new HeifFile { Items = items, PrimaryItem = primary, BitsPerChannel = bits };
    }

    private static (uint, string, string?)? Infe(byte[] d, int s, int e)
    {
        int version = d[s];
        int p = s + 4;
        if (version < 2)
        {
            uint legacyId = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p));
            p += 4;
            string name = CString(d, ref p, e);
            _ = name;
            return (legacyId, "mime", CString(d, ref p, e));
        }
        uint id = version == 2 ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
        p += version == 2 ? 2 : 4;
        p += 2;   // protection index
        string type = Encoding.ASCII.GetString(d, p, 4);
        p += 4;
        CString(d, ref p, e);   // item name
        string? content = type == "mime" && p < e ? CString(d, ref p, e) : null;
        return (id, type, content);
    }

    private static string CString(byte[] d, ref int p, int end)
    {
        int z = Array.IndexOf(d, (byte)0, p, Math.Max(0, end - p));
        if (z < 0) z = end;
        var s = Encoding.UTF8.GetString(d, p, z - p);
        p = Math.Min(end, z + 1);
        return s;
    }

    private static void Iloc(byte[] d, int s, int e, Dictionary<uint, List<(long, long)>> locations)
    {
        int version = d[s];
        int p = s + 4;
        int offsetSize = d[p] >> 4, lengthSize = d[p] & 15, baseSize = d[p + 1] >> 4, indexSize = version is 1 or 2 ? d[p + 1] & 15 : 0;
        p += 2;
        uint count = version < 2 ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
        p += version < 2 ? 2 : 4;
        for (uint i = 0; i < count && p < e; i++)
        {
            uint id = version < 2 ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
            p += version < 2 ? 2 : 4;
            int method = 0;
            if (version is 1 or 2)
            {
                method = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)) & 15;
                p += 2;
            }
            p += 2;   // data reference index
            long baseOffset = Read(d, ref p, baseSize);
            int extents = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p));
            p += 2;
            var list = new List<(long, long)>();
            for (int k = 0; k < extents; k++)
            {
                Read(d, ref p, indexSize);
                long off = baseOffset + Read(d, ref p, offsetSize), len = Read(d, ref p, lengthSize);
                // method 0: file offset; method 1: offset in the idat box (marked negative, resolved later)
                if (method == 0) list.Add((off, len));
                else if (method == 1) list.Add((-off - 1, len));
            }
            if (list.Count == extents) locations[id] = list;
        }
    }

    private static long Read(byte[] d, ref int p, int size)
    {
        long v = size switch
        {
            0 => 0,
            4 => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p)),
            8 => (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(p)),
            _ => throw new ArgumentOutOfRangeException(nameof(size)),
        };
        p += size;
        return v;
    }

    private static void Ipma(byte[] d, int s, int e, Dictionary<uint, List<int>> associations)
    {
        int version = d[s];
        bool wide = (d[s + 3] & 1) != 0;
        int p = s + 4;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
        p += 4;
        for (uint i = 0; i < count && p < e; i++)
        {
            uint id = version < 1 ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)) : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
            p += version < 1 ? 2 : 4;
            int n = d[p++];
            var list = new List<int>(n);
            for (int k = 0; k < n; k++)
            {
                if (wide)
                {
                    list.Add(BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)) & 0x7FFF);
                    p += 2;
                }
                else
                {
                    list.Add(d[p++] & 0x7F);
                }
            }
            associations[id] = list;
        }
    }
}
