using System.Globalization;

namespace PreviewCore.Metadata;

/// <summary>Which directory a tag lives in.</summary>
public enum ExifDirectory { Tiff, Exif, Gps }

/// <summary>Known tag: number, ImageIO-style key name (as in macOS property dictionaries), TIFF type for writing.</summary>
public sealed record ExifTag(ushort Number, string Name, TiffType Type, ExifDirectory Directory);

/// <summary>
/// Conversion between EXIF directories and ImageIO-style property dictionaries ({TIFF}, {Exif}, {GPS}), so the
/// macOS logic (and tests) that read e.g. properties["{GPS}"]["Latitude"] port unchanged. Tag names follow the EXIF 2.32
/// field names, which is also how ImageIO names its keys. Unknown tags are not put in dictionaries (they survive the
/// lossless paths untouched).
/// </summary>
public static class ExifDictionary
{
    public static readonly IReadOnlyList<ExifTag> Tags =
    [
        // IFD0 (TIFF) descriptive fields
        new(270, "ImageDescription", TiffType.Ascii, ExifDirectory.Tiff),
        new(271, "Make", TiffType.Ascii, ExifDirectory.Tiff),
        new(272, "Model", TiffType.Ascii, ExifDirectory.Tiff),
        new(259, "Compression", TiffType.Short, ExifDirectory.Tiff),
        new(274, "Orientation", TiffType.Short, ExifDirectory.Tiff),
        new(282, "XResolution", TiffType.Rational, ExifDirectory.Tiff),
        new(283, "YResolution", TiffType.Rational, ExifDirectory.Tiff),
        new(296, "ResolutionUnit", TiffType.Short, ExifDirectory.Tiff),
        new(305, "Software", TiffType.Ascii, ExifDirectory.Tiff),
        new(306, "DateTime", TiffType.Ascii, ExifDirectory.Tiff),
        new(315, "Artist", TiffType.Ascii, ExifDirectory.Tiff),
        new(316, "HostComputer", TiffType.Ascii, ExifDirectory.Tiff),
        new(318, "WhitePoint", TiffType.Rational, ExifDirectory.Tiff),
        new(319, "PrimaryChromaticities", TiffType.Rational, ExifDirectory.Tiff),
        new(33432, "Copyright", TiffType.Ascii, ExifDirectory.Tiff),
        // EXIF sub-IFD
        new(33434, "ExposureTime", TiffType.Rational, ExifDirectory.Exif),
        new(33437, "FNumber", TiffType.Rational, ExifDirectory.Exif),
        new(34850, "ExposureProgram", TiffType.Short, ExifDirectory.Exif),
        new(34852, "SpectralSensitivity", TiffType.Ascii, ExifDirectory.Exif),
        new(34855, "ISOSpeedRatings", TiffType.Short, ExifDirectory.Exif),
        new(34864, "SensitivityType", TiffType.Short, ExifDirectory.Exif),
        new(36864, "ExifVersion", TiffType.Undefined, ExifDirectory.Exif),
        new(36867, "DateTimeOriginal", TiffType.Ascii, ExifDirectory.Exif),
        new(36868, "DateTimeDigitized", TiffType.Ascii, ExifDirectory.Exif),
        new(36880, "OffsetTime", TiffType.Ascii, ExifDirectory.Exif),
        new(36881, "OffsetTimeOriginal", TiffType.Ascii, ExifDirectory.Exif),
        new(36882, "OffsetTimeDigitized", TiffType.Ascii, ExifDirectory.Exif),
        new(37121, "ComponentsConfiguration", TiffType.Undefined, ExifDirectory.Exif),
        new(37122, "CompressedBitsPerPixel", TiffType.Rational, ExifDirectory.Exif),
        new(37377, "ShutterSpeedValue", TiffType.SRational, ExifDirectory.Exif),
        new(37378, "ApertureValue", TiffType.Rational, ExifDirectory.Exif),
        new(37379, "BrightnessValue", TiffType.SRational, ExifDirectory.Exif),
        new(37380, "ExposureBiasValue", TiffType.SRational, ExifDirectory.Exif),
        new(37381, "MaxApertureValue", TiffType.Rational, ExifDirectory.Exif),
        new(37382, "SubjectDistance", TiffType.Rational, ExifDirectory.Exif),
        new(37383, "MeteringMode", TiffType.Short, ExifDirectory.Exif),
        new(37384, "LightSource", TiffType.Short, ExifDirectory.Exif),
        new(37385, "Flash", TiffType.Short, ExifDirectory.Exif),
        new(37386, "FocalLength", TiffType.Rational, ExifDirectory.Exif),
        new(37396, "SubjectArea", TiffType.Short, ExifDirectory.Exif),
        new(37510, "UserComment", TiffType.Undefined, ExifDirectory.Exif),
        new(37520, "SubsecTime", TiffType.Ascii, ExifDirectory.Exif),
        new(37521, "SubsecTimeOriginal", TiffType.Ascii, ExifDirectory.Exif),
        new(37522, "SubsecTimeDigitized", TiffType.Ascii, ExifDirectory.Exif),
        new(40960, "FlashPixVersion", TiffType.Undefined, ExifDirectory.Exif),
        new(40961, "ColorSpace", TiffType.Short, ExifDirectory.Exif),
        new(40962, "PixelXDimension", TiffType.Long, ExifDirectory.Exif),
        new(40963, "PixelYDimension", TiffType.Long, ExifDirectory.Exif),
        new(41486, "FocalPlaneXResolution", TiffType.Rational, ExifDirectory.Exif),
        new(41487, "FocalPlaneYResolution", TiffType.Rational, ExifDirectory.Exif),
        new(41488, "FocalPlaneResolutionUnit", TiffType.Short, ExifDirectory.Exif),
        new(41495, "SensingMethod", TiffType.Short, ExifDirectory.Exif),
        new(41728, "FileSource", TiffType.Undefined, ExifDirectory.Exif),
        new(41729, "SceneType", TiffType.Undefined, ExifDirectory.Exif),
        new(41985, "CustomRendered", TiffType.Short, ExifDirectory.Exif),
        new(41986, "ExposureMode", TiffType.Short, ExifDirectory.Exif),
        new(41987, "WhiteBalance", TiffType.Short, ExifDirectory.Exif),
        new(41988, "DigitalZoomRatio", TiffType.Rational, ExifDirectory.Exif),
        new(41989, "FocalLenIn35mmFilm", TiffType.Short, ExifDirectory.Exif),
        new(41990, "SceneCaptureType", TiffType.Short, ExifDirectory.Exif),
        new(41991, "GainControl", TiffType.Short, ExifDirectory.Exif),
        new(41992, "Contrast", TiffType.Short, ExifDirectory.Exif),
        new(41993, "Saturation", TiffType.Short, ExifDirectory.Exif),
        new(41994, "Sharpness", TiffType.Short, ExifDirectory.Exif),
        new(41996, "SubjectDistRange", TiffType.Short, ExifDirectory.Exif),
        new(42016, "ImageUniqueID", TiffType.Ascii, ExifDirectory.Exif),
        new(42032, "CameraOwnerName", TiffType.Ascii, ExifDirectory.Exif),
        new(42033, "BodySerialNumber", TiffType.Ascii, ExifDirectory.Exif),
        new(42034, "LensSpecification", TiffType.Rational, ExifDirectory.Exif),
        new(42035, "LensMake", TiffType.Ascii, ExifDirectory.Exif),
        new(42036, "LensModel", TiffType.Ascii, ExifDirectory.Exif),
        new(42037, "LensSerialNumber", TiffType.Ascii, ExifDirectory.Exif),
        // GPS sub-IFD
        new(0, "GPSVersion", TiffType.Byte, ExifDirectory.Gps),
        new(1, "LatitudeRef", TiffType.Ascii, ExifDirectory.Gps),
        new(2, "Latitude", TiffType.Rational, ExifDirectory.Gps),
        new(3, "LongitudeRef", TiffType.Ascii, ExifDirectory.Gps),
        new(4, "Longitude", TiffType.Rational, ExifDirectory.Gps),
        new(5, "AltitudeRef", TiffType.Byte, ExifDirectory.Gps),
        new(6, "Altitude", TiffType.Rational, ExifDirectory.Gps),
        new(7, "TimeStamp", TiffType.Rational, ExifDirectory.Gps),
        new(8, "Satellites", TiffType.Ascii, ExifDirectory.Gps),
        new(9, "Status", TiffType.Ascii, ExifDirectory.Gps),
        new(10, "MeasureMode", TiffType.Ascii, ExifDirectory.Gps),
        new(11, "DOP", TiffType.Rational, ExifDirectory.Gps),
        new(12, "SpeedRef", TiffType.Ascii, ExifDirectory.Gps),
        new(13, "Speed", TiffType.Rational, ExifDirectory.Gps),
        new(14, "TrackRef", TiffType.Ascii, ExifDirectory.Gps),
        new(15, "Track", TiffType.Rational, ExifDirectory.Gps),
        new(16, "ImgDirectionRef", TiffType.Ascii, ExifDirectory.Gps),
        new(17, "ImgDirection", TiffType.Rational, ExifDirectory.Gps),
        new(18, "MapDatum", TiffType.Ascii, ExifDirectory.Gps),
        new(19, "DestLatitudeRef", TiffType.Ascii, ExifDirectory.Gps),
        new(20, "DestLatitude", TiffType.Rational, ExifDirectory.Gps),
        new(21, "DestLongitudeRef", TiffType.Ascii, ExifDirectory.Gps),
        new(22, "DestLongitude", TiffType.Rational, ExifDirectory.Gps),
        new(23, "DestBearingRef", TiffType.Ascii, ExifDirectory.Gps),
        new(24, "DestBearing", TiffType.Rational, ExifDirectory.Gps),
        new(25, "DestDistanceRef", TiffType.Ascii, ExifDirectory.Gps),
        new(26, "DestDistance", TiffType.Rational, ExifDirectory.Gps),
        new(29, "DateStamp", TiffType.Ascii, ExifDirectory.Gps),
        new(30, "Differental", TiffType.Short, ExifDirectory.Gps),
        new(31, "HPositioningError", TiffType.Rational, ExifDirectory.Gps),
    ];

