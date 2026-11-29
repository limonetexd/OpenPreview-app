using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>PDFView's display modes, numbered like the View menu items (setPageViewMode in PDFContent.swift).</summary>
public enum PdfDisplayMode { Continuous = 1, SinglePage = 2, TwoUp = 3 }

/// <summary>
/// Page layout, zoom, scrolling and page navigation of the PDF view (PDFView's role). View coordinates are DIPs with the
/// origin at the top-left; page coordinates are PDF user space (origin bottom-left, y up). Pages are separated and
/// surrounded by an 8 DIP margin that does not scale with the zoom.
/// </summary>
public sealed class PdfViewport
{
    public const double Margin = 8;

    /// <summary>Wheel travel past the page edge that turns the page in the non-continuous modes.</summary>
    private const double TurnPageTravel = 60;

    private IReadOnlyList<PdfPageInfo> _pages = [];
    private RectD[] _content = [];          // page rectangles in content coordinates; Null when not laid out
    private readonly List<int> _laidOut = [];
    private SizeD _contentSize;
    private PdfDisplayMode _mode = PdfDisplayMode.Continuous;
    private double _displayScale = 1;
    private int _current;
    private double _overscroll;

    /// <summary>Magnification or scroll position changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The current page changed (subtitle, inspector).</summary>
    public event EventHandler? PageChanged;

    public SizeD ViewSize { get; set; } = new(800, 600);

    /// <summary>DIPs per point at 100 % (96/72 when "size on screen equals size on printout" is on).</summary>
    public double DisplayScale
    {
        get => _displayScale;
        set { _displayScale = value > 0 ? value : 1; Layout(); }
    }

