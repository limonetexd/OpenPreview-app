using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using PreviewCore;

namespace OpenPreview.Imaging;

/// <summary>
/// Pictures on the Windows clipboard. Copy publishes "PNG" (lossless with transparency, like Preview's PNG pasteboard
/// type) and a CF_DIB for applications that only read bitmaps. Paste takes PNG, then a DIB, then copied image files.
/// </summary>
public static class ClipboardImage
{
    public const uint CF_DIB = 8, CF_HDROP = 15, CF_DIBV5 = 17;
    private const int BI_RGB = 0, BI_BITFIELDS = 3, BI_ALPHABITFIELDS = 6;

    /// <summary>
    /// Formats to try for Paste, best first: PNG, then the DIB variants in the order the clipboard lists them, then
    /// files. The clipboard lists formats in the order the application placed them and synthesized ones after those; a
    /// CF_DIBV5 that Windows synthesizes can lose the alpha of the application's own CF_DIB (seen with pictures copied
    /// through WinRT and WinForms), so the variant listed first is the better one.
    /// </summary>
    public static uint[] PasteOrder(IEnumerable<uint> available, uint pngFormat)
    {
        var formats = available.ToList();
        var order = new List<uint>();
        if (formats.Contains(pngFormat)) order.Add(pngFormat);
        order.AddRange(formats.Where(f => f is CF_DIB or CF_DIBV5).Distinct());
        if (formats.Contains(CF_HDROP)) order.Add(CF_HDROP);
        return [.. order];
    }

