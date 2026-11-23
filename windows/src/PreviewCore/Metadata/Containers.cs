using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace PreviewCore.Metadata;

/// <summary>One JPEG marker segment before the scan data (payload excludes marker and length).</summary>
public sealed record JpegSegment(byte Marker, byte[] Payload)
{
    public const byte App0 = 0xE0, App1 = 0xE1, App2 = 0xE2, App13 = 0xED, Sos = 0xDA;
    private static readonly byte[] ExifHeader = "Exif\0\0"u8.ToArray();
    private static readonly byte[] XmpHeader = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();

    public bool IsExif => Marker == App1 && Payload.AsSpan().StartsWith(ExifHeader);
    public bool IsXmp => Marker == App1 && Payload.AsSpan().StartsWith(XmpHeader);
    public bool IsIcc => Marker == App2 && Payload.AsSpan().StartsWith("ICC_PROFILE\0"u8);

    public ReadOnlySpan<byte> ExifBlob => Payload.AsSpan(ExifHeader.Length);
    public string XmpText => Encoding.UTF8.GetString(Payload, XmpHeader.Length, Payload.Length - XmpHeader.Length);

    public static JpegSegment Exif(byte[] tiffBlob) => new(App1, [.. ExifHeader, .. tiffBlob]);
    public static JpegSegment Xmp(string text) => new(App1, [.. XmpHeader, .. Encoding.UTF8.GetBytes(text)]);
}

/// <summary>
/// JPEG marker-level reader/writer: segments up to the first SOS are parsed; everything from SOS on (entropy-coded data,
/// later markers, EOI) is kept byte for byte, so rewriting metadata never touches the compressed image.
/// </summary>
public static class JpegFile
{
    public static (List<JpegSegment> Segments, byte[] Scan)? Parse(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        var segments = new List<JpegSegment>();
        int i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF) return null;
            byte marker = data[i + 1];
            if (marker == 0xFF) { i++; continue; }                       // fill byte
            if (marker == JpegSegment.Sos) return (segments, data[i..]);
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }   // standalone markers
            int len = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 2));
            if (len < 2 || i + 2 + len > data.Length) return null;
            segments.Add(new JpegSegment(marker, data[(i + 4)..(i + 2 + len)]));
            i += 2 + len;
        }
        return null;
    }

    /// <summary>Serialises segments (payload ≤ 65533 bytes each) followed by the scan data; null when a segment is too big.</summary>
    public static byte[]? Build(IEnumerable<JpegSegment> segments, byte[] rest)
    {
        var ms = new MemoryStream();
        ms.WriteByte(0xFF);
        ms.WriteByte(0xD8);
        foreach (var s in segments)
        {
            if (s.Payload.Length > 65533) return null;
            ms.WriteByte(0xFF);
            ms.WriteByte(s.Marker);
            int len = s.Payload.Length + 2;
            ms.WriteByte((byte)(len >> 8));
            ms.WriteByte((byte)len);
            ms.Write(s.Payload);
        }
        ms.Write(rest);
        return ms.ToArray();
    }
}

/// <summary>One PNG chunk (type and data; the CRC is computed when writing).</summary>
public sealed record PngChunk(string Type, byte[] Data)
{
    public bool IsCritical => char.IsUpper(Type[0]);

    /// <summary>XMP lives in an iTXt chunk with keyword "XML:com.adobe.xmp".</summary>
    public bool IsXmp => Type == "iTXt" && Data.AsSpan().StartsWith("XML:com.adobe.xmp\0"u8);
}

