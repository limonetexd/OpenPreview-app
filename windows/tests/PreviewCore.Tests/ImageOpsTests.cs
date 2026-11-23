using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>Extra coverage of the ImageOps port (operations Core Graphics did on macOS). Not ports of Swift tests.</summary>
public class ImageOpsTests
{
    /// <summary>Image without any symmetry: every pixel distinct.</summary>
    private static RGBABuffer Pattern(int w, int h)
    {
        var b = new RGBABuffer(w, h);
        for (int i = 0; i < w * h; i++)
        {
            b.Pixels[i * 4] = (byte)(i * 7);
            b.Pixels[i * 4 + 1] = (byte)(i * 13 + 1);
            b.Pixels[i * 4 + 2] = (byte)(255 - i);
            b.Pixels[i * 4 + 3] = 255;
        }
        return b;
    }

    [Fact]
    public void EveryOrientationIsDetectedAndUndone()
    {
        var img = Pattern(5, 3);
        for (int o = 1; o <= 8; o++)
        {
            var oriented = ImageOps.ApplyingOrientation(img, o);
            Assert.Equal(o, ImageCodec.Orientation(img, oriented));
            int inverse = Enumerable.Range(1, 8).Single(p => ImageCodec.ComposeOrientation(o, p) == 1);
            Assert.True(ImageOps.ApplyingOrientation(oriented, inverse).PixelsEqual(img), $"orientation {o} then {inverse}");
        }
    }

    [Fact]
    public void RotationsAndFlipsRoundTrip()
    {
        var img = Pattern(4, 3);
        var r = img;
        for (int i = 0; i < 4; i++) r = ImageOps.Rotate(r, clockwise: true).Image;
        Assert.True(r.PixelsEqual(img));
        Assert.True(ImageOps.Rotate(ImageOps.Rotate(img, true).Image, false).Image.PixelsEqual(img));
        Assert.True(ImageOps.Flip(ImageOps.Flip(img, true).Image, true).Image.PixelsEqual(img));
        Assert.True(ImageOps.Flip(ImageOps.Flip(img, false).Image, false).Image.PixelsEqual(img));
        // Clockwise rotation equals EXIF orientation 6.
        Assert.True(ImageOps.Rotate(img, true).Image.PixelsEqual(ImageOps.ApplyingOrientation(img, 6)));
    }

    [Fact]
    public void EllipticalCropClearsCorners()
    {
        var img = Make(20, 20, RGBAColor.White);
        var (cropped, t) = ImageOps.Crop(img, new RectD(0, 0, 20, 20), elliptical: true)!.Value;
        Assert.Equal(0, Pixel(cropped, 0, 0)[3]);
        Assert.Equal(0, Pixel(cropped, 19, 19)[3]);
        Assert.Equal(255, Pixel(cropped, 10, 10)[3]);
        Assert.Equal(AffineTransform.Identity, t);
    }

    [Fact]
    public void CropMakesRectIntegralAndReportsTranslation()
    {
        var img = Make(10, 10, RGBAColor.White, (new RectD(3, 4, 1, 1), RGBAColor.Black));
        var (cropped, t) = ImageOps.Crop(img, new RectD(2.5, 3.2, 3, 3))!.Value;
        Assert.Equal(4, cropped.Width);   // 2...6
        Assert.Equal(4, cropped.Height);  // 3...7
        Assert.Equal(0, Pixel(cropped, 1, 1)[0]);
        Assert.Equal(new PointD(1, 1), t.Apply(new PointD(3, 4)));
        Assert.Null(ImageOps.Crop(img, new RectD(20, 20, 5, 5)));
    }

