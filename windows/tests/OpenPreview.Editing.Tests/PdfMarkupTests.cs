using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Markup tools, annotation selection, snapping, clipboard and style (MarkupPDFView in PDFContent.swift).</summary>
public class PdfMarkupTests
{
    private static readonly RGBAColor Underlined = new(236 / 255.0, 40 / 255.0, 20 / 255.0);

    private static PointD Start(RectD word) => new(word.MinX + 0.5, word.MidY);
    private static PointD End(RectD word) => new(word.MaxX - 0.5, word.MidY);

    private static void Close(RectD expected, RectD actual, double tolerance = 0.05)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Width, expected.Width - tolerance, expected.Width + tolerance);
        Assert.InRange(actual.Height, expected.Height - tolerance, expected.Height + tolerance);
    }

    private static void Close(RGBAColor expected, RGBAColor? actual)
    {
        Assert.NotNull(actual);
        Assert.InRange(actual!.Value.R, expected.R - 0.01, expected.R + 0.01);
        Assert.InRange(actual.Value.G, expected.G - 0.01, expected.G + 0.01);
        Assert.InRange(actual.Value.B, expected.B - 0.01, expected.B + 0.01);
    }

    private static PdfKit Shapes(MarkupKind kind)
    {
        var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.Shape(kind);
        return kit;
    }

    [Fact]
    public void HighlightingADragMarksEveryLineAsOneStep()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Tools.Tool = Tool.Highlight(PdfMarkupStyle.Highlight);
        var a = kit.Find("world");
        var b = kit.Find("line");
        kit.DragView(kit.V(Start(a).X, a.MidY), kit.V(End(b).X, b.MidY));
        var marks = kit.Annotations();
        Assert.Equal([PdfAnnotationType.Highlight, PdfAnnotationType.Highlight], marks.Select(m => m.Type));
        Assert.Equal(["world of previews", "Second line"], marks.Select(m => m.Contents));
        Close(ToolState.SystemYellow, marks[0].Color);
        Assert.InRange(marks[0].Quads.Single().Bounds.MinX, a.MinX - 1, a.MinX + 1);
        Assert.Equal("", kit.Editor.SelectedText);
        Assert.Equal("Highlight", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Assert.Empty(kit.Annotations());
        kit.Document.UndoManager.Redo();
        Assert.Equal(2, kit.Annotations().Count);
    }

    [Theory]
    [InlineData(PdfMarkupStyle.Underline, PdfAnnotationType.Underline, "Underline")]
    [InlineData(PdfMarkupStyle.StrikeOut, PdfAnnotationType.StrikeOut, "Strike Through")]
    public void UnderlineAndStrikeThroughAreRed(PdfMarkupStyle style, PdfAnnotationType type, string name)
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Tools.Tool = Tool.Highlight(style);
        var a = kit.Find("world");
        kit.DragView(kit.V(Start(a).X, a.MidY), kit.V(End(a).X, a.MidY));
        var mark = Assert.Single(kit.Annotations());
        Assert.Equal(type, mark.Type);
        Close(Underlined, mark.Color);
        Assert.Equal(name, kit.UndoName);
    }

    [Fact]
    public void DraggingAShapeToolCreatesAndSelectsIt()
    {
        using var kit = Shapes(MarkupKind.Rectangle);
        kit.Drag(100, 100, 200, 160);
        var square = Assert.Single(kit.Annotations());
        Assert.Equal(PdfAnnotationType.Square, square.Type);
        Close(new RectD(100, 100, 100, 60), square.Bounds);
        Close(ToolState.SystemRed, square.Color);
        Assert.Equal(3, square.BorderWidth);
        Assert.Null(square.InteriorColor);
        Assert.Null(square.Author);
        Assert.Equal(square.Id, kit.Editor.Selected!.Value.Annotation.Id);
        Assert.Equal("Add Rectangle", kit.UndoName);
        Assert.Equal(Tool.Shape(MarkupKind.Rectangle), kit.Tools.Tool);
        kit.Document.UndoManager.Undo();
        Assert.Empty(kit.Annotations());
        Assert.Null(kit.Editor.Selected);
    }

    [Fact]
    public void FillColourBecomesTheInteriorColour()
    {
        using var kit = Shapes(MarkupKind.Oval);
        kit.Tools.FillColor = new RGBAColor(0, 0, 1);
        kit.Tools.LineWidth = 1;
        kit.Drag(100, 100, 150, 150);
        var circle = Assert.Single(kit.Annotations());
        Assert.Equal(PdfAnnotationType.Circle, circle.Type);
        Close(new RGBAColor(0, 0, 1), circle.InteriorColor);
        Assert.Equal(1, circle.BorderWidth);
        Assert.Equal("Add Oval", kit.UndoName);
    }

    [Fact]
    public void AClickDropsADefaultSizedShape()
    {
        using var kit = Shapes(MarkupKind.Oval);
        kit.Click(300, 300);
        Close(new RectD(300, 200, 100, 100), Assert.Single(kit.Annotations()).Bounds);
        kit.Tools.Tool = Tool.Shape(MarkupKind.Line);
        kit.Click(50, 600);
        var line = kit.Annotations()[1];
        Assert.Equal((50, 600, 150, 600), ((int)line.LineStart.X, (int)line.LineStart.Y, (int)line.LineEnd.X, (int)line.LineEnd.Y));
    }

    [Fact]
    public void ArrowsAndStarsBecomeLinesAndInk()
    {
        using var kit = Shapes(MarkupKind.Arrow);
        kit.Drag(100, 100, 200, 200);
        var arrow = Assert.Single(kit.Annotations());
        Assert.Equal(PdfAnnotationType.Line, arrow.Type);
        Assert.Equal(PdfLineEnding.ClosedArrow, arrow.EndStyle);
        Close(ToolState.SystemRed, arrow.InteriorColor);
        Assert.Equal(200, arrow.LineEnd.X, 1);
        Assert.Equal("Add Arrow", kit.UndoName);

        kit.Tools.Tool = Tool.Shape(MarkupKind.Star);
        kit.Drag(300, 300, 400, 400);
        var star = kit.Annotations()[1];
        Assert.Equal(PdfAnnotationType.Ink, star.Type);
        Assert.Equal(11, star.Strokes.Single().Count);

        kit.Tools.Tool = Tool.Shape(MarkupKind.SpeechBubble);
        kit.Drag(100, 400, 300, 500);
        Assert.Equal(PdfAnnotationType.Ink, kit.Annotations()[2].Type);
    }

    [Fact]
    public void ShiftMakesNewShapesSquare()
    {
        using var kit = Shapes(MarkupKind.Rectangle);
        kit.Drag(100, 100, 200, 130, KeyModifiers.Shift);
        Close(new RectD(100, 100, 100, 100), Assert.Single(kit.Annotations()).Bounds);
    }

    [Fact]
    public void TextBoxesStartEditingAtTwelvePointsOnScreen()
    {
        using var kit = Shapes(MarkupKind.Text);
        kit.Drag(100, 100, 250, 130);
        var box = Assert.Single(kit.Annotations());
        Assert.Equal(PdfAnnotationType.FreeText, box.Type);
        Assert.Equal("Text", box.Contents);
        Assert.Equal(12, box.FontSize);
        Assert.Equal(PdfTextAlignment.Center, box.Alignment);
        Assert.Equal(0, box.BorderWidth);
        Assert.Equal("Helv", box.FontName);
        Assert.Equal(box.Id, kit.Host.TextEditor!.Value.Annotation.Id);
        Assert.Contains(box.Id, kit.Editor.HiddenAnnotations(0));
        kit.Host.EditorText = "Hello there";
        kit.Editor.EndEditing();
        Assert.Equal("Hello there", Assert.Single(kit.Annotations()).Contents);
        Assert.Equal("Text", kit.UndoName);
        Assert.Empty(kit.Editor.HiddenAnnotations(0));
    }

    [Fact]
    public void NotesOpenTheirEditor()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.Note;
        kit.Click(200, 500);
        var note = Assert.Single(kit.Annotations());
        Assert.Equal(PdfAnnotationType.Text, note.Type);
        Close(new RectD(190, 490, 20, 20), note.Bounds);
        Assert.Equal("Note", note.Icon);
        Assert.Equal(note.Id, kit.Host.NoteEditor!.Value.Annotation.Id);
        kit.Host.EditorText = "Remember";
        kit.Editor.EndEditing();
        Assert.Equal("Remember", Assert.Single(kit.Annotations()).Contents);

        // Double-click opens the note again.
        kit.Tools.Tool = Tool.TextSelection;
        kit.Click(200, 500, clicks: 2);
        Assert.Equal("Remember", kit.Host.EditorText);
        kit.Editor.EndEditing();
        Assert.Equal("Text", kit.UndoName);
    }

    [Fact]
    public void SketchSignatureAndRedactionTools()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Tools.Tool = Tool.Sketch;
        kit.Drag(100, 100, 200, 150);
        var ink = Assert.Single(kit.Annotations());
        Assert.Equal(PdfAnnotationType.Ink, ink.Type);
        Assert.Equal(11, ink.Strokes.Single().Count);
        Assert.Equal("Add Sketch", kit.UndoName);

        kit.Signatures.Add(new Signature([[new(0, 0), new(0.5, 0.2), new(1, 0)]]));
        kit.Tools.Tool = Tool.Signature(0);
        kit.Click(300, 300);
        var signature = kit.Annotations()[1];
        Assert.Equal(PdfAnnotationType.Ink, signature.Type);
        Close(RGBAColor.Black, signature.Color);
        Assert.Equal(1.5, signature.BorderWidth);
        Assert.Equal(225, signature.Strokes.Single()[0].X, 1);
        Assert.Equal("Add Signature", kit.UndoName);

        kit.Tools.Tool = Tool.Redact;
        kit.Drag(100, 600, 200, 620);
        var mark = kit.Annotations()[2];
        Assert.True(mark.IsRedaction);
        Assert.Equal("Redact", kit.UndoName);
        Assert.True(kit.Document.HasPendingRedactions);
    }

    [Fact]
    public void ClickingSelectsAndShowsTheStyle()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        var circle = kit.Document.Add(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Circle, Bounds = new RectD(100, 100, 100, 100), Color = new RGBAColor(0, 1, 0), BorderWidth = 6,
        }, "Add Oval");
        kit.Click(150, 150);
        Assert.Equal(circle.Id, kit.Editor.Selected!.Value.Annotation.Id);
        Close(new RGBAColor(0, 1, 0), kit.Tools.StrokeColor);
        Assert.Equal(6, kit.Tools.LineWidth);
        Assert.True(kit.Tools.FillColor.A == 0);
        Assert.True(kit.Editor.KeyDown(EditorKey.Escape, KeyModifiers.None));
        Assert.Null(kit.Editor.Selected);
    }

    [Fact]
    public void MovingSnapsToOtherAnnotationsAndShowsGuides()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        var a = kit.Document.Add(0, Square(100, 100, 100, 50), "Add");
        var b = kit.Document.Add(0, Square(300, 300, 60, 60), "Add");
        var from = kit.V(330, 330);
        var g = kit.Editor.PointerPressed(from, KeyModifiers.None, 1)!;
        // Left edge 2 pt right of a's left edge: snaps to it.
        var to = kit.V(132, 280);
        g.Move(to, KeyModifiers.None);
        Assert.Contains(kit.Editor.Guides, guide => guide.Vertical && Math.Abs(guide.Position - 100) < 0.01);
        g.End(to, KeyModifiers.None);
        Assert.Empty(kit.Editor.Guides);
        var moved = kit.Document.Annotation(0, b.Id)!;
        Close(new RectD(100, 250, 60, 60), moved.Bounds);
        Assert.Equal("Move", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Close(new RectD(300, 300, 60, 60), kit.Document.Annotation(0, b.Id)!.Bounds);
        Assert.Equal(a.Id, kit.Annotations()[0].Id);
    }

    [Fact]
    public void ResizeHandlesAnchorTheOppositeCorner()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        var a = kit.Document.Add(0, Square(100, 100, 100, 50), "Add");
        kit.Click(150, 120);
        kit.Drag(200, 150, 260, 190);
        Close(new RectD(100, 100, 160, 90), kit.Document.Annotation(0, a.Id)!.Bounds);
        Assert.Equal("Resize", kit.UndoName);
    }

    [Fact]
    public void LinesAndHighlightsMoveByTheirGeometry()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var line = kit.Document.Add(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Line, LineStart = new PointD(100, 300), LineEnd = new PointD(200, 300), Color = RGBAColor.Black,
        }, "Add");
        kit.Drag(150, 300, 170, 320);
        var moved = kit.Document.Annotation(0, line.Id)!;
        Assert.Equal(120, moved.LineStart.X, 1);
        Assert.Equal(320, moved.LineEnd.Y, 1);

        // Text markup can be selected but not dragged: a drag over it selects text.
        var world = kit.Find("world");
        var mark = kit.Document.Add(0, new PdfAnnotation { Type = PdfAnnotationType.Highlight, Bounds = world, Color = RGBAColor.Yellow }, "Highlight");
        kit.Click(world.MidX, world.MidY);
        Assert.Equal(mark.Id, kit.Editor.Selected!.Value.Annotation.Id);
        kit.DragView(kit.V(world.MinX + 0.5, world.MidY), kit.V(world.MaxX - 0.5, world.MidY));
        Assert.Equal("world", kit.Editor.SelectedText);
        Assert.InRange(kit.Document.Annotation(0, mark.Id)!.Quads[0].Bounds.MinX, world.MinX - 1, world.MinX + 1);
    }

    [Fact]
    public void KeysNudgeAndDelete()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        var a = kit.Document.Add(0, Square(100, 100, 100, 50), "Add");
        kit.Click(150, 120);
        Assert.True(kit.Editor.KeyDown(EditorKey.Left, KeyModifiers.None));
        Assert.True(kit.Editor.KeyDown(EditorKey.Down, KeyModifiers.Shift));
        Close(new RectD(99, 90, 100, 50), kit.Document.Annotation(0, a.Id)!.Bounds);
        Assert.Equal("Nudge", kit.UndoName);
        Assert.True(kit.Editor.KeyDown(EditorKey.ForwardDelete, KeyModifiers.None));
        Assert.Empty(kit.Annotations());
        Assert.Equal("Delete", kit.UndoName);
        Assert.Null(kit.Editor.Selected);
        kit.Document.UndoManager.Undo();
        Assert.Single(kit.Annotations());
    }

    [Fact]
    public void CopyPasteCascadesAndDuplicateCuts()
    {
        using var kit = new PdfKit(PdfKit.Blank(2));
        var a = kit.Document.Add(0, Square(100, 100, 100, 50) with { Contents = "boxed" }, "Add");
        kit.Click(150, 120);
        kit.Editor.Copy();
        Assert.Equal("boxed", kit.Host.ClipboardText);
        Assert.True(kit.Editor.CanPaste);
        Assert.True(kit.Editor.Paste());
        Assert.True(kit.Editor.Paste());
        var all = kit.Annotations();
        Close(new RectD(110, 90, 100, 50), all[1].Bounds);
        Close(new RectD(120, 80, 100, 50), all[2].Bounds);
        Assert.Equal("Paste", kit.UndoName);
        Assert.Equal(all[2].Id, kit.Editor.Selected!.Value.Annotation.Id);

        Assert.True(kit.Editor.Duplicate());
        Close(new RectD(130, 70, 100, 50), kit.Annotations()[3].Bounds);
        Assert.Equal("Duplicate", kit.UndoName);

        Assert.True(kit.Editor.Cut());
        Assert.Equal(3, kit.Annotations().Count);
        Assert.Equal("Cut", kit.UndoName);

        // Something else was copied since: our copy is no longer pasted.
        kit.Host.Sequence++;
        Assert.False(kit.Editor.CanPaste);
        Assert.False(kit.Editor.Paste());
        Assert.Equal(a.Id, kit.Annotations()[0].Id);
    }

    [Fact]
    public void StyleChangesApplyToTheSelection()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        var a = kit.Document.Add(0, Square(100, 100, 100, 50), "Add");
        kit.Click(150, 120);
        kit.Tools.StrokeColor = new RGBAColor(0, 0, 1);
        Close(new RGBAColor(0, 0, 1), kit.Document.Annotation(0, a.Id)!.Color);
        Assert.Equal("Color", kit.UndoName);
        kit.Tools.FillColor = new RGBAColor(0, 1, 0);
        Close(new RGBAColor(0, 1, 0), kit.Document.Annotation(0, a.Id)!.InteriorColor);
        Assert.Equal("Fill Color", kit.UndoName);
        kit.Tools.LineWidth = 8;
        Assert.Equal(8, kit.Document.Annotation(0, a.Id)!.BorderWidth);
        Assert.Equal("Border Line Width", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Assert.Equal(1, kit.Document.Annotation(0, a.Id)!.BorderWidth);
    }

    [Fact]
    public void RotateAndCropAreUndoable()
    {
        using var kit = new PdfKit(PdfKit.Blank(2));
        kit.Editor.RotateRight();
        Assert.Equal(90, kit.Document.Pages[0].Rotation);
        Assert.Equal("Rotate Right", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Assert.Equal(0, kit.Document.Pages[0].Rotation);

        Assert.False(kit.Editor.CanCrop);
        kit.Tools.Tool = Tool.RectangularSelection;
        kit.Drag(100, 100, 300, 300);
        Assert.True(kit.Editor.CanCrop);
        kit.Editor.CropToSelection();
        Assert.Equal(new RectD(100, 100, 200, 200), kit.Document.Pages[0].CropBox);
        Assert.Null(kit.Editor.Marquee);
        Assert.Equal("Crop", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Assert.Equal(new RectD(0, 0, 612, 792), kit.Document.Pages[0].CropBox);
    }

    [Fact]
    public void ArrowsOnARotatedPageFollowTheScreen()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Document.RotatePages([0], 90);
        var a = kit.Document.Add(0, Square(100, 100, 100, 50), "Add");
        kit.Click(150, 120);
        kit.Editor.KeyDown(EditorKey.Up, KeyModifiers.None);
        // Up on screen is towards -x on a page turned clockwise.
        Close(new RectD(99, 100, 100, 50), kit.Document.Annotation(0, a.Id)!.Bounds);
    }

    [Fact]
    public void MagnifierZoomsWithinItsRange()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        Assert.False(kit.Editor.MagnifierOn);
        kit.Editor.ToggleMagnifier();
        Assert.True(kit.Editor.MagnifierOn);
        Assert.Equal(1.75, kit.Editor.LoupeMagnification);
        kit.Editor.MagnifyLoupe(10);
        Assert.Equal(4, kit.Editor.LoupeMagnification);
        kit.Editor.MagnifyLoupe(-10);
        Assert.Equal(1.25, kit.Editor.LoupeMagnification);
    }

    private static PdfAnnotation Square(double x, double y, double w, double h) => new()
    {
        Type = PdfAnnotationType.Square, Bounds = new RectD(x, y, w, h), Color = RGBAColor.Black, BorderWidth = 1,
    };
}