    /// <summary>
    /// BITMAPINFOHEADER and bottom-up 32-bit BGRA rows, composited on white with alpha 255, for applications that
    /// ignore alpha (white is inferred, not observed).
    /// </summary>
    public static byte[] EncodeDib(RGBABuffer img)
    {
        int w = img.Width, h = img.Height;
        var data = new byte[40 + w * h * 4];
        var s = data.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, 40);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], w);
        BinaryPrimitives.WriteInt32LittleEndian(s[8..], h);
        BinaryPrimitives.WriteInt16LittleEndian(s[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[14..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(s[20..], w * h * 4);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], 2835);   // 72 dpi
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], 2835);
        var px = img.Pixels;
        for (int row = 0; row < h; row++)
        {
            int src = (h - 1 - row) * w * 4, dst = 40 + row * w * 4;
            for (int x = 0; x < w; x++, src += 4, dst += 4)
            {
                int a = px[src + 3];
                data[dst] = (byte)((px[src + 2] * a + 255 * (255 - a) + 127) / 255);
                data[dst + 1] = (byte)((px[src + 1] * a + 255 * (255 - a) + 127) / 255);
                data[dst + 2] = (byte)((px[src] * a + 255 * (255 - a) + 127) / 255);
                data[dst + 3] = 255;
            }
        }
        return data;
    }

    /// <summary>
    /// A packed DIB (CF_DIB or CF_DIBV5) as straight RGBA, or null. 24- and 32-bit uncompressed and bit-field bitmaps
    /// are read here. A 32-bit one keeps its alpha unless every alpha byte is zero: applications that ignore alpha
    /// leave it at zero, so such a picture is taken as opaque (inferred; browsers do the same). Alpha is taken as
    /// straight; a DIB has no field saying otherwise. Palette, 16-bit, compressed and OS/2 bitmaps go through
    /// <paramref name="codec"/>'s BMP decoder when one is given.
    /// </summary>
    public static RGBABuffer? DecodeDib(byte[] d, IImageCodec? codec = null)
    {
        if (d.Length < 16) return null;
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(d);
        if (headerSize < 12 || headerSize > d.Length) return null;
        if (headerSize < 40) return ViaCodec(d, codec);
        int w = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(4));
        int hRaw = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(8));
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(14));
        int compression = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(16));
        int colours = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(32));
        if (w <= 0 || hRaw == 0 || hRaw == int.MinValue || colours is < 0 or > 65536) return null;
        bool trueColour = (bpp == 24 && compression == BI_RGB) || (bpp == 32 && compression is BI_RGB or BI_BITFIELDS or BI_ALPHABITFIELDS);
        if (!trueColour) return ViaCodec(d, codec);

        // Byte positions of R, G, B and A in a pixel; alpha -1 when the bitmap has none.
        int r = 2, g = 1, b = 0, a = bpp == 32 ? 3 : -1;
        if (compression != BI_RGB)
        {
            const int at = 40;   // masks follow a BITMAPINFOHEADER, or are bV5RedMask… inside a V2–V5 header
            if (d.Length < at + 12) return null;
            uint rm = Mask(d, at), gm = Mask(d, at + 4), bm = Mask(d, at + 8);
            uint am = compression == BI_ALPHABITFIELDS || headerSize >= 56 ? (d.Length >= at + 16 ? Mask(d, at + 12) : 0) : 0xFF000000;
            if (headerSize == 40 && compression == BI_BITFIELDS) am = (rm | gm | bm) == 0x00FFFFFF ? 0xFF000000 : 0;   // the free byte, as in BI_RGB
            if (Position(rm) is not { } rp || Position(gm) is not { } gp || Position(bm) is not { } bp) return ViaCodec(d, codec);
            (r, g, b) = (rp, gp, bp);
            a = am == 0 ? -1 : Position(am) ?? -1;
        }

        int offset = headerSize + (headerSize == 40 ? compression switch { BI_BITFIELDS => 12, BI_ALPHABITFIELDS => 16, _ => 0 } : 0) + colours * 4;
        int h = Math.Abs(hRaw);
        bool topDown = hRaw < 0;
        long stride = ((long)w * bpp / 8 + 3) & ~3L;
        if (offset + stride * h > d.Length) return null;
        int step = bpp / 8;
        var img = new RGBABuffer(w, h);
        var px = img.Pixels;
        bool anyAlpha = false;
        for (int row = 0; row < h; row++)
        {
            int src = offset + (int)((topDown ? row : h - 1 - row) * stride), di = row * w * 4;
            for (int x = 0; x < w; x++, src += step, di += 4)
            {
                px[di] = d[src + r];
                px[di + 1] = d[src + g];
                px[di + 2] = d[src + b];
                byte alpha = a >= 0 ? d[src + a] : (byte)255;
                px[di + 3] = alpha;
                anyAlpha |= alpha != 0;
            }
        }
        if (!anyAlpha)
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        return img;
    }

    private static uint Mask(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));

    /// <summary>The byte a mask selects, for masks of exactly one whole byte.</summary>
    private static int? Position(uint mask)
    {
        if (mask == 0) return null;
        int shift = BitOperations.TrailingZeroCount(mask);
        return shift % 8 == 0 && mask >> shift == 0xFF ? shift / 8 : null;
    }

    /// <summary>The DIB as a BMP file (BITMAPFILEHEADER in front) through the codec.</summary>
    private static RGBABuffer? ViaCodec(byte[] dib, IImageCodec? codec)
    {
        if (codec is null) return null;
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        int bits;
        if (headerSize < 40)
        {
            int bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(10));
            bits = headerSize + (bpp <= 8 ? (1 << bpp) * 3 : 0);
        }
        else
        {
            int bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
            int compression = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(16));
            int colours = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(32));
            if (colours == 0 && bpp is > 0 and <= 8) colours = 1 << bpp;
            if (colours is < 0 or > 65536) return null;
            bits = headerSize + (headerSize == 40 ? compression switch { BI_BITFIELDS => 12, BI_ALPHABITFIELDS => 16, _ => 0 } : 0) + colours * 4;
        }
        if (bits >= dib.Length) return null;
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), 14 + bits);
        dib.CopyTo(file, 14);
        try
        {
            return codec.Decode(file).Frames[0].Image;
        }
        catch (Exception e) when (e is PreviewException or COMException)
        {
            return null;
        }
    }
}