    public PdfDisplayMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            Layout();
            if (_pages.Count > 0) GoToPage(_current);
        }
    }

    public double Magnification { get; private set; } = 1;

    /// <summary>Sticky fit (autoScales): the zoom follows the window until the user zooms.</summary>
    public bool FitsWindow { get; private set; } = true;

    public double ScrollX { get; private set; }
    public double ScrollY { get; private set; }

    /// <summary>DIPs per page point.</summary>
    public double Scale => DisplayScale * Magnification;

    public int PageCount => _pages.Count;
    public int CurrentPage => _current;
    public IReadOnlyList<int> LaidOutPages => _laidOut;
    public SizeD ContentSize => _contentSize;
    public double MaxScrollX => Math.Max(0, _contentSize.Width - ViewSize.Width);
    public double MaxScrollY => Math.Max(0, _contentSize.Height - ViewSize.Height);

    public IReadOnlyList<int> VisiblePages
    {
        get
        {
            var view = new RectD(0, 0, ViewSize.Width, ViewSize.Height);
            return _laidOut.Where(p => PageRect(p).Intersects(view)).ToList();
        }
    }

    public PdfPageInfo PageInfo(int page) => _pages[page];

    /// <summary>The document's pages changed (opened, unlocked, rotated, inserted, cropped).</summary>
    public void SetPages(IReadOnlyList<PdfPageInfo> pages)
    {
        _pages = pages;
        int current = Math.Clamp(_current, 0, Math.Max(0, pages.Count - 1));
        bool changed = current != _current;
        _current = current;
        Layout();
        if (changed) PageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Call after the view size changed: keeps sticky fit and clamps the scroll position.</summary>
    public void Layout()
    {
        if (FitsWindow) Magnification = FitMagnification;
        Arrange();
        Clamp();
        UpdateCurrentFromScroll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // MARK: Layout

    private SizeD PageSize(int page) => _pages[page].DisplaySize;

    /// <summary>First page of the row containing <paramref name="page"/> (pairs in two-page mode).</summary>
    private int RowStart(int page) => _mode == PdfDisplayMode.TwoUp ? page & ~1 : page;

    private IEnumerable<int> Row(int page)
    {
        int first = RowStart(page);
        yield return first;
        if (_mode == PdfDisplayMode.TwoUp && first + 1 < _pages.Count) yield return first + 1;
    }

    /// <summary>
    /// The scale that fits: the widest page's width in continuous mode, otherwise the whole page (or pair) shown.
    /// </summary>
    public double FitMagnification
    {
        get
        {
            if (_pages.Count == 0) return 1;
            double z;
            if (_mode == PdfDisplayMode.Continuous)
            {
                double widest = Enumerable.Range(0, _pages.Count).Max(p => PageSize(p).Width);
                z = (ViewSize.Width - 2 * Margin) / Math.Max(widest * _displayScale, 1);
            }
            else
            {
                var row = Row(_current).ToList();
                double w = row.Sum(p => PageSize(p).Width), h = row.Max(p => PageSize(p).Height);
                double gaps = 2 * Margin;
                if (_mode == PdfDisplayMode.TwoUp)
                {
                    if (row.Count == 1) w *= 2; // a lone last page keeps the zoom of a pair
                    gaps = 3 * Margin;
                }
                z = Math.Min((ViewSize.Width - gaps) / Math.Max(w * _displayScale, 1),
                    (ViewSize.Height - 2 * Margin) / Math.Max(h * _displayScale, 1));
            }
            return Math.Clamp(z, ZoomSteps.Minimum, ZoomSteps.Maximum);
        }
    }

    private void Arrange()
    {
        _content = Enumerable.Repeat(RectD.Null, _pages.Count).ToArray();
        _laidOut.Clear();
        if (_pages.Count == 0)
        {
            _contentSize = default;
            return;
        }
        _current = Math.Clamp(_current, 0, _pages.Count - 1);
        double s = Scale;
        var rows = _mode == PdfDisplayMode.Continuous
            ? Enumerable.Range(0, _pages.Count).Select(p => new List<int> { p }).ToList()
            : [Row(_current).ToList()];
        var widths = rows.Select(r => r.Sum(p => PageSize(p).Width * s) + Margin * (r.Count - 1)).ToList();
        double contentWidth = widths.Max() + 2 * Margin;
        double inner = Math.Max(contentWidth, ViewSize.Width);
        double y = Margin;
        for (int i = 0; i < rows.Count; i++)
        {
            double height = rows[i].Max(p => PageSize(p).Height * s);
            // Centred horizontally within the wider of the content and the view.
            double x = (inner - widths[i]) / 2;
            foreach (var p in rows[i])
            {
                var size = PageSize(p);
                _content[p] = new RectD(x, y + (height - size.Height * s) / 2, size.Width * s, size.Height * s);
                _laidOut.Add(p);
                x += size.Width * s + Margin;
            }
            y += height + Margin;
        }
        _contentSize = new SizeD(contentWidth, y);
    }

    /// <summary>Offset of short content, centred vertically in the view.</summary>
    private double TopInset => _contentSize.Height < ViewSize.Height ? (ViewSize.Height - _contentSize.Height) / 2 : 0;

    // Horizontal centring is part of the content rectangles (inner width = view width when the content is narrower).
    private PointD ToViewOffset(PointD content) => new(content.X - ScrollX, content.Y - ScrollY + TopInset);

    private void Clamp()
    {
        ScrollX = Math.Clamp(ScrollX, 0, MaxScrollX);
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY);
    }

    // MARK: Coordinates

    /// <summary>The page's rectangle in view coordinates; <see cref="RectD.Null"/> when the page isn't shown.</summary>
    public RectD PageRect(int page)
    {
        if (page < 0 || page >= _content.Length || _content[page].IsNull) return RectD.Null;
        var r = _content[page];
        var o = ToViewOffset(r.Origin);
        return new RectD(o.X, o.Y, r.Width, r.Height);
    }

    /// <summary>
    /// Point of the displayed page (points, origin at its top-left) for a user space point, following /Rotate (clockwise)
    /// and the crop box.
    /// </summary>
    public static PointD PageToDisplay(PdfPageInfo info, PointD p)
    {
        var c = info.CropBox;
        return Rotation(info) switch
        {
            90 => new PointD(p.Y - c.MinY, p.X - c.MinX),
            180 => new PointD(c.MaxX - p.X, p.Y - c.MinY),
            270 => new PointD(c.MaxY - p.Y, c.MaxX - p.X),
            _ => new PointD(p.X - c.MinX, c.MaxY - p.Y),
        };
    }

    public static PointD DisplayToPage(PdfPageInfo info, PointD d)
    {
        var c = info.CropBox;
        return Rotation(info) switch
        {
            90 => new PointD(c.MinX + d.Y, c.MinY + d.X),
            180 => new PointD(c.MaxX - d.X, c.MinY + d.Y),
            270 => new PointD(c.MaxX - d.Y, c.MaxY - d.X),
            _ => new PointD(c.MinX + d.X, c.MaxY - d.Y),
        };
    }

    public static RectD PageToDisplay(PdfPageInfo info, RectD r) => RectD.FromCorners(
        PageToDisplay(info, new PointD(r.MinX, r.MinY)), PageToDisplay(info, new PointD(r.MaxX, r.MaxY)));

    public static int Rotation(PdfPageInfo info) => ((info.Rotation % 360) + 360) % 360;

    /// <summary>The user space step that moves something right or up on screen on a page with this rotation.</summary>
    public static PointD ScreenToPageStep(int rotation, double right, double up) => (((rotation % 360) + 360) % 360) switch
    {
        90 => new PointD(-up, right),
        180 => new PointD(-right, -up),
        270 => new PointD(up, -right),
        _ => new PointD(right, up),
    };

    public PointD ToView(int page, PointD p)
    {
        var r = PageRect(page);
        var d = PageToDisplay(_pages[page], p);
        return new PointD(r.X + d.X * Scale, r.Y + d.Y * Scale);
    }

    public RectD ToView(int page, RectD r) => RectD.FromCorners(
        ToView(page, new PointD(r.MinX, r.MinY)), ToView(page, new PointD(r.MaxX, r.MaxY)));

    public PointD ToPage(int page, PointD v)
    {
        var r = PageRect(page);
        return DisplayToPage(_pages[page], new PointD((v.X - r.X) / Scale, (v.Y - r.Y) / Scale));
    }

    public RectD ToPage(int page, RectD v) => RectD.FromCorners(
        ToPage(page, new PointD(v.MinX, v.MinY)), ToPage(page, new PointD(v.MaxX, v.MaxY)));

    /// <summary>The shown page under a view point, or -1.</summary>
    public int PageAt(PointD v)
    {
        foreach (var p in _laidOut)
            if (PageRect(p).Contains(v)) return p;
        return -1;
    }

    /// <summary>The shown page nearest to a view point (page:forPoint:nearest:), or -1 without pages.</summary>
    public int NearestPage(PointD v)
    {
        int best = -1;
        double distance = double.MaxValue;
        foreach (var p in _laidOut)
        {
            var r = PageRect(p);
            double dx = Math.Max(Math.Max(r.MinX - v.X, v.X - r.MaxX), 0), dy = Math.Max(Math.Max(r.MinY - v.Y, v.Y - r.MaxY), 0);
            double d = dx * dx + dy * dy;
            if (d < distance) (best, distance) = (p, d);
        }
        return best;
    }

    // MARK: Zoom

    /// <summary>Ends sticky fit and zooms keeping the page point under <paramref name="anchor"/> in place.</summary>
    public void SetZoom(double z, PointD? anchor = null)
    {
        FitsWindow = false;
        var a = anchor ?? new PointD(ViewSize.Width / 2, ViewSize.Height / 2);
        int page = NearestPage(a);
        var under = page >= 0 ? ToPage(page, a) : default;
        Magnification = Math.Clamp(z, ZoomSteps.Minimum, ZoomSteps.Maximum);
        Arrange();
        if (page >= 0)
        {
            var d = PageToDisplay(_pages[page], under);
            ScrollX = _content[page].X + d.X * Scale - a.X;
            ScrollY = _content[page].Y + d.Y * Scale + TopInset - a.Y;
        }
        Clamp();
        UpdateCurrentFromScroll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool CanZoomIn => Magnification < ZoomSteps.Maximum;
    public bool CanZoomOut => Magnification > ZoomSteps.Minimum;
    public void ZoomIn() => SetZoom(ZoomSteps.ZoomIn(Magnification));
    public void ZoomOut() => SetZoom(ZoomSteps.ZoomOut(Magnification));
    public void ZoomToActualSize() => SetZoom(1);

    public void ZoomToFit()
    {
        FitsWindow = true;
        Layout();
    }

    /// <summary>Continuous zoom (pinch, Ctrl+wheel) about a view point.</summary>
    public void Magnify(double factor, PointD anchor) => SetZoom(Magnification * factor, anchor);

    public void PinchEnded()
    {
        if (Math.Abs(Magnification - FitMagnification) < Viewport.StickyFitEpsilon) ZoomToFit();
    }

    /// <summary>Zoom to Selection: the rectangle fills the view less a 10 DIP margin on each side.</summary>
    public void ZoomToRect(int page, RectD rect)
    {
        if (page < 0 || page >= _pages.Count || rect.Width <= 0 || rect.Height <= 0) return;
        ShowRow(page);
        var d = PageToDisplay(_pages[page], rect);
        FitsWindow = false;
        Magnification = Math.Clamp(Math.Min((ViewSize.Width - 20) / (d.Width * _displayScale), (ViewSize.Height - 20) / (d.Height * _displayScale)),
            ZoomSteps.Minimum, ZoomSteps.Maximum);
        Arrange();
        var c = d.Center;
        ScrollX = _content[page].X + c.X * Scale - ViewSize.Width / 2;
        ScrollY = _content[page].Y + c.Y * Scale + TopInset - ViewSize.Height / 2;
        Clamp();
        SetCurrent(page);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // MARK: Scrolling

    public void ScrollTo(double x, double y)
    {
        _overscroll = 0;
        ScrollX = x;
        ScrollY = y;
        Clamp();
        UpdateCurrentFromScroll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ScrollBy(double dx, double dy) => ScrollTo(ScrollX + dx, ScrollY + dy);

    /// <summary>
    /// Wheel or touch scrolling in DIPs (positive y = down). In the single and two-page modes, scrolling on past the
    /// top or bottom of the page turns it.
    /// </summary>
    public void Wheel(double dx, double dy)
    {
        if (_mode != PdfDisplayMode.Continuous)
        {
            bool turnNext = dy > 0 && ScrollY >= MaxScrollY - 0.5 && NextRow() >= 0;
            bool turnPrevious = dy < 0 && ScrollY <= 0.5 && PreviousRow() >= 0;
            if (turnNext || turnPrevious)
            {
                _overscroll += dy;
                if (Math.Abs(_overscroll) < TurnPageTravel) return;
                _overscroll = 0;
                GoToPage(turnNext ? NextRow() : PreviousRow());
                if (turnPrevious) ScrollTo(ScrollX, MaxScrollY);
                return;
            }
        }
        ScrollBy(dx, dy);
    }

    public bool CanGoToPreviousPage => _pages.Count > 0 && (_mode == PdfDisplayMode.Continuous ? _current > 0 : PreviousRow() >= 0);
    public bool CanGoToNextPage => _pages.Count > 0 && (_mode == PdfDisplayMode.Continuous ? _current < _pages.Count - 1 : NextRow() >= 0);

    public void GoToPreviousPage()
    {
        if (!CanGoToPreviousPage) return;
        GoToPage(_mode == PdfDisplayMode.Continuous ? _current - 1 : PreviousRow());
    }

    public void GoToNextPage()
    {
        if (!CanGoToNextPage) return;
        GoToPage(_mode == PdfDisplayMode.Continuous ? _current + 1 : NextRow());
    }

    private int NextRow()
    {
        int next = RowStart(_current) + (_mode == PdfDisplayMode.TwoUp ? 2 : 1);
        return next < _pages.Count ? next : -1;
    }

    private int PreviousRow()
    {
        int previous = RowStart(_current) - (_mode == PdfDisplayMode.TwoUp ? 2 : 1);
        return previous >= 0 ? previous : -1;
    }

    public void PageDown()
    {
        if (_mode == PdfDisplayMode.Continuous || ScrollY < MaxScrollY - 0.5) ScrollBy(0, ViewSize.Height * 0.9);
        else if (NextRow() is var n && n >= 0) GoToPage(n);
    }

    public void PageUp()
    {
        if (_mode == PdfDisplayMode.Continuous || ScrollY > 0.5) ScrollBy(0, -ViewSize.Height * 0.9);
        else if (PreviousRow() is var p && p >= 0)
        {
            GoToPage(p);
            ScrollTo(ScrollX, MaxScrollY);
        }
    }

    /// <summary>Scrolls so that the rectangle (page coordinates) is visible, centring it when it wasn't.</summary>
    public void ScrollRectToVisible(int page, RectD rect)
    {
        if (page < 0 || page >= _pages.Count) return;
        ShowRow(page);
        var v = ToView(page, rect);
        bool visible = v.MinX >= 0 && v.MinY >= 0 && v.MaxX <= ViewSize.Width && v.MaxY <= ViewSize.Height;
        if (visible) return;
        double x = ScrollX, y = ScrollY;
        if (v.MinX < 0 || v.MaxX > ViewSize.Width) x += v.Width >= ViewSize.Width ? v.MinX - Margin : v.MidX - ViewSize.Width / 2;
        if (v.MinY < 0 || v.MaxY > ViewSize.Height) y += v.Height >= ViewSize.Height ? v.MinY - Margin : v.MidY - ViewSize.Height / 2;
        ScrollTo(x, y);
    }

    /// <summary>Shows a rectangle and makes its page current (search results, bookmarks).</summary>
    public void Reveal(int page, RectD rect)
    {
        ScrollRectToVisible(page, rect);
        SetCurrent(page);
    }

    // MARK: Navigation

    /// <summary>Lays out the row of a page in the non-continuous modes.</summary>
    private void ShowRow(int page)
    {
        if (_mode == PdfDisplayMode.Continuous || RowStart(page) == RowStart(_current)) return;
        SetCurrent(page);
        if (FitsWindow) Magnification = FitMagnification;
        Arrange();
        ScrollX = ScrollY = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetCurrent(int page)
    {
        if (page == _current) return;
        _current = page;
        PageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows the top of a page.</summary>
    public void GoToPage(int page)
    {
        if (_pages.Count == 0) return;
        page = Math.Clamp(page, 0, _pages.Count - 1);
        _overscroll = 0;
        if (_mode != PdfDisplayMode.Continuous)
        {
            SetCurrent(page);
            if (FitsWindow) Magnification = FitMagnification;
            Arrange();
            ScrollX = ScrollY = 0;
        }
        else
        {
            ScrollY = _content[page].Y - Margin + TopInset;
            Clamp();
            SetCurrent(page); // even when the end of the document keeps it from reaching the top
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A link destination: the point goes to the top of the view (go(to: PDFDestination)).</summary>
    public void GoTo(int page, PointD point)
    {
        if (page < 0 || page >= _pages.Count) return;
        GoToPage(page);
        var info = _pages[page];
        if (double.IsNaN(point.X)) point = point with { X = info.CropBox.MinX };
        if (double.IsNaN(point.Y)) point = point with { Y = info.CropBox.MaxY };
        var d = PageToDisplay(info, point);
        ScrollY = _content[page].Y + d.Y * Scale + TopInset - Margin;
        if (_contentSize.Width > ViewSize.Width) ScrollX = _content[page].X + d.X * Scale - Margin;
        Clamp();
        SetCurrent(page);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A saved scroll position (history).</summary>
    public void RestorePosition(int page, double x, double y)
    {
        if (_pages.Count == 0) return;
        GoToPage(page);
        ScrollX = x;
        ScrollY = y;
        Clamp();
        SetCurrent(Math.Clamp(page, 0, _pages.Count - 1));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>In continuous mode the current page is the one with the largest visible part.</summary>
    private void UpdateCurrentFromScroll()
    {
        if (_mode != PdfDisplayMode.Continuous || _pages.Count == 0) return;
        double VisibleHeight(int p)
        {
            var r = PageRect(p);
            return Math.Max(0, Math.Min(r.MaxY, ViewSize.Height) - Math.Max(r.MinY, 0));
        }
        int best = _current;
        double most = VisibleHeight(_current);
        foreach (var p in _laidOut)
        {
            double h = VisibleHeight(p);
            if (h > most + 0.5) (best, most) = (p, h);
        }
        SetCurrent(best);
    }
}
