using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>Port of AdjustColorTests (PreviewCoreTests.swift).</summary>
public class AdjustColorTests
{
    [Fact]
    public void RangeTransformerMatchesObservedConstants()
    {
        var c = RangeTransformer.Contrast;
        Assert.Equal(1, c.ToModel(0), 9);
        Assert.Equal(4, c.ToModel(1), 9);
        Assert.Equal(0.3, c.ToModel(-1), 9);
        Assert.Equal(0.37, c.ToUI(c.ToModel(0.37)), 9);
        Assert.Equal(3.4, c.Exponent, 12);
        Assert.Equal(1, RangeTransformer.Gamma.ToModel(0.5), 9);
    }

    [Fact]
    public void WhiteBalanceNeutralIsIdentity()
    {
        var m = WhiteBalance.Matrix(5000, 0);
        double[] id = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        for (int i = 0; i < 9; i++) Assert.Equal(id[i], m[i], 9);
    }

    [Fact]
    public void HigherTemperatureWarms()
    {
        var m = WhiteBalance.Matrix(6500, 0);
        // Grey (1,1,1) should gain red and lose blue.
        double r = m[0] + m[1] + m[2], b = m[6] + m[7] + m[8];
        Assert.True(r > 1);
        Assert.True(b < 1);
    }

    [Fact]
    public void PositiveTintIsMagenta()
    {
        var m = WhiteBalance.Matrix(5000, 100);
        double g = m[3] + m[4] + m[5];
        Assert.True(g < 1);
    }

    [Fact]
    public void LocusMatchesDaylightFormula()
    {
        var (x, y) = WhiteBalance.LocusXY(5000);
        Assert.InRange(x, 0.3456 - 0.001, 0.3456 + 0.001);
        Assert.InRange(y, 0.3585 - 0.001, 0.3585 + 0.001);
    }

    [Fact]
    public void AutoLevelsFindsRange()
    {
        var img = Make(64, 64, new RGBAColor(0.2, 0.2, 0.2), (new RectD(0, 0, 32, 64), new RGBAColor(0.8, 0.8, 0.8)));
        var (lo, hi) = ColorAdjustments.AutoLevels(img);
        Assert.InRange(lo, 0.19, 0.21);
        Assert.InRange(hi, 0.79, 0.81);
    }

    [Fact]
    public void ExposureBrightens()
    {
        var a = new ColorAdjustments { Exposure = 1 };
        var img = Make(8, 8, new RGBAColor(0.25, 0.25, 0.25));
        Assert.True(Pixel(a.Apply(img), 4, 4)[0] > Pixel(img, 4, 4)[0]);
    }
}
