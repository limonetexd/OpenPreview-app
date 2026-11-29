using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

// Mouse handling (mouseDown and the tracking loops of MarkupPDFView) and cursors.
public sealed partial class PdfEditor
{
    /// <summary>Reach of resize handles in view points (5 pt tolerance × 1.5).</summary>
    public const double HandleReach = 7.5;

    /// <summary>View movement before a press becomes a drag.</summary>
    private const double DragThreshold = 3;

    private IPdfGesture? _gesture;
    private PdfCursor? _gestureCursor;

    public (int Page, PdfAnnotation Annotation)? Pending { get; private set; }
    /// <summary>The moved or resized annotation while it is dragged (the original is hidden meanwhile).</summary>
    public (int Page, PdfAnnotation Annotation)? Ghost { get; private set; }
    public IReadOnlyList<PdfGuide> Guides { get; private set; } = [];

    public bool IsDragging => _gesture is not null;

    public IPdfGesture? PointerPressed(PointD view, KeyModifiers mods, int clickCount)
    {
        EndEditing();
        Hovered = null;
        var gesture = Press(view, mods, clickCount);
        _host.Invalidate();
        if (gesture is null) return null;
        _gesture = new TrackedGesture(this, gesture);
        return _gesture;
    }

    private IPdfGesture? Press(PointD view, KeyModifiers mods, int clickCount)
    {
        int page = _viewport.NearestPage(view);
        if (page < 0) return null;
        var p = _viewport.ToPage(page, view);
        var tool = _tools.Tool;
        bool selecting = tool.Kind is ToolKind.TextSelection or ToolKind.RectangularSelection;

        if (selecting && _viewport.PageAt(view) == page && WidgetAt(page, p) is { ReadOnly: false } widget && ActivateField(page, widget))
            return null;
        if (selecting && _marquee is { } m && m.Page == page && MarqueeGestureAt(view, p) is { } marqueeGesture)
            return marqueeGesture;
        if (Selected is { } s && s.Page == page && PdfGeometry.IsResizable(s.Annotation) && CornerAt(s.Annotation.Bounds, page, view) is { } corner)
            return new ResizeGesture(this, page, s.Annotation, corner, view);

        var hit = AnnotationAt(page, p);
        if (hit is not null && !(tool.Kind == ToolKind.Highlight && hit.IsTextMarkup))
        {
            Select(page, hit.Id);
            if (clickCount >= 2)
            {
                BeginEditing(page, hit);
                return null;
            }
            if (PdfGeometry.IsMovable(hit)) return new MoveGesture(this, page, hit, p, view);
            if (!hit.IsTextMarkup) return null;
        }
        else
        {
            Select(null);
        }
        if (_marquee is not null) SetMarquee(null);

        switch (tool.Kind)
        {
            case ToolKind.TextSelection:
                if (!mods.HasFlag(KeyModifiers.Shift) && LinkAt(page, p) is { } link) return new LinkGesture(this, page, link, p, view);
                if ((mods.HasFlag(KeyModifiers.Shift) && _anchor is not null) || _document.Text(page).CharAt(p, 2) >= 0)
                    return new TextGesture(this, page, p, view, mods, clickCount);
                ClearTextSelection();
                return new MarqueeGesture(this, page, p, view);
            case ToolKind.Highlight:
                return new TextGesture(this, page, p, view, mods, clickCount);
            case ToolKind.RectangularSelection:
                ClearTextSelection();
                return new MarqueeGesture(this, page, p, view);
            case ToolKind.Redact:
                ClearTextSelection();
                return new CreateGesture(this, page, p, view, null);
            case ToolKind.Shape when tool.ShapeKind == MarkupKind.Sketch:
            case ToolKind.Sketch:
                return new InkGesture(this, page, p);
            case ToolKind.Shape:
                return new CreateGesture(this, page, p, view, tool.ShapeKind);
            case ToolKind.Note:
                AddNote(page, p);
                return null;
            case ToolKind.Signature:
                PlaceSignature(tool.SignatureIndex, page, p);
                return null;
            default:
                return null;
        }
    }

