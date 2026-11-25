using PreviewCore;

namespace OpenPreview.Editing;

[Flags]
public enum KeyModifiers { None = 0, Shift = 1, Control = 2, Alt = 4 }

public enum EditorKey { Delete, Backspace, ForwardDelete, Escape, Left, Right, Up, Down }

/// <summary>Cursors of the image canvas (marqueeCursorForMouseLocation: and the tool cursors).</summary>
public enum CursorKind { Arrow, Crosshair, ResizeLeftRight, ResizeUpDown, OpenHand, ClosedHand }

/// <summary>What the editor needs from the on-screen canvas.</summary>
public interface ICanvasHost
{
    /// <summary>Image pixels per view point (DIP) at the current zoom.</summary>
    double PixelsPerPoint { get; }
    /// <summary>Visible area in image coordinates.</summary>
    RectD VisibleImageRect { get; }
    void Invalidate();
    void Beep();
    /// <summary>Scrolls by view points; positive <paramref name="dyUp"/> moves towards the top of the image.</summary>
    void ScrollByPoints(double dx, double dyUp);
    /// <summary>A selection gesture finished (the controller's onPageChange: subtitle, inspector).</summary>
    void SelectionDidChange();
    void CursorChanged();
    /// <summary>Shows an inline text editor over <paramref name="frame"/> (image coordinates) with the shape's text selected.</summary>
    void ShowTextEditor(MarkupShape shape, RectD frame);
    /// <summary>Removes the inline editor and returns its text (null when none is shown).</summary>
    string? CloseTextEditor();
}

/// <summary>One mouse drag, from press to release (the local dragLoop of ImageCanvasView).</summary>
public interface IPointerGesture
{
    /// <param name="p">Pointer in image coordinates (may lie outside the image).</param>
    /// <param name="viewPoint">Pointer in view points (Instant Alpha measures its drag distance there).</param>
    void Move(PointD p, KeyModifiers mods, PointD viewPoint);
    void End(PointD p, KeyModifiers mods);
}

/// <summary>
/// Selection, markup and tool handling of the image canvas without drawing: port of ImageCanvasView and the edit
/// commands of ImageContentController (macos/Sources/OpenPreview/ImageContent.swift). Coordinates are image pixels,
/// origin bottom-left. The WinUI canvas forwards pointer and key events here and draws what this exposes.
/// </summary>
public sealed class ImageEditor
{
    /// <summary>PVIKImageView2 loupe: default 3x, range 1.5...7.5.</summary>
    public const double LoupeMinimum = 1.5, LoupeMaximum = 7.5;

    private readonly ImageDocument _document;
    private readonly ToolState _tools;
    private readonly ICanvasHost _host;
    private readonly SignatureStore? _signatures;
    private ImageSelection? _selection;
    private Guid? _selectedShape;
    private List<MarkupShape>? _pendingMarkup;
    private readonly List<PointD> _lassoPoints = [];
    private bool _magnifierOn;
    private Action<PointD>? _eyedropper;
    private CursorKind? _gestureCursor;

    public ImageEditor(ImageDocument document, ToolState tools, ICanvasHost host, SignatureStore? signatures = null)
    {
        _document = document;
        _tools = tools;
        _host = host;
        _signatures = signatures;
    }

    public ImageDocument Document => _document;
    public ToolState Tools => _tools;
    private ImageFrame? Frame => _document.CurrentFrame;
    private double Ppp => _host.PixelsPerPoint;
    private RectD ImageBounds => Frame?.Bounds ?? RectD.Zero;

    // MARK: State shown by the canvas

    public event EventHandler? SelectionChanged;

