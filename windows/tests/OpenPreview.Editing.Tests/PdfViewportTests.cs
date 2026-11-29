using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Page layout, zoom, scrolling and navigation of the PDF view.</summary>
public class PdfViewportTests
{
    private static PdfPageInfo Letter(int rotation = 0) => new(new RectD(0, 0, 612, 792), new RectD(0, 0, 612, 792), rotation);

    private static PdfViewport Make(int pages, PdfDisplayMode mode = PdfDisplayMode.Continuous, double w = 628, double h = 808)
    {
        var vp = new PdfViewport { ViewSize = new SizeD(w, h), Mode = mode };
        vp.SetPages(Enumerable.Repeat(Letter(), pages).ToList());
        return vp;
    }

    private static void Close(double expected, double actual) => Assert.InRange(actual, expected - 0.01, expected + 0.01);

    private static void Close(RectD expected, RectD actual)
    {
        Close(expected.X, actual.X);
        Close(expected.Y, actual.Y);
        Close(expected.Width, actual.Width);
        Close(expected.Height, actual.Height);
    }

    [Fact]
    public void ContinuousModeFitsTheWidthAndStacksPages()
    {
        var vp = Make(3);
        Close(1, vp.Magnification);
        Assert.True(vp.FitsWindow);
        Close(new RectD(8, 8, 612, 792), vp.PageRect(0));
        Close(808, vp.PageRect(1).Y);
        Close(2408, vp.ContentSize.Height);
        Assert.Equal([0, 1, 2], vp.LaidOutPages);
        Assert.Equal([0], vp.VisiblePages);
    }

    [Fact]
    public void ShortDocumentsAreCentredVertically()
    {
        var vp = Make(1, h: 2000);
        Close(604, vp.PageRect(0).Y);
        Close(0, vp.MaxScrollY);
    }

    [Fact]
    public void SinglePageModeShowsOnePageFittedWhole()
    {
        var vp = Make(3, PdfDisplayMode.SinglePage, w: 1000);
        Close(1, vp.Magnification);
        Close(new RectD(194, 8, 612, 792), vp.PageRect(0));
        Assert.True(vp.PageRect(1).IsNull);
        Assert.Equal([0], vp.LaidOutPages);
    }

