using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using OpenPreview.Imaging.Wic;
using PreviewCore;
using PreviewCore.Metadata;
using Windows.Win32.Graphics.Imaging;

namespace OpenPreview.Imaging;

/// <summary>Metadata of one frame as ImageIO-style properties, plus the EXIF orientation stored in the file.</summary>
internal sealed class FrameMetadata
{
    public ImageProperties Properties { get; } = new();
    public int Orientation { get; set; } = 1;
    /// <summary>Bits per sample declared by the file, when the decoder's pixel format doesn't show it (HEIF).</summary>
    public int? Depth { get; set; }
}

/// <summary>
/// Metadata read from the file bytes for JPEG, PNG, TIFF, WebP and BMP: WIC does not expose PNG eXIf at all, and
/// parsing the bytes keeps values exactly as stored. Other formats go through the WIC metadata reader
/// (<see cref="FromWic"/>).
/// </summary>
internal static unsafe class FileMetadata
{
    public static List<FrameMetadata>? Read(byte[] data, string? uti) => uti switch
    {
        Formats.Jpeg => [Jpeg(data)],
        Formats.Png => [Png(data)],
        Formats.Tiff => Tiff(data),
        Formats.WebP => [WebP(data)],
        Formats.Bmp => [Bmp(data)],
        Formats.Heic or Formats.Heif or Formats.Avif => [Heif(data)],
        _ => null,
    };

    /// <summary>
    /// Formats whose WIC decoder applies the rotation itself: the HEIF decoder applies the irot/imir properties and
    /// reports orientation 1 (observed on Windows 11 with the HEIF extension), and HEIF's EXIF orientation is only
    /// informational. No EXIF orientation is applied on top.
    /// </summary>
    public static bool DecoderAppliesOrientation(string? uti) => uti is Formats.Heic or Formats.Heif or Formats.Avif;

    private static void ApplyExif(FrameMetadata m, ExifData exif, TiffIfd? ifd = null)
    {
        ifd ??= exif.Ifd0;
        ExifDictionary.AddTo(m.Properties, exif, ifd);
        if (ifd[274] is { Type: TiffType.Short, Count: 1 } e && ExifData.DecodeValue(e, exif.BigEndian) is int o and >= 1 and <= 8)
            m.Orientation = o;
    }

    /// <summary>Resolution from TIFF/EXIF tags (ResolutionUnit 2 = inch, the TIFF default; 3 = cm; 1 = no unit).</summary>
    private static void DpiFromTags(FrameMetadata m, ExifData exif, TiffIfd ifd)
    {
        if (ifd[282] is not { } xr || ExifData.DecodeValue(xr, exif.BigEndian) is not double x || x <= 0) return;
        double y = ifd[283] is { } yr && ExifData.DecodeValue(yr, exif.BigEndian) is double yv && yv > 0 ? yv : x;
        int unit = ifd[296] is { } u && ExifData.DecodeValue(u, exif.BigEndian) is int uv ? uv : 2;
        if (unit == 3) SetDpi(m.Properties, x * 2.54, y * 2.54);
        else if (unit == 2) SetDpi(m.Properties, x, y);
    }

    public static void SetDpi(ImageProperties p, double x, double y)
    {
        p[ImageProperties.DpiWidth] = RoundDpi(x);
        p[ImageProperties.DpiHeight] = RoundDpi(y);
    }

    /// <summary>
    /// Metric resolutions (PNG pHYs, BMP) don't give round numbers (2835 px/m = 72.009 dpi). Values within 0.05 of an
    /// integer are reported as that integer (inferred: ImageIO reports 72 for 2835 px/m).
    /// </summary>
    public static double RoundDpi(double v)
    {
        double r = Math.Round(v);
        return Math.Abs(v - r) < 0.05 ? r : Math.Round(v, 2);
    }

    // MARK: JPEG