    public ImageSelection? Selection
    {
        get => _selection;
        set
        {
            _selection = value;
            _host.Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Guid? SelectedShape
    {
        get => _selectedShape;
        set
        {
            var old = _selectedShape;
            _selectedShape = value;
            _host.Invalidate();
            if (value is { } id && id != old && Frame?.Markup.FirstOrDefault(s => s.Id == id) is { } s)
            {
                double k = Ppp;
                _tools.Sync(stroke: s.StrokeColor, fill: s.FillColor, width: s.LineWidth / k, font: s.FontName,
                    size: s.FontSize / k, text: s.TextColor);
            }
        }
    }

    /// <summary>Markup to draw: the live list during a drag, else the frame's.</summary>
    public IReadOnlyList<MarkupShape> Markup => _pendingMarkup ?? (IReadOnlyList<MarkupShape>?)Frame?.Markup ?? [];

    /// <summary>"W x H" pill at the pointer while a selection is dragged (PVIVSelectionRect updateDimensionsDisplay).</summary>
    public (string Text, PointD At)? DimensionLabel { get; private set; }

    /// <summary>Instant Alpha region shown in red while dragging.</summary>
    public SelectionMask? WandMask { get; private set; }

    /// <summary>Live Lasso / Smart Lasso path (image pixels).</summary>
    public IReadOnlyList<PointD> LassoPoints => _lassoPoints;
    public bool LassoIsSmart { get; private set; }
    /// <summary>Smart Lasso pen size in view points (TRPenOutline penSize 7...45).</summary>
    public double SmartLassoPenSize { get; set; } = SmartLasso.DefaultPenSize;

    /// <summary>Shape whose text is being edited inline (not drawn by the canvas meanwhile).</summary>
    public Guid? EditingShape { get; private set; }

    public PointD? MouseLocation { get; private set; }
    public double LoupeMagnification { get; private set; } = 3.0;

    public bool MagnifierOn
    {
        get => _magnifierOn;
        set { _magnifierOn = value; _host.Invalidate(); _host.CursorChanged(); }
    }

    /// <summary>One-shot sampling mode (Adjust Color's white-point dropper): the next click calls this with the image pixel.</summary>
    public Action<PointD>? EyedropperHandler
    {
        get => _eyedropper;
        set { _eyedropper = value; _host.CursorChanged(); }
    }

    // MARK: Content and tool changes

    /// <summary>The current frame changed (edit, undo, page switch): drop a selected shape that no longer exists.</summary>
    public void FrameChanged()
    {
        if (_selectedShape is { } s && Frame is { } f && !f.Markup.Any(m => m.Id == s)) SelectedShape = null;
        _host.Invalidate();
    }

    public void ClearSelection()
    {
        Selection = null;
        SelectedShape = null;
        WandMask = null;
        EndTextEditing();
    }

    public void ToolChanged()
    {
        if (_tools.Tool != Tool.InstantAlpha) WandMask = null;
        EndTextEditing();
        _host.CursorChanged();
        _host.Invalidate();
    }

    /// <summary>Restyles the selected shape when colours, widths or fonts change in the markup bar.</summary>
    public void StyleChanged()
    {
        if (_selectedShape is { } id && Frame is { } f && f.Markup.FindIndex(s => s.Id == id) is var i and >= 0)
        {
            var before = f.Markup[i];
            var s = before with
            {
                StrokeColor = _tools.StrokeColor,
                FillColor = _tools.FillColor,
                LineWidth = _tools.LineWidth * Ppp,
                FontName = _tools.FontName,
                FontSize = _tools.FontSize * Ppp,
                TextColor = _tools.TextColor,
            };
            if (s != before)
            {
                var shapes = f.Markup.ToList();
                shapes[i] = s;
                _document.Edit("Change of Annotation Properties", fr => { fr.Markup = shapes; return true; });
            }
        }
        _host.Invalidate();
    }

    // MARK: Geometry helpers

    /// <summary>Rectangle or ellipse selection (they have eight handles).</summary>
    public RectD? ResizableSelectionRect => _selection switch
    {
        ImageSelection.Rectangle r => r.Rect.Standardized(),
        ImageSelection.Ellipse e => e.Rect.Standardized(),
        _ => null,
    };

    /// <summary>Corners first (0 bottom-left, 1 bottom-right, 2 top-left, 3 top-right), then edge midpoints (4 left, 5 right, 6 bottom, 7 top).</summary>
    public static PointD[] SelectionHandlePoints(RectD r) =>
    [
        new(r.MinX, r.MinY), new(r.MaxX, r.MinY), new(r.MinX, r.MaxY), new(r.MaxX, r.MaxY),
        new(r.MinX, r.MidY), new(r.MaxX, r.MidY), new(r.MidX, r.MinY), new(r.MidX, r.MaxY),
    ];

    private int? SelectionHandle(PointD p)
    {
        if (ResizableSelectionRect is not { } r) return null;
        double tol = 4.5 * Ppp;
        var pts = SelectionHandlePoints(r);
        for (int i = 0; i < pts.Length; i++) if (pts[i].DistanceTo(p) <= tol) return i;
        return null;
    }

    public bool SelectionContains(PointD p)
    {
        switch (_selection)
        {
            case ImageSelection.Rectangle r:
                return r.Rect.Contains(p);
            case ImageSelection.Ellipse e:
            {
                var c = e.Rect.Standardized();
                if (!(c.Width > 0 && c.Height > 0)) return false;
                double dx = (p.X - c.MidX) / (c.Width / 2), dy = (p.Y - c.MidY) / (c.Height / 2);
                return dx * dx + dy * dy <= 1;
            }
            case ImageSelection.Mask { Value: var m }:
            {
                int x = (int)Math.Floor(p.X), row = m.Height - 1 - (int)Math.Floor(p.Y);
                return x >= 0 && x < m.Width && row >= 0 && row < m.Height && m.Bits[row * m.Width + x] != 0;
            }
            default:
                return false;
        }
    }

    /// <summary>Preview rounds image points to whole pixels (pixelAlignedImagePoint: floor(x + 0.5)).</summary>
    private static PointD PixelAligned(PointD p) => new(Math.Floor(p.X + 0.5), Math.Floor(p.Y + 0.5));

    private PointD ClampToImage(PointD p) => new(Math.Clamp(p.X, 0, ImageBounds.Width), Math.Clamp(p.Y, 0, ImageBounds.Height));

    /// <summary>Swift's rounded(): to nearest, halves away from zero.</summary>
    private static double Round(double v) => Math.Round(v, MidpointRounding.AwayFromZero);

    public static PointD[] HandlePoints(MarkupShape s)
    {
        if (s.Kind.IsLinear()) return [s.Start, s.End];
        var r = s.Bounds;
        return [new(r.MinX, r.MinY), new(r.MaxX, r.MinY), new(r.MinX, r.MaxY), new(r.MaxX, r.MaxY)];
    }

    private void ShowDimensions(RectD r, PointD p) =>
        DimensionLabel = ($"{(int)Round(r.Width)} x {(int)Round(r.Height)}", p);

    private static ImageSelection Shifted(ImageSelection s, double dx, double dy) => s switch
    {
        ImageSelection.Rectangle r => new ImageSelection.Rectangle(r.Rect.Offset(dx, dy)),
        ImageSelection.Ellipse e => new ImageSelection.Ellipse(e.Rect.Offset(dx, dy)),
        ImageSelection.Mask m => new ImageSelection.Mask(m.Value.Shifted((int)dx, (int)dy)),
        _ => s,
    };

    // MARK: Cursor and hover

    /// <summary>Marquee cursors: resize at handles, open hand inside a selection, crosshair for drawing tools.</summary>
    public CursorKind CursorAt(PointD p)
    {
        if (_gestureCursor is { } g) return g;
        if (_eyedropper is not null) return CursorKind.Crosshair;
        if (_selectedShape is null && _selection is not null)
        {
            if (SelectionHandle(p) is int h)
                return h switch { 4 or 5 => CursorKind.ResizeLeftRight, 6 or 7 => CursorKind.ResizeUpDown, _ => CursorKind.Crosshair };
            if (SelectionContains(p)) return CursorKind.OpenHand;
        }
        return _tools.Tool.Kind switch
        {
            ToolKind.RectangularSelection or ToolKind.EllipticalSelection or ToolKind.InstantAlpha or ToolKind.Lasso
                or ToolKind.SmartLasso or ToolKind.Shape or ToolKind.Sketch or ToolKind.Signature or ToolKind.Redact => CursorKind.Crosshair,
            _ => CursorKind.Arrow,
        };
    }

    public void PointerMoved(PointD p)
    {
        MouseLocation = p;
        _host.CursorChanged();
        if (_magnifierOn) _host.Invalidate();
    }

    public void PointerExited()
    {
        MouseLocation = null;
        if (_magnifierOn) _host.Invalidate();
    }

    /// <summary>Pinch while the loupe is on changes its level (magnify(with:) when magnifierOn).</summary>
    public void MagnifyLoupe(double delta)
    {
        LoupeMagnification = Math.Clamp(LoupeMagnification * (1 + delta), LoupeMinimum, LoupeMaximum);
        _host.Invalidate();
    }

    // MARK: Mouse

    /// <summary>mouseDown(with:): returns the drag to feed with moves until release, or null when the click is complete.</summary>
    public IPointerGesture? PointerPressed(PointD p, KeyModifiers mods, int clickCount, PointD viewPoint)
    {
        if (Frame is not { } f) return null;
        double tol = 5 * Ppp;

        if (_eyedropper is { } handler)
        {
            EyedropperHandler = null;
            handler(p);
            return null;
        }

        // Existing markup: handles first, then bodies (topmost wins).
        if (_selectedShape is { } id && f.Markup.FirstOrDefault(s => s.Id == id) is { } sel)
        {
            var hp = HandlePoints(sel);
            for (int h = 0; h < hp.Length; h++)
                if (hp[h].DistanceTo(p) <= tol * 1.5) return new ResizeShapeGesture(this, sel, h);
        }
        if (f.Markup.LastOrDefault(s => s.HitTest(p, tol)) is { } hit)
        {
            SelectedShape = hit.Id;
            Selection = null;
            if (clickCount == 2 && hit.Kind.HasText())
            {
                BeginTextEditing(hit);
                return null;
            }
            return new MoveShapeGesture(this, hit, p);
        }
        SelectedShape = null;
        EndTextEditing();

        switch (_tools.Tool.Kind)
        {
            case ToolKind.RectangularSelection or ToolKind.TextSelection or ToolKind.Redact:
                return new SelectionGesture(this, p, elliptical: false);
            case ToolKind.EllipticalSelection:
                return new SelectionGesture(this, p, elliptical: true);
            case ToolKind.InstantAlpha:
                return new InstantAlphaGesture(this, p, viewPoint);
            case ToolKind.Lasso or ToolKind.SmartLasso:
                return _selection is not null && SelectionContains(p)
                    ? new SelectionGesture(this, p, elliptical: false)
                    : new LassoGesture(this, p, smart: _tools.Tool.Kind == ToolKind.SmartLasso);
            case ToolKind.Shape:
                return new NewShapeGesture(this, _tools.Tool.ShapeKind, p);
            case ToolKind.Sketch:
                return new SketchGesture(this, p);
            case ToolKind.Signature:
                PlaceSignature(_tools.Tool.SignatureIndex, p);
                return null;
            default:   // note, highlight
                _host.Beep();
                return null;
        }
    }

    /// <summary>trackSelection(from:elliptical:): resize at a handle, move from inside, otherwise draw a new selection.</summary>
    private sealed class SelectionGesture : IPointerGesture
    {
        private enum Mode { Resize, Move, New }

        private readonly ImageEditor _e;
        private readonly Mode _mode;
        private readonly PointD _start, _anchor;
        private readonly bool _elliptical, _isEllipse;
        private readonly int _handle;
        private readonly RectD _r0, _base;
        private readonly ImageSelection? _original;

        private static readonly (int X, int Y)[] Directions = [(-1, -1), (1, -1), (-1, 1), (1, 1), (-1, 0), (1, 0), (0, -1), (0, 1)];

        public SelectionGesture(ImageEditor e, PointD start, bool elliptical)
        {
            _e = e;
            _start = start;
            _elliptical = elliptical;
            if (e.SelectionHandle(start) is int handle && e.ResizableSelectionRect is { } r0)
            {
                _mode = Mode.Resize;
                _handle = handle;
                _r0 = r0;
                _isEllipse = e._selection is ImageSelection.Ellipse;
            }
            else if (e._selection is { } original && e.SelectionContains(start))
            {
                _mode = Mode.Move;
                _original = original;
                _base = original.Bounds;
                e._gestureCursor = CursorKind.ClosedHand;
                e._host.CursorChanged();
            }
            else
            {
                _mode = Mode.New;
                e.Selection = null;
                _anchor = e.ClampToImage(PixelAligned(start));
            }
        }

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint)
        {
            double maxX = _e.ImageBounds.Width, maxY = _e.ImageBounds.Height;
            bool shift = mods.HasFlag(KeyModifiers.Shift);
            switch (_mode)
            {
                case Mode.Resize:
                {
                    var q = _e.ClampToImage(PixelAligned(p));
                    var (hx, hy) = Directions[_handle];
                    double minX = _r0.MinX, maxXr = _r0.MaxX, minY = _r0.MinY, maxYr = _r0.MaxY;
                    if (hx < 0) minX = q.X; else if (hx > 0) maxXr = q.X;
                    if (hy < 0) minY = q.Y; else if (hy > 0) maxYr = q.Y;
                    var r = new RectD(Math.Min(minX, maxXr), Math.Min(minY, maxYr), Math.Abs(maxXr - minX), Math.Abs(maxYr - minY));
                    if (shift && hx != 0 && hy != 0)
                    {
                        double side = Math.Max(r.Width, r.Height);
                        double ax = hx < 0 ? _r0.MaxX : _r0.MinX, ay = hy < 0 ? _r0.MaxY : _r0.MinY;
                        r = RectD.FromCorners(new PointD(ax, ay), new PointD(
                            Math.Min(Math.Max(ax + (q.X < ax ? -side : side), 0), maxX),
                            Math.Min(Math.Max(ay + (q.Y < ay ? -side : side), 0), maxY)));
                    }
                    _e.Selection = _isEllipse ? new ImageSelection.Ellipse(r) : new ImageSelection.Rectangle(r);
                    _e.ShowDimensions(r, p);
                    break;
                }
                case Mode.Move:
                {
                    // Whole-pixel steps, kept inside the image.
                    double dx = Round(p.X - _start.X), dy = Round(p.Y - _start.Y);
                    dx = Math.Min(Math.Max(dx, -_base.MinX), maxX - _base.MaxX);
                    dy = Math.Min(Math.Max(dy, -_base.MinY), maxY - _base.MaxY);
                    _e.Selection = Shifted(_original!, dx, dy);
                    break;
                }
                default:
                {
                    var r = RectD.FromCorners(_anchor, _e.ClampToImage(PixelAligned(p)));
                    if (shift)
                    {
                        double s = Math.Max(r.Width, r.Height);
                        r = new RectD(r.X, r.Y, s, s);
                    }
                    _e.Selection = _elliptical ? new ImageSelection.Ellipse(r) : new ImageSelection.Rectangle(r);
                    _e.ShowDimensions(r, p);
                    break;
                }
            }
        }

        public void End(PointD p, KeyModifiers mods)
        {
            switch (_mode)
            {
                case Mode.Resize:
                    _e.DimensionLabel = null;
                    _e._host.Invalidate();
                    break;
                case Mode.Move:
                    _e._gestureCursor = null;
                    _e._host.CursorChanged();
                    break;
                default:
                    _e.DimensionLabel = null;
                    if (RectD.FromCorners(_anchor, _e.ClampToImage(PixelAligned(p))).Width < 1 || (_e._selection?.Bounds.Height ?? 0) < 1)
                        _e.Selection = null;
                    _e._host.Invalidate();
                    break;
            }
            _e._host.SelectionDidChange();
        }
    }

    /// <summary>_trackSelectMagicWand: tolerance grows with the drag distance in view points (distance / 150).</summary>
    private sealed class InstantAlphaGesture : IPointerGesture
    {
        private readonly ImageEditor _e;
        private readonly RGBABuffer _buffer;
        private readonly PointD _seed, _viewStart;

        public InstantAlphaGesture(ImageEditor e, PointD seed, PointD viewStart)
        {
            _e = e;
            _buffer = e.Frame!.Adjusted();
            _seed = seed;
            _viewStart = viewStart;
            Update(0);
        }

        private void Update(double distance)
        {
            _e.WandMask = InstantAlpha.Mask(_buffer, _seed, InstantAlpha.Tolerance(distance));
            _e._host.Invalidate();
        }

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint) => Update(viewPoint.DistanceTo(_viewStart));

        public void End(PointD p, KeyModifiers mods)
        {
            var m = _e.WandMask;
            _e.WandMask = null;
            if (m is not null && !m.IsEmpty) _e.Selection = new ImageSelection.Mask(m);
            _e._host.Invalidate();
        }
    }