    private static readonly Dictionary<(ExifDirectory, ushort), ExifTag> s_byNumber =
        Tags.ToDictionary(t => (t.Directory, t.Number));

    private static readonly Dictionary<(ExifDirectory, string), ExifTag> s_byName =
        Tags.ToDictionary(t => (t.Directory, t.Name));

    public static ExifTag? Find(ExifDirectory dir, ushort number) => s_byNumber.GetValueOrDefault((dir, number));
    public static ExifTag? Find(ExifDirectory dir, string name) => s_byName.GetValueOrDefault((dir, name));

    private static readonly HashSet<string> s_degreeKeys = ["Latitude", "Longitude", "DestLatitude", "DestLongitude"];

    /// <summary>ImageIO-style value of a tag. GPS coordinates become decimal degrees, the GPS time "HH:mm:ss.ss",
    /// version fields int arrays, UserComment a string.</summary>
    public static object? ToDictionaryValue(ExifTag tag, object? raw, bool big = false)
    {
        switch (raw)
        {
            case null:
                return null;
            case double[] dms when tag.Directory == ExifDirectory.Gps && s_degreeKeys.Contains(tag.Name):
                return dms.Length >= 3 ? dms[0] + dms[1] / 60 + dms[2] / 3600 : dms.Length > 0 ? dms[0] : null;
            case double[] hms when tag.Directory == ExifDirectory.Gps && tag.Name == "TimeStamp" && hms.Length >= 3:
            {
                double s = hms[2];
                string sec = s == Math.Floor(s) ? ((int)s).ToString("00", CultureInfo.InvariantCulture) : s.ToString("00.00", CultureInfo.InvariantCulture);
                return $"{(int)hms[0]:00}:{(int)hms[1]:00}:{sec}";
            }
            case byte[] b when tag.Name is "ExifVersion" or "FlashPixVersion":
                return b.Select(c => c is >= (byte)'0' and <= (byte)'9' ? c - '0' : c).SkipWhile(v => v == 0).ToArray() is { Length: > 0 } digits
                    ? digits : [0];
            case byte[] b when tag.Name is "GPSVersion" or "ComponentsConfiguration":
                return b.Select(x => (int)x).ToArray();
            case byte[] b when tag.Name == "UserComment":
                return UserComment(b, big);
            case byte[] b when tag.Name is "FileSource" or "SceneType" or "AltitudeRef":
                return b.Length > 0 ? b[0] : 0;
            case int i when tag.Name == "ISOSpeedRatings":
                return new[] { i };
            default:
                return raw;
        }
    }

