using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using OpenPreview.Rendering;
using PreviewCore;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using WinColor = Windows.UI.Color;

namespace OpenPreview.Views;

/// <summary>
/// The image canvas (ImageCanvasView + the scroll view of ImageContentController in ImageContent.swift): Win2D drawing,
/// own zoom/scroll viewport with overlay scroll bars, pointer/keyboard/wheel input forwarded to <see cref="ImageEditor"/>,
/// and the inline text editor for markup text.
/// </summary>
public sealed partial class ImageView : UserControl, ICanvasHost
{
    private static readonly RGBAColor SelectionHandleFill = new(0.10588, 0.45490, 0.79608);   // PVSelectionHandlesLayer
    private static readonly RGBAColor MaskSelectionTint = new(0.2, 0.45, 1, 0.25);
    private static readonly RGBAColor WandTint = new(1, 0, 0, 0.45);

    private readonly CanvasControl _canvas = new() { IsTabStop = false };
    private readonly ScrollBar _hBar = new() { Orientation = Orientation.Horizontal, IndicatorMode = ScrollingIndicatorMode.MouseIndicator };
    private readonly ScrollBar _vBar = new() { Orientation = Orientation.Vertical, IndicatorMode = ScrollingIndicatorMode.MouseIndicator };
    private readonly Canvas _overlay = new();
    private readonly GpuBitmapCache _bitmaps = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _antsTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _pinchTimer;
    private readonly Dictionary<CursorKind, InputCursor> _cursors = [];
    private double _antsPhase;
    private bool _updatingBars;

    private IPointerGesture? _gesture;
    private Point _lastGestureView;
    private ulong _lastPressTime;
    private Point _lastPressPos;
    private int _clickCount;

    private TextBox? _textBox;
    private MarkupShape? _editingShape;
    private RectD _editingFrame;

    private RGBABuffer? _display;
    private ImageFrame? _displayFor;
    private bool _displayHasAlpha;
    private (SelectionMask Mask, CanvasGeometry Outline, CanvasBitmap? Fill, RectD Bounds)? _maskCache;
    private (SelectionMask Mask, CanvasBitmap? Bitmap, RectD Bounds)? _wandCache;
    private (CanvasDevice Device, float Dpi, CanvasImageBrush Brush)? _checker;

    public ImageView(ImageDocument document, ToolState tools, Prefs prefs, SignatureStore signatures)
    {
        Document = document;
        Tools = tools;
        Prefs = prefs;
        Editor = new ImageEditor(document, tools, this, signatures);

        IsTabStop = true;
        UseSystemFocusVisuals = false;
        _hBar.HorizontalAlignment = HorizontalAlignment.Stretch;
        _hBar.VerticalAlignment = VerticalAlignment.Bottom;
        _vBar.HorizontalAlignment = HorizontalAlignment.Right;
        _vBar.VerticalAlignment = VerticalAlignment.Stretch;
        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(_overlay);
        root.Children.Add(_hBar);
        root.Children.Add(_vBar);
        Content = root;

        _canvas.Draw += (s, e) => DrawContent(e.DrawingSession, s);
        _canvas.CreateResources += (_, _) => { _bitmaps.Clear(); _maskCache = null; _wandCache = null; _checker = null; };
        _canvas.SizeChanged += (_, e) =>
        {
            Viewport.ViewSize = new SizeD(e.NewSize.Width, e.NewSize.Height);
            Viewport.Layout();
        };
        _canvas.PointerPressed += OnPointerPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.PointerCaptureLost += (_, _) => { if (_gesture is not null) PointerUp(_lastGestureView, KeyModifiers.None); };
        _canvas.PointerExited += (_, _) => { if (_gesture is null) Editor.PointerExited(); };
        _canvas.PointerWheelChanged += OnPointerWheelChanged;
        _hBar.ValueChanged += (_, e) => { if (!_updatingBars) Viewport.ScrollTo(e.NewValue, Viewport.ScrollY); };
        _vBar.ValueChanged += (_, e) => { if (!_updatingBars) Viewport.ScrollTo(Viewport.ScrollX, e.NewValue); };

        Viewport.Changed += (_, _) =>
        {
            UpdateScrollBars();
            UpdateTextEditorLayout();
            _canvas.Invalidate();
            ViewportChanged?.Invoke(this, EventArgs.Empty);
        };
        _antsTimer = DispatcherQueue.CreateTimer();
        _antsTimer.Interval = TimeSpan.FromMilliseconds(120);
        _antsTimer.Tick += (_, _) => { _antsPhase += 1; _canvas.Invalidate(); };
        _pinchTimer = DispatcherQueue.CreateTimer();
        _pinchTimer.Interval = TimeSpan.FromMilliseconds(350);
        _pinchTimer.IsRepeating = false;
        _pinchTimer.Tick += (_, _) => Viewport.PinchEnded();
        Editor.SelectionChanged += (_, _) =>
        {
            if (Editor.Selection is not null) { if (!_antsTimer.IsRunning) _antsTimer.Start(); }
            else _antsTimer.Stop();
        };
        document.ContentChanged += (_, _) => ReloadContent();
        prefs.Changed += (_, _) => ReloadContent();
        ActualThemeChanged += (_, _) => _canvas.Invalidate();
        Unloaded += (_, _) =>
        {
            _adjustCancel?.Cancel();
            _antsTimer.Stop();
            _bitmaps.Dispose();
            _canvas.RemoveFromVisualTree();
        };
        ReloadContent();
    }

