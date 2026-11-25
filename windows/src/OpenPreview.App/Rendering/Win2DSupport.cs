using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using PreviewCore;
using PreviewCore.Drawing;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using WinColor = Windows.UI.Color;

namespace OpenPreview.Rendering;

internal static class Win2DExtensions
{
    public static WinColor ToColor(this RGBAColor c) =>
        WinColor.FromArgb(ColorMath.To8(c.A), ColorMath.To8(c.R), ColorMath.To8(c.G), ColorMath.To8(c.B));

    public static RGBAColor ToRgba(this WinColor c) => new(c.R / 255.0, c.G / 255.0, c.B / 255.0, c.A / 255.0);

    /// <summary>CGAffineTransform-style (x' = a·x + c·y + tx) → System.Numerics row-vector matrix.</summary>
    public static Matrix3x2 ToMatrix(this AffineTransform t) =>
        new((float)t.A, (float)t.B, (float)t.C, (float)t.D, (float)t.Tx, (float)t.Ty);

    public static Rect ToRect(this RectD r) => new(r.MinX, r.MinY, Math.Max(0, r.Width), Math.Max(0, r.Height));

    public static Vector2 ToVector(this PointD p) => new((float)p.X, (float)p.Y);

    /// <summary>Builds a Direct2D geometry from a PreviewCore path (Core Graphics subpath rules).</summary>
    public static CanvasGeometry ToGeometry(this GraphicsPath path, ICanvasResourceCreator rc, FillRule rule = FillRule.NonZero)
    {
        using var pb = new CanvasPathBuilder(rc);
        pb.SetFilledRegionDetermination(rule == FillRule.EvenOdd ? CanvasFilledRegionDetermination.Alternate : CanvasFilledRegionDetermination.Winding);
        bool open = false;
        Vector2 start = default, current = default;
        foreach (var c in path.Commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.MoveTo:
                    if (open) pb.EndFigure(CanvasFigureLoop.Open);
                    start = current = c.Point.ToVector();
                    pb.BeginFigure(start);
                    open = true;
                    break;
                case PathCommandKind.LineTo:
                    if (!open) { pb.BeginFigure(current); start = current; open = true; }
                    current = c.Point.ToVector();
                    pb.AddLine(current);
                    break;
                case PathCommandKind.CubicTo:
                    if (!open) { pb.BeginFigure(current); start = current; open = true; }
                    current = c.Point.ToVector();
                    pb.AddCubicBezier(c.Control1.ToVector(), c.Control2.ToVector(), current);
                    break;
                case PathCommandKind.Close:
                    if (open) pb.EndFigure(CanvasFigureLoop.Closed);
                    open = false;
                    current = start;
                    break;
            }
        }
        if (open) pb.EndFigure(CanvasFigureLoop.Open);
        return CanvasGeometry.CreatePath(pb);
    }

    /// <summary>Straight RGBA8 (row 0 at the top) → premultiplied RGBA8 bytes of a sub-rectangle.</summary>
    public static byte[] PremultipliedRgba(RGBABuffer b, int x0, int y0, int w, int h)
    {
        var dst = new byte[w * h * 4];
        var src = b.Pixels;
        Parallel.For(0, h, row =>
        {
            int s = ((y0 + row) * b.Width + x0) * 4, d = row * w * 4;
            for (int x = 0; x < w; x++, s += 4, d += 4)
            {
                int a = src[s + 3];
                if (a == 255)
                {
                    dst[d] = src[s]; dst[d + 1] = src[s + 1]; dst[d + 2] = src[s + 2]; dst[d + 3] = 255;
                }
                else if (a != 0)
                {
                    dst[d] = (byte)((src[s] * a + 127) / 255);
                    dst[d + 1] = (byte)((src[s + 1] * a + 127) / 255);
                    dst[d + 2] = (byte)((src[s + 2] * a + 127) / 255);
                    dst[d + 3] = (byte)a;
                }
            }
        });
        return dst;
    }

    /// <summary>Premultiplied BGRA8 (Direct2D render target bytes) → straight RGBA8 buffer.</summary>
    public static RGBABuffer FromPremultipliedBgra(byte[] bgra, int w, int h)
    {
        var buf = new RGBABuffer(w, h);
        var px = buf.Pixels;
        for (int i = 0; i < w * h * 4; i += 4)
        {
            int a = bgra[i + 3];
            if (a == 0) continue;
            px[i] = (byte)Math.Min(255, (bgra[i + 2] * 255 + a / 2) / a);
            px[i + 1] = (byte)Math.Min(255, (bgra[i + 1] * 255 + a / 2) / a);
            px[i + 2] = (byte)Math.Min(255, (bgra[i] * 255 + a / 2) / a);
            px[i + 3] = (byte)a;
        }
        return buf;
    }
}

