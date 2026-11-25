namespace PreviewCore;

public enum PreviewErrorKind { Unreadable, Unwritable, OperationFailed }

/// <summary>Errors with user-facing messages (PreviewError in ImageCodec.swift).</summary>
public sealed class PreviewException(PreviewErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public PreviewErrorKind Kind { get; } = kind;
}

/// <summary>
/// Image metadata as a property dictionary keyed like ImageIO (so the macOS logic ports unchanged). Nested dictionaries
/// (TIFF, EXIF, GPS, ...) are <see cref="ImageProperties"/> too. The WIC codec (M2) maps Windows metadata onto these keys.
/// </summary>
public sealed class ImageProperties : Dictionary<string, object?>
{
    public const string PixelWidth = "PixelWidth";
    public const string PixelHeight = "PixelHeight";
    public const string DpiWidth = "DPIWidth";
    public const string DpiHeight = "DPIHeight";
    public const string Orientation = "Orientation";
    public const string Depth = "Depth";
    public const string ColorModel = "ColorModel";
    public const string ProfileName = "ProfileName";
    public const string HasAlpha = "HasAlpha";
    public const string TiffDictionary = "{TIFF}";
    public const string TiffXResolution = "XResolution";
    public const string TiffYResolution = "YResolution";
    public const string TiffOrientation = "Orientation";
    public const string ExifDictionary = "{Exif}";
    public const string GpsDictionary = "{GPS}";
    public const string IptcDictionary = "{IPTC}";

    public ImageProperties() : base(StringComparer.Ordinal) { }

    /// <summary>Deep copy (nested property dictionaries are copied, other values shared).</summary>
    public ImageProperties Clone()
    {
        var p = new ImageProperties();
        foreach (var (k, v) in this) p[k] = v is ImageProperties nested ? nested.Clone() : v;
        return p;
    }

    public ImageProperties? Nested(string key) => TryGetValue(key, out var v) ? v as ImageProperties : null;
}

/// <summary>One decoded image frame plus its metadata.</summary>
public sealed record DecodedFrame(RGBABuffer Image, ImageProperties Properties);

/// <summary>All frames of a file, its type identifier (UTI, e.g. "public.jpeg") and container metadata.</summary>
public sealed record DecodedImage(IReadOnlyList<DecodedFrame> Frames, string? Type, ImageProperties Container);

/// <summary>Format the user can export to. <see cref="Identifier"/> is a UTI as in reference/current/document-types.json.</summary>
public sealed record ExportFormat(string Identifier, string Name, bool SupportsQuality, bool SupportsAlpha, bool SupportsMultipleFrames);

/// <summary>
/// Image decoding/encoding (ImageCodec in ImageCodec.swift). Interface only in PreviewCore; the Windows Imaging Component
/// implementation arrives in milestone M2.
/// </summary>
public interface IImageCodec
{
    /// <summary>Reads every frame, baking EXIF orientation into the pixels so frames display upright.</summary>
    DecodedImage Decode(byte[] data);

    /// <summary>Encodes frames with their metadata; <paramref name="quality"/> is 0...1 for lossy formats.</summary>
    byte[] Encode(IReadOnlyList<DecodedFrame> frames, string typeIdentifier, double? quality = null, ImageProperties? container = null);

    /// <summary>Rewrites the file without recompressing pixels, optionally dropping GPS metadata and setting the orientation tag.</summary>
    byte[] CopyLosslessly(byte[] data, bool removingGps, int? orientation = null);

    /// <summary>Formats offered in Export, filtered by what this system can write.</summary>
    IReadOnlyList<ExportFormat> ExportFormats { get; }

    bool CanWrite(string typeIdentifier);

    /// <summary>
    /// EXIF orientation stored for the first frame (1 when the decoder applies it itself). ImageDocument.swift reads it
    /// from CGImageSource; decoded properties always report 1 because the pixels are upright.
    /// </summary>
    int FileOrientation(byte[] data) => 1;
}

/// <summary>Codec-independent helpers from ImageCodec.swift.</summary>
public static class ImageCodec
{
    /// <summary>Codec used when none is passed explicitly (set by the app at start-up).</summary>
    public static IImageCodec? Default { get; set; }

    /// <summary>Linear part of each EXIF orientation (same transforms as <see cref="ImageOps.ApplyingOrientation"/>).</summary>
    internal static readonly IReadOnlyDictionary<int, (double A, double B, double C, double D)> OrientationMatrices =
        new Dictionary<int, (double, double, double, double)>
        {
            [1] = (1, 0, 0, 1), [2] = (-1, 0, 0, 1), [3] = (-1, 0, 0, -1), [4] = (1, 0, 0, -1),
            [5] = (0, -1, -1, 0), [6] = (0, -1, 1, 0), [7] = (0, 1, 1, 0), [8] = (0, 1, -1, 0),
        };

    /// <summary>EXIF orientation equivalent to applying <paramref name="first"/>, then <paramref name="then"/>.</summary>
    public static int ComposeOrientation(int first, int then)
    {
        if (!OrientationMatrices.TryGetValue(first, out var m1) || !OrientationMatrices.TryGetValue(then, out var m2)) return first;
        var r = new AffineTransform(m1.A, m1.B, m1.C, m1.D, 0, 0).Concatenating(new AffineTransform(m2.A, m2.B, m2.C, m2.D, 0, 0));
        foreach (var (key, m) in OrientationMatrices)
            if (m.A == r.A && m.B == r.B && m.C == r.C && m.D == r.D) return key;
        return first;
    }

    /// <summary>Which orientation (1...8) turns <paramref name="original"/> into <paramref name="current"/> pixel for pixel, if any.</summary>
    public static int? Orientation(RGBABuffer original, RGBABuffer current)
    {
        if (ReferenceEquals(original, current)) return 1;
        for (int o = 1; o <= 8; o++)
        {
            bool swapped = o >= 5;
            int w = swapped ? original.Height : original.Width, h = swapped ? original.Width : original.Height;
            if (w != current.Width || h != current.Height) continue;
            if (ImageOps.ApplyingOrientation(original, o).PixelsEqual(current)) return o;
        }
        return null;
    }

    /// <summary>Resolution in pixels per inch stored in metadata (72 when absent).</summary>
    public static double Dpi(IReadOnlyDictionary<string, object?> properties)
    {
        double v = properties.TryGetValue(ImageProperties.DpiWidth, out var o) && o is IConvertible c ? c.ToDouble(null) : 72;
        return v > 0 ? v : 72;
    }

    public static ImageProperties SettingDpi(double dpi, ImageProperties properties)
    {
        var p = properties.Clone();
        p[ImageProperties.DpiWidth] = dpi;
        p[ImageProperties.DpiHeight] = dpi;
        if (p.Nested(ImageProperties.TiffDictionary) is { } tiff)
        {
            tiff[ImageProperties.TiffXResolution] = dpi;
            tiff[ImageProperties.TiffYResolution] = dpi;
        }
        return p;
    }
}
