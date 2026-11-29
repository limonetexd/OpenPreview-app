using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Text selection, Automatic Selection and the rectangular marquee (PDFContent.swift).</summary>
public class PdfSelectionTests
{
    private static PointD Start(RectD word) => new(word.MinX + 0.5, word.MidY);
    private static PointD End(RectD word) => new(word.MaxX - 0.5, word.MidY);

    private static void DragText(PdfKit kit, PointD a, PointD b, int fromPage = 0, int toPage = 0) =>
        kit.DragView(kit.V(a.X, a.Y, fromPage), kit.V(b.X, b.Y, toPage));

    [Fact]
    public void DraggingOverTextSelectsIt()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        DragText(kit, Start(kit.Find("world")), End(kit.Find("previews")));
        Assert.Equal("world of previews", kit.Editor.SelectedText);
        Assert.Null(kit.Editor.Marquee);
        var quads = kit.Editor.TextQuads(0);
        var quad = Assert.Single(quads);
        Assert.InRange(quad.Bounds.MinX, kit.Find("world").MinX - 1, kit.Find("world").MinX + 1);
        Assert.Empty(kit.Editor.TextQuads(1));
    }

    [Fact]
    public void SelectionRunsAcrossLinesAndPages()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        DragText(kit, Start(kit.Find("world")), End(kit.Find("line")));
        Assert.Equal("world of previews\nSecond line", kit.Editor.SelectedText);
        Assert.Equal(2, kit.Editor.TextQuads(0).Count);

        kit.Click(Start(kit.Find("Second")).X, Start(kit.Find("Second")).Y);
        var two = kit.Find("two", 1);
        kit.Viewport.ScrollTo(0, 0);
        var g = kit.Editor.PointerPressed(kit.V(Start(kit.Find("Second")).X, Start(kit.Find("Second")).Y), KeyModifiers.None, 1)!;
        kit.Viewport.ScrollTo(0, 300);
        g.Move(kit.V(End(two).X, End(two).Y, 1), KeyModifiers.None);
        g.End(kit.V(End(two).X, End(two).Y, 1), KeyModifiers.None);
        Assert.StartsWith("Second line here\nVisit", kit.Editor.SelectedText);
        Assert.EndsWith("\nPage two", kit.Editor.SelectedText);
        Assert.NotEmpty(kit.Editor.TextQuads(1));
    }

    [Fact]
    public void DoubleAndTripleClickSelectWordAndLine()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var world = kit.Find("world");
        kit.Click(world.MidX, world.MidY, clicks: 2);
        Assert.Equal("world", kit.Editor.SelectedText);
        kit.Click(world.MidX, world.MidY, clicks: 3);
        Assert.Equal("Hello world of previews", kit.Editor.SelectedText);
    }

    [Fact]
    public void DeselectAllClearsTextAndMarquee()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Editor.SelectAll();
        kit.Editor.DeselectAll();
        Assert.False(kit.Editor.HasTextSelection);
        Assert.False(kit.Editor.HasSelection);

        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 300, 200, 200);
        Assert.True(kit.Editor.HasSelection);
        kit.Editor.DeselectAll();
        Assert.Null(kit.Editor.Marquee);
    }

    [Fact]
    public void JumpToSelectionScrollsBackToIt()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Editor.JumpToSelection();
        Assert.Equal(1, kit.Host.Beeps);

        var world = kit.Find("world");
        kit.Click(world.MidX, world.MidY, clicks: 2);
        kit.Viewport.ScrollTo(0, kit.Viewport.MaxScrollY);
        kit.Editor.JumpToSelection();
        var shown = kit.Viewport.ToView(0, world);
        Assert.InRange(shown.MinY, 0, kit.Viewport.ViewSize.Height - shown.Height);
        Assert.Equal(1, kit.Host.Beeps);
    }

    [Fact]
    public void ShiftClickExtendsAndSelectAllTakesEverything()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var hello = kit.Find("Hello");
        var world = kit.Find("world");
        kit.Click(Start(hello).X, hello.MidY);
        Assert.Equal("", kit.Editor.SelectedText);
        kit.Click(End(world).X, world.MidY, mods: KeyModifiers.Shift);
        Assert.Equal("Hello world", kit.Editor.SelectedText);

        kit.Editor.SelectAll();
        Assert.StartsWith("Hello world of previews\n", kit.Editor.SelectedText);
        Assert.EndsWith("\nPage two text", kit.Editor.SelectedText);
        kit.Editor.Copy();
        Assert.Equal(kit.Editor.SelectedText, kit.Host.ClipboardText);
    }

    [Fact]
    public void ClickingElsewhereClearsTheSelection()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var world = kit.Find("world");
        kit.Click(world.MidX, world.MidY, clicks: 2);
        kit.Click(400, 300);
        Assert.Equal("", kit.Editor.SelectedText);
    }

    [Fact]
    public void AutomaticSelectionMakesAMarqueeAwayFromText()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Drag(300, 300, 400, 400);
        var (page, rect) = kit.Editor.Marquee!.Value;
        Assert.Equal(0, page);
        Assert.Equal(new RectD(300, 300, 100, 100), rect, new RectComparer());
        Assert.Equal("", kit.Editor.SelectedText);
    }

    [Fact]
    public void ShiftMakesTheMarqueeSquare()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 100, 300, 150, KeyModifiers.Shift);
        Assert.Equal(new RectD(100, 100, 200, 200), kit.Editor.Marquee!.Value.Rect, new RectComparer());
    }

    [Fact]
    public void MarqueeResizesByHandleAndMovesInside()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 100, 300, 250);
        kit.Drag(300, 250, 350, 300); // top-right handle
        Assert.Equal(new RectD(100, 100, 250, 200), kit.Editor.Marquee!.Value.Rect, new RectComparer());
        kit.Drag(225, 100, 225, 80);  // bottom edge handle
        Assert.Equal(new RectD(100, 80, 250, 220), kit.Editor.Marquee!.Value.Rect, new RectComparer());
        kit.Drag(200, 200, 600, 200); // inside: moved and kept on the page
        Assert.Equal(new RectD(362, 80, 250, 220), kit.Editor.Marquee!.Value.Rect, new RectComparer());
    }

    [Fact]
    public void ArrowsMoveTheMarqueeAndEscapeRemovesIt()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 100, 200, 200);
        Assert.True(kit.Editor.KeyDown(EditorKey.Right, KeyModifiers.None));
        Assert.True(kit.Editor.KeyDown(EditorKey.Up, KeyModifiers.Shift));
        Assert.Equal(new RectD(101, 110, 100, 100), kit.Editor.Marquee!.Value.Rect, new RectComparer());
        Assert.True(kit.Editor.KeyDown(EditorKey.Escape, KeyModifiers.None));
        Assert.Null(kit.Editor.Marquee);
    }

    [Fact]
    public void ToolChangesAndTinyDragsDropTheMarquee()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 100, 101, 101);
        Assert.Null(kit.Editor.Marquee);
        kit.Drag(100, 100, 200, 200);
        kit.Tools.Tool = Tool.TextSelection;
        Assert.Null(kit.Editor.Marquee);
    }

    [Fact]
    public void CopyingAMarqueePutsItsPictureOnTheClipboard()
    {
        using var kit = new PdfKit(TestPages.Red());
        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 100, 200, 150);
        kit.Editor.Copy();
        var image = kit.Host.ClipboardImage!;
        Assert.Equal((200, 100), (image.Width, image.Height)); // rendered at 2 pixels per point
        Assert.Equal(255, image.Pixels[0]);
        Assert.Equal(0, image.Pixels[1]);
    }

    [Fact]
    public void ZoomToSelectionUsesTheMarqueeThenText()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Editor.ZoomToSelection();
        Assert.Equal(1, kit.Host.Beeps);
        kit.Drag(300, 300, 400, 350);
        kit.Editor.ZoomToSelection();
        Assert.InRange(kit.Viewport.Magnification, 6.0, 6.1);
    }

    [Fact]
    public void CursorsFollowTheContent()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var world = kit.Find("world");
        Assert.Equal(PdfCursor.IBeam, kit.Editor.CursorAt(kit.V(world.MidX, world.MidY)));
        Assert.Equal(PdfCursor.Arrow, kit.Editor.CursorAt(kit.V(400, 300)));
        kit.Tools.Tool = Tool.RectangularSelection;
        Assert.Equal(PdfCursor.Crosshair, kit.Editor.CursorAt(kit.V(400, 300)));
        kit.Drag(300, 300, 400, 400);
        Assert.Equal(PdfCursor.OpenHand, kit.Editor.CursorAt(kit.V(350, 350)));
        Assert.Equal(PdfCursor.ResizeLeftRight, kit.Editor.CursorAt(kit.V(400, 350)));
        Assert.Equal(PdfCursor.ResizeUpDown, kit.Editor.CursorAt(kit.V(350, 400)));
        Assert.Equal(PdfCursor.ResizeDiagonalUp, kit.Editor.CursorAt(kit.V(400, 400)));
        Assert.Equal(PdfCursor.ResizeDiagonalDown, kit.Editor.CursorAt(kit.V(300, 400)));
    }

    private sealed class RectComparer : IEqualityComparer<RectD>
    {
        public bool Equals(RectD a, RectD b) => Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01
            && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

        public int GetHashCode(RectD r) => 0;
    }
}

internal static class TestPages
{
    /// <summary>A page with a red square at (50, 50, 300 × 300).</summary>
    public static byte[] Red() => OpenPreview.Pdf.Tests.TestPdf.Build(
        OpenPreview.Pdf.Tests.TestPdf.Fill(new RGBAColor(1, 0, 0), new RectD(50, 50, 300, 300)));
}
