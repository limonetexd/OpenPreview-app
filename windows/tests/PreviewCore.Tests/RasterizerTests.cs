using PreviewCore;
using PreviewCore.Drawing;

namespace PreviewCore.Tests;

/// <summary>
/// The Windows port replaces Core Graphics path filling with its own rasterizer; these tests pin its behaviour
/// (not ports of Swift tests).
/// </summary>
public class RasterizerTests
{
    private static float[] Coverage(GraphicsPath path, int w, int h, FillRule rule = FillRule.NonZero, bool aa = true)
    {
        var cov = new float[w * h];
        Rasterizer.Fill(path.Flatten(AffineTransform.Identity, 0.01), rule, aa, w, h, (row, x0, c) =>
        {
            for (int i = 0; i < c.Length; i++) cov[row * w + x0 + i] = c[i];
        });
        return cov;
    }

    [Fact]
    public void IntegralRectangleIsExact()
    {
        var cov = Coverage(GraphicsPath.Rect(new RectD(2, 3, 5, 5)), 10, 10);
        for (int y = 0; y < 10; y++)
            for (int x = 0; x < 10; x++)
                Assert.Equal(x is >= 2 and < 7 && y is >= 3 and < 8 ? 1f : 0f, cov[y * 10 + x], 5);
    }

    [Fact]
    public void HalfPixelEdgesGetHalfCoverage()
    {
        var cov = Coverage(GraphicsPath.Rect(new RectD(0.5, 0, 2, 1)), 4, 1);
        Assert.Equal(0.5f, cov[0], 3);
        Assert.Equal(1f, cov[1], 3);
        Assert.Equal(0.5f, cov[2], 3);
        Assert.Equal(0f, cov[3], 3);
    }

    [Fact]
    public void EllipseAreaMatches()
    {
        var cov = Coverage(GraphicsPath.Ellipse(new RectD(10, 10, 100, 60)), 120, 80);
        double area = cov.Sum(c => (double)c);
        Assert.InRange(area, Math.PI * 50 * 30 * 0.995, Math.PI * 50 * 30 * 1.005);
    }

    [Fact]
    public void EvenOddLeavesHoleNonZeroDoesNot()
    {
        var ring = new GraphicsPath().AddRect(new RectD(0, 0, 10, 10)).AddRect(new RectD(3, 3, 4, 4));
        var eo = Coverage(ring, 10, 10, FillRule.EvenOdd);
        Assert.Equal(0f, eo[5 * 10 + 5]);
        Assert.Equal(1f, eo[1 * 10 + 1]);
        var nz = Coverage(ring, 10, 10, FillRule.NonZero);
        Assert.Equal(1f, nz[5 * 10 + 5]);   // same orientation: union
    }

    [Fact]
    public void AliasedFillUsesPixelCentres()
    {
        var wide = Coverage(GraphicsPath.Rect(new RectD(0.4, 0, 2.2, 1)), 4, 1, aa: false);
        Assert.Equal(new float[] { 1, 1, 1, 0 }, wide);
        var narrow = Coverage(GraphicsPath.Rect(new RectD(0.6, 0, 1.8, 1)), 4, 1, aa: false);
        Assert.Equal(new float[] { 0, 1, 0, 0 }, narrow);
    }

    [Fact]
    public void RoundStrokeCoversCapsule()
    {
        var line = new GraphicsPath().MoveTo(5, 10).LineTo(15, 10);
        var outline = Stroker.StrokeRound(line.Flatten(AffineTransform.Identity, 0.01), 4);
        var cov = new float[20 * 20];
        Rasterizer.Fill(outline, FillRule.NonZero, true, 20, 20, (row, x0, c) =>
        {
            for (int i = 0; i < c.Length; i++) cov[row * 20 + x0 + i] = c[i];
        });
        double expected = 10 * 4 + Math.PI * 2 * 2;
        Assert.InRange(cov.Sum(c => (double)c), expected * 0.98, expected * 1.02);
        Assert.Equal(1f, cov[9 * 20 + 10]);
        Assert.Equal(0f, cov[13 * 20 + 10]);
    }

    [Fact]
    public void SoftwareCanvasUsesBottomLeftOrigin()
    {
        var img = RGBABuffer.Filled(10, 10, RGBAColor.White);
        var ctx = new SoftwareCanvas(img);
        ctx.FillPath(GraphicsPath.Rect(new RectD(0, 0, 10, 2)), RGBAColor.Black);   // bottom two rows
        Assert.Equal(0, TestImages.Pixel(img, 5, 0)[0]);
        Assert.Equal(0, TestImages.Pixel(img, 5, 1)[0]);
        Assert.Equal(255, TestImages.Pixel(img, 5, 2)[0]);
        Assert.Equal(0, img.Pixels[img.Offset(5, 9)]);   // buffer row 9 is the bottom row
    }

    [Fact]
    public void ClipLimitsDrawing()
    {
        var img = RGBABuffer.Filled(10, 10, RGBAColor.White);
        var ctx = new SoftwareCanvas(img);
        ctx.SaveState();
        ctx.ClipToPath(GraphicsPath.Rect(new RectD(0, 0, 5, 10)));
        ctx.FillPath(GraphicsPath.Rect(new RectD(0, 0, 10, 10)), RGBAColor.Black);
        ctx.RestoreState();
        Assert.Equal(0, TestImages.Pixel(img, 2, 5)[0]);
        Assert.Equal(255, TestImages.Pixel(img, 7, 5)[0]);
        ctx.FillPath(GraphicsPath.Rect(new RectD(0, 0, 10, 10)), RGBAColor.Black);   // clip restored
        Assert.Equal(0, TestImages.Pixel(img, 7, 5)[0]);
    }

    [Fact]
    public void SemiTransparentFillComposites()
    {
        var img = RGBABuffer.Filled(4, 4, RGBAColor.White);
        new SoftwareCanvas(img).FillPath(GraphicsPath.Rect(new RectD(0, 0, 4, 4)), new RGBAColor(0, 0, 0, 0.5));
        Assert.InRange(TestImages.Pixel(img, 1, 1)[0], 127, 128);
        Assert.Equal(255, TestImages.Pixel(img, 1, 1)[3]);
    }
}