    [Fact]
    public void TwoPageModeShowsPairs()
    {
        var vp = Make(3, PdfDisplayMode.TwoUp, w: 1248);
        Close(1, vp.Magnification);
        Assert.Equal([0, 1], vp.LaidOutPages);
        Close(8, vp.PageRect(0).X);
        Close(628, vp.PageRect(1).X);
        vp.GoToPage(2);
        Assert.Equal([2], vp.LaidOutPages);
        Assert.Equal(2, vp.CurrentPage);
        vp.GoToPage(1);
        Assert.Equal([0, 1], vp.LaidOutPages);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void MappingFollowsRotationAndCrop(int rotation)
    {
        var info = new PdfPageInfo(new RectD(0, 0, 612, 792), new RectD(100, 100, 200, 300), rotation);
        var vp = new PdfViewport { ViewSize = new SizeD(1000, 1000), Mode = PdfDisplayMode.SinglePage };
        vp.SetPages([info]);
        vp.SetZoom(1);
        var page = vp.PageRect(0);
        Close(rotation % 180 == 0 ? 200 : 300, page.Width);
        // The crop box corners map to page corners, turned clockwise with the page.
        var bottomLeft = vp.ToView(0, new PointD(100, 100));
        var expected = rotation switch
        {
            0 => new PointD(page.MinX, page.MaxY),
            90 => new PointD(page.MinX, page.MinY),
            180 => new PointD(page.MaxX, page.MinY),
            _ => new PointD(page.MaxX, page.MaxY),
        };
        Close(expected.X, bottomLeft.X);
        Close(expected.Y, bottomLeft.Y);
        var p = new PointD(150, 220);
        var back = vp.ToPage(0, vp.ToView(0, p));
        Close(p.X, back.X);
        Close(p.Y, back.Y);
        var rect = new RectD(120, 130, 30, 40);
        Close(rect, vp.ToPage(0, vp.ToView(0, rect)));
    }

    [Fact]
    public void ZoomingKeepsThePointUnderTheAnchor()
    {
        var vp = Make(3);
        var anchor = new PointD(300, 400);
        var before = vp.ToPage(0, anchor);
        vp.SetZoom(2, anchor);
        var after = vp.ToPage(0, anchor);
        Close(before.X, after.X);
        Close(before.Y, after.Y);
        Assert.False(vp.FitsWindow);
    }

    [Fact]
    public void ZoomStepsAndStickyFit()
    {
        var vp = Make(2);
        vp.ZoomIn();
        Close(1.5, vp.Magnification);
        vp.ZoomOut();
        Close(1, vp.Magnification);
        vp.ZoomToFit();
        vp.ViewSize = new SizeD(322, 808);
        vp.Layout();
        Close(0.5, vp.Magnification);
        vp.ZoomToActualSize();
        vp.ViewSize = new SizeD(628, 808);
        vp.Layout();
        Close(1, vp.Magnification);
        vp.Magnify(1.001, new PointD(0, 0));
        vp.PinchEnded();
        Assert.True(vp.FitsWindow);
    }

    [Fact]
    public void CurrentPageFollowsScrolling()
    {
        var vp = Make(4);
        int changes = 0;
        vp.PageChanged += (_, _) => changes++;
        vp.ScrollTo(0, 1600);
        Assert.Equal(2, vp.CurrentPage);
        Assert.Equal(1, changes);
        Assert.Contains(2, vp.VisiblePages);
    }

    [Fact]
    public void GoToPageShowsItsTop()
    {
        var vp = Make(3);
        vp.GoToPage(1);
        Close(8, vp.PageRect(1).Y);
        Assert.Equal(1, vp.CurrentPage);
        // A last page that cannot reach the top is still the current page.
        vp.ViewSize = new SizeD(628, 1600);
        vp.Layout();
        vp.GoToPage(2);
        Assert.Equal(2, vp.CurrentPage);
    }

    [Fact]
    public void SinglePageModeTurnsPagesAtTheEdges()
    {
        var vp = Make(3, PdfDisplayMode.SinglePage);
        vp.Wheel(0, 60);
        Assert.Equal(1, vp.CurrentPage);
        vp.Wheel(0, -60);
        Assert.Equal(0, vp.CurrentPage);
        vp.Wheel(0, -60);
        Assert.Equal(0, vp.CurrentPage);
        vp.SetZoom(2);
        vp.ScrollTo(0, 0);
        vp.Wheel(0, 60);
        Assert.Equal(0, vp.CurrentPage); // scrolls within the page first
        Close(60, vp.ScrollY);
        vp.ScrollTo(0, vp.MaxScrollY);
        vp.Wheel(0, 60);
        Assert.Equal(1, vp.CurrentPage);
        Close(0, vp.ScrollY);
    }

    [Fact]
    public void PageKeysMoveByScreenOrPage()
    {
        var vp = Make(3);
        vp.PageDown();
        Assert.True(vp.ScrollY > 600);
        vp.PageUp();
        Close(0, vp.ScrollY);
        vp.Mode = PdfDisplayMode.SinglePage;
        vp.PageDown();
        Assert.Equal(1, vp.CurrentPage);
    }

    [Fact]
    public void ZoomToRectFillsTheViewWithATenPointMargin()
    {
        var vp = Make(2);
        vp.ZoomToRect(0, new RectD(100, 100, 100, 50));
        Close(6.08, vp.Magnification);
        var shown = vp.ToView(0, new RectD(100, 100, 100, 50));
        Assert.True(shown.MinX >= -1 && shown.MaxX <= vp.ViewSize.Width + 1);
        Assert.True(shown.MinY >= -1 && shown.MaxY <= vp.ViewSize.Height + 1);
    }

    [Fact]
    public void ScrollsRectsIntoView()
    {
        var vp = Make(3);
        vp.ScrollRectToVisible(2, new RectD(100, 100, 50, 20));
        var shown = vp.ToView(2, new RectD(100, 100, 50, 20));
        Assert.True(shown.MinY >= 0 && shown.MaxY <= vp.ViewSize.Height);
        var y = vp.ScrollY;
        vp.ScrollRectToVisible(2, new RectD(100, 110, 50, 20)); // already visible
        Close(y, vp.ScrollY);
    }

    [Fact]
    public void DestinationsGoToTheTopOfTheView()
    {
        var vp = Make(3);
        vp.GoTo(1, new PointD(0, 400));
        Close(8, vp.ToView(1, new PointD(0, 400)).Y);
        Assert.Equal(1, vp.CurrentPage);
    }

    [Fact]
    public void NearestPageCoversMargins()
    {
        var vp = Make(3);
        Assert.Equal(-1, vp.PageAt(new PointD(2, 2)));
        Assert.Equal(0, vp.NearestPage(new PointD(2, 2)));
        Assert.Equal(1, vp.NearestPage(new PointD(300, 815)));
    }
}
