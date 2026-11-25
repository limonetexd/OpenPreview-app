using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Markup creation and editing on images (ImageCanvasView in ImageContent.swift).</summary>
public class MarkupEditingTests
{
    private static MarkupShape Only(EditorKit k) => Assert.Single(k.Frame.Markup);

    [Fact]
    public void DraggingAShapeToolAddsAStyledShape()
    {
        var k = new EditorKit(200, 160, pixelsPerPoint: 2);
        k.Tools.Tool = Tool.Shape(MarkupKind.Rectangle);
        k.Drag(10, 10, 50, 40);
        var s = Only(k);
        Assert.Equal(MarkupKind.Rectangle, s.Kind);
        Assert.Equal(new RectD(10, 10, 40, 30), s.Bounds);
        Assert.Equal(ToolState.SystemRed, s.StrokeColor);
        Assert.Equal(6, s.LineWidth);       // 3 pt at 2 pixels per point
        Assert.Equal(48, s.FontSize);
        Assert.Equal(s.Id, k.Editor.SelectedShape);
        Assert.Equal("Add Rectangle", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void ShiftDragMakesASquareShape()
    {
        var k = new EditorKit();
        k.Tools.Tool = Tool.Shape(MarkupKind.Oval);
        k.Drag(10, 10, 40, 20, KeyModifiers.Shift);
        Assert.Equal(new RectD(10, 10, 30, 30), Only(k).Bounds);
    }

    [Fact]
    public void ClickWithoutDragDropsADefaultSizedShape()
    {
        var k = new EditorKit(400, 300, pixelsPerPoint: 0.5);
        k.Tools.Tool = Tool.Shape(MarkupKind.Star);
        k.Click(100, 100);
        Assert.Equal(new RectD(70, 70, 60, 60), Only(k).Bounds);   // 120 pt
        Assert.Equal("Add Star", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void TinyDragCountsAsAClick()
    {
        // The threshold is on the shape's frame, which includes the line width (3 pt would already exceed it).
        var k = new EditorKit(300, 300);
        k.Tools.LineWidth = 0.5;
        k.Tools.Tool = Tool.Shape(MarkupKind.Rectangle);
        k.Drag(100, 100, 101, 102);
        Assert.Equal(new RectD(41, 42, 120, 120), Only(k).Bounds);   // centred on the release point
    }

    [Fact]
    public void SmallDragWithAThickLineKeepsTheDraggedSize()
    {
        var k = new EditorKit(300, 300);
        k.Tools.Tool = Tool.Shape(MarkupKind.Rectangle);
        k.Drag(100, 100, 101, 102);
        Assert.Equal(new RectD(100, 100, 1, 2), Only(k).Bounds);
    }

    [Fact]
    public void TextShapeGetsPlaceholderRedTextAndAnEditor()
    {
        var k = new EditorKit(400, 300);
        k.Tools.TextColor = RGBAColor.Black;
        k.Tools.Tool = Tool.Shape(MarkupKind.Text);
        k.Click(100, 100);
        var s = Only(k);
        Assert.Equal(new RectD(40, 80, 120, 40), s.Bounds);       // height is a third of the side
        Assert.Equal("Text", s.Text);
        Assert.Equal(ToolState.SystemRed, s.TextColor);           // black text becomes red for Text boxes
        Assert.Equal(s.Id, k.Host.EditorShape?.Id);
        Assert.Equal(new RectD(43, 83, 114, 34), k.Host.EditorFrame);
        Assert.Equal(s.Id, k.Editor.EditingShape);
    }

    [Fact]
    public void SpeechBubbleKeepsBlackTextAndInsetsTheEditor()
    {
        var k = new EditorKit(400, 300);
        k.Tools.TextColor = RGBAColor.Black;
        k.Tools.Tool = Tool.Shape(MarkupKind.SpeechBubble);
        k.Drag(100, 100, 200, 150);
        var s = Only(k);
        Assert.Equal(RGBAColor.Black, s.TextColor);
        var b = s.Bounds;
        var expected = b.Inset(b.Width * 0.1, b.Height * 0.12).Offset(0, b.Height * 0.08);
        Assert.Equal(expected, k.Host.EditorFrame);
    }

    [Fact]
    public void EditedTextIsCommittedWithTextUndo()
    {
        var k = new EditorKit(400, 300);
        k.Tools.Tool = Tool.Shape(MarkupKind.Text);
        k.Click(100, 100);
        k.Host.EditorText = "Hello";
        k.Editor.EndTextEditing();
        Assert.Equal("Hello", Only(k).Text);
        Assert.Equal("Text", k.Document.UndoManager.UndoActionName);
        Assert.Null(k.Editor.EditingShape);
        Assert.Null(k.Host.EditorShape);
    }

    [Fact]
    public void UnchangedTextAddsNoUndoStep()
    {
        var k = new EditorKit(400, 300);
        k.Tools.Tool = Tool.Shape(MarkupKind.Text);
        k.Click(100, 100);
        k.Editor.EndTextEditing();
        Assert.Equal("Add Text", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void DoubleClickOnATextShapeEditsIt()
    {
        var k = new EditorKit(400, 300);
        var shape = new MarkupShape(MarkupKind.Text, new RectD(50, 50, 100, 30)) { Text = "Old" };
        k.Document.Edit("Add Text", f => { f.Markup.Add(shape); return true; });
        k.Click(60, 60, clickCount: 2);
        Assert.Equal(shape.Id, k.Host.EditorShape?.Id);
        Assert.Equal("Old", k.Host.EditorText);
    }

    [Fact]
    public void LinearShapesUseEndPoints()
    {
        var k = new EditorKit(400, 300);
        k.Tools.Tool = Tool.Shape(MarkupKind.Arrow);
        k.Drag(10, 10, 60, 30);
        var s = Only(k);
        Assert.Equal(new PointD(10, 10), s.Start);
        Assert.Equal(new PointD(60, 30), s.End);
        Assert.Equal(new RectD(10, 10, 50, 20), s.Bounds);
    }

    [Fact]
    public void ClickWithALineToolDropsAHorizontalLine()
    {
        var k = new EditorKit(400, 300);
        k.Tools.Tool = Tool.Shape(MarkupKind.Line);
        k.Click(200, 100);
        var s = Only(k);
        Assert.Equal(new PointD(140, 100), s.Start);
        Assert.Equal(new PointD(260, 100), s.End);
    }

    [Fact]
    public void MaskShapesHaveNoFill()
    {
        var k = new EditorKit();
        k.Tools.FillColor = RGBAColor.White;
        k.Tools.Tool = Tool.Shape(MarkupKind.Mask);
        k.Drag(10, 10, 50, 40);
        Assert.Equal(RGBAColor.Clear, Only(k).FillColor);
    }

    [Fact]
    public void SketchAddsOneStrokeWithoutSelectingIt()
    {
        var k = new EditorKit();
        k.Tools.Tool = Tool.Sketch;
        k.Path(new PointD(10, 10), new PointD(20, 15), new PointD(30, 30));
        var s = Only(k);
        Assert.Equal(MarkupKind.Sketch, s.Kind);
        Assert.Equal([new PointD(10, 10), new PointD(20, 15), new PointD(30, 30)], s.Strokes[0]);
        Assert.Null(k.Editor.SelectedShape);
        Assert.Equal("Add Sketch", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void SignatureIsPlacedTwoHundredPointsWide()
    {
        var k = new EditorKit(400, 300);
        k.Signatures.Add(new Signature([[new PointD(0, 0), new PointD(1, 0.25)]]));
        k.Tools.Tool = Tool.Signature(0);
        k.Click(200, 150);
        var s = Only(k);
        Assert.Equal(MarkupKind.Sketch, s.Kind);
        Assert.Equal(new PointD(100, 125), s.Strokes[0][0]);
        Assert.Equal(new PointD(300, 175), s.Strokes[0][1]);
        Assert.Equal(RGBAColor.Black, s.StrokeColor);
        Assert.Equal(1.5, s.LineWidth);
        Assert.Equal(s.Id, k.Editor.SelectedShape);
        Assert.Equal("Add Signature", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void NoteAndHighlightToolsBeepOnImages()
    {
        var k = new EditorKit();
        k.Tools.Tool = Tool.Note;
        k.Click(10, 10);
        Assert.Equal(1, k.Host.Beeps);
        Assert.Empty(k.Frame.Markup);
    }

    private static (EditorKit Kit, MarkupShape A, MarkupShape B) TwoShapes()
    {
        var k = new EditorKit(200, 200);
        var a = new MarkupShape(MarkupKind.Rectangle, new RectD(10, 10, 40, 30));
        var b = new MarkupShape(MarkupKind.Oval, new RectD(30, 20, 40, 30));
        k.Document.Edit("Add", f => { f.Markup.Add(a); f.Markup.Add(b); return true; });
        return (k, a, b);
    }

    [Fact]
    public void ClickSelectsTheTopmostShapeAndDropsThePixelSelection()
    {
        var (k, _, b) = TwoShapes();
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(100, 100, 10, 10));
        k.Click(35, 25);
        Assert.Equal(b.Id, k.Editor.SelectedShape);
        Assert.Null(k.Editor.Selection);
        Assert.Equal("Add", k.Document.UndoManager.UndoActionName);   // a click is not a move
    }

    [Fact]
    public void DraggingAShapeMovesIt()
    {
        var (k, a, _) = TwoShapes();
        k.Drag(12, 12, 22, 7);
        var moved = k.Frame.Markup.Single(s => s.Id == a.Id);
        Assert.Equal(new RectD(20, 5, 40, 30), moved.Bounds);
        Assert.Equal("Move", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void DraggingAHandleResizesFromTheOppositeCorner()
    {
        var (k, a, _) = TwoShapes();
        k.Editor.SelectedShape = a.Id;
        k.Drag(50, 40, 70, 60);   // handle 3 = top-right
        var s = k.Frame.Markup.Single(x => x.Id == a.Id);
        Assert.Equal(new RectD(10, 10, 60, 50), s.Bounds);
        Assert.Equal("Resize", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void DraggingALineHandleMovesThatEnd()
    {
        var k = new EditorKit(200, 200);
        var line = MarkupShape.Linear(MarkupKind.Line, new PointD(10, 10), new PointD(60, 10));
        k.Document.Edit("Add Line", f => { f.Markup.Add(line); return true; });
        k.Editor.SelectedShape = line.Id;
        k.Drag(60, 10, 80, 40);
        var s = Assert.Single(k.Frame.Markup);
        Assert.Equal(new PointD(10, 10), s.Start);
        Assert.Equal(new PointD(80, 40), s.End);
    }

    [Fact]
    public void ArrowKeysNudgeTheSelectedShapeInPoints()
    {
        var (k, a, _) = TwoShapes();
        k.Host.PixelsPerPoint = 2;
        k.Editor.SelectedShape = a.Id;
        k.Editor.KeyDown(EditorKey.Left, KeyModifiers.None);
        Assert.Equal(new RectD(8, 10, 40, 30), k.Frame.Markup.Single(s => s.Id == a.Id).Bounds);
        k.Editor.KeyDown(EditorKey.Up, KeyModifiers.Shift);
        Assert.Equal(new RectD(8, 30, 40, 30), k.Frame.Markup.Single(s => s.Id == a.Id).Bounds);
        Assert.Equal("Nudge", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void DeleteRemovesTheSelectedShape()
    {
        var (k, a, b) = TwoShapes();
        k.Editor.SelectedShape = a.Id;
        k.Editor.KeyDown(EditorKey.Backspace, KeyModifiers.None);
        Assert.Equal(b.Id, Assert.Single(k.Frame.Markup).Id);
        Assert.Null(k.Editor.SelectedShape);
        Assert.Equal("Delete", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void SelectingAShapeShowsItsStyleWithoutRestyling()
    {
        var k = new EditorKit(200, 200, pixelsPerPoint: 2);
        var s = new MarkupShape(MarkupKind.Rectangle, new RectD(10, 10, 40, 30)) { LineWidth = 8, StrokeColor = RGBAColor.Black, FontSize = 36 };
        k.Document.Edit("Add", f => { f.Markup.Add(s); return true; });
        var changes = new List<ToolChange>();
        k.Tools.Changed += changes.Add;
        k.Editor.SelectedShape = s.Id;
        Assert.Equal(4, k.Tools.LineWidth);
        Assert.Equal(18, k.Tools.FontSize);
        Assert.Equal(RGBAColor.Black, k.Tools.StrokeColor);
        Assert.Equal([ToolChange.Sync], changes);
        Assert.Equal("Add", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void StyleChangesRestyleTheSelectedShape()
    {
        var (k, a, _) = TwoShapes();
        k.Editor.SelectedShape = a.Id;
        k.Tools.StrokeColor = new RGBAColor(0, 0, 1);
        k.Editor.StyleChanged();
        var s = k.Frame.Markup.Single(x => x.Id == a.Id);
        Assert.Equal(new RGBAColor(0, 0, 1), s.StrokeColor);
        Assert.Equal("Change of Annotation Properties", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void StyleChangeWithoutDifferenceAddsNoUndo()
    {
        var (k, a, _) = TwoShapes();
        k.Editor.SelectedShape = a.Id;
        k.Editor.StyleChanged();   // tools were synced from the shape: nothing differs
        Assert.Equal("Add", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void PasteCentresTheImageInTheVisibleAreaAndScalesItDown()
    {
        var k = new EditorKit(100, 80);
        k.Host.VisibleImageRect = new RectD(-50, 0, 200, 80);   // wider than the image: clipped to it
        k.Editor.Selection = new ImageSelection.Rectangle(new RectD(1, 1, 5, 5));
        var picture = new RGBABuffer(200, 100);
        k.Editor.PasteImage(picture, [1, 2, 3]);
        var s = Only(k);
        Assert.Equal(new RectD(0, 15, 100, 50), s.Bounds);
        Assert.Equal(MarkupKind.Rectangle, s.Kind);
        Assert.Equal(0, s.LineWidth);
        Assert.Equal([1, 2, 3], s.ImageData);
        Assert.Equal(s.Id, k.Editor.SelectedShape);
        Assert.Null(k.Editor.Selection);
        Assert.Equal("Paste Image", k.Document.UndoManager.UndoActionName);
    }

    [Fact]
    public void SmallPastedPicturesKeepTheirSize()
    {
        var k = new EditorKit(100, 80);
        k.Editor.PasteImage(new RGBABuffer(11, 7), [9]);
        Assert.Equal(new RectD(45, 37, 11, 7), Only(k).Bounds);   // (50 - 5.5, 40 - 3.5) rounded
    }

    [Fact]
    public void UndoingAShapeDropsItsSelection()
    {
        var k = new EditorKit();
        k.Tools.Tool = Tool.Shape(MarkupKind.Rectangle);
        k.Drag(10, 10, 50, 40);
        Assert.NotNull(k.Editor.SelectedShape);
        k.Document.Undo();
        k.Editor.FrameChanged();
        Assert.Null(k.Editor.SelectedShape);
    }

    [Fact]
    public void ToolChangeClosesTheTextEditor()
    {
        var k = new EditorKit(400, 300);
        k.Tools.Tool = Tool.Shape(MarkupKind.Text);
        k.Click(100, 100);
        k.Host.EditorText = "Typed";
        k.Tools.Tool = Tool.RectangularSelection;
        k.Editor.ToolChanged();
        Assert.Null(k.Host.EditorShape);
        Assert.Equal("Typed", Only(k).Text);
    }

    [Fact]
    public void LoupeLevelStaysInPreviewsRange()
    {
        var k = new EditorKit();
        Assert.Equal(3.0, k.Editor.LoupeMagnification);
        k.Editor.ToggleMagnifier();
        Assert.True(k.Editor.MagnifierOn);
        k.Editor.MagnifyLoupe(10);
        Assert.Equal(7.5, k.Editor.LoupeMagnification);
        k.Editor.MagnifyLoupe(-0.99);
        Assert.Equal(1.5, k.Editor.LoupeMagnification);
    }

    [Fact]
    public void EyedropperTakesTheNextClick()
    {
        var k = new EditorKit();
        PointD? sampled = null;
        k.Editor.EyedropperHandler = p => sampled = p;
        Assert.Equal(CursorKind.Crosshair, k.Editor.CursorAt(new PointD(1, 1)));
        k.Click(12, 34);
        Assert.Equal(new PointD(12, 34), sampled);
        Assert.Null(k.Editor.EyedropperHandler);
        Assert.Null(k.Editor.Selection);
    }
}