    /// <summary>Clears the drag state when a gesture finishes, and tells listeners.</summary>
    private sealed class TrackedGesture(PdfEditor editor, IPdfGesture inner) : IPdfGesture
    {
        public void Move(PointD view, KeyModifiers mods) => inner.Move(view, mods);

        public void End(PointD view, KeyModifiers mods)
        {
            inner.End(view, mods);
            editor._gesture = null;
            editor._gestureCursor = null;
            editor.Pending = null;
            editor.Ghost = null;
            editor.Guides = [];
            editor._host.CursorChanged();
            editor.SelectionDidChange();
        }
    }

    private static bool Dragged(PointD start, PointD now) => start.DistanceTo(now) >= DragThreshold;

    // MARK: Hit testing

    private PdfAnnotation? AnnotationAt(int page, PointD p)
    {
        var annotations = _document.Annotations(page);
        for (int i = annotations.Count - 1; i >= 0; i--)
        {
            var a = annotations[i];
            if (!PdfGeometry.IsEditable(a)) continue;
            bool hit = a.IsTextMarkup && a.Quads.Count > 0
                ? a.Quads.Any(q => Inside(q.Bounds, p))
                : Inside(a.Bounds, p);
            if (hit) return a;
        }
        return null;
    }

    private static bool Inside(RectD r, PointD p) => p.X >= r.MinX && p.X <= r.MaxX && p.Y >= r.MinY && p.Y <= r.MaxY;

    private int? CornerAt(RectD bounds, int page, PointD view)
    {
        var corners = PdfGeometry.Corners(bounds);
        for (int i = 0; i < corners.Length; i++)
            if (_viewport.ToView(page, corners[i]).DistanceTo(view) <= HandleReach) return i;
        return null;
    }

    private (PointD Point, int X, int Y)? MarqueeHandleAt(PointD view)
    {
        if (_marquee is not { } m || _viewport.PageRect(m.Page).IsNull) return null;
        foreach (var h in PdfGeometry.MarqueeHandles(m.Rect))
            if (_viewport.ToView(m.Page, h.Point).DistanceTo(view) <= HandleReach) return h;
        return null;
    }

    private IPdfGesture? MarqueeGestureAt(PointD view, PointD p)
    {
        if (MarqueeHandleAt(view) is { } handle) return new MarqueeResizeGesture(this, handle.X, handle.Y);
        return Inside(_marquee!.Value.Rect, p) ? new MarqueeMoveGesture(this, p) : null;
    }

    private PointD ClampedToPage(int page, PointD p)
    {
        var box = _document.Pages[page].CropBox;
        return new PointD(Math.Clamp(p.X, box.MinX, box.MaxX), Math.Clamp(p.Y, box.MinY, box.MaxY));
    }

    private RectD KeptOnPage(int page, RectD r)
    {
        var box = _document.Pages[page].CropBox;
        return r with
        {
            X = Math.Max(Math.Min(r.X, box.MaxX - r.Width), box.MinX),
            Y = Math.Max(Math.Min(r.Y, box.MaxY - r.Height), box.MinY),
        };
    }

    private void DropTinyMarquee()
    {
        if (_marquee is { } m && (m.Rect.Width < 2 || m.Rect.Height < 2)) SetMarquee(null);
    }

    // MARK: Gestures

    private sealed class MarqueeGesture(PdfEditor editor, int page, PointD start, PointD pressed) : IPdfGesture
    {
        private bool _dragging;

        public void Move(PointD view, KeyModifiers mods)
        {
            _dragging |= Dragged(pressed, view);
            if (!_dragging) return;
            var q = editor._viewport.ToPage(page, view);
            var r = RectD.FromCorners(start, q);
            if (mods.HasFlag(KeyModifiers.Shift)) // constrained to a square (resizeByMovingHandle:withModifiers:)
            {
                double side = Math.Max(r.Width, r.Height);
                r = new RectD(q.X >= start.X ? start.X : start.X - side, q.Y >= start.Y ? start.Y : start.Y - side, side, side);
            }
            var clipped = r.Intersection(editor._document.Pages[page].CropBox);
            editor.SetMarquee(clipped.IsNull ? null : (page, clipped));
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            editor.DropTinyMarquee();
        }
    }

