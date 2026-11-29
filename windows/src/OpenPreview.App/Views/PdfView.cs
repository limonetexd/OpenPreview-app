using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using OpenPreview.Pdf;
using OpenPreview.Rendering;
using OpenPreview.Services;
using PreviewCore;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.System;
using WinColor = Windows.UI.Color;

namespace OpenPreview.Views;

/// <summary>
/// The PDF view (PDFView and MarkupPDFView in PDFContent.swift): page images from MuPDF drawn as tiles with Win2D,
/// overlays (text selection, marquee, guides, bookmark ribbons, loupe, search results), the note, text box and form
/// field editors, own scroll bars, and input forwarded to <see cref="PdfEditor"/>.
/// </summary>
internal sealed partial class PdfView : UserControl, IPdfHost
{
    private const int TileSize = 512, PreviewSide = 1024, MaxInFlight = 2;
    private const double NoteWidth = 180, NoteHeight = 110;

    private new sealed record Tag(int Revision, string Skip);
    private sealed record Tile(CanvasBitmap Bitmap, Tag Tag);
    private readonly record struct TileKey(int Page, int Document, int Scale, int X, int Y);
    private readonly record struct PreviewKey(int Page, int Document);

    private readonly CanvasControl _canvas = new() { IsTabStop = false };
    private readonly ScrollBar _hBar = new() { Orientation = Orientation.Horizontal, IndicatorMode = ScrollingIndicatorMode.MouseIndicator };
    private readonly ScrollBar _vBar = new() { Orientation = Orientation.Vertical, IndicatorMode = ScrollingIndicatorMode.MouseIndicator };
    // Pages are white, so their editors use light colours in any app theme.
    private readonly Canvas _overlay = new() { RequestedTheme = ElementTheme.Light };
    private readonly Grid _root = new();
    private readonly BitmapCache _tiles = new(96), _previews = new(24);
    private readonly HashSet<object> _inFlight = [];
    private readonly HashSet<(object, Tag)> _failed = [];
    private readonly Dictionary<PdfCursor, InputCursor> _cursors = [];
    private readonly ViewInput.ClickCounter _clicks = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _pinchTimer;
    private readonly Func<nint> _window;
    private (object Key, PdfSprite Sprite, CanvasBitmap Bitmap)? _sprite;
    private IPdfGesture? _gesture;
    private Point _lastView;
    private Point? _pointer;
    private bool _updatingBars, _closed, _synchronous;
    private StackPanel? _lockedPanel;

    // The open note, text box or form field editor.
    private FrameworkElement? _editor;
    private TextBox? _editorText;
    private int _editorPage;
    private RectD _editorBounds;
    private double _editorFontPoints;
    private bool _editorIsNote, _editorIsField;
    private PdfAnnotation? _editorAnnotation;
    private PdfWidget? _editorWidget;
    private RGBAColor? _leaderColor;

    public PdfView(PdfDocumentModel document, ToolState tools, Prefs prefs, SignatureStore signatures, Func<nint> window)
    {
        Document = document;
        Prefs = prefs;
        _window = window;
        Editor = new PdfEditor(document, Viewport, tools, this, signatures);

        IsTabStop = true;
        UseSystemFocusVisuals = false;
        _hBar.HorizontalAlignment = HorizontalAlignment.Stretch;
        _hBar.VerticalAlignment = VerticalAlignment.Bottom;
        _vBar.HorizontalAlignment = HorizontalAlignment.Right;
        _vBar.VerticalAlignment = VerticalAlignment.Stretch;
        _root.Children.Add(_canvas);
        _root.Children.Add(_overlay);
        _root.Children.Add(_hBar);
        _root.Children.Add(_vBar);
        Content = _root;

        _canvas.Draw += (s, e) => DrawContent(e.DrawingSession, s);
        _canvas.CreateResources += (_, _) => ClearBitmaps();
        _canvas.SizeChanged += (_, e) =>
        {
            Viewport.ViewSize = new SizeD(e.NewSize.Width, e.NewSize.Height);
            Viewport.Layout();
        };
        _canvas.PointerPressed += OnPointerPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.PointerCaptureLost += (_, _) => { if (_gesture is not null) PointerUp(_lastView, KeyModifiers.None); };
        _canvas.PointerExited += (_, _) => { if (_gesture is null) { _pointer = null; Editor.PointerExited(); } };
        _canvas.PointerWheelChanged += OnPointerWheelChanged;
        _hBar.ValueChanged += (_, e) => { if (!_updatingBars) Viewport.ScrollTo(e.NewValue, Viewport.ScrollY); };
        _vBar.ValueChanged += (_, e) => { if (!_updatingBars) Viewport.ScrollTo(Viewport.ScrollX, e.NewValue); };

        Viewport.Changed += (_, _) =>
        {
            UpdateScrollBars();
            UpdateEditorLayout();
            _canvas.Invalidate();
            ViewportChanged?.Invoke(this, EventArgs.Empty);
        };
        Viewport.PageChanged += (_, _) => PageChanged?.Invoke(this, EventArgs.Empty);
        _pinchTimer = DispatcherQueue.CreateTimer();
        _pinchTimer.Interval = TimeSpan.FromMilliseconds(350);
        _pinchTimer.IsRepeating = false;
        _pinchTimer.Tick += (_, _) => Viewport.PinchEnded();
        document.Changed += OnDocumentChanged;
        prefs.Changed += OnPrefsChanged;
        ActualThemeChanged += (_, _) => _canvas.Invalidate();
        Unloaded += (_, _) =>
        {
            Close();
            _canvas.RemoveFromVisualTree();
        };
        UpdateLockedPanel();
    }

    public PdfDocumentModel Document { get; }
    public Prefs Prefs { get; }
    public PdfEditor Editor { get; }
    public PdfViewport Viewport { get; } = new();

    /// <summary>Zoom or scroll changed.</summary>
    public event EventHandler? ViewportChanged;
    public event EventHandler? PageChanged;
    /// <summary>The "Enter Password…" button of a locked document.</summary>
    public event EventHandler? PasswordRequested;