/// <summary>Markup font names (macOS families) → installed Windows families. The substitutions are ours (inferred).</summary>
internal static class FontMap
{
    private static readonly Dictionary<string, string> s_map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Helvetica"] = "Arial",
        ["Helvetica Neue"] = "Arial",
        ["Avenir Next"] = "Segoe UI",
        ["Menlo"] = "Consolas",
        ["Marker Felt"] = "Segoe Print",
        ["Noteworthy"] = "Segoe Print",
    };

    public static string Family(string name) => s_map.TryGetValue(name, out var f) ? f : name;
}

/// <summary>
/// An image as GPU bitmaps no larger than the device allows. Several tiles are composed 1:1 (integer offsets, no
/// filtering) into one command list that is then scaled as a single image, so filtering has no seams.
/// </summary>
internal sealed class TiledBitmap : IDisposable
{
    private readonly List<(CanvasBitmap Bitmap, int X, int Y)> _tiles = [];
    private readonly CanvasCommandList? _composite;
    public int Width { get; }
    public int Height { get; }

    public TiledBitmap(ICanvasResourceCreator rc, RGBABuffer image, int maxTile)
    {
        Width = image.Width;
        Height = image.Height;
        int step = Math.Max(64, maxTile);
        for (int y = 0; y < Height; y += step)
            for (int x = 0; x < Width; x += step)
            {
                int w = Math.Min(step, Width - x), h = Math.Min(step, Height - y);
                var bytes = Win2DExtensions.PremultipliedRgba(image, x, y, w, h);
                _tiles.Add((CanvasBitmap.CreateFromBytes(rc, bytes, w, h, DirectXPixelFormat.R8G8B8A8UIntNormalized, 96, CanvasAlphaMode.Premultiplied), x, y));
            }
        if (_tiles.Count > 1)
        {
            _composite = new CanvasCommandList(rc);
            using var ds = _composite.CreateDrawingSession();
            ds.Antialiasing = CanvasAntialiasing.Aliased;
            foreach (var (bmp, x, y) in _tiles)
                ds.DrawImage(bmp, x, y, bmp.Bounds, 1, CanvasImageInterpolation.NearestNeighbor);
        }
    }

    /// <summary>Draws the image into <paramref name="dest"/> (in the session's current coordinates, row 0 at the top).</summary>
    public void Draw(CanvasDrawingSession ds, Rect dest, CanvasImageInterpolation interpolation, float opacity = 1)
    {
        if (_composite is { } c) ds.DrawImage(c, dest, new Rect(0, 0, Width, Height), opacity, interpolation);
        else ds.DrawImage(_tiles[0].Bitmap, dest, _tiles[0].Bitmap.Bounds, opacity, interpolation);
    }

    public void Dispose()
    {
        _composite?.Dispose();
        foreach (var t in _tiles) t.Bitmap.Dispose();
        _tiles.Clear();
    }
}

/// <summary>GPU copies of pixel buffers, by reference, least recently used dropped first.</summary>
internal sealed class GpuBitmapCache(int capacity = 8) : IDisposable
{
    private readonly Dictionary<RGBABuffer, (TiledBitmap Bitmap, long Used)> _entries = new(ReferenceEqualityComparer.Instance);
    private long _clock;

