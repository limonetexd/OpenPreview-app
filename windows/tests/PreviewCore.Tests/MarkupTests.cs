using System.Text.Json;
using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>Markup model and renderer behaviour (Markup.swift); not ports of Swift tests.</summary>
public class MarkupTests
{
    [Fact]
    public void LineHitTestUsesHalfWidthPlusTolerance()
    {
        var s = MarkupShape.Linear(MarkupKind.Line, new PointD(0, 0), new PointD(10, 0)) with { LineWidth = 4 };
        Assert.True(s.HitTest(new PointD(5, 3.9), 2));
        Assert.False(s.HitTest(new PointD(5, 4.1), 2));
        Assert.Equal(new RectD(-2, -2, 14, 4), s.Frame);
    }

    [Fact]
    public void SketchHitTestIncludesSinglePoints()
    {
        var s = MarkupShape.Sketch([[new PointD(5, 5)], [new PointD(0, 10), new PointD(10, 10)]]);
        Assert.True(s.HitTest(new PointD(6, 5), 0));
        Assert.True(s.HitTest(new PointD(5, 11), 0));
        Assert.False(s.HitTest(new PointD(5, 7.5), 0));
        Assert.Equal(new RectD(0, 5, 10, 5), s.Bounds);
    }

    [Fact]
    public void ApplyingScalesWidthsAndFonts()
    {
        var s = new MarkupShape(MarkupKind.Text, new RectD(1, 1, 10, 5)) { Text = "a" };
        var t = s.Applying(AffineTransform.Scale(2, 2));
        Assert.Equal(new RectD(2, 2, 20, 10), t.Bounds);
        Assert.Equal(6, t.LineWidth);
        Assert.Equal(36, t.FontSize);
        Assert.Equal(s.Id, t.Id);
        Assert.Equal(3, s.LineWidth);   // original unchanged
    }

    [Fact]
    public void FittedMovesAndScales()
    {
        var line = MarkupShape.Linear(MarkupKind.Arrow, new PointD(0, 0), new PointD(10, 5));
        var f = line.FittedTo(new RectD(10, 10, 20, 5));
        Assert.Equal(new PointD(10, 10), f.Start);
        Assert.Equal(new PointD(30, 15), f.End);
        var sketch = MarkupShape.Sketch([[new PointD(0, 0), new PointD(4, 2)]]);
        var g = sketch.FittedTo(new RectD(1, 1, 8, 4));
        Assert.Equal(new PointD(9, 5), g.Strokes[0][1]);
    }

    [Fact]
    public void MaskDarkensOutsideEllipseOnly()
    {
        var img = Make(40, 40, RGBAColor.White);
        var output = MarkupRenderer.Flatten([new MarkupShape(MarkupKind.Mask, new RectD(10, 10, 20, 20))], img);
        Assert.Equal(255, Pixel(output, 20, 20)[0]);
        Assert.InRange(Pixel(output, 2, 2)[0], 113, 117);   // 255 · (1 − 0.55)
    }

    [Fact]
    public void ArrowAndSketchDotRender()
    {
        var img = Make(60, 60, RGBAColor.White);
        var arrow = MarkupShape.Linear(MarkupKind.Arrow, new PointD(5, 30), new PointD(50, 30)) with { StrokeColor = RGBAColor.Black };
        var dot = MarkupShape.Sketch([[new PointD(10, 10)]]) with { StrokeColor = RGBAColor.Black, LineWidth = 6 };
        var output = MarkupRenderer.Flatten([arrow, dot], img);
        Assert.Equal(0, Pixel(output, 30, 30)[0]);   // shaft
        // Head: lineWidth 3 → length 18, half-angle π/7, so at x = 40 it spans y 25.2...34.8.
        Assert.Equal(0, Pixel(output, 40, 33)[0]);   // head is wider than the shaft
        Assert.Equal(255, Pixel(output, 30, 33)[0]);
        Assert.Equal(0, Pixel(output, 10, 10)[0]);
    }

    [Fact]
    public void LoupeMagnifiesSource()
    {
        var img = Make(40, 40, RGBAColor.White, (new RectD(19, 19, 2, 2), RGBAColor.Black));
        var loupe = new MarkupShape(MarkupKind.Loupe, new RectD(10, 10, 20, 20)) { Magnification = 2 };
        var output = MarkupRenderer.Flatten([loupe], img);
        // The 2-px block (19...21) magnified ×2 around (20, 20) spans 18...22; edges are interpolated.
        Assert.Equal(0, Pixel(output, 20, 20)[0]);
        Assert.True(Pixel(output, 18, 20)[0] < 128);  // white in the source, covered by the magnified block
        Assert.Equal(255, Pixel(output, 16, 20)[0]);
        Assert.Equal(255, Pixel(img, 18, 20)[0]);     // source untouched
        Assert.Equal(255, Pixel(output, 35, 35)[0]);  // outside the loupe
    }

    [Fact]
    public void StarAndBubblePathsFitTheirBox()
    {
        var box = new RectD(0, 0, 100, 80);
        var star = MarkupRenderer.StarPath(box).Bounds;
        Assert.Equal(80, star.MaxY, 6);              // top point on the box edge
        Assert.True(star.MinY >= 0 && star.MinX >= 0 && star.MaxX <= 100);
        var bubble = MarkupRenderer.BubblePath(box).Bounds;
        Assert.Equal(0, bubble.MinY, 6);             // tail tip touches the bottom
        Assert.Equal(80, bubble.MaxY, 6);
    }

    [Fact]
    public void JsonRoundTrip()
    {
        var s = MarkupShape.Sketch([[new PointD(1, 2), new PointD(3, 4)]]) with { Text = "x", ImageData = [1, 2, 3] };
        var json = JsonSerializer.Serialize(s);
        var back = JsonSerializer.Deserialize<MarkupShape>(json)!;
        Assert.Equal(s, back);
        Assert.Contains("\"Sketch\"", json);
    }
}