    public ImageDocument Document { get; }
    public ToolState Tools { get; }
    public Prefs Prefs { get; }
    public ImageEditor Editor { get; }
    public Viewport Viewport { get; } = new();

    /// <summary>Zoom or scroll changed (menu validation, magnification in snapshots).</summary>
    public event EventHandler? ViewportChanged;
    /// <summary>A selection gesture finished (ImageContentController.onPageChange).</summary>
    public event EventHandler? SelectionFinished;

    // MARK: Content

    /// <summary>reloadContent(): size at 100 %, display image, sticky fit.</summary>
    public void ReloadContent()
    {
        if (Document.CurrentFrame is not { } f) return;
        // "1 image pixel equals 1 screen point", or the printed size when size on screen equals size on printout.
        Viewport.DisplayScale = Prefs.RespectDpiForScale ? 72 / f.Dpi : 1;
        Viewport.ImageSize = f.PixelSize;
        Editor.FrameChanged();
        Viewport.Layout();
        _canvas.Invalidate();
    }

    /// <summary>
    /// The adjusted image to draw. Small images are adjusted at once. For large ones an adjusted copy at screen
    /// resolution is shown while the full-resolution image is computed in the background, so Adjust Color sliders stay
    /// live (Core Image renders on the GPU on macOS; the threshold is inferred).
    /// </summary>
    private RGBABuffer DisplayImage(ImageFrame f)
    {
        if (ReferenceEquals(f, _displayFor) && _display is not null) return _display;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _displayFor = f;
        var adjustments = f.Adjustments;
        if (adjustments.IsNeutral) _display = f.Base;
        else if (_fullAdjusted is { } full && ReferenceEquals(full.Base, f.Base) && full.Adjustments == adjustments) _display = full.Image;
        else if (_forceFullResolution || (long)f.Base.Width * f.Base.Height <= SynchronousAdjustPixels)
        {
            _display = adjustments.Apply(f.Base);
            _fullAdjusted = (f.Base, adjustments, _display);
        }
        else
        {
            _display = adjustments.Apply(ProxyBase(f.Base));
            AdjustInBackground(f.Base, adjustments);
        }
        if (!ReferenceEquals(_alphaFor, f.Base))
        {
            _alphaFor = f.Base;
            _displayHasAlpha = f.Properties.TryGetValue(ImageProperties.HasAlpha, out var a) && a is true || f.Base.HasTransparency();
        }
        LastDisplayMilliseconds = clock.ElapsedMilliseconds;
        return _display;
    }

