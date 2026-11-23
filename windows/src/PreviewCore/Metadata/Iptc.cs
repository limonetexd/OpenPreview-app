using System.Buffers.Binary;
using System.Text;

namespace PreviewCore.Metadata;

/// <summary>
/// IPTC-IIM "application record" (record 2) as an ImageIO-style {IPTC} dictionary. Key names are ImageIO's public
/// kCGImagePropertyIPTC* values; repeatable datasets (Keywords, By-line, ...) become string arrays.
/// Stored in JPEG APP13 (Photoshop resource 0x0404) and in TIFF tag 33723.
/// </summary>
public static class Iptc
{
    public const ushort TiffTag = 33723;

    private sealed record Dataset(byte Number, string Name, bool Repeatable);

    // Which datasets ImageIO returns as arrays is inferred from the IIM "repeatable" flags (Keywords is an array in
    // Preview's Inspector code: macos/Sources/OpenPreview/Inspector.swift loadKeywords).
    private static readonly Dataset[] s_datasets =
    [
        new(3, "ObjectTypeReference", false), new(4, "ObjectAttributeReference", true), new(5, "ObjectName", false),
        new(7, "EditStatus", false), new(8, "EditorialUpdate", false), new(10, "Urgency", false),
        new(12, "SubjectReference", true), new(15, "Category", false), new(20, "SupplementalCategory", true),
        new(22, "FixtureIdentifier", false), new(25, "Keywords", true), new(26, "ContentLocationCode", true),
        new(27, "ContentLocationName", true), new(30, "ReleaseDate", false), new(35, "ReleaseTime", false),
        new(37, "ExpirationDate", false), new(38, "ExpirationTime", false), new(40, "SpecialInstructions", false),
        new(42, "ActionAdvised", false), new(45, "ReferenceService", true), new(47, "ReferenceDate", true),
        new(50, "ReferenceNumber", true), new(55, "DateCreated", false), new(60, "TimeCreated", false),
        new(62, "DigitalCreationDate", false), new(63, "DigitalCreationTime", false), new(65, "OriginatingProgram", false),
        new(70, "ProgramVersion", false), new(75, "ObjectCycle", false), new(80, "By-line", true),
        new(85, "By-lineTitle", true), new(90, "City", false), new(92, "SubLocation", false),
        new(95, "Province/State", false), new(100, "Country/PrimaryLocationCode", false),
        new(101, "Country/PrimaryLocationName", false), new(103, "OriginalTransmissionReference", false),
        new(105, "Headline", false), new(110, "Credit", false), new(115, "Source", false),
        new(116, "CopyrightNotice", false), new(118, "Contact", true), new(120, "Caption/Abstract", false),
        new(122, "Writer/Editor", true), new(130, "ImageType", false), new(131, "ImageOrientation", false),
        new(135, "LanguageIdentifier", false),
    ];

    private static readonly Dictionary<byte, Dataset> s_byNumber = s_datasets.ToDictionary(d => d.Number);
    private static readonly Dictionary<string, Dataset> s_byName = s_datasets.ToDictionary(d => d.Name);

    /// <summary>{IPTC} dictionary from IIM bytes; null when there is no record-2 dataset this table knows.</summary>
    public static ImageProperties? Parse(ReadOnlySpan<byte> iim)
    {
        bool utf8 = false;
        var values = new List<(Dataset Set, byte[] Raw)>();
        int i = 0;
        while (i + 5 <= iim.Length)
        {
            if (iim[i] != 0x1C) break;
            byte record = iim[i + 1], number = iim[i + 2];
            int len = BinaryPrimitives.ReadUInt16BigEndian(iim[(i + 3)..]);
            i += 5;
            if ((len & 0x8000) != 0)
            {
                // Extended dataset: the low bits give how many bytes hold the real length.
                int n = len & 0x7FFF;
                if (n is 0 or > 4 || i + n > iim.Length) break;
                len = 0;
                for (int k = 0; k < n; k++) len = (len << 8) | iim[i + k];
                i += n;
            }
            if (len < 0 || i + len > iim.Length) break;
            var raw = iim.Slice(i, len);
            i += len;
            if (record == 1 && number == 90) utf8 = raw.SequenceEqual("\u001B%G"u8);
            else if (record == 2 && s_byNumber.TryGetValue(number, out var set)) values.Add((set, raw.ToArray()));
        }
        if (values.Count == 0) return null;
        var dict = new ImageProperties();
        foreach (var group in values.GroupBy(v => v.Set))
        {
            var texts = group.Select(v => Text(v.Raw, utf8)).ToArray();
            dict[group.Key.Name] = group.Key.Repeatable ? texts : texts[^1];
        }
        return dict;
    }