    /// <summary>Stops following the document and frees the page images.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _pinchTimer.Stop();
        Document.Changed -= OnDocumentChanged;
        Prefs.Changed -= OnPrefsChanged;
        Editor.Detach();
        ClearBitmaps();
    }

    private void OnDocumentChanged(object? sender, PdfDocumentChange change)
    {
        UpdateLockedPanel();
        _canvas.Invalidate();
    }

    private void OnPrefsChanged(object? sender, EventArgs e)
    {
        double scale = Prefs.PdfRespectScreenDpi ? 96.0 / 72 : 1;
        if (Viewport.DisplayScale != scale) Viewport.DisplayScale = scale;
        _canvas.Invalidate();
    }

    private void ClearBitmaps()
    {
        _tiles.Clear();
        _previews.Clear();
        _failed.Clear();
        _sprite?.Bitmap.Dispose();
        _sprite = null;
    }

    private void UpdateLockedPanel()
    {
        if (Document.IsLocked && _lockedPanel is null)
        {
            var open = new Button { Content = "Enter Password…", HorizontalAlignment = HorizontalAlignment.Center };
            open.Click += (_, _) => PasswordRequested?.Invoke(this, EventArgs.Empty);
            _lockedPanel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12,
                Children = { new TextBlock { Text = "This document is password protected.", HorizontalAlignment = HorizontalAlignment.Center }, open },
            };
            _root.Children.Add(_lockedPanel);
        }
        else if (!Document.IsLocked && _lockedPanel is not null)
        {
            _root.Children.Remove(_lockedPanel);
            _lockedPanel = null;
        }
    }

    // MARK: Drawing

    private WinColor BackgroundColor =>
        Prefs.BackgroundColor is { } c ? c.ToColor()
        // macOS default is windowBackgroundColor; the Windows 11 base background is the counterpart (inferred).
        : ActualTheme == ElementTheme.Dark ? WinColor.FromArgb(255, 0x20, 0x20, 0x20) : WinColor.FromArgb(255, 0xF3, 0xF3, 0xF3);

    private WinColor AccentColor =>
        Application.Current.Resources.TryGetValue("SystemAccentColor", out var v) && v is WinColor c ? c : WinColor.FromArgb(255, 0, 103, 192);

    private static WinColor Alpha(WinColor c, byte a) => WinColor.FromArgb(a, c.R, c.G, c.B);

    private static readonly WinColor SystemRed = WinColor.FromArgb(255, 255, 59, 48);
    private static readonly WinColor SystemBlue = WinColor.FromArgb(255, 0, 122, 255);
    private static readonly WinColor SystemYellow = WinColor.FromArgb(255, 255, 204, 0);

    /// <summary>Draws pages and overlays in view coordinates (also used for snapshots).</summary>
    public void DrawContent(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc)
    {
        ds.Clear(BackgroundColor);
        if (_closed || Viewport.PageCount == 0) return;
        double raster = rc.Dpi / 96.0;
        var visible = Viewport.VisiblePages;
        foreach (var page in visible) DrawPage(ds, page, raster);
        foreach (var page in visible) DrawPageOverlays(ds, page);
        DrawGhost(ds, raster);
        DrawPending(ds);
        DrawSelection(ds);
        DrawMarquee(ds);
        DrawGuides(ds);
        DrawLeader(ds);
        if (Editor.MagnifierOn) DrawLoupe(ds, raster);
        if (_synchronous) return;
        _tiles.Trim();
        _previews.Trim();
    }

    /// <summary>The page's image: white paper, a low-resolution page below, then full-resolution tiles.</summary>
    private void DrawPage(CanvasDrawingSession ds, int page, double raster)
    {
        var r = Viewport.PageRect(page);
        var size = Viewport.PageInfo(page).DisplaySize;
        double pps = Viewport.Scale * raster;   // pixels per point
        int pw = Math.Max(1, (int)Math.Ceiling(size.Width * pps - 1e-6)), ph = Math.Max(1, (int)Math.Ceiling(size.Height * pps - 1e-6));
        // On whole device pixels, so tiles are not resampled.
        double ox = Math.Round(r.X * raster) / raster, oy = Math.Round(r.Y * raster) / raster;
        var paper = new Rect(ox, oy, pw / raster, ph / raster);
        ds.FillRectangle(new Rect(paper.X - 1, paper.Y, paper.Width + 2, paper.Height + 1.5), WinColor.FromArgb(40, 0, 0, 0));
        ds.FillRectangle(paper, Microsoft.UI.Colors.White);

        var (documentRevision, pageRevision) = Document.Revision(page);
        var skip = Editor.HiddenAnnotations(page);
        var tag = new Tag(pageRevision, string.Join(",", skip));

        double previewScale = Math.Min(pps, PreviewSide / Math.Max(size.Width, size.Height));
        var preview = Image(_previews, new PreviewKey(page, documentRevision), tag, page, previewScale, 0, 0,
            Math.Max(1, (int)(size.Width * previewScale)), Math.Max(1, (int)(size.Height * previewScale)), skip);
        if (preview is not null) ds.DrawImage(preview, paper, preview.Bounds);

        double vx0 = Math.Max(0, -ox * raster), vy0 = Math.Max(0, -oy * raster);
        double vx1 = Math.Min(pw, (Viewport.ViewSize.Width - ox) * raster), vy1 = Math.Min(ph, (Viewport.ViewSize.Height - oy) * raster);
        if (vx1 <= vx0 || vy1 <= vy0) return;
        int scaleKey = (int)Math.Round(pps * 1000);
        for (int ty = (int)(vy0 / TileSize); ty * TileSize < vy1; ty++)
            for (int tx = (int)(vx0 / TileSize); tx * TileSize < vx1; tx++)
            {
                int x = tx * TileSize, y = ty * TileSize, w = Math.Min(TileSize, pw - x), h = Math.Min(TileSize, ph - y);
                if (w <= 0 || h <= 0) continue;
                var tile = Image(_tiles, new TileKey(page, documentRevision, scaleKey, tx, ty), tag, page, pps, x, y, w, h, skip);
                if (tile is not null) ds.DrawImage(tile, new Rect(ox + x / raster, oy + y / raster, w / raster, h / raster), tile.Bounds);
            }
    }

    /// <summary>
    /// The cached image for a key. A missing or outdated one is rendered in the background (at once for snapshots) and
    /// the outdated one is returned meanwhile.
    /// </summary>
    private CanvasBitmap? Image(BitmapCache cache, object key, Tag tag, int page, double scale, int x, int y, int w, int h,
        IReadOnlyList<int> skip)
    {
        var tile = cache.Get(key);
        if (tile?.Tag == tag) return tile.Bitmap;
        var options = new PdfRenderOptions { Skip = skip };
        if (_synchronous)
        {
            var bgra = new byte[w * h * 4];
            Document.Pdf.RenderBgra(page, scale, x, y, w, h, bgra, options);
            return cache.Put(key, new Tile(Bitmap(bgra, w, h), tag)).Bitmap;
        }
        if (_inFlight.Count < MaxInFlight && !_failed.Contains((key, tag)) && _inFlight.Add(key))
            _ = RenderAsync(cache, key, tag, page, scale, x, y, w, h, options);
        return tile?.Bitmap;
    }

    private CanvasBitmap Bitmap(byte[] bgra, int w, int h) => CanvasBitmap.CreateFromBytes(_canvas, bgra, w, h,
        DirectXPixelFormat.B8G8R8A8UIntNormalized, 96, CanvasAlphaMode.Premultiplied);

    private async Task RenderAsync(BitmapCache cache, object key, Tag tag, int page, double scale, int x, int y, int w, int h,
        PdfRenderOptions options)
    {
        try
        {
            var bgra = await Document.Pdf.RenderTileAsync(page, scale, x, y, w, h, options);
            if (!_closed) cache.Put(key, new Tile(Bitmap(bgra, w, h), tag));
        }
        catch (Exception e) when (e is PdfException or ObjectDisposedException or ArgumentException)
        {
            _failed.Add((key, tag));   // not retried until the page changes
            Debug.WriteLine(e);
        }
        finally
        {
            _inFlight.Remove(key);
            if (!_closed) _canvas.Invalidate();
        }
    }

    private Point View(int page, PointD p)
    {
        var v = Viewport.ToView(page, p);
        return new Point(v.X, v.Y);
    }

    private CanvasGeometry Quad(ICanvasResourceCreator rc, int page, PdfQuad q) => CanvasGeometry.CreatePolygon(rc,
        [Viewport.ToView(page, q.TopLeft).ToVector(), Viewport.ToView(page, q.TopRight).ToVector(),
         Viewport.ToView(page, q.BottomRight).ToVector(), Viewport.ToView(page, q.BottomLeft).ToVector()]);

    /// <summary>Search results, text selection, detected data under the pointer and the bookmark ribbon.</summary>
    private void DrawPageOverlays(CanvasDrawingSession ds, int page)
    {
        var results = Editor.SearchResults;
        for (int i = 0; i < results.Count; i++)
        {
            if (results[i].Page != page) continue;
            var color = i == Editor.SearchIndex ? WinColor.FromArgb(150, 255, 149, 0) : WinColor.FromArgb(110, 255, 230, 0);
            foreach (var q in results[i].Quads)
            {
                using var g = Quad(ds, page, q);
                ds.FillGeometry(g, color);
            }
        }
        var selection = Alpha(AccentColor, 90);
        foreach (var q in Editor.TextQuads(page))
        {
            using var g = Quad(ds, page, q);
            ds.FillGeometry(g, selection);
        }
        if (Editor.Hovered is { } hover && hover.Page == page)
        {
            foreach (var rect in hover.Rects)
            {
                var v = Viewport.ToView(page, rect);
                ds.FillRectangle(v.ToRect(), Alpha(SystemBlue, 46));
                ds.DrawLine((float)v.MinX, (float)v.MaxY, (float)v.MaxX, (float)v.MaxY, SystemBlue, 1);
            }
        }
        if (Editor.IsBookmarked(page)) DrawRibbon(ds, page);
    }

    /// <summary>A notched red ribbon from the page's top edge, 20 pt wide, 10 pt from the right.</summary>
    private void DrawRibbon(CanvasDrawingSession ds, int page)
    {
        var r = Viewport.PageRect(page);
        double s = Viewport.Scale, left = r.MaxX - 30 * s, right = r.MaxX - 10 * s;
        using var g = CanvasGeometry.CreatePolygon(ds,
        [
            new((float)left, (float)r.Y), new((float)right, (float)r.Y), new((float)right, (float)(r.Y + 46 * s)),
            new((float)((left + right) / 2), (float)(r.Y + 37 * s)), new((float)left, (float)(r.Y + 46 * s)),
        ]);
        ds.FillGeometry(g, SystemRed);
    }

    /// <summary>The annotation being dragged, drawn from its own image at the new place and size.</summary>
    private void DrawGhost(CanvasDrawingSession ds, double raster)
    {
        if (Editor.Ghost is not { } ghost || Viewport.PageRect(ghost.Page).IsNull) return;
        var (page, moved) = ghost;
        if (Document.Annotation(page, moved.Id) is not { } original) return;
        double pps = Viewport.Scale * raster;
        object key = (page, moved.Id, Document.Revision(page), (int)Math.Round(pps * 1000));
        if (_sprite is not { } cached || !cached.Key.Equals(key))
        {
            _sprite?.Bitmap.Dispose();
            _sprite = null;
            try
            {
                var sprite = Document.Pdf.RenderAnnotation(page, moved.Id, pps);
                _sprite = cached = (key, sprite, Bitmap(sprite.Bgra, sprite.Width, sprite.Height));
            }
            catch (PdfException e)
            {
                Debug.WriteLine(e);   // too large to draw: only the outline follows
                return;
            }
        }
        var paper = Viewport.PageRect(page);
        var source = new Rect(paper.X + cached.Sprite.X / raster, paper.Y + cached.Sprite.Y / raster,
            cached.Sprite.Width / raster, cached.Sprite.Height / raster);
        var from = Viewport.ToView(page, original.Bounds);
        var to = Viewport.ToView(page, moved.Bounds);
        double sx = from.Width > 0 ? to.Width / from.Width : 1, sy = from.Height > 0 ? to.Height / from.Height : 1;
        var dest = new Rect(to.X + (source.X - from.X) * sx, to.Y + (source.Y - from.Y) * sy, source.Width * sx, source.Height * sy);
        ds.DrawImage(cached.Bitmap, dest, cached.Bitmap.Bounds);
    }

    /// <summary>The shape being drawn (not yet an annotation).</summary>
    private void DrawPending(CanvasDrawingSession ds)
    {
        if (Editor.Pending is not { } pending || Viewport.PageRect(pending.Page).IsNull) return;
        var (page, a) = pending;
        float width = (float)((a.BorderWidth ?? 1) * Viewport.Scale);
        var r = Viewport.ToView(page, a.Bounds);
        var stroke = a.Color is { IsVisible: true } c ? c.ToColor() : (WinColor?)null;
        var fill = a.InteriorColor is { IsVisible: true } f ? f.ToColor() : (WinColor?)null;
        var inner = r.Width > width && r.Height > width ? r.Inset(width / 2, width / 2) : r;
        using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
        switch (a.Type)
        {
            case PdfAnnotationType.Square:
                if (fill is { } sf) ds.FillRectangle(inner.ToRect(), sf);
                if (stroke is { } ss && width > 0) ds.DrawRectangle(inner.ToRect(), ss, width);
                break;
            case PdfAnnotationType.Circle:
            {
                float cx = (float)inner.MidX, cy = (float)inner.MidY, rx = (float)(inner.Width / 2), ry = (float)(inner.Height / 2);
                if (fill is { } cf) ds.FillEllipse(cx, cy, rx, ry, cf);
                if (stroke is { } cs && width > 0) ds.DrawEllipse(cx, cy, rx, ry, cs, width);
                break;
            }
            case PdfAnnotationType.Line when stroke is { } ls:
            {
                var start = Viewport.ToView(page, a.LineStart).ToVector();
                var end = Viewport.ToView(page, a.LineEnd).ToVector();
                var direction = end - start;
                if (a.EndStyle == PdfLineEnding.ClosedArrow && direction.Length() > 0.1f)
                {
                    var u = System.Numerics.Vector2.Normalize(direction);
                    var n = new System.Numerics.Vector2(-u.Y, u.X);
                    float size = Math.Max(width * 4, 8);
                    using var head = CanvasGeometry.CreatePolygon(ds, [end, end - u * size + n * size / 2, end - u * size - n * size / 2]);
                    ds.FillGeometry(head, ls);
                    end -= u * size * 0.8f;
                }
                ds.DrawLine(start, end, ls, width, round);
                break;
            }
            case PdfAnnotationType.Ink when stroke is { } ink:
                foreach (var points in a.Strokes)
                {
                    if (points.Count < 2) continue;
                    using var pb = new CanvasPathBuilder(ds);
                    pb.BeginFigure(Viewport.ToView(page, points[0]).ToVector());
                    for (int i = 1; i < points.Count; i++) pb.AddLine(Viewport.ToView(page, points[i]).ToVector());
                    pb.EndFigure(CanvasFigureLoop.Open);
                    using var g = CanvasGeometry.CreatePath(pb);
                    ds.DrawGeometry(g, ink, width, round);
                }
                break;
            case PdfAnnotationType.Redact:
                ds.FillRectangle(r.ToRect(), Microsoft.UI.Colors.Black);
                break;
            case PdfAnnotationType.FreeText:
            {
                if (a.Color is { IsVisible: true } paper) ds.FillRectangle(r.ToRect(), paper.ToColor());
                using var dashes = new CanvasStrokeStyle { CustomDashStyle = [4, 3] };
                ds.DrawRectangle(r.ToRect(), AccentColor, 1, dashes);
                break;
            }
        }
    }

    private void DrawSelection(CanvasDrawingSession ds)
    {
        if (Editor.Selected is not { } selected || Viewport.PageRect(selected.Page).IsNull) return;
        var (page, a) = selected;
        if (Editor.Editing is { } editing && editing.Annotation.Id == a.Id && a.Type == PdfAnnotationType.FreeText) return;
        var bounds = Editor.Ghost is { } g && g.Annotation.Id == a.Id ? g.Annotation.Bounds : a.Bounds;
        var accent = AccentColor;
        ds.DrawRectangle(Viewport.ToView(page, bounds).Inset(-2, -2).ToRect(), accent, 1);
        if (!PdfGeometry.IsResizable(a)) return;
        foreach (var corner in PdfGeometry.Corners(bounds))
        {
            var p = Viewport.ToView(page, corner).ToVector();
            ds.FillCircle(p, 4, Microsoft.UI.Colors.White);
            ds.DrawCircle(p, 4, accent, 1.5f);
        }
    }

    /// <summary>The rectangular selection: black dashes on white, with eight handles.</summary>
    private void DrawMarquee(CanvasDrawingSession ds)
    {
        if (Editor.Marquee is not { } marquee || Viewport.PageRect(marquee.Page).IsNull) return;
        var r = Viewport.ToView(marquee.Page, marquee.Rect).ToRect();
        using var dashes = new CanvasStrokeStyle { CustomDashStyle = [4, 4] };
        ds.DrawRectangle(r, Microsoft.UI.Colors.White, 1);
        ds.DrawRectangle(r, Microsoft.UI.Colors.Black, 1, dashes);
        foreach (var handle in PdfGeometry.MarqueeHandles(marquee.Rect))
        {
            var p = Viewport.ToView(marquee.Page, handle.Point);
            var box = new Rect(p.X - 3.5, p.Y - 3.5, 7, 7);
            ds.FillRectangle(box, Microsoft.UI.Colors.White);
            ds.DrawRectangle(box, Microsoft.UI.Colors.Black, 1);
        }
    }

    /// <summary>Yellow alignment lines across the page while an annotation is moved.</summary>
    private void DrawGuides(CanvasDrawingSession ds)
    {
        if (Editor.Ghost is not { } ghost || Viewport.PageRect(ghost.Page).IsNull) return;
        var box = Viewport.PageInfo(ghost.Page).CropBox;
        foreach (var guide in Editor.Guides)
        {
            var a = guide.Vertical ? new PointD(guide.Position, box.MinY) : new PointD(box.MinX, guide.Position);
            var b = guide.Vertical ? new PointD(guide.Position, box.MaxY) : new PointD(box.MaxX, guide.Position);
            ds.DrawLine(Viewport.ToView(ghost.Page, a).ToVector(), Viewport.ToView(ghost.Page, b).ToVector(), SystemYellow, 1);
        }
    }

    /// <summary>The line from an annotation to its note in the gutter.</summary>
    private void DrawLeader(CanvasDrawingSession ds)
    {
        if (!_editorIsNote || _editor is not { Visibility: Visibility.Visible } note || _leaderColor is not { } color) return;
        if (Viewport.PageRect(_editorPage).IsNull) return;
        var from = Viewport.ToView(_editorPage, _editorBounds).Center;
        double left = Canvas.GetLeft(note), top = Canvas.GetTop(note);
        double x = left + NoteWidth / 2 < from.X ? left + NoteWidth : left;
        ds.DrawLine(from.ToVector(), new System.Numerics.Vector2((float)x, (float)(top + NoteHeight / 2)), color.ToColor(), 1.5f);
    }

    /// <summary>Tools > Show Magnifier: 240 × 120, the page re-rendered at the loupe's magnification under the pointer.</summary>
    private void DrawLoupe(CanvasDrawingSession ds, double raster)
    {
        if (Editor.PointerLocation is not { } p || Viewport.PageAt(p) is var page && page < 0) return;
        const double width = 240, height = 120;
        var box = new Rect(p.X - width / 2, p.Y - height / 2, width, height);
        var paper = Viewport.PageRect(page);
        var size = Viewport.PageInfo(page).DisplaySize;
        double pps = Viewport.Scale * Editor.LoupeMagnification * raster;
        int w = (int)Math.Ceiling(width * raster), h = (int)Math.Ceiling(height * raster);
        int x = (int)Math.Round((p.X - paper.X) / Viewport.Scale * pps - width * raster / 2);
        int y = (int)Math.Round((p.Y - paper.Y) / Viewport.Scale * pps - height * raster / 2);
        var bgra = new byte[w * h * 4];
        Document.Pdf.RenderBgra(page, pps, x, y, w, h, bgra, new PdfRenderOptions { Skip = Editor.HiddenAnnotations(page) });
        using var image = Bitmap(bgra, w, h);
        using var shape = CanvasGeometry.CreateRoundedRectangle(ds, box, 7.5f, 7.5f);
        using (ds.CreateLayer(1f, shape))
        {
            ds.FillRectangle(box, BackgroundColor);
            var shown = new Rect(box.X - x / raster, box.Y - y / raster, size.Width * pps / raster, size.Height * pps / raster);
            shown.Intersect(box);
            if (!shown.IsEmpty)
                using (ds.CreateLayer(1f, shown))
                    ds.DrawImage(image, box, image.Bounds);
        }
        var frame = new Rect(box.X + 2.5, box.Y + 2.5, box.Width - 5, box.Height - 5);
        ds.DrawRoundedRectangle(frame, 7.5f, 7.5f, Microsoft.UI.Colors.Black, 5);
        ds.DrawRoundedRectangle(frame, 7.5f, 7.5f, WinColor.FromArgb(255, 238, 237, 242), 3);
    }

    /// <summary>The canvas as it is on screen, rendered without waiting for background tiles (snapshot mode).</summary>
    public RGBABuffer RenderSnapshot()
    {
        var device = CanvasDevice.GetSharedDevice();
        int w = Math.Max(1, (int)Viewport.ViewSize.Width), h = Math.Max(1, (int)Viewport.ViewSize.Height);
        using var target = new CanvasRenderTarget(device, w, h, 96);
        _synchronous = true;
        try
        {
            using (var ds = target.CreateDrawingSession()) DrawContent(ds, target);
        }
        finally
        {
            _synchronous = false;
        }
        return Win2DExtensions.FromPremultipliedBgra(target.GetPixelBytes(), w, h);
    }

    // MARK: Scroll bars

    private void UpdateScrollBars()
    {
        _updatingBars = true;
        try
        {
            var vp = Viewport;
            Set(_hBar, vp.MaxScrollX, vp.ViewSize.Width, vp.ScrollX);
            Set(_vBar, vp.MaxScrollY, vp.ViewSize.Height, vp.ScrollY);
        }
        finally
        {
            _updatingBars = false;
        }

        static void Set(ScrollBar bar, double max, double view, double value)
        {
            bar.Maximum = max;
            bar.ViewportSize = view;
            bar.LargeChange = view * 0.9;
            bar.SmallChange = 40;
            bar.Value = value;
            bar.Visibility = max > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // MARK: Pointer

    private static PointD ToPoint(Point p) => new(p.X, p.Y);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        if (!pt.Properties.IsLeftButtonPressed) return;
        Focus(FocusState.Pointer);
        PointerDown(pt.Position, ViewInput.Mods(e.KeyModifiers), _clicks.Count(pt));
        if (_gesture is not null) _canvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(_canvas).Position;
        if (_gesture is not null) PointerDrag(position, ViewInput.Mods(e.KeyModifiers));
        else Hover(position);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_gesture is null) return;
        PointerUp(e.GetCurrentPoint(_canvas).Position, ViewInput.Mods(e.KeyModifiers));
        _canvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    /// <summary>Mouse down at a view point (also driven by the snapshot harness).</summary>
    internal void PointerDown(Point view, KeyModifiers mods, int clickCount)
    {
        _lastView = view;
        _pointer = view;
        _gesture = Editor.PointerPressed(ToPoint(view), mods, clickCount);
        UpdateCursor();
    }

    internal void PointerDrag(Point view, KeyModifiers mods)
    {
        if (_gesture is null) return;
        AutoScroll(view);
        _lastView = view;
        _pointer = view;
        _gesture.Move(ToPoint(view), mods);
        UpdateCursor();
    }

    internal void PointerUp(Point view, KeyModifiers mods)
    {
        var g = _gesture;
        _gesture = null;
        _pointer = view;
        g?.End(ToPoint(view), mods);
        Editor.PointerMoved(ToPoint(view));
        UpdateCursor();
    }

    internal void Hover(Point view)
    {
        _pointer = view;
        Editor.PointerMoved(ToPoint(view));
        UpdateCursor();
    }

    /// <summary>NSView.autoscroll: dragging past an edge scrolls the content.</summary>
    private void AutoScroll(Point view)
    {
        double dx = view.X < 0 ? view.X : view.X > Viewport.ViewSize.Width ? view.X - Viewport.ViewSize.Width : 0;
        double dy = view.Y < 0 ? view.Y : view.Y > Viewport.ViewSize.Height ? view.Y - Viewport.ViewSize.Height : 0;
        if (dx != 0 || dy != 0) Viewport.ScrollBy(Math.Clamp(dx, -40, 40), Math.Clamp(dy, -40, 40));
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        Wheel(pt.Position, pt.Properties.MouseWheelDelta, pt.Properties.IsHorizontalMouseWheel, e.KeyModifiers);
        e.Handled = true;
    }

    /// <summary>Mouse wheel / touchpad: scroll; Ctrl (and touchpad pinch) zooms about the pointer, or sets the loupe level.</summary>
    internal void Wheel(Point view, int delta, bool horizontal, VirtualKeyModifiers mods)
    {
        if (mods.HasFlag(VirtualKeyModifiers.Control))
        {
            if (Editor.MagnifierOn) Editor.MagnifyLoupe(delta / 1200.0);
            else
            {
                Viewport.Magnify(Math.Pow(1.2, delta / 120.0), ToPoint(view));
                // A pinch that ends within 0.005 of fit re-enables sticky fit.
                _pinchTimer.Stop();
                _pinchTimer.Start();
            }
        }
        else if (horizontal) Viewport.ScrollBy(delta * 0.5, 0);
        else if (mods.HasFlag(VirtualKeyModifiers.Shift)) Viewport.ScrollBy(-delta * 0.5, 0);
        else Viewport.Wheel(0, -delta * 0.5);
    }

    private void UpdateCursor()
    {
        var kind = _pointer is { } p ? Editor.CursorAt(ToPoint(p)) : PdfCursor.Arrow;
        if (!_cursors.TryGetValue(kind, out var cursor))
        {
            cursor = InputSystemCursor.Create(kind switch
            {
                PdfCursor.IBeam => InputSystemCursorShape.IBeam,
                PdfCursor.Crosshair => InputSystemCursorShape.Cross,
                PdfCursor.PointingHand => InputSystemCursorShape.Hand,
                PdfCursor.ResizeLeftRight => InputSystemCursorShape.SizeWestEast,
                PdfCursor.ResizeUpDown => InputSystemCursorShape.SizeNorthSouth,
                PdfCursor.ResizeDiagonalUp => InputSystemCursorShape.SizeNortheastSouthwest,
                PdfCursor.ResizeDiagonalDown => InputSystemCursorShape.SizeNorthwestSoutheast,
                // Windows has no open/closed hand system cursors: the move cursor stands in (inferred substitute).
                PdfCursor.OpenHand or PdfCursor.ClosedHand => InputSystemCursorShape.SizeAll,
                _ => InputSystemCursorShape.Arrow,
            });
            _cursors[kind] = cursor;
        }
        ProtectedCursor = cursor;
    }

    // MARK: Keyboard

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        // Keys typed in an editor stay there.
        if (e.Handled || _editor is not null && e.OriginalSource is DependencyObject d && IsWithin(d, _editor))
        {
            base.OnKeyDown(e);
            return;
        }
        var mods = ViewInput.CurrentMods();
        EditorKey? key = e.Key switch
        {
            VirtualKey.Back => EditorKey.Backspace,
            VirtualKey.Delete => EditorKey.ForwardDelete,
            VirtualKey.Escape => EditorKey.Escape,
            VirtualKey.Left => EditorKey.Left,
            VirtualKey.Right => EditorKey.Right,
            VirtualKey.Up => EditorKey.Up,
            VirtualKey.Down => EditorKey.Down,
            _ => null,
        };
        if (key is { } k && Editor.KeyDown(k, mods) || Scroll(e.Key, mods))
        {
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Arrows, Page Up/Down, Home, End and Space without a selection move through the document (inferred).</summary>
    private bool Scroll(VirtualKey key, KeyModifiers mods)
    {
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Alt) || Viewport.PageCount == 0) return false;
        bool paged = Viewport.Mode != PdfDisplayMode.Continuous;
        switch (key)
        {
            case VirtualKey.Up: Viewport.Wheel(0, -40); break;
            case VirtualKey.Down: Viewport.Wheel(0, 40); break;
            case VirtualKey.Left when Viewport.MaxScrollX > 0.5: Viewport.ScrollBy(-40, 0); break;
            case VirtualKey.Right when Viewport.MaxScrollX > 0.5: Viewport.ScrollBy(40, 0); break;
            case VirtualKey.Left when paged: Viewport.PageUp(); break;
            case VirtualKey.Right when paged: Viewport.PageDown(); break;
            case VirtualKey.PageUp: Viewport.PageUp(); break;
            case VirtualKey.PageDown: Viewport.PageDown(); break;
            case VirtualKey.Space: if (mods.HasFlag(KeyModifiers.Shift)) Viewport.PageUp(); else Viewport.PageDown(); break;
            case VirtualKey.Home: Viewport.GoToPage(0); break;
            case VirtualKey.End: Viewport.GoToPage(Viewport.PageCount - 1); break;
            default: return false;
        }
        return true;
    }

    // MARK: IPdfHost

    public void Invalidate() => _canvas.Invalidate();
    public void Beep() => ViewInput.Beep();
    public void CursorChanged() => UpdateCursor();

    public async void OpenLink(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u)) await Launcher.LaunchUriAsync(u);
    }

    public void SetClipboard(string? text, RGBABuffer? image)
    {
        if (image is not null) ImageClipboard.Copy(_window(), image, App.Codec);
        else ImageClipboard.CopyText(_window(), text ?? "");
    }

    public long ClipboardSequence => ImageClipboard.SequenceNumber;

    /// <summary>Detected data and links that are not web, mail or phone addresses: nothing opens without a choice.</summary>
    public void ShowDetectorMenu(PdfDetection detection, PointD viewPoint)
    {
        var menu = new MenuFlyout();
        if (detection.Uri is { } uri && PdfDetectors.CanOpen(uri))
        {
            var title = uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? "New Email"
                : uri.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ? "Call" : "Open Link";
            var open = new MenuFlyoutItem { Text = title };
            open.Click += (_, _) => OpenLink(uri);
            menu.Items.Add(open);
        }
        var copy = new MenuFlyoutItem { Text = "Copy" };
        copy.Click += (_, _) => SetClipboard(detection.Text, null);
        menu.Items.Add(copy);
        menu.ShowAt(_canvas, new FlyoutShowOptions { Position = new Point(viewPoint.X, viewPoint.Y) });
    }

    // MARK: Note and text box editors

    private static TextBox EditorBox(Brush background, Brush foreground)
    {
        var box = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0,
            BorderThickness = new Thickness(0), Background = background, Foreground = foreground, IsSpellCheckEnabled = false,
        };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in (string[])["TextControlBackground", "TextControlBackgroundFocused", "TextControlBackgroundPointerOver"])
            box.Resources[key] = background;
        foreach (var key in (string[])["TextControlForeground", "TextControlForegroundFocused", "TextControlForegroundPointerOver"])
            box.Resources[key] = foreground;
        foreach (var key in (string[])["TextControlBorderBrush", "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver"])
            box.Resources[key] = clear;
        return box;
    }

    /// <summary>A sticky note in the page gutter, joined to the annotation by a leader line (PVPDFPopupStickyNoteView).</summary>
    public void ShowNoteEditor(int page, PdfAnnotation annotation)
    {
        var fill = new SolidColorBrush(WinColor.FromArgb(255, 255, 235, 107));
        var box = EditorBox(new SolidColorBrush(Microsoft.UI.Colors.Transparent), new SolidColorBrush(Microsoft.UI.Colors.Black));
        box.Text = annotation.Contents;
        box.FontSize = 12;
        box.Padding = new Thickness(6, 4, 6, 4);
        var note = new Border
        {
            Child = box, Width = NoteWidth, Height = NoteHeight, CornerRadius = new CornerRadius(2), Background = fill,
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(WinColor.FromArgb(255, 229, 201, 99)),
        };
        var c = annotation.Color ?? ToolState.SystemYellow;
        _leaderColor = annotation.Type == PdfAnnotationType.Highlight ? new RGBAColor(1, 59 / 255.0, 48 / 255.0)
            : new RGBAColor(c.R * 0.9, c.G * 0.9, c.B * 0.9);
        _editorAnnotation = annotation;
        _editorIsNote = true;
        ShowEditor(note, box, page, annotation.Bounds);
    }

    public void ShowTextEditor(int page, PdfAnnotation annotation)
    {
        var foreground = new SolidColorBrush((annotation.FontColor ?? RGBAColor.Black).ToColor());
        var box = EditorBox(new SolidColorBrush(WinColor.FromArgb(230, 255, 255, 255)), foreground);
        box.Text = annotation.Contents;
        box.FontFamily = new FontFamily(annotation.FontName switch { "TiRo" => "Times New Roman", "Cour" => "Courier New", _ => "Arial" });
        box.TextAlignment = Alignment(annotation.Alignment);
        _editorFontPoints = annotation.FontSize;
        _editorAnnotation = annotation;
        ShowEditor(box, box, page, annotation.Bounds);
    }

    private static Microsoft.UI.Xaml.TextAlignment Alignment(PdfTextAlignment a) => a switch
    {
        PdfTextAlignment.Center => Microsoft.UI.Xaml.TextAlignment.Center,
        PdfTextAlignment.Right => Microsoft.UI.Xaml.TextAlignment.Right,
        _ => Microsoft.UI.Xaml.TextAlignment.Left,
    };

    private static string Lines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    public string? CloseAnnotationEditor()
    {
        if (_editor is null || _editorIsField || _editorText is null || _editorAnnotation is not { } annotation) return null;
        var text = Lines(_editorText.Text);
        RemoveEditor();
        // Unchanged text keeps its original line breaks.
        return text == Lines(annotation.Contents) ? annotation.Contents : text;
    }

    // MARK: Form field editors

    public void ShowFieldEditor(int page, PdfWidget widget)
    {
        _editorWidget = widget;
        _editorIsField = true;
        _editorFontPoints = widget.FontSize > 0 ? widget.FontSize : Math.Min(12, widget.Bounds.Height * 0.65);
        var black = new SolidColorBrush(Microsoft.UI.Colors.Black);
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        switch (widget.Type)
        {
            case PdfWidgetType.Text when widget.Password:
            {
                var password = new PasswordBox { Password = widget.Value, MinHeight = 0, MinWidth = 0, Padding = new Thickness(2) };
                if (widget.MaxLength > 0) password.MaxLength = widget.MaxLength;
                ShowEditor(password, null, page, widget.Bounds);
                break;
            }
            case PdfWidgetType.Text:
            {
                var box = EditorBox(white, black);
                box.AcceptsReturn = widget.Multiline;
                box.TextWrapping = widget.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
                if (widget.MaxLength > 0) box.MaxLength = widget.MaxLength;
                box.Padding = new Thickness(2, 0, 2, 0);
                box.TextAlignment = Alignment(widget.Alignment);
                box.VerticalContentAlignment = widget.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
                box.Text = widget.Value;
                ShowEditor(box, box, page, widget.Bounds);
                break;
            }
            case PdfWidgetType.ComboBox:
            {
                var combo = new ComboBox
                {
                    IsEditable = widget.Editable, MinHeight = 0, MinWidth = 0, Padding = new Thickness(4, 0, 0, 0),
                    ItemsSource = widget.Options.Select(o => o.Label).ToList(),
                };
                int at = widget.Options.ToList().FindIndex(o => o.Value == widget.Value);
                combo.SelectedIndex = at;
                if (widget.Editable && at < 0) combo.Loaded += (_, _) => combo.Text = widget.Value;
                if (!widget.Editable)
                {
                    combo.Loaded += (_, _) => combo.IsDropDownOpen = true;
                    // Picking from the list is the commit (a popup menu in Preview).
                    combo.DropDownClosed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(_editor, combo)) CommitAndFocus(); });
                }
                ShowEditor(combo, null, page, widget.Bounds);
                break;
            }
            default:
            {
                var list = new ListView
                {
                    SelectionMode = widget.MultiSelect ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single,
                    ItemsSource = widget.Options.Select(o => o.Label).ToList(), Background = white,
                    BorderThickness = new Thickness(1), BorderBrush = black,
                };
                list.Loaded += (_, _) =>
                {
                    foreach (var value in widget.Selected)
                    {
                        int i = widget.Options.ToList().FindIndex(o => o.Value == value);
                        if (i < 0) continue;
                        if (widget.MultiSelect) list.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(i, 1));
                        else list.SelectedIndex = i;
                    }
                    if (!widget.MultiSelect)
                        list.SelectionChanged += (_, _) => DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(_editor, list)) CommitAndFocus(); });
                };
                ShowEditor(list, null, page, widget.Bounds);
                break;
            }
        }
    }

    public IReadOnlyList<string>? CloseFieldEditor()
    {
        if (_editor is null || !_editorIsField || _editorWidget is not { } widget) return null;
        string Value(string label) => widget.Options.FirstOrDefault(o => o.Label == label) is { Value: { } v } ? v : label;
        IReadOnlyList<string>? values = _editor switch
        {
            TextBox box => [Lines(box.Text)],
            PasswordBox password => [password.Password],
            ComboBox { SelectedItem: string label } => [Value(label)],
            ComboBox { IsEditable: true } combo => [Value(combo.Text)],
            ListView list => list.SelectedItems.OfType<string>().Select(Value).ToList(),
            _ => null,
        };
        RemoveEditor();
        return values;
    }

    /// <summary>Text typed into the open editor (snapshot harness).</summary>
    internal bool TypeInEditor(string text)
    {
        if (_editorText is { } box) box.Text = text;
        else if (_editor is PasswordBox password) password.Password = text;
        else if (_editor is ComboBox combo) combo.SelectedItem = text;
        else return false;
        return true;
    }

    // MARK: Editor placement and focus

    private void ShowEditor(FrameworkElement element, TextBox? text, int page, RectD bounds)
    {
        RemoveEditorElement();
        _editor = element;
        _editorText = text;
        _editorPage = page;
        _editorBounds = bounds;
        element.PreviewKeyDown += OnEditorKeyDown;
        element.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() => CommitIfFocusLeft(element));
        _overlay.Children.Add(element);
        UpdateEditorLayout();
        element.Loaded += (_, _) =>
        {
            if (!ReferenceEquals(_editor, element)) return;
            (_editorText ?? (Control)element).Focus(FocusState.Programmatic);
            _editorText?.SelectAll();
        };
        _canvas.Invalidate();
    }

    private void RemoveEditorElement()
    {
        if (_editor is not { } element) return;
        _editor = null;
        _overlay.Children.Remove(element);
    }

    private void RemoveEditor()
    {
        RemoveEditorElement();
        _editorText = null;
        _editorAnnotation = null;
        _editorWidget = null;
        _editorIsNote = _editorIsField = false;
        _leaderColor = null;
        _canvas.Invalidate();
    }

    private void OnEditorKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = ViewInput.CurrentMods().HasFlag(KeyModifiers.Shift);
        if (e.Key == VirtualKey.Escape)
        {
            if (sender is ComboBox { IsDropDownOpen: true }) return;
            e.Handled = true;
            if (_editorIsField) Editor.CancelFieldEditing();
            else Editor.EndEditing();
            Focus(FocusState.Programmatic);
        }
        else if (e.Key == VirtualKey.Tab && _editorIsField)
        {
            e.Handled = true;
            Editor.FocusNextField(backwards: shift);
            if (_editor is null) Focus(FocusState.Programmatic);
        }
        else if (e.Key == VirtualKey.Enter && _editorIsField && _editorWidget is { Multiline: false }
                 && sender is not ComboBox { IsDropDownOpen: true })
        {
            e.Handled = true;
            CommitAndFocus();
        }
    }

    private void CommitAndFocus()
    {
        Editor.EndEditing();
        Focus(FocusState.Programmatic);
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, ancestor)) return true;
        return false;
    }

    /// <summary>Commits when focus moves elsewhere in the window; popups of the editor itself keep it open.</summary>
    private void CommitIfFocusLeft(FrameworkElement element)
    {
        if (!ReferenceEquals(_editor, element) || XamlRoot?.Content is not { } content) return;
        if (FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused) return;
        if (IsWithin(focused, element) || !IsWithin(focused, content)) return;
        Editor.EndEditing();
    }

    private void UpdateEditorLayout()
    {
        if (_editor is not { } element) return;
        var paper = Viewport.PageRect(_editorPage);
        element.Visibility = paper.IsNull ? Visibility.Collapsed : Visibility.Visible;
        if (paper.IsNull) return;
        var r = Viewport.ToView(_editorPage, _editorBounds);
        if (_editorIsNote)
        {
            // In the gutter on the side of the page with more room, else beside the annotation.
            var view = Viewport.ViewSize;
            double x = paper.MinX > view.Width - paper.MaxX ? paper.MinX - NoteWidth - 12 : paper.MaxX + 12;
            if (x < 4 || x + NoteWidth > view.Width - 4) x = Math.Min(Math.Max(r.MaxX + 24, 4), view.Width - NoteWidth - 4);
            double y = Math.Min(Math.Max(r.MidY - NoteHeight / 2, 4), view.Height - NoteHeight - 4);
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            return;
        }
        Canvas.SetLeft(element, r.X);
        Canvas.SetTop(element, r.Y);
        element.Width = Math.Max(element is ComboBox ? 80 : 1, r.Width);
        element.Height = Math.Max(element is ListView ? 60 : 1, r.Height);
        if (element is Control control) control.FontSize = Math.Max(6, _editorFontPoints * Viewport.Scale);
    }

    /// <summary>GPU bitmaps by key; the least recently drawn are freed first.</summary>
    private sealed class BitmapCache(int capacity)
    {
        private readonly Dictionary<object, (Tile Tile, long Used)> _entries = [];
        private long _clock;

        public Tile? Get(object key)
        {
            if (!_entries.TryGetValue(key, out var e)) return null;
            _entries[key] = (e.Tile, ++_clock);
            return e.Tile;
        }

        public Tile Put(object key, Tile tile)
        {
            if (_entries.TryGetValue(key, out var old)) old.Tile.Bitmap.Dispose();
            _entries[key] = (tile, ++_clock);
            return tile;
        }

        /// <summary>Called between frames, never while the evicted bitmaps are being drawn.</summary>
        public void Trim()
        {
            if (_entries.Count <= capacity) return;
            foreach (var (key, e) in _entries.OrderBy(kv => kv.Value.Used).Take(_entries.Count - capacity).ToList())
            {
                e.Tile.Bitmap.Dispose();
                _entries.Remove(key);
            }
        }

        public void Clear()
        {
            foreach (var e in _entries.Values) e.Tile.Bitmap.Dispose();
            _entries.Clear();
        }
    }
}
