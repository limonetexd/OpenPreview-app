using PreviewCore;

namespace PreviewCore.Tests;

/// <summary>Helpers mirroring makeImage/pixel in macos/Tests/PreviewCoreTests/PreviewCoreTests.swift.</summary>
internal static class TestImages
{
    /// <summary>Solid-colour image with coloured blocks. Block rects are integral, in image coordinates (origin bottom-left).</summary>
    public static RGBABuffer Make(int w, int h, RGBAColor fill, params (RectD Rect, RGBAColor Color)[] blocks)
    {
        var buf = new RGBABuffer(w, h);
        Fill(buf, new RectD(0, 0, w, h), fill);
        foreach (var (r, c) in blocks) Fill(buf, r, c);
        return buf;
    }

    private static void Fill(RGBABuffer b, RectD r, RGBAColor c)
    {
        byte[] px = [To8(c.R), To8(c.G), To8(c.B), To8(c.A)];
        for (int y = (int)r.MinY; y < (int)r.MaxY; y++)
        {
            if (y < 0 || y >= b.Height) continue;
            int row = b.Height - 1 - y;
            for (int x = (int)r.MinX; x < (int)r.MaxX; x++)
            {
                if (x < 0 || x >= b.Width) continue;
                px.CopyTo(b.Pixels, (row * b.Width + x) * 4);
            }
        }
    }

    private static byte To8(double v) => (byte)Math.Clamp(Math.Round(v * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>RGBA of pixel (x, y) with y measured from the bottom, like the Swift tests.</summary>
    public static byte[] Pixel(RGBABuffer img, int x, int y)
    {
        int i = ((img.Height - 1 - y) * img.Width + x) * 4;
        return img.Pixels[i..(i + 4)];
    }
}