    private const long SynchronousAdjustPixels = 2_000_000;
    private (RGBABuffer Base, ColorAdjustments Adjustments, RGBABuffer Image)? _fullAdjusted;
    private (RGBABuffer Base, int Side, RGBABuffer Proxy)? _proxy;
    private RGBABuffer? _alphaFor;
    private CancellationTokenSource? _adjustCancel;
    private bool _forceFullResolution;

    /// <summary>
    /// The base image reduced to about the size it has on screen: the long side in device pixels rounded up to a power
    /// of two, 512...2048 (so zooming a little does not rebuild it).
    /// </summary>
    private RGBABuffer ProxyBase(RGBABuffer image)
    {
        var r = Viewport.ImageRectInView;
        double onScreen = Math.Max(r.Width, r.Height) * (XamlRoot?.RasterizationScale ?? 1);
        int side = (int)Math.Clamp(Math.Pow(2, Math.Ceiling(Math.Log2(Math.Max(onScreen, 1)))), 512, 2048);
        if (_proxy is { } p && ReferenceEquals(p.Base, image) && p.Side == side) return p.Proxy;
        double scale = Math.Min(1, (double)side / Math.Max(image.Width, image.Height));
        int w = Math.Max(1, (int)Math.Round(image.Width * scale)), h = Math.Max(1, (int)Math.Round(image.Height * scale));
        var proxy = PreviewCore.Drawing.Resampler.AreaAverage(image, w, h);
        _proxy = (image, side, proxy);
        return proxy;
    }

    /// <summary>How long the last display image took to compute (snapshot log).</summary>
    internal long LastDisplayMilliseconds { get; private set; }