    /// <summary>
    /// ImageIO-style dictionaries from an EXIF structure: {TIFF} (IFD0), {Exif}, {GPS}. Empty directories are omitted.
    /// </summary>
    public static void AddTo(ImageProperties props, ExifData exif, TiffIfd? ifd = null)
    {
        ifd ??= exif.Ifd0;   // another TIFF page when given
        Add(props, ImageProperties.TiffDictionary, ifd, ExifDirectory.Tiff, exif.BigEndian);
        if (ifd.SubIfds.GetValueOrDefault(ExifData.ExifIfdPointer) is { } e) Add(props, ImageProperties.ExifDictionary, e, ExifDirectory.Exif, exif.BigEndian);
        if (ifd.SubIfds.GetValueOrDefault(ExifData.GpsIfdPointer) is { } g) Add(props, ImageProperties.GpsDictionary, g, ExifDirectory.Gps, exif.BigEndian);
    }

    /// <summary>EXIF UserComment: 8-byte character code ("ASCII", "UNICODE" in the file's byte order, "JIS" or zeros), then text.</summary>
    private static string UserComment(byte[] b, bool big)
    {
        if (b.Length <= 8) return "";
        var text = b.AsSpan(8);
        string s = b.AsSpan(0, 8).SequenceEqual("UNICODE\0"u8)
            ? (big ? System.Text.Encoding.BigEndianUnicode : System.Text.Encoding.Unicode).GetString(text)
            : System.Text.Encoding.UTF8.GetString(text);
        return s.TrimEnd('\0', ' ');
    }

