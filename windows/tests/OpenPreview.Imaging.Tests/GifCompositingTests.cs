using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace OpenPreview.Imaging.Tests;

/// <summary>Hand-built GIF with partial frames, offsets, transparency and every disposal method.</summary>
public class GifCompositingTests
{
    private sealed record GifFrame(int Left, int Top, int Width, int Height, byte[] Indices, int Disposal, int? Transparent = null);

    /// <summary>GIF89a with a 4-colour global palette; LZW written as literals (a clear code every two pixels keeps codes 3 bits wide).</summary>
    private static byte[] BuildGif(int w, int h, byte[][] palette, IEnumerable<GifFrame> frames)
    {
        var ms = new MemoryStream();
        void U16(int v) { ms.WriteByte((byte)v); ms.WriteByte((byte)(v >> 8)); }
        ms.Write("GIF89a"u8);
        U16(w); U16(h);
        ms.WriteByte(0xF1);   // global colour table, 4 entries
        ms.WriteByte(0);
        ms.WriteByte(0);
        foreach (var c in palette) ms.Write(c);
        foreach (var f in frames)
        {
            ms.Write([0x21, 0xF9, 4, (byte)(f.Disposal << 2 | (f.Transparent != null ? 1 : 0)), 10, 0, (byte)(f.Transparent ?? 0), 0]);
            ms.WriteByte(0x2C);
            U16(f.Left); U16(f.Top); U16(f.Width); U16(f.Height);
            ms.WriteByte(0);
            ms.WriteByte(2);   // LZW minimum code size
            var bits = new List<byte>();
            int buffer = 0, count = 0;
            void Code(int code)
            {
                buffer |= code << count;
                count += 3;
                while (count >= 8) { bits.Add((byte)buffer); buffer >>= 8; count -= 8; }
            }
            for (int i = 0; i < f.Indices.Length; i++)
            {
                if (i % 2 == 0) Code(4);   // clear
                Code(f.Indices[i]);
            }
            Code(5);   // end of information
            if (count > 0) bits.Add((byte)buffer);
            for (int i = 0; i < bits.Count; i += 255)
            {
                int n = Math.Min(255, bits.Count - i);
                ms.WriteByte((byte)n);
                ms.Write(bits.GetRange(i, n).ToArray());
            }
            ms.WriteByte(0);
        }
        ms.WriteByte(0x3B);
        return ms.ToArray();
    }

    private static byte[] At(RGBABuffer img, int x, int yFromTop) => Pixel(img, x, img.Height - 1 - yFromTop);

    [Fact]
    public void GifFramesAreComposited()
    {
        byte[][] palette = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [0, 0, 0]];
        var gif = BuildGif(4, 4, palette,
        [
            new GifFrame(0, 0, 4, 4, Enumerable.Repeat((byte)0, 16).ToArray(), Disposal: 1),    // red, kept
            new GifFrame(1, 1, 2, 2, [1, 1, 1, 1], Disposal: 2),                                // green, then cleared
            new GifFrame(3, 3, 1, 1, [2], Disposal: 3),                                         // blue, then restored
            new GifFrame(0, 0, 2, 1, [3, 1], Disposal: 1, Transparent: 1),                      // black + see-through
        ]);
        var d = WicImageCodec.Shared.Decode(gif);
        Assert.Equal(4, d.Frames.Count);
        var (a, b, c, e) = (d.Frames[0].Image, d.Frames[1].Image, d.Frames[2].Image, d.Frames[3].Image);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(a, 2, 2));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, At(b, 1, 1));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(b, 0, 0));
        Assert.Equal(0, At(c, 1, 1)[3]);                                  // disposal 2 cleared the green rectangle
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, At(c, 3, 3));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(e, 3, 3));        // disposal 3 removed the blue pixel
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, At(e, 0, 0));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, At(e, 1, 0));        // transparent index shows the frame below
        Assert.Equal(0, At(e, 2, 2)[3]);
        Assert.Equal(0.1, (double)d.Frames[0].Properties.Nested("{GIF}")!["DelayTime"]!, 6);
        Assert.Equal(4, d.Frames[3].Properties[ImageProperties.PixelWidth]);
    }
}
