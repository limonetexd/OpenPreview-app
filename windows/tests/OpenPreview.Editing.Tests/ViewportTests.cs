using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Zoom and scroll math of ImageContentController (ImageContent.swift) plus the centring clip view.</summary>
public class ViewportTests
{
    private static Viewport Make(double w, double h, double vw, double vh, double displayScale = 1)
    {
        var v = new Viewport { ImageSize = new SizeD(w, h), DisplayScale = displayScale, ViewSize = new SizeD(vw, vh) };
        v.Layout();
        return v;
    }

    [Fact]
    public void FitNeverEnlargesSmallImages()
    {
        var v = Make(200, 100, 800, 600);
        Assert.Equal(1, v.Magnification);
        Assert.True(v.FitsWindow);
    }

    [Fact]
    public void FitLeavesTwoPercentMargin()
    {
        var v = Make(1000, 500, 800, 600);
        Assert.Equal(0.8 * 0.98, v.Magnification, 12);
    }

    [Fact]
    public void StickyFitFollowsWindowResizes()
    {
        var v = Make(1000, 500, 800, 600);
        v.ViewSize = new SizeD(500, 600);
        v.Layout();
        Assert.Equal(0.5 * 0.98, v.Magnification, 12);
    }

    [Fact]
    public void ZoomingEndsStickyFit()
    {
        var v = Make(1000, 500, 800, 600);
        v.ZoomIn();
        Assert.False(v.FitsWindow);
        double z = v.Magnification;
        v.ViewSize = new SizeD(400, 300);
        v.Layout();
        Assert.Equal(z, v.Magnification);
        v.ZoomToFit();
        Assert.True(v.FitsWindow);
        Assert.Equal(0.4 * 0.98, v.Magnification, 12);
    }

    [Fact]
    public void ZoomInAndOutFollowTheTable()
    {
        var v = Make(100, 100, 800, 600);
        v.ZoomIn();
        Assert.Equal(ZoomSteps.ZoomIn(1), v.Magnification);
        v.ZoomOut();
        v.ZoomOut();
        Assert.Equal(ZoomSteps.ZoomOut(1), v.Magnification);
        v.ZoomToActualSize();
        Assert.Equal(1, v.Magnification);
    }

    [Fact]
    public void ZoomIsClampedToTheTableLimits()
    {
        var v = Make(100, 100, 800, 600);
        v.SetZoom(100);
        Assert.Equal(ZoomSteps.Maximum, v.Magnification);
        Assert.False(v.CanZoomIn);
        v.SetZoom(0.0001);
        Assert.Equal(ZoomSteps.Minimum, v.Magnification);
        Assert.False(v.CanZoomOut);
    }

    [Fact]
    public void PinchEndingNearFitRestoresStickyFit()
    {
        var v = Make(1000, 500, 800, 600);
        double fit = v.FitMagnification;
        v.SetZoom(fit + 0.004);
        v.PinchEnded();
        Assert.True(v.FitsWindow);
        v.SetZoom(fit + 0.006);
        v.PinchEnded();
        Assert.False(v.FitsWindow);
    }

    [Fact]
    public void SmallerContentIsCentred()
    {
        var v = Make(200, 100, 800, 600);
        Assert.Equal(new RectD(300, 250, 200, 100), v.ImageRectInView);
        Assert.Equal(new PointD(300, 350), v.ImageToView(new PointD(0, 0)));   // bottom-left of the image
        Assert.Equal(new PointD(500, 250), v.ImageToView(new PointD(200, 100)));
    }

    [Fact]
    public void ViewAndImagePointsRoundTrip()
    {
        var v = Make(3000, 2000, 800, 600);
        v.SetZoom(1.5);
        v.ScrollTo(700, 400);
        var p = new PointD(1234.5, 876.25);
        var back = v.ViewToImage(v.ImageToView(p));
        Assert.Equal(p.X, back.X, 9);
        Assert.Equal(p.Y, back.Y, 9);
        Assert.Equal(1 / 1.5, v.PixelsPerPoint, 12);
    }

    [Fact]
    public void ZoomKeepsTheAnchorFixed()
    {
        var v = Make(3000, 2000, 800, 600);
        v.SetZoom(1);
        v.ScrollTo(1000, 700);
        var anchor = new PointD(200, 150);
        var under = v.ViewToImage(anchor);
        v.SetZoom(2, anchor);
        var after = v.ImageToView(under);
        Assert.Equal(anchor.X, after.X, 9);
        Assert.Equal(anchor.Y, after.Y, 9);
    }

    [Fact]
    public void MenuZoomKeepsTheVisibleCentre()
    {
        var v = Make(3000, 2000, 800, 600);
        v.SetZoom(1);
        v.ScrollTo(1000, 700);
        var centre = v.ViewToImage(new PointD(400, 300));
        v.ZoomIn();
        var after = v.ViewToImage(new PointD(400, 300));
        Assert.Equal(centre.X, after.X, 9);
        Assert.Equal(centre.Y, after.Y, 9);
    }

    [Fact]
    public void ZoomToSelectionFillsNinetyFivePercentAndCentresIt()
    {
        var v = Make(1000, 800, 800, 600);
        var sel = new RectD(100, 100, 200, 100);
        v.ZoomToSelection(sel);
        Assert.Equal(Math.Min(800 / 200.0, 600 / 100.0) * 0.95, v.Magnification, 12);
        var c = v.ImageToView(new PointD(200, 150));
        Assert.Equal(400, c.X, 9);
        Assert.Equal(300, c.Y, 9);
        Assert.False(v.FitsWindow);
    }

    [Fact]
    public void PrintedSizeModeScalesTheDisplay()
    {
        var v = Make(1000, 1000, 2000, 2000, displayScale: 72.0 / 144);
        Assert.Equal(1, v.Magnification);
        Assert.Equal(new SizeD(500, 500), v.ContentSize);
        Assert.Equal(2, v.PixelsPerPoint, 12);
    }

    [Fact]
    public void ScrollingIsClampedToTheContent()
    {
        var v = Make(3000, 2000, 800, 600);
        v.SetZoom(1);
        v.ScrollTo(-50, 99999);
        Assert.Equal(0, v.ScrollX);
        Assert.Equal(2000 - 600, v.ScrollY);
        v.ScrollBy(10, 0);
        Assert.Equal(10, v.ScrollX);
    }

    [Fact]
    public void ScrollByPointsUpMovesTowardsTheTop()
    {
        var v = Make(3000, 2000, 800, 600);
        v.SetZoom(1);
        v.ScrollTo(100, 100);
        v.ScrollByPoints(0, 10);   // arrow up without a selection: positive is towards the top of the image
        Assert.Equal(90, v.ScrollY);
    }

    [Fact]
    public void VisibleImageRectIsInImageCoordinates()
    {
        var v = Make(3000, 2000, 800, 600);
        v.SetZoom(2);
        v.ScrollTo(200, 100);
        var r = v.VisibleImageRect;
        Assert.Equal(new RectD(100, 2000 - 50 - 300, 400, 300), r);
    }
}
