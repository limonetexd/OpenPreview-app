using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>Instant Alpha, Lasso and Smart Lasso gestures (trackInstantAlpha / trackLasso in ImageContent.swift).</summary>
public class SelectionToolTests
{
    private static readonly RGBAColor Blue = new(0, 0, 1), Red = new(1, 0, 0);

    private static EditorKit RedSquareOnBlue() =>
        new(TestImages.Make(60, 60, Blue, (new RectD(20, 20, 20, 20), Red)));

    [Fact]
    public void InstantAlphaClickSelectsTheMatchingRegion()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.InstantAlpha;
        var p = new PointD(30, 30);
        var g = k.Editor.PointerPressed(p, KeyModifiers.None, 1, k.View(p))!;
        Assert.Equal(400, k.Editor.WandMask!.Count);      // red overlay shown from the first event
        g.End(p, KeyModifiers.None);
        var m = Assert.IsType<ImageSelection.Mask>(k.Editor.Selection);
        Assert.Equal(new RectD(20, 20, 20, 20), m.Value.Bounds);
        Assert.Null(k.Editor.WandMask);
    }

    [Fact]
    public void InstantAlphaToleranceGrowsWithDragDistanceInPoints()
    {
        var k = RedSquareOnBlue();
        k.Host.PixelsPerPoint = 0.5;
        k.Tools.Tool = Tool.InstantAlpha;
        var p = new PointD(30, 30);
        var g = k.Editor.PointerPressed(p, KeyModifiers.None, 1, k.View(p))!;
        var far = new PointD(30 + 75, 30);   // 150 points away at 0.5 pixels per point
        g.Move(far, KeyModifiers.None, k.View(far));
        Assert.Equal(3600, k.Editor.WandMask!.Count);     // tolerance 1: everything matches
        g.End(far, KeyModifiers.None);
        Assert.Equal(3600, Assert.IsType<ImageSelection.Mask>(k.Editor.Selection).Value.Count);
    }

    [Fact]
    public void ToolChangeHidesTheWandOverlay()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.InstantAlpha;
        var p = new PointD(30, 30);
        k.Editor.PointerPressed(p, KeyModifiers.None, 1, k.View(p));
        k.Tools.Tool = Tool.Lasso;
        k.Editor.ToolChanged();
        Assert.Null(k.Editor.WandMask);
    }

    [Fact]
    public void LassoPathBecomesAMaskSelection()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.Lasso;
        k.Path(new PointD(10, 10), new PointD(50, 10), new PointD(50, 50), new PointD(10, 50));
        var m = Assert.IsType<ImageSelection.Mask>(k.Editor.Selection);
        Assert.InRange(m.Value.Count, 1500, 1700);
        var b = m.Value.Bounds;
        Assert.InRange(b.MinX, 9, 11);
        Assert.InRange(b.MaxX, 49, 51);
        Assert.Empty(k.Editor.LassoPoints);
    }

    [Fact]
    public void LassoSkipsPointsCloserThanOnePixel()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.Lasso;
        var g = k.Editor.PointerPressed(new PointD(10, 10), KeyModifiers.None, 1, default)!;
        g.Move(new PointD(10.5, 10), KeyModifiers.None, default);
        Assert.Single(k.Editor.LassoPoints);
        g.Move(new PointD(12, 10), KeyModifiers.None, default);
        Assert.Equal(2, k.Editor.LassoPoints.Count);
        Assert.False(k.Editor.LassoIsSmart);
        g.End(new PointD(12, 10), KeyModifiers.None);
        Assert.Null(k.Editor.Selection);                    // fewer than three points
    }

    [Fact]
    public void LassoPointsAreClampedToTheImage()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.Lasso;
        var g = k.Editor.PointerPressed(new PointD(-5, 70), KeyModifiers.None, 1, default)!;
        Assert.Equal(new PointD(0, 60), k.Editor.LassoPoints[0]);
        g.End(new PointD(-5, 70), KeyModifiers.None);
    }

    [Fact]
    public void LassoToolDragsAnExistingSelection()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.Lasso;
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 10, 10));
        k.Drag(15, 15, 20, 15);
        Assert.Equal(new RectD(15, 10, 10, 10), k.SelectionRect);
    }

    [Fact]
    public void SmartLassoExtractsTheObjectAlongThePenStroke()
    {
        var k = RedSquareOnBlue();
        k.Tools.Tool = Tool.SmartLasso;
        var circle = Enumerable.Range(0, 91)
            .Select(i => new PointD(30 + 16 * Math.Cos(i * Math.PI / 45), 30 + 16 * Math.Sin(i * Math.PI / 45)))
            .ToArray();
        var g = k.Editor.PointerPressed(circle[0], KeyModifiers.None, 1, default)!;
        foreach (var p in circle.Skip(1)) g.Move(p, KeyModifiers.None, default);
        Assert.True(k.Editor.LassoIsSmart);
        g.End(circle[^1], KeyModifiers.None);
        var m = Assert.IsType<ImageSelection.Mask>(k.Editor.Selection).Value;
        bool On(int x, int y) => m.Bits[(m.Height - 1 - y) * m.Width + x] != 0;
        Assert.True(On(30, 30));
        Assert.False(On(2, 2));
        Assert.False(On(57, 57));
    }

    [Fact]
    public void SmartLassoPenSizeIsInPoints()
    {
        var k = RedSquareOnBlue();
        Assert.Equal(SmartLasso.DefaultPenSize, k.Editor.SmartLassoPenSize);
    }
}
