using OpenPreview.Imaging;
using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>Stand-in for the WinUI canvas: records what the editor asks the view to do.</summary>
internal sealed class FakeHost : ICanvasHost
{
    public double PixelsPerPoint { get; set; } = 1;
    public RectD VisibleImageRect { get; set; } = RectD.Null;
    public int Invalidations, Beeps, SelectionChanges, CursorUpdates;
    public readonly List<(double Dx, double Dy)> Scrolls = [];
    public MarkupShape? EditorShape;
    public RectD EditorFrame;
    public string? EditorText;

    public void Invalidate() => Invalidations++;
    public void Beep() => Beeps++;
    public void ScrollByPoints(double dx, double dy) => Scrolls.Add((dx, dy));
    public void SelectionDidChange() => SelectionChanges++;
    public void CursorChanged() => CursorUpdates++;

    public void ShowTextEditor(MarkupShape shape, RectD frame)
    {
        EditorShape = shape;
        EditorFrame = frame;
        EditorText = shape.Text;
    }

    public string? CloseTextEditor()
    {
        var text = EditorShape is null ? null : EditorText;
        EditorShape = null;
        EditorText = null;
        return text;
    }
}

internal sealed class EditorKit
{
    public ImageDocument Document { get; }
    public ToolState Tools { get; } = new();
    public FakeHost Host { get; } = new();
    public SignatureStore Signatures { get; } = new(new MemorySettingsStore());
    public ImageEditor Editor { get; }

    public EditorKit(RGBABuffer image, double pixelsPerPoint = 1)
    {
        Document = ImageDocument.FromImage(image, WicImageCodec.Shared);
        Host.PixelsPerPoint = pixelsPerPoint;
        Host.VisibleImageRect = image.Bounds;
        Editor = new ImageEditor(Document, Tools, Host, Signatures);
    }

    public EditorKit(int width = 100, int height = 80, double pixelsPerPoint = 1)
        : this(TestImages.Make(width, height, RGBAColor.White), pixelsPerPoint) { }

    public ImageFrame Frame => Document.CurrentFrame!;

    /// <summary>View point for an image point (only distances matter to the editor).</summary>
    public PointD View(PointD p) => new(p.X / Host.PixelsPerPoint, -p.Y / Host.PixelsPerPoint);

    /// <summary>Press at <paramref name="a"/>, ten moves to <paramref name="b"/>, release at <paramref name="b"/> (like the macOS snapshot harness).</summary>
    public void Drag(PointD a, PointD b, KeyModifiers mods = KeyModifiers.None)
    {
        var g = Editor.PointerPressed(a, mods, 1, View(a));
        for (int i = 1; i <= 10; i++)
        {
            double t = i / 10.0;
            var p = new PointD(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            g?.Move(p, mods, View(p));
        }
        g?.End(b, mods);
    }

    public void Drag(double x1, double y1, double x2, double y2, KeyModifiers mods = KeyModifiers.None) =>
        Drag(new PointD(x1, y1), new PointD(x2, y2), mods);

    /// <summary>Drag through every point in order (lasso paths).</summary>
    public void Path(params PointD[] points)
    {
        var g = Editor.PointerPressed(points[0], KeyModifiers.None, 1, View(points[0]));
        foreach (var p in points.Skip(1)) g?.Move(p, KeyModifiers.None, View(p));
        g?.End(points[^1], KeyModifiers.None);
    }

    public void Click(double x, double y, int clickCount = 1)
    {
        var p = new PointD(x, y);
        Editor.PointerPressed(p, KeyModifiers.None, clickCount, View(p))?.End(p, KeyModifiers.None);
    }

    public RectD SelectionRect => Editor.Selection switch
    {
        ImageSelection.Rectangle r => r.Rect,
        ImageSelection.Ellipse e => e.Rect,
        { } s => s.Bounds,
        null => RectD.Null,
    };
}
