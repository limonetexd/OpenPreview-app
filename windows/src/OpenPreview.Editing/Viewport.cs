using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>
/// Zoom and scroll state of the image view: the NSScrollView magnification plus CenteringClipView of ImageContent.swift.
/// View coordinates are DIPs with the origin at the top-left; image coordinates are pixels with the origin at the
/// bottom-left (PreviewCore convention). At 100 % one image pixel is <see cref="DisplayScale"/> DIPs (1, or 72/dpi
/// when "size on screen equals size on printout" is on).
/// </summary>
public sealed class Viewport
{
    /// <summary>Within this distance of the fit magnification, a finished pinch re-enables sticky fit (_enableAutoResizingIfWithinEpsilon).</summary>
    public const double StickyFitEpsilon = 0.005;

    public SizeD ImageSize { get; set; } = new(1, 1);
    public double DisplayScale { get; set; } = 1;
    public SizeD ViewSize { get; set; } = new(800, 600);
    public double Magnification { get; private set; } = 1;
    /// <summary>Sticky fit: the image follows the window size until the user zooms.</summary>
    public bool FitsWindow { get; private set; } = true;
    /// <summary>Scroll offset of the visible area inside the scaled content, in DIPs from its top-left.</summary>
    public double ScrollX { get; private set; }
    public double ScrollY { get; private set; }

    /// <summary>Raised whenever magnification or scroll offset changes.</summary>
    public event EventHandler? Changed;

    private double Scale => DisplayScale * Magnification;

    /// <summary>Size of the image at the current magnification, in DIPs.</summary>
    public SizeD ContentSize => new(ImageSize.Width * Scale, ImageSize.Height * Scale);

    /// <summary>Image pixels per DIP (handle sizes and hit tolerances).</summary>
    public double PixelsPerPoint => 1 / Scale;

    public bool CanZoomIn => Magnification < ZoomSteps.Maximum;
    public bool CanZoomOut => Magnification > ZoomSteps.Minimum;

    /// <summary>Preview never enlarges small images beyond 100 % when fitting; 2 % margin.</summary>
    public double FitMagnification
    {
        get
        {
            double w = ImageSize.Width * DisplayScale, h = ImageSize.Height * DisplayScale;
            if (w <= 0 || h <= 0) return 1;
            return Math.Min(1, Math.Min(ViewSize.Width / w, ViewSize.Height / h) * 0.98);
        }
    }

    /// <summary>Top-left of the image in view coordinates (centred when smaller than the view).</summary>
    public PointD Origin
    {
        get
        {
            var c = ContentSize;
            return new PointD(c.Width < ViewSize.Width ? (ViewSize.Width - c.Width) / 2 : -ScrollX,
                              c.Height < ViewSize.Height ? (ViewSize.Height - c.Height) / 2 : -ScrollY);
        }
    }

    public RectD ImageRectInView
    {
        get
        {
            var o = Origin;
            var c = ContentSize;
            return new RectD(o.X, o.Y, c.Width, c.Height);
        }
    }

    public PointD ImageToView(PointD p)
    {
        var o = Origin;
        return new PointD(o.X + p.X * Scale, o.Y + (ImageSize.Height - p.Y) * Scale);
    }

    public PointD ViewToImage(PointD v)
    {
        var o = Origin;
        return new PointD((v.X - o.X) / Scale, ImageSize.Height - (v.Y - o.Y) / Scale);
    }

    /// <summary>Image rectangle → view rectangle (top-left origin).</summary>
    public RectD ImageToView(RectD r)
    {
        var a = ImageToView(new PointD(r.MinX, r.MaxY));
        return new RectD(a.X, a.Y, r.Width * Scale, r.Height * Scale);
    }

    /// <summary>Visible area in image coordinates (may extend past the image when it is smaller than the view).</summary>
    public RectD VisibleImageRect
    {
        get
        {
            var a = ViewToImage(new PointD(0, ViewSize.Height));
            return new RectD(a.X, a.Y, ViewSize.Width / Scale, ViewSize.Height / Scale);
        }
    }

    /// <summary>Call after the view or image size changed (viewDidLayout): keeps sticky fit and clamps the scroll offset.</summary>
    public void Layout()
    {
        if (FitsWindow) Magnification = FitMagnification;
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// setZoom: ends sticky fit and magnifies about <paramref name="anchor"/> (view point kept fixed; default: the view
    /// centre, which is what NSScrollView's setMagnification(_:centeredAt:) does with the visible-rect centre).
    /// </summary>
    public void SetZoom(double z, PointD? anchor = null)
    {
        FitsWindow = false;
        ApplyZoom(Math.Clamp(z, ZoomSteps.Minimum, ZoomSteps.Maximum), anchor ?? new PointD(ViewSize.Width / 2, ViewSize.Height / 2));
    }

    private void ApplyZoom(double z, PointD anchor)
    {
        var under = ViewToImage(anchor);
        Magnification = z;
        // Scroll so the same image point is under the anchor again.
        ScrollX = under.X * Scale - anchor.X;
        ScrollY = (ImageSize.Height - under.Y) * Scale - anchor.Y;
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ZoomIn() => SetZoom(ZoomSteps.ZoomIn(Magnification));
    public void ZoomOut() => SetZoom(ZoomSteps.ZoomOut(Magnification));
    public void ZoomToActualSize() => SetZoom(1);

    public void ZoomToFit()
    {
        FitsWindow = true;
        Layout();
    }

    /// <summary>
    /// Zoom to Selection: 95 % of the view, selection centred. The macOS port passes the selection centre to
    /// setMagnification(_:centeredAt:); centring it in the view is inferred from Preview's visible behaviour.
    /// </summary>
    public void ZoomToSelection(RectD selection)
    {
        if (selection.IsNull || selection.Width <= 0 || selection.Height <= 0) return;
        double w = selection.Width * DisplayScale, h = selection.Height * DisplayScale;
        double z = Math.Clamp(Math.Min(ViewSize.Width / w, ViewSize.Height / h) * 0.95, ZoomSteps.Minimum, ZoomSteps.Maximum);
        FitsWindow = false;
        Magnification = z;
        var c = selection.Center;
        ScrollX = c.X * Scale - ViewSize.Width / 2;
        ScrollY = (ImageSize.Height - c.Y) * Scale - ViewSize.Height / 2;
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Continuous zoom for pinch and Ctrl+wheel, about a view point.</summary>
    public void Magnify(double factor, PointD anchor) => SetZoom(Magnification * factor, anchor);

    public void PinchEnded() => FitsWindow = Math.Abs(Magnification - FitMagnification) < StickyFitEpsilon;

    public void ScrollTo(double x, double y)
    {
        ScrollX = x;
        ScrollY = y;
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Scrolls by DIPs; positive moves the view right/down over the content.</summary>
    public void ScrollBy(double dx, double dy) => ScrollTo(ScrollX + dx, ScrollY + dy);

    /// <summary>Arrow keys without a selection: points with positive y towards the top of the image (y-up, as on macOS).</summary>
    public void ScrollByPoints(double dx, double dyUp) => ScrollBy(dx, -dyUp);

    public double MaxScrollX => Math.Max(0, ContentSize.Width - ViewSize.Width);
    public double MaxScrollY => Math.Max(0, ContentSize.Height - ViewSize.Height);

    private void Clamp()
    {
        ScrollX = Math.Clamp(ScrollX, 0, MaxScrollX);
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY);
    }
}
