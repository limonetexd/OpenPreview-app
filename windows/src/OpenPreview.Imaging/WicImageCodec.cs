using PreviewCore;

namespace OpenPreview.Imaging;

/// <summary>
/// <see cref="IImageCodec"/> on the Windows Imaging Component: the port of ImageCodec.swift (ImageIO). Decoded pixels
/// are sRGB RGBA8 with the EXIF orientation applied; metadata uses ImageIO's property keys.
/// </summary>
public sealed class WicImageCodec : IImageCodec
{
    public static WicImageCodec Shared { get; } = new();

    public DecodedImage Decode(byte[] data) => WicDecoder.Decode(data);

    public byte[] Encode(IReadOnlyList<DecodedFrame> frames, string typeIdentifier, double? quality = null, ImageProperties? container = null) =>
        WicEncoder.Encode(frames, typeIdentifier, quality, container);

    public byte[] CopyLosslessly(byte[] data, bool removingGps, int? orientation = null) => WicLossless.Copy(data, removingGps, orientation);

    public IReadOnlyList<ExportFormat> ExportFormats => Formats.ExportFormats;

    public bool CanWrite(string typeIdentifier) => Formats.CanWrite(typeIdentifier);

    /// <summary>Export format for a type (ImageCodec.format(for:)); HEIF maps to HEIC.</summary>
    public ExportFormat? Format(string typeIdentifier) => Formats.Export(typeIdentifier);

    /// <summary>EXIF orientation stored for the first frame (ImageDocument.read keeps it as the file orientation).</summary>
    public int FileOrientation(byte[] data) => WicDecoder.FileOrientation(data);

    /// <summary>Encoded size estimate for the Export and Adjust Size panels (ImageCodec.estimatedSize).</summary>
    public int? EstimatedSize(DecodedFrame frame, string typeIdentifier, double? quality)
    {
        try { return Encode([frame], typeIdentifier, quality).Length; }
        catch (PreviewException) { return null; }
    }
}