    /// <summary>_trackSelectLasso: / _trackSelectSmartLasso: freehand path; release closes it.</summary>
    private sealed class LassoGesture : IPointerGesture
    {
        private readonly ImageEditor _e;
        private readonly bool _smart;

        public LassoGesture(ImageEditor e, PointD start, bool smart)
        {
            _e = e;
            _smart = smart;
            e.Selection = null;
            e.LassoIsSmart = smart;
            e._lassoPoints.Clear();
            e._lassoPoints.Add(e.ClampToImage(start));
        }

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint)
        {
            var q = _e.ClampToImage(p);
            if (_e._lassoPoints.Count > 0 && q.DistanceTo(_e._lassoPoints[^1]) < PreviewCore.Lasso.MinPointDistance) return;
            _e._lassoPoints.Add(q);
            _e._host.Invalidate();
        }

        public void End(PointD p, KeyModifiers mods)
        {
            var pts = _e._lassoPoints.ToArray();
            _e._lassoPoints.Clear();
            _e._host.Invalidate();
            _e.FinishLasso(pts, _smart);
        }
    }

    private void FinishLasso(IReadOnlyList<PointD> pts, bool smart)
    {
        if (Frame is not { } f || pts.Count < 3) return;
        int w = f.Base.Width, h = f.Base.Height;
        var m = smart
            ? PreviewCore.SmartLasso.Mask(f.Adjusted(), pts, SmartLassoPenSize * Ppp)
            : PreviewCore.Lasso.Mask(pts, w, h);
        if (!m.IsEmpty) Selection = new ImageSelection.Mask(m);
        _host.SelectionDidChange();
    }

    /// <summary>
    /// Snapshot-mode hook (debugLasso in ImageContent.swift): a closed circular lasso, radius a quarter of the shorter
    /// side, through the same finishing code as a drag.
    /// </summary>
    public void DebugLasso(bool smart)
    {
        if (Frame is not { } f) return;
        var c = new PointD(f.PixelSize.Width / 2, f.PixelSize.Height / 2);
        double r = Math.Min(f.PixelSize.Width, f.PixelSize.Height) / 4;
        var pts = Enumerable.Range(0, 90).Select(i => new PointD(c.X + r * Math.Cos(i * Math.PI / 45), c.Y + r * Math.Sin(i * Math.PI / 45))).ToArray();
        FinishLasso(pts, smart);
    }

    /// <summary>trackNewShape: drag out a shape; a click (or a tiny drag) drops one 120 points wide.</summary>
    private sealed class NewShapeGesture : IPointerGesture
    {
        private readonly ImageEditor _e;
        private readonly MarkupKind _kind;
        private readonly PointD _start;
        private readonly List<MarkupShape> _base;
        private MarkupShape _shape;
        private bool _moved;

        public NewShapeGesture(ImageEditor e, MarkupKind kind, PointD start)
        {
            _e = e;
            _kind = kind;
            _start = start;
            _base = e.Frame?.Markup.ToList() ?? [];
            var shape = kind.IsLinear() ? MarkupShape.Linear(kind, start, start) : new MarkupShape(kind, new RectD(start.X, start.Y, 0, 0));
            shape = e._tools.Style(shape);
            shape = shape with { LineWidth = shape.LineWidth * e.Ppp, FontSize = shape.FontSize * e.Ppp };
            if (kind is MarkupKind.Text or MarkupKind.SpeechBubble)
                shape = shape with
                {
                    TextColor = e._tools.TextColor == RGBAColor.Black && kind == MarkupKind.Text ? ToolState.SystemRed : e._tools.TextColor,
                    Text = "Text",
                };
            if (kind == MarkupKind.Mask) shape = shape with { FillColor = RGBAColor.Clear };
            _shape = shape;
        }

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint)
        {
            _moved = true;
            if (_kind.IsLinear())
            {
                _shape = _shape with { End = p, Bounds = RectD.FromCorners(_start, p) };
            }
            else
            {
                var r = RectD.FromCorners(_start, p);
                if (mods.HasFlag(KeyModifiers.Shift))
                {
                    double s = Math.Max(r.Width, r.Height);
                    r = new RectD(r.X, r.Y, s, s);
                }
                _shape = _shape with { Bounds = r };
            }
            _e._pendingMarkup = [.. _base, _shape];
            _e._host.Invalidate();
        }

        public void End(PointD p, KeyModifiers mods)
        {
            _e._pendingMarkup = null;
            double ppp = _e.Ppp;
            if (!_moved || _shape.Frame.Width < 3 * ppp && _shape.Frame.Height < 3 * ppp)
            {
                // Click without drag: drop a default-sized shape like Preview does.
                double side = 120 * ppp;
                if (_kind.IsLinear())
                {
                    var a = new PointD(p.X - side / 2, p.Y);
                    var b = new PointD(p.X + side / 2, p.Y);
                    _shape = _shape with { Start = a, End = b, Bounds = RectD.FromCorners(a, b) };
                }
                else
                {
                    double h = _kind == MarkupKind.Text ? side / 3 : side;
                    _shape = _shape with { Bounds = new RectD(p.X - side / 2, p.Y - h / 2, side, h) };
                }
            }
            var final = _shape;
            _e._document.Edit($"Add {_kind.Title()}", f => { f.Markup.Add(final); return true; });
            _e.SelectedShape = final.Id;
            if (_kind.HasText()) _e.BeginTextEditing(final);
        }
    }

    private sealed class SketchGesture : IPointerGesture
    {
        private readonly ImageEditor _e;
        private readonly List<MarkupShape> _base;
        private readonly List<PointD> _points;
        private MarkupShape _shape;

        public SketchGesture(ImageEditor e, PointD start)
        {
            _e = e;
            _base = e.Frame?.Markup.ToList() ?? [];
            _points = [start];
            _shape = Styled(MarkupShape.Sketch([_points.ToArray()]));
        }

        private MarkupShape Styled(MarkupShape s)
        {
            s = _e._tools.Style(s);
            return s with { LineWidth = s.LineWidth * _e.Ppp };
        }

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint)
        {
            _points.Add(p);
            _shape = _shape with { Strokes = [_points.ToArray()] };
            _e._pendingMarkup = [.. _base, _shape];
            _e._host.Invalidate();
        }

        public void End(PointD p, KeyModifiers mods)
        {
            _e._pendingMarkup = null;
            var final = Styled(MarkupShape.Sketch([_points.ToArray()])) with { Id = _shape.Id };
            _e._document.Edit("Add Sketch", f => { f.Markup.Add(final); return true; });
        }
    }

    private void PlaceSignature(int index, PointD p)
    {
        if (_signatures is null || index < 0 || index >= _signatures.Signatures.Count) return;
        var sig = _signatures.Signatures[index];
        double width = 200 * Ppp;
        var shape = MarkupShape.Sketch(sig.StrokesFitting(width, p)) with
        {
            StrokeColor = RGBAColor.Black,
            LineWidth = Math.Max(1.5 * Ppp, 1),
        };
        _document.Edit("Add Signature", f => { f.Markup.Add(shape); return true; });
        SelectedShape = shape.Id;
    }

    private sealed class MoveShapeGesture(ImageEditor e, MarkupShape shape, PointD start) : IPointerGesture
    {
        private readonly List<MarkupShape> _base = e.Frame?.Markup.ToList() ?? [];
        private bool _moved;

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint)
        {
            int i = _base.FindIndex(s => s.Id == shape.Id);
            if (i < 0) return;
            _moved = true;
            var shapes = _base.ToList();
            shapes[i] = shape.Applying(AffineTransform.Translation(p.X - start.X, p.Y - start.Y));
            e._pendingMarkup = shapes;
            e._host.Invalidate();
        }

        public void End(PointD p, KeyModifiers mods)
        {
            if (_moved && e._pendingMarkup is { } final)
            {
                e._pendingMarkup = null;
                e._document.Edit("Move", f => { f.Markup = final; return true; });
            }
            e._pendingMarkup = null;
        }
    }

    private sealed class ResizeShapeGesture : IPointerGesture
    {
        private readonly ImageEditor _e;
        private readonly MarkupShape _shape;
        private readonly int _handle;
        private readonly List<MarkupShape> _base;
        private readonly PointD[] _anchors;

        public ResizeShapeGesture(ImageEditor e, MarkupShape shape, int handle)
        {
            _e = e;
            _shape = shape;
            _handle = handle;
            _base = e.Frame?.Markup.ToList() ?? [];
            var r = shape.Bounds;
            _anchors = [new(r.MaxX, r.MaxY), new(r.MinX, r.MaxY), new(r.MaxX, r.MinY), new(r.MinX, r.MinY)];
        }

        public void Move(PointD p, KeyModifiers mods, PointD viewPoint)
        {
            int i = _base.FindIndex(s => s.Id == _shape.Id);
            if (i < 0) return;
            MarkupShape s;
            if (_shape.Kind.IsLinear())
            {
                s = _handle == 0 ? _shape with { Start = p } : _shape with { End = p };
                s = s with { Bounds = RectD.FromCorners(s.Start, s.End) };
            }
            else
            {
                s = _shape.FittedTo(RectD.FromCorners(_anchors[_handle], p));
            }
            var shapes = _base.ToList();
            shapes[i] = s;
            _e._pendingMarkup = shapes;
            _e._host.Invalidate();
        }

        public void End(PointD p, KeyModifiers mods)
        {
            if (_e._pendingMarkup is { } final)
            {
                _e._pendingMarkup = null;
                _e._document.Edit("Resize", f => { f.Markup = final; return true; });
            }
        }
    }

    // MARK: Keyboard

    /// <summary>keyDown(with:): Delete clears, Escape deselects, arrows nudge or scroll. False when not handled.</summary>
    public bool KeyDown(EditorKey key, KeyModifiers mods)
    {
        switch (key)
        {
            case EditorKey.Delete or EditorKey.Backspace or EditorKey.ForwardDelete:
                DeleteSelection();
                return true;
            case EditorKey.Escape:
                ClearSelection();
                return true;
            default:
                return Nudge(key, mods.HasFlag(KeyModifiers.Shift));
        }
    }

    private bool Nudge(EditorKey key, bool big)
    {
        var (ux, uy) = key switch
        {
            EditorKey.Left => (-1.0, 0.0),
            EditorKey.Right => (1.0, 0.0),
            EditorKey.Up => (0.0, 1.0),
            EditorKey.Down => (0.0, -1.0),
            _ => (0.0, 0.0),
        };
        if (ux == 0 && uy == 0) return false;
        double step = big ? 10 : 1;
        if (_selectedShape is null && _selection is { } sel)
        {
            // PVIKImageView2 keyDown:: arrows move the selection by one pixel (ten with Shift).
            var b = sel.Bounds;
            double dx = Math.Min(Math.Max(ux * step, -b.MinX), ImageBounds.Width - b.MaxX);
            double dy = Math.Min(Math.Max(uy * step, -b.MinY), ImageBounds.Height - b.MaxY);
            Selection = Shifted(sel, dx, dy);
            return true;
        }
        if (_selectedShape is null)
        {
            // Without a selection the arrows scroll the image by 10 points.
            _host.ScrollByPoints(ux * 10, uy * 10);
            return true;
        }
        if (Frame is not { } f) return false;
        int i = f.Markup.FindIndex(s => s.Id == _selectedShape);
        if (i < 0) return false;
        double d = step * Ppp;
        var shapes = f.Markup.ToList();
        shapes[i] = shapes[i].Applying(AffineTransform.Translation(ux * d, uy * d));
        _document.Edit("Nudge", fr => { fr.Markup = shapes; return true; });
        return true;
    }

    // MARK: Commands (ImageContentController)

    public void RotateLeft() { ClearSelection(); _document.Edit("Rotate Left", f => f.Rotate(clockwise: false)); }
    public void RotateRight() { ClearSelection(); _document.Edit("Rotate Right", f => f.Rotate(clockwise: true)); }
    public void FlipHorizontal() { ClearSelection(); _document.Edit("Flip Horizontal", f => f.Flip(horizontal: true)); }
    public void FlipVertical() { ClearSelection(); _document.Edit("Flip Vertical", f => f.Flip(horizontal: false)); }

    public void CropToSelection()
    {
        if (_selection is not { } sel) { _host.Beep(); return; }
        ClearSelection();
        _document.Edit("Crop", f => f.Crop(sel));
    }

    public void InvertSelection()
    {
        if (Frame is not { } f || _selection is not { } sel) { _host.Beep(); return; }
        Selection = new ImageSelection.Mask(sel.ToMask(f.Base.Width, f.Base.Height).Inverted());
    }

    /// <summary>PVIKImageView2 selectAll: switches to a selection tool (setToolMode:) before selecting the whole image.</summary>
    public void SelectAll()
    {
        if (Frame is not { } f) return;
        if (_tools.Tool.Kind is not (ToolKind.RectangularSelection or ToolKind.EllipticalSelection or ToolKind.InstantAlpha))
            _tools.Tool = Tool.RectangularSelection;
        SelectedShape = null;
        Selection = new ImageSelection.Rectangle(f.Bounds);
    }

    public void DeselectAll() => ClearSelection();

    /// <summary>Delete: removes the selected shape, or clears the selected pixels to transparent.</summary>
    public void DeleteSelection()
    {
        if (_selectedShape is { } id)
        {
            SelectedShape = null;
            _document.Edit("Delete", f => { f.Markup.RemoveAll(s => s.Id == id); return true; });
        }
        else if (_selection is { } sel)
        {
            Selection = null;
            _document.Edit("Delete", f => f.Clear(sel, inverted: false));
        }
        else
        {
            _host.Beep();
        }
    }

    /// <summary>Copy: the rendered image (with markup), cropped to the selection and masked by it.</summary>
    public RGBABuffer? CopyImage()
    {
        if (Frame is not { } f) return null;
        var img = f.Rendered(_document.Codec, _document.TextRasterizer);
        if (_selection is { } sel && ImageOps.Crop(img, sel) is { } cropped) img = cropped.Image;
        return img;
    }

    public RGBABuffer? Cut()
    {
        var img = CopyImage();
        DeleteSelection();
        return img;
    }

    /// <summary>
    /// Paste: the picture becomes a movable, resizable image annotation centred in the visible area and scaled down to
    /// fit it (undo "Paste Image"; -[PVIKImageView2 paste:] / _addImageAnnotation:).
    /// </summary>
    public void PasteImage(RGBABuffer image, byte[] encoded)
    {
        if (Frame is not { } f) { _host.Beep(); return; }
        double w = image.Width, h = image.Height;
        var visible = _host.VisibleImageRect.Intersection(f.Bounds);
        bool hasVisible = !visible.IsNull && visible.Width > 0 && visible.Height > 0;
        if (hasVisible)
        {
            double k = Math.Min(1, Math.Min(visible.Width / w, visible.Height / h));
            w *= k;
            h *= k;
        }
        var c = hasVisible ? visible.Center : f.Bounds.Center;
        var shape = new MarkupShape(MarkupKind.Rectangle, new RectD(Round(c.X - w / 2), Round(c.Y - h / 2), Round(w), Round(h)))
        {
            ImageData = encoded,
            LineWidth = 0,
        };
        ClearSelection();
        _document.Edit("Paste Image", fr => { fr.Markup.Add(shape); return true; });
        SelectedShape = shape.Id;
    }

    public void ToggleMagnifier() => MagnifierOn = !MagnifierOn;

    // Menu validation (validateMenuItem in ImageContentController).
    public bool CanUseSelection => _selection is not null;
    public bool CanDelete => _selection is not null || _selectedShape is not null;

    // MARK: Text editing (inline, like AnnotationKit's text boxes)

    public void BeginTextEditing(MarkupShape s)
    {
        EndTextEditing();
        EditingShape = s.Id;
        var b = s.Bounds;
        var r = s.Kind == MarkupKind.SpeechBubble
            ? b.Inset(b.Width * 0.1, b.Height * 0.12).Offset(0, b.Height * 0.08)
            : b.Inset(3, 3);
        _host.ShowTextEditor(s, r);
        _host.Invalidate();
    }

    /// <summary>Commits the inline editor's text (undo "Text" when it changed) and removes the editor.</summary>
    public void EndTextEditing()
    {
        if (EditingShape is not { } id) return;
        EditingShape = null;
        var text = _host.CloseTextEditor();
        if (text is not null && Frame is { } f && f.Markup.FindIndex(s => s.Id == id) is var i and >= 0 && f.Markup[i].Text != text)
        {
            var shapes = f.Markup.ToList();
            shapes[i] = shapes[i] with { Text = text };
            _document.Edit("Text", fr => { fr.Markup = shapes; return true; });
        }
        _host.Invalidate();
    }
}