    private sealed class MarqueeResizeGesture(PdfEditor editor, int x, int y) : IPdfGesture
    {
        private readonly (int Page, RectD Rect) _start = editor._marquee!.Value;

        public void Move(PointD view, KeyModifiers mods)
        {
            var (page, r) = _start;
            var q = editor.ClampedToPage(page, editor._viewport.ToPage(page, view));
            double minX = r.MinX, maxX = r.MaxX, minY = r.MinY, maxY = r.MaxY;
            if (x < 0) minX = q.X; else if (x > 0) maxX = q.X;
            if (y < 0) minY = q.Y; else if (y > 0) maxY = q.Y;
            editor.SetMarquee((page, RectD.FromCorners(new PointD(minX, minY), new PointD(maxX, maxY))));
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            editor.DropTinyMarquee();
        }
    }

    private sealed class MarqueeMoveGesture : IPdfGesture
    {
        private readonly PdfEditor _editor;
        private readonly (int Page, RectD Rect) _start;
        private readonly PointD _from;

        public MarqueeMoveGesture(PdfEditor editor, PointD from)
        {
            _editor = editor;
            _start = editor._marquee!.Value;
            _from = from;
            editor._gestureCursor = PdfCursor.ClosedHand;
            editor._host.CursorChanged();
        }

        public void Move(PointD view, KeyModifiers mods)
        {
            var (page, r) = _start;
            var q = _editor._viewport.ToPage(page, view);
            _editor.SetMarquee((page, _editor.KeptOnPage(page, r.Offset(q.X - _from.X, q.Y - _from.Y))));
        }

        public void End(PointD view, KeyModifiers mods) => Move(view, mods);
    }

    private sealed class MoveGesture(PdfEditor editor, int page, PdfAnnotation original, PointD from, PointD pressed) : IPdfGesture
    {
        private bool _dragging;

        public void Move(PointD view, KeyModifiers mods)
        {
            _dragging |= Dragged(pressed, view);
            if (!_dragging) return;
            var q = editor._viewport.ToPage(page, view);
            var moved = PdfGeometry.Moved(original, q - from);
            var others = editor._document.Annotations(page)
                .Where(a => a.Id != original.Id && PdfGeometry.IsEditable(a)).Select(a => a.Bounds).ToList();
            var (snap, guides) = PdfGeometry.Snap(moved.Bounds, others, 4 / editor._viewport.Scale);
            editor.Ghost = (page, PdfGeometry.Moved(original, q - from + snap));
            editor.Guides = guides;
            editor._host.Invalidate();
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            if (editor.Ghost is { } ghost) editor._document.Change(page, ghost.Annotation, "Move");
        }
    }

    private sealed class ResizeGesture(PdfEditor editor, int page, PdfAnnotation original, int corner, PointD pressed) : IPdfGesture
    {
        private bool _dragging;

        public void Move(PointD view, KeyModifiers mods)
        {
            _dragging |= Dragged(pressed, view);
            if (!_dragging) return;
            // The opposite corner stays put.
            var anchor = PdfGeometry.Corners(original.Bounds)[3 - corner];
            var bounds = RectD.FromCorners(anchor, editor._viewport.ToPage(page, view));
            editor.Ghost = (page, PdfGeometry.Resized(original, bounds));
            editor._host.Invalidate();
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            if (editor.Ghost is { Annotation: var a } && a.Bounds.Width >= 2 && a.Bounds.Height >= 2)
                editor._document.Change(page, a, "Resize");
        }
    }

    private sealed class TextGesture : IPdfGesture
    {
        private enum Unit { Character, Word, Line }

        private readonly PdfEditor _editor;
        private readonly PointD _pressed;
        private readonly PointD _pressedOnPage;
        private readonly int _page;
        private readonly int _clickCount;
        private readonly bool _shift;
        private readonly Unit _unit = Unit.Character;
        private readonly (int Start, int End) _first;
        private bool _dragging;

