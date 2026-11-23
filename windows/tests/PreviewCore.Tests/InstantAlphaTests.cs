using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>Port of InstantAlphaTests (PreviewCoreTests.swift).</summary>
public class InstantAlphaTests
{
    [Fact]
    public void PerChannelToleranceMatchesPreview()
    {
        // Seed colour 100; neighbour block differs by 20 in red only.
        var img = Make(20, 20, new RGBAColor(100 / 255.0, 100 / 255.0, 100 / 255.0),
            (new RectD(10, 0, 10, 20), new RGBAColor(120 / 255.0, 100 / 255.0, 100 / 255.0)));
        var tight = InstantAlpha.Mask(img, new PointD(2, 2), 19.0 / 255 + 0.0001);
        Assert.Equal(200, tight.Count); // t = 19 must exclude a 20-level red difference
        var loose = InstantAlpha.Mask(img, new PointD(2, 2), 20.0 / 255 + 0.0001);
        Assert.Equal(400, loose.Count);
    }

    [Fact]
    public void FourConnectedOnly()
    {
        // Two same-colour squares touching only at a corner must not join.
        var img = Make(10, 10, RGBAColor.White,
            (new RectD(0, 0, 5, 5), RGBAColor.Black), (new RectD(5, 5, 5, 5), RGBAColor.Black));
        var m = InstantAlpha.Mask(img, new PointD(1, 1), 0);
        Assert.Equal(25, m.Count);
        Assert.Equal(new RectD(0, 0, 5, 5), m.Bounds);
    }

    [Fact]
    public void DragDistanceMapping()
    {
        Assert.Equal(0.5, InstantAlpha.Tolerance(75), 9);
        Assert.Equal(1.0, InstantAlpha.Tolerance(400));
    }

    [Fact]
    public void ClearWithMaskMakesTransparent()
    {
        var img = Make(10, 10, RGBAColor.White, (new RectD(0, 0, 5, 10), RGBAColor.Black));
        var m = InstantAlpha.Mask(img, new PointD(8, 5), 0);
        var output = ImageOps.Clear(img, new ImageSelection.Mask(m), inverted: false)!;
        Assert.Equal(0, Pixel(output, 8, 5)[3]);
        Assert.Equal(255, Pixel(output, 2, 5)[3]);
    }
}
