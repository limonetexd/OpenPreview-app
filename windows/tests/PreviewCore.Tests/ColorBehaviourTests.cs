using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>
/// Direction and neutrality of every colour filter of the Windows pipeline (not ports of Swift tests). Exact agreement
/// with Core Image is checked separately against macOS reference renders (pending, see docs/PROGRESS.md).
/// </summary>
public class ColorBehaviourTests
{
    private static byte[] One(ColorAdjustments a, RGBAColor c) => Pixel(a.Apply(Make(4, 4, c)), 1, 1);

    [Fact]
    public void NeutralReturnsInput()
    {
        var img = Make(4, 4, RGBAColor.Red);
        Assert.Same(img, ColorAdjustments.Neutral.Apply(img));
        Assert.True(new ColorAdjustments().IsNeutral);
        Assert.False((ColorAdjustments.Neutral with { Tint = 1 }).IsNeutral);
    }

    [Fact]
    public void ExposureDoublesLinearLight()
    {
        // sRGB byte 137 ≈ linear 0.25; +1 EV → linear 0.5 ≈ sRGB byte 188 (Core Image works in linear light).
        var p = One(new ColorAdjustments { Exposure = 1 }, RGBAColor.Gray(137 / 255.0));
        Assert.InRange(p[0], 187, 189);
        Assert.True(One(new ColorAdjustments { Exposure = -1 }, RGBAColor.Gray(0.5))[0] < 128);
    }

    [Fact]
    public void SaturationZeroIsGrey()
    {
        var p = One(new ColorAdjustments { Saturation = 0 }, new RGBAColor(0.9, 0.2, 0.1));
        Assert.Equal(p[0], p[1]);
        Assert.Equal(p[1], p[2]);
    }

    [Fact]
    public void ContrastSpreadsTones()
    {
        var a = new ColorAdjustments { Contrast = 2 };
        Assert.True(One(a, RGBAColor.Gray(0.3))[0] < Make(1, 1, RGBAColor.Gray(0.3)).Pixels[0]);
        Assert.True(One(a, RGBAColor.Gray(0.9))[0] > Make(1, 1, RGBAColor.Gray(0.9)).Pixels[0]);
    }

    [Fact]
    public void LevelsClipBelowBlackPoint()
    {
        var a = new ColorAdjustments { LevelsLow = 0.5 };
        Assert.Equal(0, One(a, RGBAColor.Gray(100 / 255.0))[0]);
        Assert.Equal(255, One(a, RGBAColor.White)[0]);
    }

    [Fact]
    public void WarmerTemperatureRaisesRedOverBlue()
    {
        var p = One(new ColorAdjustments { Temperature = 6500 }, RGBAColor.Gray(0.6));
        Assert.True(p[0] > p[2]);
    }

    [Fact]
    public void GammaAboveOneDarkensMidtones()
    {
        Assert.True(One(new ColorAdjustments { Gamma = 2 }, RGBAColor.Gray(0.5))[0] < 128);
        Assert.Equal(255, One(new ColorAdjustments { Gamma = 2 }, RGBAColor.White)[0]);
    }

    [Fact]
    public void SepiaTintsGreyBrown()
    {
        var p = One(new ColorAdjustments { Sepia = 1 }, RGBAColor.Gray(0.5));
        Assert.True(p[0] > p[1] && p[1] > p[2]);
    }

    [Fact]
    public void HighlightsAndShadows()
    {
        Assert.True(One(new ColorAdjustments { Highlights = 0.3 }, RGBAColor.Gray(0.9))[0] < Make(1, 1, RGBAColor.Gray(0.9)).Pixels[0]);
        Assert.True(One(new ColorAdjustments { Shadows = 1 }, RGBAColor.Gray(0.2))[0] > Make(1, 1, RGBAColor.Gray(0.2)).Pixels[0]);
    }

    [Fact]
    public void NegativeSharpnessBlursPositiveSharpens()
    {
        var edge = Make(20, 4, RGBAColor.Gray(100 / 255.0), (new RectD(10, 0, 10, 4), RGBAColor.Gray(150 / 255.0)));
        var soft = new ColorAdjustments { Sharpness = -1 }.Apply(edge);
        Assert.InRange(Pixel(soft, 10, 2)[0], 101, 149);
        var sharp = new ColorAdjustments { Sharpness = 1 }.Apply(edge);
        Assert.True(Pixel(sharp, 10, 2)[0] > 150);   // overshoot on the bright side of the edge
        Assert.True(Pixel(sharp, 9, 2)[0] < 100);    // undershoot on the dark side
        Assert.InRange(Pixel(sharp, 2, 2)[0], 99, 101);
    }

    [Fact]
    public void AlphaIsPreserved()
    {
        var p = One(new ColorAdjustments { Exposure = 1, Saturation = 1.5, Sepia = 0.5 }, new RGBAColor(0.5, 0.3, 0.2, 0.5));
        Assert.InRange(p[3], 127, 128);
    }
}