    private void AdjustInBackground(RGBABuffer image, ColorAdjustments adjustments)
    {
        _adjustCancel?.Cancel();
        var cancel = _adjustCancel = new CancellationTokenSource();
        var queue = DispatcherQueue;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150, cancel.Token);   // a slider still moving cancels this run
                var result = adjustments.Apply(image);
                if (cancel.IsCancellationRequested) return;
                queue.TryEnqueue(() =>
                {
                    if (cancel.IsCancellationRequested) return;
                    _fullAdjusted = (image, adjustments, result);
                    if (_displayFor is { } current && ReferenceEquals(current.Base, image) && current.Adjustments == adjustments)
                    {
                        _display = result;
                        _canvas.Invalidate();
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private WinColor BackgroundColor =>
        Prefs.BackgroundColor is { } c ? c.ToColor()
        // macOS default is windowBackgroundColor; the Windows 11 base background is the counterpart (inferred).
        : ActualTheme == ElementTheme.Dark ? WinColor.FromArgb(255, 0x20, 0x20, 0x20) : WinColor.FromArgb(255, 0xF3, 0xF3, 0xF3);

    // MARK: Drawing

    /// <summary>Draws background, image, markup and every overlay in view coordinates (also used for snapshots).</summary>
    public void DrawContent(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc)
    {
        ds.Clear(BackgroundColor);
        if (Document.CurrentFrame is not { } f) return;
        var display = DisplayImage(f);
        var vp = Viewport;
        double ppp = vp.PixelsPerPoint, s = 1 / ppp;
        var imageRect = vp.ImageRectInView;
        var userToView = new AffineTransform(s, 0, 0, -s, imageRect.X, imageRect.Y + f.PixelSize.Height * s);
        var interpolation = ppp < 0.5 ? CanvasImageInterpolation.NearestNeighbor : CanvasImageInterpolation.HighQualityCubic;

        if (Prefs.ShowImageBackground && _displayHasAlpha) DrawCheckerboard(ds, rc, imageRect);
        ds.Transform = Matrix3x2.Identity;
        _bitmaps.Get(rc, display).Draw(ds, imageRect.ToRect(), interpolation);

        // Markup is clipped to the image, as in the saved file (the macOS view may draw past its bounds: inferred).
        var ctx = new Win2DDrawingContext(ds, userToView, _bitmaps, interpolation);
        var editing = Editor.EditingShape;
        using (ds.CreateLayer(1f, imageRect.ToRect()))
            MarkupRenderer.Draw(Editor.Markup.Where(m => m.Id != editing), ctx, f.Bounds, display, Document.Codec);
        ds.Transform = Matrix3x2.Identity;

        if (Editor.WandMask is { } wand) DrawWand(ds, rc, wand);
        DrawLassoPath(ds);
        DrawSelection(ds, rc, userToView);
        if (Editor.SelectedShape is { } id && Editor.Markup.FirstOrDefault(m => m.Id == id) is { } shape) DrawShapeHandles(ds, shape);
        DrawDimensionLabel(ds);
        if (Editor.MagnifierOn && Editor.MouseLocation is { } p) DrawMagnifier(ds, userToView, display, p, interpolation);
        ds.Transform = Matrix3x2.Identity;
    }

    /// <summary>8-point cells, white and 0.8 grey, aligned to the image's bottom-left corner (drawCheckerboard).</summary>
    private void DrawCheckerboard(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, RectD imageRect)
    {
        if (_checker is not { } c || c.Device != rc.Device || c.Dpi != rc.Dpi)
        {
            var tile = new CanvasRenderTarget(rc, 16, 16);
            using (var t = tile.CreateDrawingSession())
            {
                t.Clear(Microsoft.UI.Colors.White);
                var grey = RGBAColor.Gray(0.8).ToColor();
                t.FillRectangle(0, 8, 8, 8, grey);    // bottom-left cell (row 0 from the bottom)
                t.FillRectangle(8, 0, 8, 8, grey);    // top-right cell
            }
            var brush = new CanvasImageBrush(rc, tile)
            {
                ExtendX = CanvasEdgeBehavior.Wrap,
                ExtendY = CanvasEdgeBehavior.Wrap,
                Interpolation = CanvasImageInterpolation.NearestNeighbor,
            };
            _checker = c = (rc.Device, rc.Dpi, brush);
        }
        ds.Transform = Matrix3x2.Identity;
        c.Brush.Transform = Matrix3x2.CreateTranslation((float)imageRect.X, (float)(imageRect.MaxY - 16));
        var visible = imageRect.Intersection(new RectD(0, 0, Viewport.ViewSize.Width, Viewport.ViewSize.Height));
        if (!visible.IsNull && visible.Width > 0 && visible.Height > 0) ds.FillRectangle(visible.ToRect(), c.Brush);
    }

    /// <summary>A mask's set pixels as a tinted bitmap of its bounding box (premultiplied).</summary>
    private static CanvasBitmap? MaskBitmap(ICanvasResourceCreator rc, SelectionMask m, RGBAColor tint, out RectD bounds)
    {
        bounds = m.Bounds;
        if (bounds.IsNull || bounds.Width <= 0 || bounds.Height <= 0) return null;
        int x0 = (int)bounds.MinX, w = (int)bounds.Width, h = (int)bounds.Height;
        int row0 = m.Height - (int)bounds.MaxY;
        byte a = ColorMath.To8(tint.A);
        byte r = (byte)(ColorMath.To8(tint.R) * a / 255), g = (byte)(ColorMath.To8(tint.G) * a / 255), b = (byte)(ColorMath.To8(tint.B) * a / 255);
        var bytes = new byte[w * h * 4];
        for (int row = 0; row < h; row++)
        {
            int src = (row0 + row) * m.Width + x0, dst = row * w * 4;
            for (int x = 0; x < w; x++, dst += 4)
                if (m.Bits[src + x] != 0) { bytes[dst] = r; bytes[dst + 1] = g; bytes[dst + 2] = b; bytes[dst + 3] = a; }
        }
        return CanvasBitmap.CreateFromBytes(rc, bytes, w, h, Windows.Graphics.DirectX.DirectXPixelFormat.R8G8B8A8UIntNormalized, 96, CanvasAlphaMode.Premultiplied);
    }

    private void DrawWand(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, SelectionMask wand)
    {
        if (_wandCache is not { } c || !ReferenceEquals(c.Mask, wand))
        {
            _wandCache?.Bitmap?.Dispose();
            var bmp = MaskBitmap(rc, wand, WandTint, out var b);
            _wandCache = c = (wand, bmp, b);
        }
        if (c.Bitmap is { } bitmap) ds.DrawImage(bitmap, Viewport.ImageToView(c.Bounds).ToRect(), bitmap.Bounds, 1, CanvasImageInterpolation.NearestNeighbor);
    }

    private static CanvasStrokeStyle? s_dash, s_roundStroke;
    private static CanvasStrokeStyle RoundStroke => s_roundStroke ??= new CanvasStrokeStyle
    {
        StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round,
    };

    private static CanvasStrokeStyle Dashes(double phase)
    {
        s_dash ??= new CanvasStrokeStyle { CustomDashStyle = [4, 4] };
        s_dash.DashOffset = (float)phase;
        return s_dash;
    }

    /// <summary>Live Lasso path (marching ants) or Smart Lasso pen stroke (red, round caps).</summary>
    private void DrawLassoPath(CanvasDrawingSession ds)
    {
        var pts = Editor.LassoPoints;
        if (pts.Count < 2) return;
        using var pb = new CanvasPathBuilder(ds);
        pb.BeginFigure(Viewport.ImageToView(pts[0]).ToVector());
        for (int i = 1; i < pts.Count; i++) pb.AddLine(Viewport.ImageToView(pts[i]).ToVector());
        pb.EndFigure(CanvasFigureLoop.Open);
        using var g = CanvasGeometry.CreatePath(pb);
        if (Editor.LassoIsSmart)
        {
            ds.DrawGeometry(g, new RGBAColor(1, 0, 0, 0.5).ToColor(), (float)Editor.SmartLassoPenSize, RoundStroke);
        }
        else
        {
            ds.DrawGeometry(g, Microsoft.UI.Colors.White, 1);
            ds.DrawGeometry(g, Microsoft.UI.Colors.Black, 1, Dashes(0));
        }
    }

    private void DrawSelection(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, AffineTransform userToView)
    {
        if (Editor.Selection is not { } sel) return;
        CanvasGeometry outline;
        switch (sel)
        {
            case ImageSelection.Rectangle r:
                outline = CanvasGeometry.CreateRectangle(rc, Viewport.ImageToView(r.Rect.Standardized()).ToRect());
                break;
            case ImageSelection.Ellipse e:
            {
                var v = Viewport.ImageToView(e.Rect.Standardized());
                outline = CanvasGeometry.CreateEllipse(rc, (float)v.MidX, (float)v.MidY, (float)(v.Width / 2), (float)(v.Height / 2));
                break;
            }
            case ImageSelection.Mask { Value: var m }:
            {
                if (_maskCache is not { } c || !ReferenceEquals(c.Mask, m) || c.Outline.Device != rc.Device)
                {
                    _maskCache?.Outline.Dispose();
                    _maskCache?.Fill?.Dispose();
                    var fill = MaskBitmap(rc, m, MaskSelectionTint, out var b);
                    _maskCache = c = (m, m.OutlinePath().ToGeometry(rc), fill, b);
                }
                if (c.Fill is { } bmp) ds.DrawImage(bmp, Viewport.ImageToView(c.Bounds).ToRect(), bmp.Bounds, 1, CanvasImageInterpolation.NearestNeighbor);
                outline = c.Outline.Transform(userToView.ToMatrix());
                break;
            }
            default:
                return;
        }
        ds.DrawGeometry(outline, Microsoft.UI.Colors.White, 1);
        ds.DrawGeometry(outline, Microsoft.UI.Colors.Black, 1, Dashes(_antsPhase));
        outline.Dispose();

        // Eight handles on rectangular and elliptical selections (blue fill, white stroke).
        if (Editor.ResizableSelectionRect is { } rr)
            foreach (var hp in ImageEditor.SelectionHandlePoints(rr))
            {
                var c = Viewport.ImageToView(hp).ToVector();
                ds.FillCircle(c, 4, SelectionHandleFill.ToColor());
                ds.DrawCircle(c, 4, Microsoft.UI.Colors.White, 1);
            }
    }

    private WinColor AccentColor =>
        Application.Current.Resources.TryGetValue("SystemAccentColor", out var v) && v is WinColor c ? c : WinColor.FromArgb(255, 0, 103, 192);

    private void DrawShapeHandles(CanvasDrawingSession ds, MarkupShape s)
    {
        var accent = AccentColor;
        if (!s.Kind.IsLinear()) ds.DrawRectangle(Viewport.ImageToView(s.Frame).ToRect(), accent, 1);
        foreach (var p in ImageEditor.HandlePoints(s))
        {
            var c = Viewport.ImageToView(p).ToVector();
            ds.FillCircle(c, 4, Microsoft.UI.Colors.White);
            ds.DrawCircle(c, 4, accent, 1.5f);
        }
    }

    /// <summary>"W x H" pill below-right of the pointer: 11 pt white text on 60 % black, radius 5.</summary>
    private void DrawDimensionLabel(CanvasDrawingSession ds)
    {
        if (Editor.DimensionLabel is not { } label) return;
        var at = Viewport.ImageToView(label.At);
        using var format = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 11 };
        using var layout = new CanvasTextLayout(ds, label.Text, format, 1000, 100);
        var size = layout.LayoutBounds;
        var box = new Rect(at.X + 12, at.Y + 17, size.Width + 10, size.Height + 5);
        ds.FillRoundedRectangle(box, 5, 5, RGBAColor.Gray(0, 0.6).ToColor());
        ds.DrawTextLayout(layout, (float)(box.X + 5), (float)(box.Y + 2.5), Microsoft.UI.Colors.White);
    }

    /// <summary>Loupe: 100 × 100 pt region at the current level (300 pt circle at 3x).</summary>
    private void DrawMagnifier(CanvasDrawingSession ds, AffineTransform userToView, RGBABuffer display, PointD p, CanvasImageInterpolation interpolation)
    {
        double ppp = Viewport.PixelsPerPoint, radius = 150 * ppp;
        var loupe = new MarkupShape(MarkupKind.Loupe, new RectD(p.X - radius, p.Y - radius, radius * 2, radius * 2))
        {
            Magnification = Editor.LoupeMagnification,
            StrokeColor = new RGBAColor(0.3, 0.3, 0.3),
            LineWidth = 2 * ppp,
        };
        var ctx = new Win2DDrawingContext(ds, userToView, _bitmaps, interpolation);
        MarkupRenderer.Draw(loupe, ctx, Document.CurrentFrame!.Bounds, display, Document.Codec);
    }

    /// <summary>Renders the canvas as it is on screen into pixels (snapshot mode; same shared device as the control).</summary>
    public RGBABuffer RenderSnapshot()
    {
        var device = CanvasDevice.GetSharedDevice();
        int w = Math.Max(1, (int)Viewport.ViewSize.Width), h = Math.Max(1, (int)Viewport.ViewSize.Height);
        using var target = new CanvasRenderTarget(device, w, h, 96);
        // Snapshots always show the full-resolution adjusted image.
        _forceFullResolution = true;
        _displayFor = null;
        try
        {
            using (var ds = target.CreateDrawingSession()) DrawContent(ds, target);
        }
        finally
        {
            _forceFullResolution = false;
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
            _hBar.Maximum = vp.MaxScrollX;
            _hBar.ViewportSize = vp.ViewSize.Width;
            _hBar.LargeChange = vp.ViewSize.Width * 0.9;
            _hBar.SmallChange = 20;
            _hBar.Value = vp.ScrollX;
            _hBar.Visibility = vp.MaxScrollX > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            _vBar.Maximum = vp.MaxScrollY;
            _vBar.ViewportSize = vp.ViewSize.Height;
            _vBar.LargeChange = vp.ViewSize.Height * 0.9;
            _vBar.SmallChange = 20;
            _vBar.Value = vp.ScrollY;
            _vBar.Visibility = vp.MaxScrollY > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updatingBars = false;
        }
    }

    // MARK: Pointer

    private static KeyModifiers Mods(VirtualKeyModifiers m) =>
        (m.HasFlag(VirtualKeyModifiers.Shift) ? KeyModifiers.Shift : 0)
        | (m.HasFlag(VirtualKeyModifiers.Control) ? KeyModifiers.Control : 0)
        | (m.HasFlag(VirtualKeyModifiers.Menu) ? KeyModifiers.Alt : 0);

    private static bool IsDown(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);

    private static KeyModifiers CurrentMods() =>
        (IsDown(VirtualKey.Shift) ? KeyModifiers.Shift : 0) | (IsDown(VirtualKey.Control) ? KeyModifiers.Control : 0) | (IsDown(VirtualKey.Menu) ? KeyModifiers.Alt : 0);

    private static PointD ToPoint(Point p) => new(p.X, p.Y);

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);

    private int CountClicks(PointerPoint pt)
    {
        ulong t = pt.Timestamp;   // microseconds
        double dx = Math.Abs(pt.Position.X - _lastPressPos.X), dy = Math.Abs(pt.Position.Y - _lastPressPos.Y);
        bool near = dx <= GetSystemMetrics(36) / 2.0 && dy <= GetSystemMetrics(37) / 2.0;   // SM_CXDOUBLECLK, SM_CYDOUBLECLK
        _clickCount = _clickCount > 0 && near && t - _lastPressTime <= GetDoubleClickTime() * 1000UL ? _clickCount + 1 : 1;
        _lastPressTime = t;
        _lastPressPos = pt.Position;
        return _clickCount;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        if (!pt.Properties.IsLeftButtonPressed) return;
        Focus(FocusState.Pointer);
        PointerDown(pt.Position, Mods(e.KeyModifiers), CountClicks(pt));
        if (_gesture is not null) _canvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        if (_gesture is not null) PointerDrag(pt.Position, Mods(e.KeyModifiers));
        else Hover(pt.Position);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_gesture is null) return;
        PointerUp(e.GetCurrentPoint(_canvas).Position, Mods(e.KeyModifiers));
        _canvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    /// <summary>Mouse down at a view point (also driven by the snapshot harness).</summary>
    internal void PointerDown(Point view, KeyModifiers mods, int clickCount)
    {
        var p = Viewport.ViewToImage(ToPoint(view));
        _lastGestureView = view;
        _gesture = Editor.PointerPressed(p, mods, clickCount, ToPoint(view));
        UpdateCursor();
    }

    internal void PointerDrag(Point view, KeyModifiers mods)
    {
        if (_gesture is null) return;
        AutoScroll(view);
        _lastGestureView = view;
        _gesture.Move(Viewport.ViewToImage(ToPoint(view)), mods, ToPoint(view));
    }

    internal void PointerUp(Point view, KeyModifiers mods)
    {
        var g = _gesture;
        _gesture = null;
        g?.End(Viewport.ViewToImage(ToPoint(view)), mods);
        Editor.PointerMoved(Viewport.ViewToImage(ToPoint(view)));
        UpdateCursor();
    }

    internal void Hover(Point view)
    {
        Editor.PointerMoved(Viewport.ViewToImage(ToPoint(view)));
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
        else Viewport.ScrollBy(0, -delta * 0.5);
    }

    // MARK: Cursor

    private void UpdateCursor()
    {
        var kind = Editor.MouseLocation is { } p ? Editor.CursorAt(p) : CursorKind.Arrow;
        if (!_cursors.TryGetValue(kind, out var cursor))
        {
            cursor = InputSystemCursor.Create(kind switch
            {
                CursorKind.Crosshair => InputSystemCursorShape.Cross,
                CursorKind.ResizeLeftRight => InputSystemCursorShape.SizeWestEast,
                CursorKind.ResizeUpDown => InputSystemCursorShape.SizeNorthSouth,
                // Windows has no open/closed hand system cursors: the move cursor stands in (inferred substitute).
                CursorKind.OpenHand or CursorKind.ClosedHand => InputSystemCursorShape.SizeAll,
                _ => InputSystemCursorShape.Arrow,
            });
            _cursors[kind] = cursor;
        }
        ProtectedCursor = cursor;
    }

    // MARK: Keyboard

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) { base.OnKeyDown(e); return; }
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
        if (key is { } k && Editor.KeyDown(k, CurrentMods()))
        {
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    // MARK: ICanvasHost

    public double PixelsPerPoint => Viewport.PixelsPerPoint;
    public RectD VisibleImageRect => Viewport.VisibleImageRect;
    public void Invalidate() => _canvas.Invalidate();
    public void Beep() => MessageBeep(0);
    public void ScrollByPoints(double dx, double dyUp) => Viewport.ScrollByPoints(dx, dyUp);
    public void SelectionDidChange() => SelectionFinished?.Invoke(this, EventArgs.Empty);
    public void CursorChanged() => UpdateCursor();

    public void ShowTextEditor(MarkupShape shape, RectD frame)
    {
        CloseTextEditor();
        _editingShape = shape;
        _editingFrame = frame;
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var box = new TextBox
        {
            Text = shape.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0),
            MinHeight = 0,
            MinWidth = 0,
            BorderThickness = new Thickness(0),
            Background = transparent,
            Foreground = new SolidColorBrush(shape.TextColor.ToColor()),
            FontFamily = new FontFamily(FontMap.Family(shape.FontName)),
            IsSpellCheckEnabled = false,
        };
        // No focus background or underline: the text sits directly on the image like AnnotationKit's text boxes.
        foreach (var key in (string[])["TextControlBackgroundFocused", "TextControlBackgroundPointerOver", "TextControlBorderBrushFocused",
                                       "TextControlBorderBrushPointerOver", "TextControlBorderBrush", "TextControlBackground"])
            box.Resources[key] = transparent;
        box.Resources["TextControlForegroundFocused"] = box.Foreground;
        box.Resources["TextControlForegroundPointerOver"] = box.Foreground;
        box.LostFocus += (_, _) => { if (ReferenceEquals(_textBox, box)) Editor.EndTextEditing(); };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            Editor.EndTextEditing();
            Focus(FocusState.Programmatic);
        };
        _textBox = box;
        _overlay.Children.Add(box);
        UpdateTextEditorLayout();
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
    }

    public string? CloseTextEditor()
    {
        if (_textBox is not { } box) return null;
        _textBox = null;
        _editingShape = null;
        var text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        _overlay.Children.Remove(box);
        return text;
    }

    /// <summary>Text currently typed in the inline editor (snapshot harness).</summary>
    internal void TypeInEditor(string text)
    {
        if (_textBox is { } box) box.Text = text;
    }

    private void UpdateTextEditorLayout()
    {
        if (_textBox is not { } box || _editingShape is not { } s) return;
        var r = Viewport.ImageToView(_editingFrame);
        Canvas.SetLeft(box, r.X);
        Canvas.SetTop(box, r.Y);
        box.Width = Math.Max(1, r.Width);
        box.Height = Math.Max(1, r.Height);
        box.FontSize = Math.Max(1, s.FontSize / Viewport.PixelsPerPoint);
    }
}
