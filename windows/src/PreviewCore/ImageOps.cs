using PreviewCore.Drawing;

namespace PreviewCore;

/// <summary>Result of a geometry operation: new pixels plus the transform (old image coordinates → new) for markup.</summary>
public readonly record struct TransformedImage(RGBABuffer Image, AffineTransform Transform)
{
    public void Deconstruct(out RGBABuffer image, out AffineTransform transform) { image = Image; transform = Transform; }
}

/// <summary>
/// Pixel geometry operations (port of ImageOps.swift). Coordinates are image pixels with the origin at the
/// bottom-left, as in Core Graphics; buffers store row 0 at the top. Each operation reports the transform it applied
/// so markup can follow. Rotations, flips and EXIF orientations are exact pixel moves (as Core Graphics' axis-aligned
/// redraw is).
/// </summary>
public static partial class ImageOps
{
    // MARK: Transforms (old pixel coordinates -> new pixel coordinates)

    public static AffineTransform RotationTransform(SizeD size, bool clockwise) => clockwise
        ? new AffineTransform(0, -1, 1, 0, 0, size.Width)
        : new AffineTransform(0, 1, -1, 0, size.Height, 0);

    public static AffineTransform FlipTransform(SizeD size, bool horizontal) => horizontal
        ? new AffineTransform(-1, 0, 0, 1, size.Width, 0)
        : new AffineTransform(1, 0, 0, -1, 0, size.Height);

    // MARK: Operations

    public static TransformedImage Rotate(RGBABuffer image, bool clockwise)
    {
        var t = RotationTransform(image.Size, clockwise);
        return new TransformedImage(Remap(image, t, image.Height, image.Width), t);
    }

    public static TransformedImage Flip(RGBABuffer image, bool horizontal)
    {
        var t = FlipTransform(image.Size, horizontal);
        return new TransformedImage(Remap(image, t, image.Width, image.Height), t);
    }

    /// <summary>
    /// Moves every pixel through an axis-aligned transform made of quarter turns, mirrors and integer translations.
    /// Pixel (x, y) (bottom-left origin) covers [x, x+1] × [y, y+1]; its image is the unit square at the transformed
    /// minimum corner.
    /// </summary>
    private static RGBABuffer Remap(RGBABuffer src, AffineTransform t, int newWidth, int newHeight)
    {
        var dst = new RGBABuffer(newWidth, newHeight);
        int w = src.Width, h = src.Height;
        var sp = src.Pixels;
        var dp = dst.Pixels;
        for (int row = 0; row < h; row++)
        {
            int y = h - 1 - row;
            for (int x = 0; x < w; x++)
            {
                var a = t.Apply(new PointD(x, y));
                var b = t.Apply(new PointD(x + 1, y + 1));
                int nx = (int)Math.Round(Math.Min(a.X, b.X));
                int ny = (int)Math.Round(Math.Min(a.Y, b.Y));
                if ((uint)nx >= (uint)newWidth || (uint)ny >= (uint)newHeight) continue;
                int nrow = newHeight - 1 - ny;
                Buffer.BlockCopy(sp, (row * w + x) * 4, dp, (nrow * newWidth + nx) * 4, 4);
            }
        }
        return dst;
    }

    /// <summary>
    /// Crops to <paramref name="rect"/> (made integral, clipped to the image). With <paramref name="elliptical"/> the
    /// area outside the inscribed ellipse becomes transparent, with an anti-aliased edge (Core Graphics clip).
    /// Returns null when nothing remains.
    /// </summary>
    public static TransformedImage? Crop(RGBABuffer image, RectD rect, bool elliptical = false)
    {
        var r = rect.Integral().Intersection(image.Bounds);
        if (r.IsNull || r.Width < 1 || r.Height < 1) return null;
        int x0 = (int)r.MinX, y0 = (int)r.MinY, cw = (int)r.Width, ch = (int)r.Height;
        var dst = new RGBABuffer(cw, ch);
        int topRow = image.Height - (y0 + ch);   // source row of the crop's top edge
        for (int row = 0; row < ch; row++)
            Buffer.BlockCopy(image.Pixels, ((topRow + row) * image.Width + x0) * 4, dst.Pixels, row * cw * 4, cw * 4);
        if (elliptical)
        {
            var keep = Rasterizer.CoverageMask(
                GraphicsPath.Ellipse(new RectD(0, 0, cw, ch)).Flatten(DeviceTransform(ch), 0.05), FillRule.NonZero, true, cw, ch);
            ScaleAlpha(dst, keep, invert: false);
        }
        return new TransformedImage(dst, AffineTransform.Translation(-r.MinX, -r.MinY));
    }

