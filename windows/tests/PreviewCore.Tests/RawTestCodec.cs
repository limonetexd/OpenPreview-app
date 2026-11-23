using System.Buffers.Binary;
using PreviewCore;

namespace PreviewCore.Tests;

/// <summary>
/// Minimal in-memory stand-in for the M2 WIC codec: "RAW1" + width + height + straight RGBA8 pixels.
/// Only Decode is used (by markup rendering of pasted pictures).
/// </summary>
internal sealed class RawTestCodec : IImageCodec
{
    public static byte[] EncodeRaw(RGBABuffer img)
    {
        var data = new byte[12 + img.Pixels.Length];
        "RAW1"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), img.Width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), img.Height);
        img.Pixels.CopyTo(data, 12);
        return data;
    }

    public DecodedImage Decode(byte[] data)
    {
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("RAW1"u8))
            throw new PreviewException(PreviewErrorKind.Unreadable, "Not a RAW1 test image.");
        int w = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        int h = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var img = new RGBABuffer(w, h, data[12..]);
        return new DecodedImage([new DecodedFrame(img, new ImageProperties())], "test.raw1", new ImageProperties());
    }

    public IReadOnlyList<ExportFormat> ExportFormats => [];
    public bool CanWrite(string typeIdentifier) => false;

    public byte[] Encode(IReadOnlyList<DecodedFrame> frames, string typeIdentifier, double? quality = null, ImageProperties? container = null) =>
        throw new NotSupportedException();

    public byte[] CopyLosslessly(byte[] data, bool removingGps, int? orientation = null) => throw new NotSupportedException();
}