    public TiledBitmap Get(ICanvasResourceCreatorWithDpi rc, RGBABuffer image)
    {
        if (_entries.TryGetValue(image, out var e))
        {
            _entries[image] = (e.Bitmap, ++_clock);
            return e.Bitmap;
        }
        int max = Math.Min(8192, rc.Device.MaximumBitmapSizeInPixels);
        var bmp = new TiledBitmap(rc, image, max);
        _entries[image] = (bmp, ++_clock);
        while (_entries.Count > capacity)
        {
            var oldest = _entries.MinBy(kv => kv.Value.Used);
            oldest.Value.Bitmap.Dispose();
            _entries.Remove(oldest.Key);
        }
        return bmp;
    }

    public void Clear()
    {
        foreach (var e in _entries.Values) e.Bitmap.Dispose();
        _entries.Clear();
    }

    public void Dispose() => Clear();
}

/// <summary>
/// <see cref="IDrawingContext"/> over a Win2D drawing session so <see cref="MarkupRenderer"/> draws on screen with
/// Direct2D. User space is image pixels with the origin at the bottom-left; <paramref name="userToDevice"/> maps it
/// to the session's coordinates (DIPs, y down).
/// </summary>
internal sealed class Win2DDrawingContext(CanvasDrawingSession ds, AffineTransform userToDevice, GpuBitmapCache bitmaps,
    CanvasImageInterpolation interpolation) : IDrawingContext
{
    private static CanvasStrokeStyle? s_round;
    private AffineTransform _ctm = userToDevice;
    private readonly Stack<(AffineTransform Ctm, int Layers)> _stack = new();
    private readonly Stack<(CanvasActiveLayer Layer, CanvasGeometry Geometry)> _layers = new();

    private static CanvasStrokeStyle Round => s_round ??= new CanvasStrokeStyle
    {
        StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, DashCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round,
    };

    public void SaveState() => _stack.Push((_ctm, _layers.Count));

    public void RestoreState()
    {
        if (_stack.Count == 0) return;
        var (ctm, layers) = _stack.Pop();
        while (_layers.Count > layers)
        {
            var (layer, geometry) = _layers.Pop();
            layer.Dispose();
            geometry.Dispose();
        }
        _ctm = ctm;
    }

    public void ConcatTransform(AffineTransform transform) => _ctm = transform.Concatenating(_ctm);

    public void ClipToPath(GraphicsPath path, FillRule rule = FillRule.NonZero)
    {
        ds.Transform = _ctm.ToMatrix();
        var g = path.ToGeometry(ds, rule);
        _layers.Push((ds.CreateLayer(1f, g), g));
    }

    public void FillPath(GraphicsPath path, RGBAColor color, FillRule rule = FillRule.NonZero)
    {
        ds.Transform = _ctm.ToMatrix();
        using var g = path.ToGeometry(ds, rule);
        ds.FillGeometry(g, color.ToColor());
    }

    public void StrokePath(GraphicsPath path, RGBAColor color, double lineWidth, LineCap cap = LineCap.Round, LineJoin join = LineJoin.Round)
    {
        ds.Transform = _ctm.ToMatrix();
        using var g = path.ToGeometry(ds);
        ds.DrawGeometry(g, color.ToColor(), (float)lineWidth, Round);
    }

    public void DrawImage(RGBABuffer image, RectD destination)
    {
        if (destination.IsNull || destination.Width <= 0 || destination.Height <= 0) return;
        var d = destination.Standardized();
        // Bitmap pixel space (x right, y down) → user space: top row at the destination's max Y.
        var local = new AffineTransform(d.Width / image.Width, 0, 0, -d.Height / image.Height, d.MinX, d.MaxY);
        ds.Transform = local.Concatenating(_ctm).ToMatrix();
        bitmaps.Get(ds, image).Draw(ds, new Rect(0, 0, image.Width, image.Height), interpolation);
    }

    public void DrawText(string text, RectD frame, string fontName, double fontSize, RGBAColor color)
    {
        if (string.IsNullOrEmpty(text) || frame.IsNull || frame.Width <= 0 || frame.Height <= 0 || fontSize <= 0) return;
        // Text space (x right, y down from the frame's top-left) → user space.
        var local = new AffineTransform(1, 0, 0, -1, frame.MinX, frame.MaxY);
        ds.Transform = local.Concatenating(_ctm).ToMatrix();
        TextDrawing.Draw(ds, text, frame.Width, frame.Height, fontName, fontSize, color);
    }
}

