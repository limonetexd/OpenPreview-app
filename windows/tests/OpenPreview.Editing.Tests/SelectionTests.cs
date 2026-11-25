using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>Selection behaviour of ImageCanvasView (ImageContent.swift) and reference/compare/image-canvas.md.</summary>
public class SelectionTests
{
    [Fact]
    public void RectangularDragIsPixelAlignedFloorXPlusHalf()
    {
        var k = new EditorKit();
        k.Drag(10.4, 10.6, 40.6, 30.2);
        // pixelAlignedImagePoint: floor(x + 0.5) -> (10, 11) to (41, 30).
        Assert.Equal(new RectD(10, 11, 31, 19), k.SelectionRect);
        Assert.IsType<ImageSelection.Rectangle>(k.Editor.Selection);
        Assert.True(k.Host.SelectionChanges > 0);
    }

    [Fact]
    public void SelectionIsClampedToTheImage()
    {
        var k = new EditorKit();
        k.Drag(10, 11, 150, -20);
        Assert.Equal(new RectD(10, 0, 90, 11), k.SelectionRect);
    }

    [Fact]
    public void ShiftDragMakesASquareFromTheMinimumCorner()
    {
        var k = new EditorKit();
        k.Drag(10, 10, 40, 20, KeyModifiers.Shift);
        Assert.Equal(new RectD(10, 10, 30, 30), k.SelectionRect);
    }

    [Fact]
    public void EllipticalToolMakesAnEllipse()
    {
        var k = new EditorKit();
        k.Tools.Tool = Tool.EllipticalSelection;
        k.Drag(10, 10, 50, 30);
        var e = Assert.IsType<ImageSelection.Ellipse>(k.Editor.Selection);
        Assert.Equal(new RectD(10, 10, 40, 20), e.Rect);
    }

    [Fact]
    public void ClickOutsideTheSelectionClearsIt()
    {
        var k = new EditorKit();
        k.Drag(10, 10, 30, 30);
        k.Click(80, 70);
        Assert.Null(k.Editor.Selection);
    }

    [Fact]
    public void DimensionLabelShowsWhileDraggingThenDisappears()
    {
        var k = new EditorKit();
        var g = k.Editor.PointerPressed(new PointD(10, 10), KeyModifiers.None, 1, default)!;
        g.Move(new PointD(40, 30), KeyModifiers.None, default);
        Assert.Equal("30 x 20", k.Editor.DimensionLabel?.Text);
        Assert.Equal(new PointD(40, 30), k.Editor.DimensionLabel?.At);
        g.End(new PointD(40, 30), KeyModifiers.None);
        Assert.Null(k.Editor.DimensionLabel);
    }

