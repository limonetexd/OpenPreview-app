using System.Buffers.Binary;
using PreviewCore;

namespace OpenPreview.Imaging.Tests;

/// <summary>
/// Clipboard image formats: the DIB OpenPreview publishes on Copy, the DIBs other applications publish (read on Paste),
/// and which clipboard format Paste uses.
/// </summary>
public class ClipboardImageTests
{
    private const uint Png = 0xC123, Bitmap = 2, Text = 13;
    private const uint Dib = ClipboardImage.CF_DIB, DibV5 = ClipboardImage.CF_DIBV5, HDrop = ClipboardImage.CF_HDROP;

    /// <summary>A packed DIB. <paramref name="pixel"/> gives BGRA for (x, row from the top).</summary>
    private static byte[] MakeDib(int w, int h, int bpp, Func<int, int, byte[]> pixel, bool topDown = false, int compression = 0,
        uint[]? masks = null, int headerSize = 40, int clrUsed = 0, byte[]? palette = null)
    {
        int stride = (w * bpp / 8 + 3) & ~3;
        int maskBytes = headerSize == 40 && masks is not null ? masks.Length * 4 : 0;
        int paletteBytes = palette?.Length ?? clrUsed * 4;
        var d = new byte[headerSize + maskBytes + paletteBytes + stride * h];
        var s = d.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], w);
        BinaryPrimitives.WriteInt32LittleEndian(s[8..], topDown ? -h : h);
        BinaryPrimitives.WriteInt16LittleEndian(s[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[14..], (short)bpp);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], compression);
        BinaryPrimitives.WriteInt32LittleEndian(s[20..], stride * h);
        BinaryPrimitives.WriteInt32LittleEndian(s[32..], clrUsed);
        // Masks follow a BITMAPINFOHEADER, or are bV5RedMask… inside a V4/V5 header: offset 40 either way.
        for (int i = 0; i < (masks?.Length ?? 0); i++) BinaryPrimitives.WriteUInt32LittleEndian(s[(40 + 4 * i)..], masks![i]);
        palette?.CopyTo(d, headerSize + maskBytes);
        int bits = headerSize + maskBytes + paletteBytes;
        for (int row = 0; row < h; row++)
        {
            int dst = bits + (topDown ? row : h - 1 - row) * stride;
            for (int x = 0; x < w; x++)
            {
                var p = pixel(x, row);
                if (bpp == 8) d[dst + x] = p[0];
                else Array.Copy(p, 0, d, dst + x * bpp / 8, bpp / 8);
            }
        }
        return d;
    }

    private static byte[] Rgba(RGBABuffer img, int x, int row) => img.Pixels[img.Offset(x, row)..(img.Offset(x, row) + 4)];

    // MARK: Copy

    [Fact]
    public void EncodedDibIsBottomUp32BitOnWhite()
    {
        var img = new RGBABuffer(3, 2);
        byte[][] px = [[255, 0, 0, 255], [0, 255, 0, 0], [255, 0, 0, 128], [0, 0, 255, 255], [10, 20, 30, 255], [0, 0, 0, 0]];
        for (int i = 0; i < 6; i++) px[i].CopyTo(img.Pixels, i * 4);
        var d = ClipboardImage.EncodeDib(img);

        Assert.Equal(40 + 3 * 2 * 4, d.Length);
        Assert.Equal(40, BinaryPrimitives.ReadInt32LittleEndian(d));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(8)));   // positive: bottom-up
        Assert.Equal(32, BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(14)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(16)));   // BI_RGB
        // First stored row is the bottom row: blue, (10,20,30), transparent → white. BGRA, alpha 255.
        Assert.Equal(new byte[] { 255, 0, 0, 255, 30, 20, 10, 255, 255, 255, 255, 255 }, d[40..52]);
        // Top row: red, transparent green → white, half-transparent red → (255, 127, 127) on white.
        Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 255, 255, 255, 127, 127, 255, 255 }, d[52..64]);
    }

    [Fact]
    public void EncodedDibDecodesToTheImageFlattenedOnWhite()
    {
        var img = new RGBABuffer(5, 4);
        var rnd = new Random(7);
        rnd.NextBytes(img.Pixels);
        var back = ClipboardImage.DecodeDib(ClipboardImage.EncodeDib(img))!;
        Assert.Equal((5, 4), (back.Width, back.Height));
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            int a = img.Pixels[i + 3];
            for (int c = 0; c < 3; c++)
                Assert.Equal((img.Pixels[i + c] * a + 255 * (255 - a) + 127) / 255, back.Pixels[i + c]);
            Assert.Equal(255, back.Pixels[i + 3]);
        }
    }

    // MARK: Paste

    [Fact]
    public void ThirtyTwoBitDibKeepsStraightAlpha()
    {
        var d = MakeDib(2, 2, 32, (x, row) => x == 0 ? [30, 20, 10, 128] : [0, 0, 0, 0]);
        var img = ClipboardImage.DecodeDib(d)!;
        Assert.Equal(new byte[] { 10, 20, 30, 128 }, Rgba(img, 0, 0));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Rgba(img, 1, 1));
    }

    [Fact]
    public void ThirtyTwoBitDibWithAllZeroAlphaIsOpaque()
    {
        // Many applications leave the fourth byte of a 32-bit BI_RGB DIB at zero.
        var d = MakeDib(2, 1, 32, (x, _) => [1, 2, 3, 0]);
        var img = ClipboardImage.DecodeDib(d)!;
        Assert.Equal(new byte[] { 3, 2, 1, 255 }, Rgba(img, 1, 0));
    }

    [Fact]
    public void TwentyFourBitRowsArePaddedAndBottomUp()
    {
        // Width 3 → 9 bytes per row, stored with a 12-byte stride; the first stored row is the bottom one.
        var d = MakeDib(3, 2, 24, (x, row) => [(byte)x, (byte)row, 200]);
        var img = ClipboardImage.DecodeDib(d)!;
        Assert.Equal(new byte[] { 200, 0, 2, 255 }, Rgba(img, 2, 0));
        Assert.Equal(new byte[] { 200, 1, 0, 255 }, Rgba(img, 0, 1));
    }

    [Fact]
    public void TopDownDib()
    {
        var d = MakeDib(1, 3, 32, (_, row) => [0, 0, (byte)(row * 50), 255], topDown: true);
        var img = ClipboardImage.DecodeDib(d)!;
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, Rgba(img, 0, 0));
        Assert.Equal(new byte[] { 100, 0, 0, 255 }, Rgba(img, 0, 2));
    }

    [Fact]
    public void ColourTableBeforeTrueColourBitsIsSkipped()
    {
        // biClrUsed entries (a palette for 8-bit displays) may precede 24/32-bit pixels.
        var d = MakeDib(2, 1, 24, (x, _) => [9, 8, (byte)(7 + x)], clrUsed: 3);
        var img = ClipboardImage.DecodeDib(d)!;
        Assert.Equal(new byte[] { 7, 8, 9, 255 }, Rgba(img, 0, 0));
        Assert.Equal(new byte[] { 8, 8, 9, 255 }, Rgba(img, 1, 0));
    }

    [Fact]
    public void BitfieldsMasksAfterTheInfoHeader()
    {
        var d = MakeDib(1, 1, 32, (_, _) => [1, 2, 3, 0], compression: 3, masks: [0x00FF0000, 0x0000FF00, 0x000000FF]);
        Assert.Equal(new byte[] { 3, 2, 1, 255 }, Rgba(ClipboardImage.DecodeDib(d)!, 0, 0));
    }

    [Fact]
    public void V5HeaderMasksInAnyByteOrderWithAlpha()
    {
        // Bytes in memory are R, G, B, A (masks 0x000000FF…), as some applications write them.
        var d = MakeDib(2, 1, 32, (x, _) => x == 0 ? [10, 20, 30, 40] : [1, 2, 3, 255], compression: 3, headerSize: 124,
            masks: [0x000000FF, 0x0000FF00, 0x00FF0000, 0xFF000000]);
        var img = ClipboardImage.DecodeDib(d)!;
        Assert.Equal(new byte[] { 10, 20, 30, 40 }, Rgba(img, 0, 0));
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, Rgba(img, 1, 0));
    }

    [Fact]
    public void V5HeaderWithoutAlphaMaskIsOpaque()
    {
        var d = MakeDib(1, 1, 32, (_, _) => [1, 2, 3, 77], compression: 3, headerSize: 124, masks: [0x00FF0000, 0x0000FF00, 0x000000FF, 0]);
        Assert.Equal(new byte[] { 3, 2, 1, 255 }, Rgba(ClipboardImage.DecodeDib(d)!, 0, 0));
    }

    [Fact]
    public void PalettedDibIsDecodedThroughTheCodec()
    {
        byte[] palette = [0, 0, 255, 0, 0, 255, 0, 0];   // index 0 red, 1 green (BGRx)
        var d = MakeDib(3, 1, 8, (x, _) => [(byte)(x % 2)], clrUsed: 2, palette: palette);
        Assert.Null(ClipboardImage.DecodeDib(d));
        var img = ClipboardImage.DecodeDib(d, WicImageCodec.Shared)!;
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Rgba(img, 0, 0));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Rgba(img, 1, 0));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Rgba(img, 2, 0));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(40)]
    [InlineData(60)]
    public void TruncatedDibIsRejected(int length)
    {
        var d = MakeDib(4, 4, 32, (_, _) => [1, 2, 3, 4]);
        Assert.Null(ClipboardImage.DecodeDib(d[..length], WicImageCodec.Shared));
    }

    [Fact]
    public void PasteOrderPrefersPngThenTheDibTheSourcePlaced()
    {
        // Windows lists formats in the order they were placed, synthesized ones last; a synthesized CF_DIBV5 can lose
        // the alpha the application's own CF_DIB had.
        Assert.Equal(new uint[] { Dib, DibV5 }, ClipboardImage.PasteOrder([Bitmap, Dib, DibV5], Png));
        Assert.Equal(new uint[] { DibV5, Dib }, ClipboardImage.PasteOrder([DibV5, Bitmap, Dib], Png));
        Assert.Equal(new uint[] { Png, Dib, DibV5 }, ClipboardImage.PasteOrder([Dib, Png, Bitmap, DibV5], Png));
        Assert.Equal(new uint[] { Png, HDrop }, ClipboardImage.PasteOrder([HDrop, Png], Png));
        Assert.Equal(new uint[] { HDrop }, ClipboardImage.PasteOrder([HDrop, Text], Png));
        Assert.Empty(ClipboardImage.PasteOrder([Text, Bitmap], Png));
    }
}