    private static void Add(ImageProperties props, string key, TiffIfd ifd, ExifDirectory dir, bool big)
    {
        var d = props.Nested(key) ?? new ImageProperties();
        foreach (var entry in ifd.Entries)
        {
            if (Find(dir, entry.Tag) is not { } tag) continue;
            if (ToDictionaryValue(tag, ExifData.DecodeValue(entry, big), big) is { } v) d[tag.Name] = v;
        }
        if (d.Count > 0) props[key] = d;
    }

    /// <summary>
    /// EXIF directory tree (IFD0 + EXIF + GPS) from {TIFF}, {Exif} and {GPS} dictionaries, for writing new files.
    /// Orientation is always 1 (pixels are stored upright), resolution comes from <paramref name="dpi"/>, pixel
    /// dimensions from the image. Unknown keys are ignored.
    /// </summary>
    public static TiffIfd Build(ImageProperties props, int pixelWidth, int pixelHeight, double dpi, bool bigEndian = false)
    {
        var ifd0 = new TiffIfd();
        var tiff = props.Nested(ImageProperties.TiffDictionary);
        if (tiff != null)
            foreach (var (k, v) in tiff)
                if (Find(ExifDirectory.Tiff, k) is { } tag && tag.Name is not ("Orientation" or "XResolution" or "YResolution" or "ResolutionUnit" or "Compression")
                    && Entry(tag, v, bigEndian) is { } e) ifd0.Entries.Add(e);
        ifd0.Entries.Add(ExifData.Shorts(274, [1], bigEndian));
        ifd0.Entries.Add(ExifData.Rationals(282, [dpi], big: bigEndian));
        ifd0.Entries.Add(ExifData.Rationals(283, [dpi], big: bigEndian));
        ifd0.Entries.Add(ExifData.Shorts(296, [2], bigEndian));

        var exif = new TiffIfd();
        var ed = props.Nested(ImageProperties.ExifDictionary);
        if (ed != null)
            foreach (var (k, v) in ed)
                if (Find(ExifDirectory.Exif, k) is { } tag && tag.Name is not ("PixelXDimension" or "PixelYDimension")
                    && Entry(tag, v, bigEndian) is { } e) exif.Entries.Add(e);
        if (exif.Entries.Count > 0 || ed != null)
        {
            if (exif[36864] == null) exif.Entries.Add(ExifData.Bytes(36864, TiffType.Undefined, "0232"u8.ToArray()));
            exif.Entries.Add(ExifData.Longs(40962, [pixelWidth], bigEndian));
            exif.Entries.Add(ExifData.Longs(40963, [pixelHeight], bigEndian));
            ifd0.SubIfds[ExifData.ExifIfdPointer] = exif;
        }

        if (props.Nested(ImageProperties.GpsDictionary) is { Count: > 0 } gd)
        {
            var gps = new TiffIfd();
            foreach (var (k, v) in gd)
                if (Find(ExifDirectory.Gps, k) is { } tag && Entry(tag, v, bigEndian) is { } e) gps.Entries.Add(e);
            if (gps[0] == null) gps.Entries.Add(ExifData.Bytes(0, TiffType.Byte, [2, 2, 0, 0]));
            ifd0.SubIfds[ExifData.GpsIfdPointer] = gps;
        }
        return ifd0;
    }