    [Fact]
    public void CornerHandleResizesTheSelection()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 40, 30));
        k.Drag(50, 40, 60.3, 45.6);   // handle 3 = top-right
        Assert.Equal(new RectD(10, 10, 50, 36), k.SelectionRect);
    }

    [Fact]
    public void ShiftCornerHandleKeepsASquareAgainstTheOppositeCorner()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 40, 30));
        k.Drag(50, 40, 60, 46, KeyModifiers.Shift);
        Assert.Equal(new RectD(10, 10, 50, 50), k.SelectionRect);
    }

    [Fact]
    public void EdgeHandleMovesOneSide()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Ellipse(new RectD(10, 10, 40, 30));
        k.Drag(50, 25, 70, 60);   // handle 5 = right edge midpoint
        var e = Assert.IsType<ImageSelection.Ellipse>(k.Editor.Selection);
        Assert.Equal(new RectD(10, 10, 60, 30), e.Rect);
    }

    [Fact]
    public void DragInsideMovesTheSelectionByWholePixels()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 20, 20));
        k.Drag(15, 15, 20.6, 13.2);
        Assert.Equal(new RectD(16, 8, 20, 20), k.SelectionRect);
    }

    [Fact]
    public void MoveRoundsHalfPixelsAwayFromZero()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 20, 20));
        k.Drag(15, 15, 17.5, 12.5);
        Assert.Equal(new RectD(13, 7, 20, 20), k.SelectionRect);
    }

    [Fact]
    public void MovedSelectionStaysInsideTheImage()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 20, 20));
        k.Drag(15, 15, 500, 500);
        Assert.Equal(new RectD(80, 60, 20, 20), k.SelectionRect);
    }

    [Fact]
    public void MovingAMaskShiftsItsPixels()
    {
        var k = new EditorKit(20, 20);
        var mask = SelectionMask.FromRect(new RectD(2, 2, 4, 4), 20, 20, elliptical: false);
        k.Editor.Selection = new ImageSelection.Mask(mask);
        k.Tools.Tool = Tool.Lasso;
        k.Drag(3, 3, 6, 5);
        Assert.Equal(new RectD(5, 4, 4, 4), k.Editor.Selection!.Bounds);
    }

    [Fact]
    public void ArrowKeysNudgeTheSelectionOneOrTenPixels()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 20, 20));
        Assert.True(k.Editor.KeyDown(EditorKey.Right, KeyModifiers.None));
        Assert.Equal(new RectD(11, 10, 20, 20), k.SelectionRect);
        Assert.True(k.Editor.KeyDown(EditorKey.Up, KeyModifiers.Shift));
        Assert.Equal(new RectD(11, 20, 20, 20), k.SelectionRect);
        for (int i = 0; i < 5; i++) k.Editor.KeyDown(EditorKey.Down, KeyModifiers.Shift);
        Assert.Equal(new RectD(11, 0, 20, 20), k.SelectionRect);
        Assert.Empty(k.Host.Scrolls);
    }

    [Fact]
    public void ArrowKeysScrollTenPointsWithoutASelection()
    {
        var k = new EditorKit();
        k.Editor.KeyDown(EditorKey.Right, KeyModifiers.None);
        k.Editor.KeyDown(EditorKey.Up, KeyModifiers.Shift);
        Assert.Equal([(10.0, 0.0), (0.0, 10.0)], k.Host.Scrolls);
    }

    [Fact]
    public void EscapeClearsSelection()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 20, 20));
        Assert.True(k.Editor.KeyDown(EditorKey.Escape, KeyModifiers.None));
        Assert.Null(k.Editor.Selection);
    }

    [Fact]
    public void InvertSelectionMakesAMaskOfTheRest()
    {
        var k = new EditorKit(20, 20);
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(0, 0, 10, 10));
        k.Editor.InvertSelection();
        var m = Assert.IsType<ImageSelection.Mask>(k.Editor.Selection);
        Assert.Equal(300, m.Value.Count);
        Assert.Equal(new RectD(0, 0, 20, 20), m.Value.Bounds);
    }

    [Fact]
    public void InvertWithoutSelectionBeeps()
    {
        var k = new EditorKit();
        k.Editor.InvertSelection();
        Assert.Equal(1, k.Host.Beeps);
    }

    [Fact]
    public void SelectAllSwitchesToASelectionTool()
    {
        var k = new EditorKit();
        k.Tools.Tool = Tool.Sketch;
        k.Editor.SelectAll();
        Assert.Equal(Tool.RectangularSelection, k.Tools.Tool);
        Assert.Equal(new RectD(0, 0, 100, 80), k.SelectionRect);

        k.Tools.Tool = Tool.EllipticalSelection;
        k.Editor.SelectAll();
        Assert.Equal(Tool.EllipticalSelection, k.Tools.Tool);
        Assert.IsType<ImageSelection.Rectangle>(k.Editor.Selection);
    }

    [Fact]
    public void DeleteClearsSelectedPixelsWithUndo()
    {
        var k = new EditorKit(20, 20);
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(5, 5, 5, 5));
        Assert.True(k.Editor.KeyDown(EditorKey.Delete, KeyModifiers.None));
        Assert.Null(k.Editor.Selection);
        Assert.Equal("Delete", k.Document.UndoManager.UndoActionName);
        Assert.Equal(0, TestImages.Pixel(k.Frame.Base, 6, 6)[3]);
        Assert.Equal(255, TestImages.Pixel(k.Frame.Base, 1, 1)[3]);
        k.Document.Undo();
        Assert.Equal(255, TestImages.Pixel(k.Frame.Base, 6, 6)[3]);
    }

    [Fact]
    public void DeleteWithNothingSelectedBeeps()
    {
        var k = new EditorKit();
        k.Editor.DeleteSelection();
        Assert.Equal(1, k.Host.Beeps);
        Assert.False(k.Document.UndoManager.CanUndo);
    }

    [Fact]
    public void CropUsesTheSelectionAndClearsIt()
    {
        var k = new EditorKit();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 30, 20));
        k.Editor.CropToSelection();
        Assert.Equal(new SizeD(30, 20), k.Frame.PixelSize);
        Assert.Null(k.Editor.Selection);
        Assert.Equal("Crop", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void CropWithoutSelectionBeeps()
    {
        var k = new EditorKit();
        k.Editor.CropToSelection();
        Assert.Equal(1, k.Host.Beeps);
    }

    [Fact]
    public void CopyReturnsTheRenderedSelection()
    {
        var k = new EditorKit(40, 40);
        k.Document.Edit("Add Rectangle", f =>
        {
            f.Markup.Add(new MarkupShape(MarkupKind.Rectangle, new RectD(0, 0, 40, 40)) { FillColor = RGBAColor.Black, LineWidth = 0 });
            return true;
        });
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 20, 10));
        var img = k.Editor.CopyImage()!;
        Assert.Equal(20, img.Width);
        Assert.Equal(10, img.Height);
        Assert.Equal([0, 0, 0, 255], TestImages.Pixel(img, 5, 5));
    }

    [Fact]
    public void CutCopiesThenDeletes()
    {
        var k = new EditorKit(20, 20);
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(0, 0, 10, 10));
        var img = k.Editor.Cut();
        Assert.Equal(10, img!.Width);
        Assert.Equal(0, TestImages.Pixel(k.Frame.Base, 2, 2)[3]);
    }

    [Fact]
    public void RotateClearsSelectionAndNamesTheUndo()
    {
        var k = new EditorKit(30, 20);
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(0, 0, 10, 10));
        k.Editor.RotateLeft();
        Assert.Null(k.Editor.Selection);
        Assert.Equal(new SizeD(20, 30), k.Frame.PixelSize);
        Assert.Equal("Rotate Left", k.Document.UndoManager.UndoActionName);
        k.Editor.FlipVertical();
        Assert.Equal("Flip Vertical", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void ZoomToSelectionNeedsASelection()
    {
        var k = new EditorKit();
        Assert.False(k.Editor.CanUseSelection);
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(1, 1, 5, 5));
        Assert.True(k.Editor.CanUseSelection);
        Assert.True(k.Editor.CanDelete);
    }

    [Fact]
    public void CursorsFollowHandlesAndSelectionBody()
    {
        var k = new EditorKit();
        Assert.Equal(CursorKind.Crosshair, k.Editor.CursorAt(new PointD(5, 5)));
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(10, 10, 40, 30));
        Assert.Equal(CursorKind.ResizeLeftRight, k.Editor.CursorAt(new PointD(10, 25)));
        Assert.Equal(CursorKind.ResizeUpDown, k.Editor.CursorAt(new PointD(30, 40)));
        Assert.Equal(CursorKind.Crosshair, k.Editor.CursorAt(new PointD(50, 40)));
        Assert.Equal(CursorKind.OpenHand, k.Editor.CursorAt(new PointD(30, 20)));
        k.Tools.Tool = Tool.Shape(MarkupKind.Arrow);
        k.Editor.Selection = null;
        Assert.Equal(CursorKind.Crosshair, k.Editor.CursorAt(new PointD(30, 20)));
        k.Tools.Tool = Tool.TextSelection;
        Assert.Equal(CursorKind.Arrow, k.Editor.CursorAt(new PointD(30, 20)));
    }
}