    private static FrameMetadata Jpeg(byte[] data)
    {
        var m = new FrameMetadata();
        if (JpegFile.Parse(data) is not var (segments, _)) return m;
        var exif = segments.FirstOrDefault(s => s.IsExif) is { } seg ? ExifData.Parse(seg.ExifBlob) : null;
        if (exif != null) ApplyExif(m, exif);

        var irb = segments.Where(s => s.Marker == JpegSegment.App13 && s.Payload.AsSpan().StartsWith(PhotoshopResources.JpegHeader))
            .SelectMany(s => s.Payload.Skip(PhotoshopResources.JpegHeader.Length)).ToArray();
        if (irb.Length > 0 && PhotoshopResources.Parse(irb).FirstOrDefault(r => r.Id == PhotoshopResources.IptcId) is { } res
            && Iptc.Parse(res.Data) is { } iptc)
            m.Properties[ImageProperties.IptcDictionary] = iptc;

        bool dpiSet = false;
        if (segments.FirstOrDefault(s => s.Marker == JpegSegment.App0 && s.Payload.Length >= 12 && s.Payload.AsSpan().StartsWith("JFIF\0"u8)) is { } app0)
        {
            var p = app0.Payload;
            int units = p[7], xd = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(8)), yd = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(10));
            m.Properties["{JFIF}"] = new ImageProperties
            {
                ["JFIFVersion"] = new[] { (int)p[5], p[6] / 10, p[6] % 10 },
                ["DensityUnit"] = units,
                ["XDensity"] = xd,
                ["YDensity"] = yd,
                ["IsProgressive"] = segments.Any(s => s.Marker is 0xC2 or 0xC6 or 0xCA or 0xCE),
            };
            // JFIF density first, then EXIF (inferred order; the two normally agree).
            if (units is 1 or 2 && xd > 0 && yd > 0)
            {
                double f = units == 2 ? 2.54 : 1;
                SetDpi(m.Properties, xd * f, yd * f);
                dpiSet = true;
            }
        }
        if (!dpiSet && exif != null) DpiFromTags(m, exif, exif.Ifd0);
        return m;
    }

    // MARK: PNG

    private static readonly Dictionary<string, string> s_pngText = new()
    {
        ["Title"] = "Title", ["Author"] = "Author", ["Description"] = "Description", ["Copyright"] = "Copyright",
        ["Creation Time"] = "CreationTime", ["Software"] = "Software", ["Disclaimer"] = "Disclaimer",
        ["Warning"] = "Warning", ["Source"] = "Source", ["Comment"] = "Comment",
    };

    /// <summary>PNG text keyword for an ImageIO {PNG} key (reverse of the table above).</summary>
    public static string? PngKeyword(string key) => s_pngText.FirstOrDefault(kv => kv.Value == key).Key;

    private static FrameMetadata Png(byte[] data)
    {
        var m = new FrameMetadata();
        if (PngFile.Parse(data) is not { } chunks) return m;
        var png = new ImageProperties();
        foreach (var c in chunks)
        {
            var d = c.Data;
            switch (c.Type)
            {
                case "IHDR" when d.Length >= 13:
                    png["InterlaceType"] = (int)d[12];
                    break;
                case "eXIf" when ExifData.Parse(d) is { } exif:
                    ApplyExif(m, exif);
                    break;
                case "pHYs" when d.Length >= 9:
                {
                    uint x = BinaryPrimitives.ReadUInt32BigEndian(d), y = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(4));
                    if (d[8] == 1 && x > 0 && y > 0)
                    {
                        png["XPixelsPerMeter"] = (long)x;
                        png["YPixelsPerMeter"] = (long)y;
                        SetDpi(m.Properties, x * 0.0254, y * 0.0254);
                    }
                    break;
                }
                case "gAMA" when d.Length >= 4:
                    png["Gamma"] = BinaryPrimitives.ReadUInt32BigEndian(d) / 100000.0;
                    break;
                case "sRGB" when d.Length >= 1:
                    png["sRGBIntent"] = (int)d[0];
                    break;
                case "tEXt" or "zTXt" or "iTXt" when !c.IsXmp && PngText(c) is var (keyword, text) && s_pngText.TryGetValue(keyword, out var key):
                    png[key] = text;
                    break;
            }
        }
        if (png.Count > 0) m.Properties["{PNG}"] = png;
        return m;
    }

    private static (string Keyword, string Text)? PngText(PngChunk c)
    {
        var d = c.Data;
        int z = Array.IndexOf(d, (byte)0);
        if (z <= 0) return null;
        string keyword = Encoding.Latin1.GetString(d, 0, z);
        try
        {
            switch (c.Type)
            {
                case "tEXt":
                    return (keyword, Encoding.Latin1.GetString(d, z + 1, d.Length - z - 1));
                case "zTXt":
                    return z + 2 <= d.Length ? (keyword, Encoding.Latin1.GetString(Inflate(d.AsSpan(z + 2)))) : null;
                default:   // iTXt: keyword\0 flag method language\0 translated\0 text
                {
                    if (z + 3 > d.Length) return null;
                    bool compressed = d[z + 1] == 1;
                    int p = Array.IndexOf(d, (byte)0, z + 3);
                    if (p < 0) return null;
                    p = Array.IndexOf(d, (byte)0, p + 1);
                    if (p < 0) return null;
                    var payload = d.AsSpan(p + 1);
                    return (keyword, Encoding.UTF8.GetString(compressed ? Inflate(payload) : payload.ToArray()));
                }
            }
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static byte[] Inflate(ReadOnlySpan<byte> zlib)
    {
        using var z = new ZLibStream(new MemoryStream(zlib.ToArray()), CompressionMode.Decompress);
        using var o = new MemoryStream();
        z.CopyTo(o);
        return o.ToArray();
    }

    // MARK: TIFF

    private static List<FrameMetadata>? Tiff(byte[] data)
    {
        if (ExifData.Parse(data) is not { } exif) return null;
        var list = new List<FrameMetadata>();
        foreach (var ifd in exif.Chain)
        {
            var m = new FrameMetadata();
            ApplyExif(m, exif, ifd);
            if (ifd[Iptc.TiffTag] is { } e && Iptc.Parse(e.Data) is { } iptc) m.Properties[ImageProperties.IptcDictionary] = iptc;
            DpiFromTags(m, exif, ifd);
            list.Add(m);
        }
        return list;
    }

    // MARK: WebP

    /// <summary>RIFF chunks of a WebP file: four-character code, payload offset and length.</summary>
    public static IEnumerable<(string FourCC, int Offset, int Length)> RiffChunks(byte[] data)
    {
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !data.AsSpan(8, 4).SequenceEqual("WEBP"u8)) yield break;
        int i = 12;
        while (i + 8 <= data.Length)
        {
            string cc = Encoding.ASCII.GetString(data, i, 4);
            long len = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i + 4));
            if (i + 8 + len > data.Length) yield break;
            yield return (cc, i + 8, (int)len);
            i += 8 + (int)len + (int)(len & 1);
        }
    }

    /// <summary>Offset of the TIFF header inside a WebP EXIF chunk (some writers prefix "Exif\0\0").</summary>
    public static int WebPExifStart(ReadOnlySpan<byte> chunk) => chunk.StartsWith("Exif\0\0"u8) ? 6 : 0;

    private static FrameMetadata WebP(byte[] data)
    {
        var m = new FrameMetadata();
        foreach (var (cc, off, len) in RiffChunks(data))
        {
            if (cc != "EXIF") continue;
            var chunk = data.AsSpan(off, len);
            if (ExifData.Parse(chunk[WebPExifStart(chunk)..]) is { } exif)
            {
                // Inferred: ImageIO applies the EXIF orientation of WebP files like any other format.
                ApplyExif(m, exif);
                DpiFromTags(m, exif, exif.Ifd0);
            }
        }
        return m;
    }

    // MARK: HEIF

    private static FrameMetadata Heif(byte[] data)
    {
        var m = new FrameMetadata();
        if (HeifFile.Parse(data) is not { } heif) return m;
        foreach (var (off, len) in heif.ExifBlobs(data))
        {
            if (ExifData.Parse(data.AsSpan(off, len)) is not { } exif) continue;
            ExifDictionary.AddTo(m.Properties, exif);
            DpiFromTags(m, exif, exif.Ifd0);
            break;
        }
        m.Depth = heif.BitsPerChannel;
        return m;
    }

    // MARK: BMP

    private static FrameMetadata Bmp(byte[] data)
    {
        var m = new FrameMetadata();
        if (data.Length < 46 || data[0] != 'B' || data[1] != 'M') return m;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(14)) < 40) return m;
        int x = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(38)), y = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(42));
        if (x > 0 && y > 0) SetDpi(m.Properties, x * 0.0254, y * 0.0254);
        return m;
    }

    // MARK: Other formats (HEIF, JPEG XR, ...): WIC metadata reader

    /// <summary>{TIFF}/{Exif}/{GPS} from the WIC query reader's IFD, EXIF and GPS blocks ("{ushort=N}" items).</summary>
    public static FrameMetadata FromWic(IWICBitmapFrameDecode* frame)
    {
        var m = new FrameMetadata();
        IWICMetadataQueryReader* q;
        try { frame->GetMetadataQueryReader(&q); }
        catch (COMException) { return m; }
        using var reader = new ComPtr<IWICMetadataQueryReader>(q);
        foreach (var item in MetadataTree.Walk(reader.Ptr))
        {
            (ExifDirectory Dir, string Key)? target = item.Block switch
            {
                BlockKind.Ifd => (ExifDirectory.Tiff, ImageProperties.TiffDictionary),
                BlockKind.Exif => (ExifDirectory.Exif, ImageProperties.ExifDictionary),
                BlockKind.Gps => (ExifDirectory.Gps, ImageProperties.GpsDictionary),
                _ => null,
            };
            if (target is not var (dir, key) || !TagNumber(item.Name, out ushort number)) continue;
            if (ExifDictionary.Find(dir, number) is not { } tag || ExifDictionary.ToDictionaryValue(tag, Normalize(item.Value)) is not { } v) continue;
            if (m.Properties.Nested(key) is not { } d) m.Properties[key] = d = new ImageProperties();
            d[tag.Name] = v;
        }
        if (m.Properties.Nested(ImageProperties.TiffDictionary)?.GetValueOrDefault("Orientation") is int o and >= 1 and <= 8) m.Orientation = o;
        return m;
    }

    private static bool TagNumber(string name, out ushort number)
    {
        number = 0;
        const string prefix = "{ushort=";
        name = name.TrimStart('/');
        return name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith('}')
            && ushort.TryParse(name.AsSpan(prefix.Length, name.Length - prefix.Length - 1), out number);
    }

    /// <summary>WIC value → the representation <see cref="ExifData.DecodeValue"/> produces (numbers as int/long/double).</summary>
    private static object? Normalize(object? v) => v switch
    {
        Rational r => r.Value,
        SRational r => r.Value,
        Rational[] a => a.Select(r => r.Value).ToArray(),
        SRational[] a => a.Select(r => r.Value).ToArray(),
        ushort u => (int)u,
        short s => (int)s,
        ushort[] a => a.Select(x => (int)x).ToArray(),
        short[] a => a.Select(x => (int)x).ToArray(),
        uint u => (long)u,
        int i => (long)i,
        uint[] a => a.Select(x => (long)x).ToArray(),
        int[] a => a.Select(x => (long)x).ToArray(),
        byte b => new[] { b },
        float f => (double)f,
        float[] a => a.Select(x => (double)x).ToArray(),
        string[] a => a.FirstOrDefault(),
        _ => v,
    };
}