    /// <summary>One entry from an ImageIO-style value; null when the value doesn't fit the tag.</summary>
    public static TiffEntry? Entry(ExifTag tag, object? value, bool big = false)
    {
        try
        {
            switch (tag.Type)
            {
                case TiffType.Ascii:
                    return value is string s ? ExifData.Ascii(tag.Number, s, big) : null;
                case TiffType.Short:
                    return Numbers(value) is { Length: > 0 } sh ? ExifData.Shorts(tag.Number, sh.Select(x => (int)Math.Round(x)).ToArray(), big) : null;
                case TiffType.Long:
                    return Numbers(value) is { Length: > 0 } lg ? ExifData.Longs(tag.Number, lg.Select(x => (long)Math.Round(x)).ToArray(), big) : null;
                case TiffType.Rational:
                case TiffType.SRational:
                {
                    bool signed = tag.Type == TiffType.SRational;
                    if (tag.Directory == ExifDirectory.Gps && s_degreeKeys.Contains(tag.Name) && Numbers(value) is [var deg])
                    {
                        double a = Math.Abs(deg);
                        double d0 = Math.Floor(a), m = Math.Floor((a - d0) * 60), sec = Math.Round(((a - d0) * 60 - m) * 60, 4);
                        if (sec >= 60) { sec -= 60; m += 1; }
                        if (m >= 60) { m -= 60; d0 += 1; }
                        return ExifData.Rationals(tag.Number, [d0, m, sec], big: big);
                    }
                    if (tag.Directory == ExifDirectory.Gps && tag.Name == "TimeStamp" && value is string ts)
                    {
                        var parts = ts.Split(':');
                        if (parts.Length != 3) return null;
                        var hms = parts.Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                        return ExifData.Rationals(tag.Number, hms, big: big);
                    }
                    return Numbers(value) is { Length: > 0 } r ? ExifData.Rationals(tag.Number, r, signed, big) : null;
                }
                case TiffType.Byte:
                    return Numbers(value) is { Length: > 0 } by ? ExifData.Bytes(tag.Number, TiffType.Byte, by.Select(x => (byte)x).ToArray()) : null;
                case TiffType.Undefined:
                    return tag.Name switch
                    {
                        "ExifVersion" or "FlashPixVersion" when Numbers(value) is { Length: > 0 } v =>
                            ExifData.Bytes(tag.Number, TiffType.Undefined, System.Text.Encoding.ASCII.GetBytes(string.Concat(v.Select(x => ((int)x).ToString(CultureInfo.InvariantCulture))).PadLeft(4, '0'))),
                        "ComponentsConfiguration" when Numbers(value) is { Length: 4 } c => ExifData.Bytes(tag.Number, TiffType.Undefined, c.Select(x => (byte)x).ToArray()),
                        "FileSource" or "SceneType" when Numbers(value) is [var one] => ExifData.Bytes(tag.Number, TiffType.Undefined, [(byte)one]),
                        "UserComment" when value is string uc => ExifData.Bytes(tag.Number, TiffType.Undefined, uc.All(char.IsAscii)
                            ? [.. "ASCII\0\0\0"u8, .. System.Text.Encoding.ASCII.GetBytes(uc)]
                            : [.. "UNICODE\0"u8, .. (big ? System.Text.Encoding.BigEndianUnicode : System.Text.Encoding.Unicode).GetBytes(uc)]),
                        _ => null,
                    };
                default:
                    return null;
            }
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static double[]? Numbers(object? v) => v switch
    {
        null => null,
        string => null,
        byte[] b => b.Select(x => (double)x).ToArray(),
        System.Collections.IEnumerable e => e.Cast<object>().Select(Convert.ToDouble).ToArray(),
        IConvertible c => [c.ToDouble(CultureInfo.InvariantCulture)],
        _ => null,
    };
}