    [Fact]
    public void ClearRegionAndInverted()
    {
        var img = Make(10, 10, RGBAColor.White);
        var cleared = ImageOps.Clear(img, new RectD(2, 2, 4, 4), elliptical: false, inverted: false);
        Assert.Equal(0, Pixel(cleared, 3, 3)[3]);
        Assert.Equal(255, Pixel(cleared, 8, 8)[3]);
        var inverse = ImageOps.Clear(img, new RectD(2, 2, 4, 4), elliptical: false, inverted: true);
        Assert.Equal(255, Pixel(inverse, 3, 3)[3]);
        Assert.Equal(0, Pixel(inverse, 8, 8)[3]);
        var half = ImageOps.Clear(img, new RectD(2.5, 0, 1, 10), elliptical: false, inverted: false);
        Assert.InRange(Pixel(half, 2, 5)[3], 126, 129);
    }

    [Fact]
    public void FlattenOnWhite()
    {
        var img = Make(4, 4, RGBAColor.Clear, (new RectD(0, 0, 2, 4), new RGBAColor(0, 0, 0, 0.5)));
        var flat = ImageOps.Flattened(img, RGBAColor.White);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, Pixel(flat, 3, 1));
        Assert.InRange(Pixel(flat, 1, 1)[0], 127, 128);
        Assert.Equal(255, Pixel(flat, 1, 1)[3]);
        var opaque = Make(2, 2, RGBAColor.Black);
        Assert.Same(opaque, ImageOps.Flattened(opaque, RGBAColor.White));
    }

    [Fact]
    public void ResizeKeepsFlatColourAndReportsScale()
    {
        var img = Make(8, 8, new RGBAColor(0.2, 0.4, 0.6));
        var (small, t) = ImageOps.Resize(img, new SizeD(3, 5));
        Assert.Equal(3, small.Width);
        Assert.Equal(5, small.Height);
        for (int i = 0; i < small.Pixels.Length; i += 4)
        {
            Assert.InRange(small.Pixels[i], 50, 52);
            Assert.InRange(small.Pixels[i + 2], 152, 154);
        }
        Assert.Equal(3.0 / 8, t.A, 9);
        Assert.Equal(5.0 / 8, t.D, 9);
        Assert.True(ImageOps.Resize(img, new SizeD(8, 8)).Image.PixelsEqual(img));
    }

    [Fact]
    public void MaskCropKeepsOnlySelectedPixels()
    {
        var img = Make(10, 10, RGBAColor.Black);
        var m = SelectionMask.FromRect(new RectD(2, 2, 4, 2), 10, 10, false);
        var top = SelectionMask.FromRect(new RectD(2, 4, 2, 2), 10, 10, false);
        for (int i = 0; i < m.Bits.Length; i++) if (top.Bits[i] != 0) m.Bits[i] = 255;
        var (cropped, _) = ImageOps.Crop(img, new ImageSelection.Mask(m))!.Value;
        Assert.Equal(4, cropped.Width);
        Assert.Equal(4, cropped.Height);
        Assert.Equal(255, Pixel(cropped, 0, 3)[3]);   // inside the L
        Assert.Equal(0, Pixel(cropped, 3, 3)[3]);     // outside the L, inside the box
    }

    [Fact]
    public void FrameCropDropsMarkupOutside()
    {
        var f = new ImageFrame(Make(20, 20, RGBAColor.White));
        f.Markup.Add(new MarkupShape(MarkupKind.Oval, new RectD(1, 1, 4, 4)));
        f.Markup.Add(new MarkupShape(MarkupKind.Oval, new RectD(15, 15, 3, 3)));
        f.Crop(new ImageSelection.Rectangle(new RectD(10, 10, 10, 10)));
        Assert.Single(f.Markup);
        Assert.Equal(new RectD(5, 5, 3, 3), f.Markup[0].Bounds);
        Assert.Equal(10, f.Properties[ImageProperties.PixelWidth]);
    }

    [Fact]
    public void ResizeWithoutResampleOnlyChangesDpi()
    {
        var f = new ImageFrame(Make(10, 10, RGBAColor.White));
        f.Resize(new SizeD(20, 20), 144, resample: false);
        Assert.Equal(new SizeD(10, 10), f.PixelSize);
        Assert.Equal(144, f.Dpi);
        f.Resize(new SizeD(20, 20), 144, resample: true);
        Assert.Equal(new SizeD(20, 20), f.PixelSize);
    }
}