internal static class TextDrawing
{
    /// <summary>
    /// Wrapped text inside a frame, first line at the top (CTFramesetter): only lines that fit entirely in the frame
    /// are drawn, as a CTFrame contains only those.
    /// </summary>
    public static void Draw(CanvasDrawingSession ds, string text, double width, double height, string fontName, double fontSize, RGBAColor color)
    {
        using var format = new CanvasTextFormat
        {
            FontFamily = FontMap.Family(fontName),
            FontSize = (float)Math.Min(fontSize, 30000),
            WordWrapping = CanvasWordWrapping.Wrap,
        };
        using var layout = new CanvasTextLayout(ds, text, format, (float)width, (float)height);
        double visible = 0;
        foreach (var line in layout.LineMetrics)
        {
            if (visible + line.Height > height + 0.01) break;
            visible += line.Height;
        }
        if (visible <= 0) return;
        using (ds.CreateLayer(1f, new Rect(0, 0, width, visible)))
            ds.DrawTextLayout(layout, 0, 0, color.ToColor());
    }
}

/// <summary>DirectWrite text for <see cref="SoftwareCanvas"/> (flattening on save, copy): rendered off-screen at device resolution.</summary>
internal sealed class Win2DTextRasterizer : ITextRasterizer
{
    public static Win2DTextRasterizer Shared { get; } = new();

    public void DrawText(SoftwareCanvas canvas, string text, RectD frame, string fontName, double fontSize, RGBAColor color)
    {
        if (string.IsNullOrEmpty(text) || frame.IsNull || frame.Width <= 0 || frame.Height <= 0) return;
        var t = canvas.CurrentTransform;
        PointD[] corners = [new(frame.MinX, frame.MinY), new(frame.MaxX, frame.MinY), new(frame.MinX, frame.MaxY), new(frame.MaxX, frame.MaxY)];
        var dev = corners.Select(t.Apply).ToArray();
        int x0 = Math.Max(0, (int)Math.Floor(dev.Min(p => p.X))), y0 = Math.Max(0, (int)Math.Floor(dev.Min(p => p.Y)));
        int x1 = Math.Min(canvas.Width, (int)Math.Ceiling(dev.Max(p => p.X))), y1 = Math.Min(canvas.Height, (int)Math.Ceiling(dev.Max(p => p.Y)));
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0) return;

        var device = CanvasDevice.GetSharedDevice();
        using var target = new CanvasRenderTarget(device, w, h, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Microsoft.UI.Colors.Transparent);
            var textToUser = new AffineTransform(1, 0, 0, -1, frame.MinX, frame.MaxY);
            ds.Transform = textToUser.Concatenating(t).Concatenating(AffineTransform.Translation(-x0, -y0)).ToMatrix();
            TextDrawing.Draw(ds, text, frame.Width, frame.Height, fontName, fontSize, color);
        }
        var buf = Win2DExtensions.FromPremultipliedBgra(target.GetPixelBytes(), w, h);
        // Device rectangle back in user space (axis-aligned transforms only: markup text is never rotated).
        var inv = t.Inverted();
        var a = inv.Apply(new PointD(x0, y0));
        var b = inv.Apply(new PointD(x1, y1));
        canvas.DrawImage(buf, RectD.FromCorners(a, b));
    }
}
