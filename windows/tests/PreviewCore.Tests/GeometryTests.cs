using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>Port of GeometryTests (PreviewCoreTests.swift).</summary>
public class GeometryTests
{
    [Fact]
    public void RotateMovesMarkupWithPixels()
    {
        // Red pixel at top-left; after clockwise rotation it must be at top-right.
        var img = Make(4, 2, RGBAColor.White, (new RectD(0, 1, 1, 1), RGBAColor.Red));
        var f = new ImageFrame(img);
        f.Markup.Add(new MarkupShape(MarkupKind.Rectangle, new RectD(0, 1, 1, 1)));
        f.Rotate(clockwise: true);
        Assert.Equal(new SizeD(2, 4), f.PixelSize);
        Assert.True(Pixel(f.Base, 1, 3)[0] > 200);
        Assert.True(Pixel(f.Base, 1, 3)[1] < 120);
        Assert.Equal(new RectD(1, 3, 1, 1), f.Markup[0].Bounds);
    }

    [Fact]
    public void FlipAndCrop()
    {
        var img = Make(10, 10, RGBAColor.White, (new RectD(0, 0, 2, 2), RGBAColor.Black));
        var f = new ImageFrame(img);
        f.Flip(horizontal: true);
        Assert.Equal(0, Pixel(f.Base, 9, 0)[0]);
        f.Crop(new ImageSelection.Rectangle(new RectD(5, 0, 5, 5)));
        Assert.Equal(new SizeD(5, 5), f.PixelSize);
        Assert.Equal(0, Pixel(f.Base, 4, 0)[0]);
    }

    [Fact]
    public void OrientationSixRotatesClockwise()
    {
        var img = Make(4, 2, RGBAColor.White, (new RectD(0, 1, 1, 1), RGBAColor.Black));
        var up = ImageOps.ApplyingOrientation(img, 6);
        Assert.Equal(2, up.Width);
        Assert.Equal(4, up.Height);
        Assert.Equal(0, Pixel(up, 1, 3)[0]);
    }

    [Fact]
    public void ZoomStepsTable()
    {
        Assert.Equal(1.5, ZoomSteps.ZoomIn(1));
        Assert.Equal(1.5, ZoomSteps.ZoomIn(0.998));
        Assert.Equal(0.75, ZoomSteps.ZoomOut(1));
        Assert.Equal(0.4, ZoomSteps.ZoomIn(0.33));
        Assert.Equal(20, ZoomSteps.ZoomIn(20));
    }
}