        public TextGesture(PdfEditor editor, int page, PointD p, PointD view, KeyModifiers mods, int clickCount)
        {
            _editor = editor;
            _page = page;
            _pressed = view;
            _pressedOnPage = p;
            _clickCount = clickCount;
            _shift = mods.HasFlag(KeyModifiers.Shift);
            var text = editor._document.Text(page);
            int insertion = text.InsertionIndex(p);
            if (_shift && editor._anchor is { } anchor)
            {
                editor.SetTextSelection(anchor, (page, insertion));
                return;
            }
            if (clickCount >= 2)
            {
                int at = text.CharAt(p, 2) is var hit and >= 0 ? hit : Math.Min(insertion, text.Count - 1);
                _unit = clickCount >= 3 ? Unit.Line : Unit.Word;
                _first = _unit == Unit.Line ? text.LineAt(at) : text.WordAt(at);
                editor.SetTextSelection((page, _first.Start), (page, _first.End));
                return;
            }
            editor.SetTextSelection((page, insertion), (page, insertion));
        }

        public void Move(PointD view, KeyModifiers mods)
        {
            _dragging |= Dragged(_pressed, view);
            if (!_dragging || _editor._anchor is not { } anchor) return;
            int page = _editor._viewport.NearestPage(view);
            if (page < 0) return;
            var text = _editor._document.Text(page);
            var p = _editor._viewport.ToPage(page, view);
            _editor.Select(null);
            if (_unit == Unit.Character)
            {
                _editor.SetTextSelection(anchor, (page, text.InsertionIndex(p)));
                return;
            }
            // Extend by whole words or lines from the one first clicked.
            int at = Math.Clamp(text.InsertionIndex(p), 0, Math.Max(0, text.Count - 1));
            var range = _unit == Unit.Line ? text.LineAt(at) : text.WordAt(at);
            bool before = page < _page || (page == _page && range.Start < _first.Start);
            _editor.SetTextSelection((_page, before ? _first.End : _first.Start), (page, before ? range.Start : range.End));
        }

        public void End(PointD view, KeyModifiers mods)
        {
            if (_dragging) Move(view, mods);
            if (_editor._tools.Tool is { Kind: ToolKind.Highlight } tool)
            {
                _editor.MarkUpSelection(tool.HighlightStyle);
                return;
            }
            // A click (not a drag) on detected text offers its actions.
            if (!_dragging && _clickCount == 1 && !_shift && _editor.Selected is null
                && _editor.DetectionAt(_page, _pressedOnPage) is { } detection)
                _editor._host.ShowDetectorMenu(detection, view);
        }
    }

    private sealed class LinkGesture(PdfEditor editor, int page, PdfLink link, PointD p, PointD pressed) : IPdfGesture
    {
        private MarqueeGesture? _marquee;

        public void Move(PointD view, KeyModifiers mods)
        {
            if (_marquee is null && Dragged(pressed, view))
            {
                editor.ClearTextSelection();
                _marquee = new MarqueeGesture(editor, page, p, pressed);
            }
            _marquee?.Move(view, mods);
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            if (_marquee is not null) _marquee.End(view, mods);
            else editor.Follow(page, link, view);
        }
    }

    private sealed class CreateGesture(PdfEditor editor, int page, PointD start, PointD pressed, MarkupKind? kind) : IPdfGesture
    {
        private bool _dragging;

        public void Move(PointD view, KeyModifiers mods)
        {
            _dragging |= Dragged(pressed, view);
            if (!_dragging) return;
            var end = editor._viewport.ToPage(page, view);
            var r = RectD.FromCorners(start, end);
            if (mods.HasFlag(KeyModifiers.Shift))
            {
                double side = Math.Max(r.Width, r.Height);
                r = new RectD(r.MinX, r.MinY, side, side);
            }
            editor.Pending = (page, editor.NewShape(kind, r, start, end));
            editor._host.Invalidate();
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            if (editor.Pending is null)
            {
                // A click without a drag drops a default-sized shape.
                double size = 100 / editor._viewport.Scale;
                var end = kind is MarkupKind.Line or MarkupKind.Arrow
                    ? new PointD(start.X + size, start.Y)
                    : new PointD(start.X + size, start.Y - (kind == MarkupKind.Text ? size / 3 : size));
                editor.Pending = (page, editor.NewShape(kind, RectD.FromCorners(start, end), start, end));
            }
            editor.Create(page, editor.Pending!.Value.Annotation,
                kind is { } k ? $"Add {k.Title()}" : "Redact", edit: kind == MarkupKind.Text);
        }
    }