    /// <summary>UTF-8 when declared or valid, else Latin-1 (inferred; IIM without 1:90 has no defined charset).</summary>
    private static string Text(byte[] raw, bool utf8)
    {
        if (utf8) return Encoding.UTF8.GetString(raw).TrimEnd('\0');
        try { return new UTF8Encoding(false, true).GetString(raw).TrimEnd('\0'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(raw).TrimEnd('\0'); }
    }

    /// <summary>IIM bytes for an {IPTC} dictionary (UTF-8, declared with dataset 1:90); unknown keys are ignored.</summary>
    public static byte[] Build(IReadOnlyDictionary<string, object?> iptc)
    {
        var ms = new MemoryStream();
        Write(ms, 1, 90, "\u001B%G"u8);
        Write(ms, 2, 0, [0, 4]);   // record version 4
        foreach (var set in s_datasets)
        {
            if (!iptc.TryGetValue(set.Name, out var v) || v is null) continue;
            IEnumerable<string> items = v switch
            {
                string s => [s],
                System.Collections.IEnumerable e => e.Cast<object?>().Where(x => x != null).Select(x => Convert.ToString(x, System.Globalization.CultureInfo.InvariantCulture)!),
                _ => [Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!],
            };
            foreach (var item in set.Repeatable ? items : items.Take(1))
            {
                var bytes = Encoding.UTF8.GetBytes(item);
                if (bytes.Length <= 0x7FFF) Write(ms, 2, set.Number, bytes);
            }
        }
        return ms.ToArray();
    }

    private static void Write(MemoryStream ms, byte record, byte number, ReadOnlySpan<byte> value)
    {
        ms.WriteByte(0x1C);
        ms.WriteByte(record);
        ms.WriteByte(number);
        ms.WriteByte((byte)(value.Length >> 8));
        ms.WriteByte((byte)value.Length);
        ms.Write(value);
    }

    /// <summary>True when the dictionary has at least one value <see cref="Build"/> writes.</summary>
    public static bool HasValues(IReadOnlyDictionary<string, object?>? iptc) =>
        iptc != null && iptc.Any(kv => kv.Value != null && s_byName.ContainsKey(kv.Key));
}

/// <summary>One Photoshop image resource ("8BIM" block).</summary>
public sealed record PhotoshopResource(ushort Id, string Name, byte[] Data);

/// <summary>Photoshop image resource blocks, as stored in a JPEG APP13 segment after "Photoshop 3.0\0".</summary>
public static class PhotoshopResources
{
    public const ushort IptcId = 0x0404;
    public static ReadOnlySpan<byte> JpegHeader => "Photoshop 3.0\0"u8;

    public static List<PhotoshopResource> Parse(ReadOnlySpan<byte> data)
    {
        var list = new List<PhotoshopResource>();
        int i = 0;
        while (i + 12 <= data.Length)
        {
            var sig = data.Slice(i, 4);
            if (!sig.SequenceEqual("8BIM"u8) && !sig.SequenceEqual("MeSa"u8) && !sig.SequenceEqual("PHUT"u8)) break;
            ushort id = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 4)..]);
            int nameLen = data[i + 6];
            int p = i + 6 + 1 + nameLen;
            if (((1 + nameLen) & 1) != 0) p++;   // the Pascal name is padded to an even size
            if (p + 4 > data.Length) break;
            string name = Encoding.Latin1.GetString(data.Slice(i + 7, Math.Min(nameLen, data.Length - i - 7)));
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
            p += 4;
            if (p + size > data.Length) break;
            list.Add(new PhotoshopResource(id, name, data.Slice(p, (int)size).ToArray()));
            i = p + (int)size + (int)(size & 1);
        }
        return list;
    }

    public static byte[] Build(IEnumerable<PhotoshopResource> resources)
    {
        var ms = new MemoryStream();
        Span<byte> buf = stackalloc byte[4];
        foreach (var r in resources)
        {
            ms.Write("8BIM"u8);
            BinaryPrimitives.WriteUInt16BigEndian(buf, r.Id);
            ms.Write(buf[..2]);
            var name = Encoding.Latin1.GetBytes(r.Name);
            int n = Math.Min(name.Length, 255);
            ms.WriteByte((byte)n);
            ms.Write(name.AsSpan(0, n));
            if (((1 + n) & 1) != 0) ms.WriteByte(0);
            BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)r.Data.Length);
            ms.Write(buf);
            ms.Write(r.Data);
            if ((r.Data.Length & 1) != 0) ms.WriteByte(0);
        }
        return ms.ToArray();
    }
}