    /// <summary>
    /// High-quality resize (separable Lanczos-3 on premultiplied values; Core Graphics' "high" kernel is not
    /// documented, inferred equivalent).
    /// </summary>
    public static TransformedImage Resize(RGBABuffer image, SizeD newSize)
    {
        int w = Math.Max(1, (int)Math.Round(newSize.Width, MidpointRounding.AwayFromZero));
        int h = Math.Max(1, (int)Math.Round(newSize.Height, MidpointRounding.AwayFromZero));
        var t = AffineTransform.Scale((double)w / image.Width, (double)h / image.Height);
        if (w == image.Width && h == image.Height) return new TransformedImage(image.Clone(), t);
        return new TransformedImage(Resampler.Lanczos3(image, w, h), t);
    }

    /// <summary>
    /// Makes pixels inside (or, inverted, outside) the region transparent, like Delete with a selection.
    /// Partial coverage at anti-aliased edges reduces alpha proportionally (clear under a soft clip).
    /// </summary>
    public static RGBABuffer Clear(RGBABuffer image, RectD region, bool elliptical, bool inverted)
    {
        var path = new GraphicsPath();
        if (inverted) path.AddRect(image.Bounds);
        if (elliptical) path.AddEllipse(region); else path.AddRect(region);
        var cover = Rasterizer.CoverageMask(path.Flatten(DeviceTransform(image.Height), 0.05), FillRule.EvenOdd, true, image.Width, image.Height);
        var output = image.Clone();
        ScaleAlpha(output, cover, invert: true);
        return output;
    }

    /// <summary>Composites over an opaque colour (for formats without alpha such as JPEG).</summary>
    public static RGBABuffer Flattened(RGBABuffer image, RGBAColor background)
    {
        if (!image.HasTransparency()) return image;
        var output = image.Clone();
        var px = output.Pixels;
        float br = (float)background.R, bg = (float)background.G, bb = (float)background.B;
        for (int i = 0; i < px.Length; i += 4)
        {
            float a = px[i + 3] / 255f;
            if (a >= 1) continue;
            px[i] = ColorMath.To8(px[i] / 255f * a + br * (1 - a));
            px[i + 1] = ColorMath.To8(px[i + 1] / 255f * a + bg * (1 - a));
            px[i + 2] = ColorMath.To8(px[i + 2] / 255f * a + bb * (1 - a));
            px[i + 3] = 255;
        }
        return output;
    }

    /// <summary>Bakes an EXIF orientation (1...8) into the pixels so the image displays upright.</summary>
    public static RGBABuffer ApplyingOrientation(RGBABuffer image, int orientation)
    {
        if (orientation < 2 || orientation > 8) return image;
        double w = image.Width, h = image.Height;
        bool swap = orientation >= 5;
        // Transforms map stored pixels to displayed pixels in a y-up space (same matrices as ImageOps.swift).
        var t = orientation switch
        {
            2 => new AffineTransform(-1, 0, 0, 1, w, 0),     // mirrored
            3 => new AffineTransform(-1, 0, 0, -1, w, h),    // 180
            4 => new AffineTransform(1, 0, 0, -1, 0, h),     // mirrored vertical
            5 => new AffineTransform(0, -1, -1, 0, h, w),    // transpose
            6 => new AffineTransform(0, -1, 1, 0, 0, w),     // 90 cw
            7 => new AffineTransform(0, 1, 1, 0, 0, 0),      // transverse
            8 => new AffineTransform(0, 1, -1, 0, h, 0),     // 90 ccw
            _ => AffineTransform.Identity,
        };
        return swap ? Remap(image, t, image.Height, image.Width) : Remap(image, t, image.Width, image.Height);
    }

    /// <summary>User space (bottom-left origin) to device space (row 0 at the top) for a canvas of this height.</summary>
    internal static AffineTransform DeviceTransform(int height) => new(1, 0, 0, -1, 0, height);

    /// <summary>
    /// alpha *= coverage (or 1 - coverage when <paramref name="invert"/>), coverage 0...255 per pixel. Pixels that end
    /// fully transparent also lose their colour, as in Core Graphics' premultiplied bitmaps.
    /// </summary>
    internal static void ScaleAlpha(RGBABuffer image, byte[] coverage, bool invert)
    {
        var px = image.Pixels;
        for (int i = 0; i < coverage.Length; i++)
        {
            int c = invert ? 255 - coverage[i] : coverage[i];
            if (c == 255) continue;
            int o = i * 4;
            byte a = (byte)((px[o + 3] * c + 127) / 255);
            if (a == 0) px[o] = px[o + 1] = px[o + 2] = 0;
            px[o + 3] = a;
        }
    }

    /// <summary>Makes one pixel fully transparent (colour cleared too, like a premultiplied clear).</summary>
    internal static void ClearPixel(byte[] px, int pixelIndex)
    {
        int o = pixelIndex * 4;
        px[o] = px[o + 1] = px[o + 2] = px[o + 3] = 0;
    }
}