    private sealed class InkGesture(PdfEditor editor, int page, PointD start) : IPdfGesture
    {
        private readonly List<PointD> _points = [start];

        public void Move(PointD view, KeyModifiers mods)
        {
            var q = editor._viewport.ToPage(page, view);
            if (q.DistanceTo(_points[^1]) < 0.01) return;
            _points.Add(q);
            editor.Pending = (page, editor.NewInk([_points.ToList()], 2));
            editor._host.Invalidate();
        }

        public void End(PointD view, KeyModifiers mods)
        {
            Move(view, mods);
            if (_points.Count >= 2) editor._document.Add(page, editor.Pending!.Value.Annotation, "Add Sketch");
        }
    }

    // MARK: Cursor (marqueeCursorForMouseLocation: and the tool cursors)

    public PdfCursor CursorAt(PointD view)
    {
        if (_gestureCursor is { } during) return during;
        int page = _viewport.NearestPage(view);
        if (page < 0) return PdfCursor.Arrow;
        var p = _viewport.ToPage(page, view);
        bool onPage = _viewport.PageAt(view) >= 0;
        var tool = _tools.Tool;
        bool selecting = tool.Kind is ToolKind.TextSelection or ToolKind.RectangularSelection;

        if (selecting && _marquee is { } m && m.Page == page)
        {
            if (MarqueeHandleAt(view) is { } handle)
                return ResizeCursor(_viewport.ToView(page, handle.Point), _viewport.ToView(page, m.Rect));
            if (Inside(m.Rect, p)) return PdfCursor.OpenHand;
        }
        if (Selected is { } s && s.Page == page && PdfGeometry.IsResizable(s.Annotation) && CornerAt(s.Annotation.Bounds, page, view) is { } corner)
            return ResizeCursor(_viewport.ToView(page, PdfGeometry.Corners(s.Annotation.Bounds)[corner]), _viewport.ToView(page, s.Annotation.Bounds));
        if (selecting && onPage && WidgetAt(page, p) is { ReadOnly: false } widget)
            return widget.Type == PdfWidgetType.Text ? PdfCursor.IBeam : PdfCursor.PointingHand;

        switch (tool.Kind)
        {
            case ToolKind.TextSelection:
                if (!onPage) return PdfCursor.Arrow;
                if (AnnotationAt(page, p) is { IsTextMarkup: false }) return PdfCursor.Arrow;
                if (LinkAt(page, p) is not null || DetectionAt(page, p) is not null) return PdfCursor.PointingHand;
                return _document.Text(page).CharAt(p, 2) >= 0 ? PdfCursor.IBeam : PdfCursor.Arrow;
            case ToolKind.Highlight:
                return PdfCursor.IBeam;
            case ToolKind.RectangularSelection or ToolKind.Shape or ToolKind.Sketch or ToolKind.Note or ToolKind.Redact or ToolKind.Signature:
                return PdfCursor.Crosshair;
            default:
                return PdfCursor.Arrow;
        }
    }

    private static PdfCursor ResizeCursor(PointD handle, RectD rect)
    {
        double dx = handle.X - rect.MidX, dy = handle.Y - rect.MidY;
        if (Math.Abs(dx) < 1) return PdfCursor.ResizeUpDown;
        if (Math.Abs(dy) < 1) return PdfCursor.ResizeLeftRight;
        return dx > 0 != dy > 0 ? PdfCursor.ResizeDiagonalUp : PdfCursor.ResizeDiagonalDown;
    }
}