/// <summary>PNG chunk-level reader/writer (CRC-32 recomputed on write).</summary>
public static class PngFile
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    public static List<PngChunk>? Parse(byte[] data)
    {
        if (!IsPng(data)) return null;
        var chunks = new List<PngChunk>();
        int i = 8;
        while (i + 12 <= data.Length)
        {
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i));
            if (len < 0 || i + 12 + len > data.Length) return null;
            string type = Encoding.ASCII.GetString(data, i + 4, 4);
            chunks.Add(new PngChunk(type, data[(i + 8)..(i + 8 + len)]));
            i += 12 + len;
            if (type == "IEND") break;
        }
        return chunks;
    }

    public static byte[] Build(IEnumerable<PngChunk> chunks)
    {
        var ms = new MemoryStream();
        ms.Write(Signature);
        Span<byte> four = stackalloc byte[4];
        foreach (var c in chunks)
        {
            BinaryPrimitives.WriteUInt32BigEndian(four, (uint)c.Data.Length);
            ms.Write(four);
            var typeBytes = Encoding.ASCII.GetBytes(c.Type);
            ms.Write(typeBytes);
            ms.Write(c.Data);
            uint crc = Crc32.Update(Crc32.Update(0xFFFFFFFF, typeBytes), c.Data) ^ 0xFFFFFFFF;
            BinaryPrimitives.WriteUInt32BigEndian(four, crc);
            ms.Write(four);
        }
        return ms.ToArray();
    }

    /// <summary>XMP text of an iTXt chunk (compressed or not); null when it is not XMP.</summary>
    public static string? XmpText(PngChunk c)
    {
        if (!c.IsXmp) return null;
        var d = c.Data;
        int p = "XML:com.adobe.xmp\0"u8.Length;
        if (p + 2 > d.Length) return null;
        bool compressed = d[p] == 1;
        p += 2;
        p = Array.IndexOf(d, (byte)0, p) + 1;    // language tag
        if (p <= 0) return null;
        p = Array.IndexOf(d, (byte)0, p) + 1;    // translated keyword
        if (p <= 0) return null;
        var payload = d.AsSpan(p);
        if (!compressed) return Encoding.UTF8.GetString(payload);
        using var z = new ZLibStream(new MemoryStream(payload.ToArray()), CompressionMode.Decompress);
        using var r = new StreamReader(z, Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>Uncompressed iTXt XMP chunk.</summary>
    public static PngChunk XmpChunk(string text) =>
        new("iTXt", [.. "XML:com.adobe.xmp\0"u8, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(text)]);
}

/// <summary>CRC-32 (ISO-HDLC, as used by PNG and zlib).</summary>
public static class Crc32
{
    private static readonly uint[] s_table = Build();

    private static uint[] Build()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = s_table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Update(0xFFFFFFFF, data) ^ 0xFFFFFFFF;
}

/// <summary>Text-level edits of XMP packets (location removal, orientation), keeping everything else verbatim.</summary>
public static partial class Xmp
{
    [GeneratedRegex(@"\s+[A-Za-z0-9_]*:GPS[A-Za-z0-9]*\s*=\s*(""[^""]*""|'[^']*')")]
    private static partial Regex GpsAttribute();

    [GeneratedRegex(@"<([A-Za-z0-9_]*:GPS[A-Za-z0-9]*)\b[^>]*/>")]
    private static partial Regex GpsEmptyElement();

    [GeneratedRegex(@"<([A-Za-z0-9_]*:GPS[A-Za-z0-9]*)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline)]
    private static partial Regex GpsElement();

    [GeneratedRegex(@"(tiff:Orientation\s*=\s*[""'])\d+([""'])")]
    private static partial Regex OrientationAttribute();

    [GeneratedRegex(@"(<tiff:Orientation>)\s*\d+\s*(</tiff:Orientation>)")]
    private static partial Regex OrientationElement();

    public static bool ContainsGps(string xmp) =>
        GpsAttribute().IsMatch(xmp) || GpsEmptyElement().IsMatch(xmp) || GpsElement().IsMatch(xmp);

    /// <summary>Removes every GPS* property (attribute or element form) of any namespace prefix (exif:GPSLatitude, ...).</summary>
    public static string RemoveGps(string xmp)
    {
        var s = GpsAttribute().Replace(xmp, "");
        s = GpsEmptyElement().Replace(s, "");
        return GpsElement().Replace(s, "");
    }

    /// <summary>
    /// Like <see cref="RemoveGps"/>, but each GPS property is overwritten with spaces so the packet keeps its exact byte
    /// length (for in-place rewrites inside TIFF and WebP files). Works on the raw UTF-8 bytes: matches start and end at
    /// ASCII markup characters, so no multi-byte character is split.
    /// </summary>
    public static byte[] BlankGps(ReadOnlySpan<byte> packet)
    {
        var chars = Encoding.Latin1.GetString(packet).ToCharArray();
        foreach (var re in new[] { GpsAttribute(), GpsEmptyElement(), GpsElement() })
        {
            foreach (Match m in re.Matches(new string(chars)))
                Array.Fill(chars, ' ', m.Index, m.Length);
        }
        return Encoding.Latin1.GetBytes(chars);
    }

    /// <summary>Updates tiff:Orientation when the packet has one (attribute or element form).</summary>
    public static string SetOrientation(string xmp, int orientation)
    {
        var s = OrientationAttribute().Replace(xmp, m => m.Groups[1].Value + orientation + m.Groups[2].Value);
        return OrientationElement().Replace(s, m => m.Groups[1].Value + orientation + m.Groups[2].Value);
    }
}

/// <summary>
/// Lossless metadata rewrites (Preview's CGImageDestinationCopyImageSource paths): remove GPS and/or set the EXIF
/// orientation without re-encoding pixels. Orientation is patched in place when the tag exists, so the file size stays
/// the same; GPS values are zeroed in place (EXIF) and removed from XMP.
/// </summary>
public static class LosslessEdit
{
    /// <summary>JPEG rewrite; null when the data is not a JPEG this code can parse.</summary>
    public static byte[]? Jpeg(byte[] data, bool removeGps, int? orientation)
    {
        if (JpegFile.Parse(data) is not var (segments, rest)) return null;
        var output = new List<JpegSegment>(segments.Count + 1);
        bool hadExif = false;
        foreach (var s in segments)
        {
            if (s.IsExif && !hadExif)
            {
                hadExif = true;
                var blob = s.ExifBlob.ToArray();
                if (ExifData.Parse(blob) is not { } exif) { output.Add(s); continue; }
                if (removeGps && exif.GpsIfd != null)
                {
                    blob = exif.WithoutGpsInPlace();
                    exif = ExifData.Parse(blob)!;
                }
                if (orientation is int o)
                {
                    blob = exif.WithShortInPlace(274, (ushort)o) ?? WithOrientation(exif, o);
                }
                output.Add(JpegSegment.Exif(blob));
                continue;
            }
            if (s.IsXmp)
            {
                var text = s.XmpText;
                var edited = removeGps ? Xmp.RemoveGps(text) : text;
                if (orientation is int xo) edited = Xmp.SetOrientation(edited, xo);
                output.Add(edited == text ? s : JpegSegment.Xmp(edited));
                continue;
            }
            output.Add(s);
        }
        if (!hadExif && orientation is int no && no != 1)
        {
            // No EXIF yet: add a minimal one right after JFIF (APP0) or at the start.
            var ifd0 = new TiffIfd();
            ifd0.Entries.Add(ExifData.Shorts(274, [no]));
            int at = output.FindLastIndex(x => x.Marker == JpegSegment.App0) + 1;
            output.Insert(at, JpegSegment.Exif(ExifData.Serialize(ifd0)));
        }
        return JpegFile.Build(output, rest);
    }

    /// <summary>Full re-serialisation with an orientation entry added (thumbnail dropped; used when the tag was missing).</summary>
    private static byte[] WithOrientation(ExifData exif, int orientation)
    {
        var ifd0 = exif.Ifd0;
        ifd0.Entries.RemoveAll(e => e.Tag == 274);
        ifd0.Entries.Add(ExifData.Shorts(274, [orientation], exif.BigEndian));
        return ExifData.Serialize(ifd0, exif.BigEndian);
    }

    /// <summary>PNG: GPS removed from eXIf (in place) and from XMP; null when the data is not a PNG.</summary>
    public static byte[]? PngRemoveGps(byte[] data)
    {
        if (PngFile.Parse(data) is not { } chunks) return null;
        var output = new List<PngChunk>(chunks.Count);
        foreach (var c in chunks)
        {
            if (c.Type == "eXIf" && ExifData.Parse(c.Data) is { GpsIfd: not null } exif)
            {
                output.Add(c with { Data = exif.WithoutGpsInPlace() });
                continue;
            }
            if (c.IsXmp && PngFile.XmpText(c) is { } text && Xmp.ContainsGps(text))
            {
                output.Add(PngFile.XmpChunk(Xmp.RemoveGps(text)));
                continue;
            }
            output.Add(c);
        }
        return PngFile.Build(output);
    }
}
