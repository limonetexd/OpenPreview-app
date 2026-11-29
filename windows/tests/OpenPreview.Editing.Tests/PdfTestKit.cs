using OpenPreview.Imaging;
using OpenPreview.Pdf;
using OpenPreview.Pdf.Tests;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Stand-in for the WinUI PDF view: records what the editor asks the view to do.</summary>
internal sealed class FakePdfHost : IPdfHost
{
    public int Invalidations, Beeps, CursorUpdates;
    public (int Page, PdfAnnotation Annotation)? NoteEditor;
    public (int Page, PdfAnnotation Annotation)? TextEditor;
    public (int Page, PdfWidget Widget)? FieldEditor;
    public string EditorText = "";
    public IReadOnlyList<string> FieldValues = [];
    public PdfDetection? Menu;
    public readonly List<string> OpenedLinks = [];
    public string? ClipboardText;
    public RGBABuffer? ClipboardImage;
    public long Sequence = 100;

    public void Invalidate() => Invalidations++;
    public void Beep() => Beeps++;
    public void CursorChanged() => CursorUpdates++;

    public void ShowNoteEditor(int page, PdfAnnotation annotation)
    {
        NoteEditor = (page, annotation);
        EditorText = annotation.Contents;
    }

    public void ShowTextEditor(int page, PdfAnnotation annotation)
    {
        TextEditor = (page, annotation);
        EditorText = annotation.Contents;
    }

    public string? CloseAnnotationEditor()
    {
        if (NoteEditor is null && TextEditor is null) return null;
        NoteEditor = null;
        TextEditor = null;
        return EditorText;
    }

    public void ShowFieldEditor(int page, PdfWidget widget)
    {
        FieldEditor = (page, widget);
        FieldValues = widget.Type == PdfWidgetType.Text ? [widget.Value] : widget.Selected;
    }

    public IReadOnlyList<string>? CloseFieldEditor()
    {
        if (FieldEditor is null) return null;
        FieldEditor = null;
        return FieldValues;
    }

    public void ShowDetectorMenu(PdfDetection detection, PointD viewPoint) => Menu = detection;
    public void OpenLink(string uri) => OpenedLinks.Add(uri);

    public void SetClipboard(string? text, RGBABuffer? image)
    {
        ClipboardText = text;
        ClipboardImage = image;
        Sequence++;
    }

    public long ClipboardSequence => Sequence;
}

internal sealed class PdfKit : IDisposable
{
    public MemorySettingsStore Store { get; } = new();
    public Prefs Prefs { get; }
    public ToolState Tools { get; } = new() { Tool = Tool.TextSelection };
    public FakePdfHost Host { get; } = new();
    public SignatureStore Signatures { get; }
    public PdfDocumentModel Document { get; }
    public PdfViewport Viewport { get; } = new();
    public PdfEditor Editor { get; }

    /// <summary>
    /// A Letter page fits the default view at 100 % with an 8 DIP margin: page point (x, y) is shown at
    /// (8 + x, 8 + 792 - y).
    /// </summary>
    public PdfKit(byte[] data, string? path = null, double viewWidth = 628, double viewHeight = 808)
    {
        Prefs = new Prefs(Store);
        Signatures = new SignatureStore(Store);
        Document = path is null
            ? new PdfDocumentModel(PdfDocument.Load(data), Prefs, WicImageCodec.Shared)
            : PdfDocumentModel.Open(path, Prefs, WicImageCodec.Shared);
        Viewport.ViewSize = new SizeD(viewWidth, viewHeight);
        Editor = new PdfEditor(Document, Viewport, Tools, Host, Signatures);
        Tools.Changed += change =>
        {
            if (change == ToolChange.Tool) Editor.ToolChanged();
            else if (change == ToolChange.Style) Editor.StyleChanged();
        };
    }

    public void Dispose() => Document.Dispose();

    /// <summary>View point of a page point.</summary>
    public PointD V(double x, double y, int page = 0) => Viewport.ToView(page, new PointD(x, y));

    public void DragView(PointD a, PointD b, KeyModifiers mods = KeyModifiers.None)
    {
        var g = Editor.PointerPressed(a, mods, 1);
        for (int i = 1; i <= 10; i++)
        {
            double t = i / 10.0;
            g?.Move(new PointD(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), mods);
        }
        g?.End(b, mods);
    }

    public void Drag(double x1, double y1, double x2, double y2, KeyModifiers mods = KeyModifiers.None, int page = 0) =>
        DragView(V(x1, y1, page), V(x2, y2, page), mods);

    public void Click(double x, double y, int clicks = 1, KeyModifiers mods = KeyModifiers.None, int page = 0)
    {
        var p = V(x, y, page);
        var g = Editor.PointerPressed(p, mods, clicks);
        g?.End(p, mods);
    }

    /// <summary>Bounds of the first match of a text on a page.</summary>
    public RectD Find(string text, int page = 0) => Document.Pdf.Search(text, page)[0].Bounds;

    public IReadOnlyList<PdfAnnotation> Annotations(int page = 0) => Document.Annotations(page);

    public string? UndoName => Document.UndoManager.UndoActionName;

    /// <summary>
    /// Two Letter pages. Page 1: "Hello world of previews" and "Second line here" at 24 pt, then a web address, an
    /// e-mail address, a phone number and a date at 12 pt. Page 2: "Page two text".
    /// </summary>
    public static byte[] TwoPages() => TestPdf.Build(
        TestPdf.Text("Hello world of previews", 72, 700) + TestPdf.Text("Second line here", 72, 670)
        + TestPdf.Text("Visit https://example.com today", 72, 600, 12)
        + TestPdf.Text("Mail me@test.org or call +1 (555) 010-2233 on 2026-03-05", 72, 570, 12),
        TestPdf.Text("Page two text", 72, 700));

    public static byte[] Blank(int pages = 1) => TestPdf.Build(Enumerable.Repeat("", pages).ToArray());

    /// <summary>
    /// Three pages; page 1 has a web link at (72, 700, 100 × 20) and a link to page 2 at (72, 600, 100 × 20).
    /// </summary>
    public static byte[] Links() => TestPdf.Assemble(
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R 7 0 R] /Count 3 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [5 0 R 6 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        "<< /Type /Annot /Subtype /Link /Rect [72 700 172 720] /Border [0 0 0] /A << /S /URI /URI (https://example.org/x) >> >>",
        "<< /Type /Annot /Subtype /Link /Rect [72 600 172 620] /Border [0 0 0] /Dest [4 0 R /XYZ 0 400 0] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
    ]);

    /// <summary>A temporary file with the bytes; deleted by <see cref="TempFile.Dispose"/>.</summary>
    public static TempFile Temp(byte[] data, string extension = ".pdf") => new(data, extension);
}

internal sealed class TempFile : IDisposable
{
    public string Path { get; }

    public TempFile(byte[] data, string extension)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"op-test-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(Path, data);
    }

    public void Dispose() => File.Delete(Path);
}
