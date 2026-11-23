namespace PreviewCore.Drawing;

public enum PathCommandKind { MoveTo, LineTo, CubicTo, Close }

/// <summary>One path element. For <see cref="PathCommandKind.CubicTo"/>, <see cref="Point"/> is the end point.</summary>
public readonly record struct PathCommand(PathCommandKind Kind, PointD Point, PointD Control1 = default, PointD Control2 = default);

public enum FillRule { NonZero, EvenOdd }

/// <summary>Flattened subpath in device space.</summary>
public sealed class Polyline(List<PointD> points, bool closed)
{
    public List<PointD> Points { get; } = points;
    public bool Closed { get; } = closed;
}

/// <summary>
/// Vector path (CGPath replacement): move/line/cubic/close commands in user space. Built-in shapes (rectangles,
/// ellipses, rounded rectangles) are counter-clockwise in y-up coordinates, so non-zero fills of several shapes union.
/// Ellipses use the usual four-cubic approximation (kappa 0.5523), as Core Graphics does.
/// </summary>
public sealed class GraphicsPath
{
    private const double Kappa = 0.5522847498307936;
    private readonly List<PathCommand> _commands = [];
    private PointD _subpathStart;

    public IReadOnlyList<PathCommand> Commands => _commands;
    public bool IsEmpty => _commands.Count == 0;
    public PointD CurrentPoint { get; private set; }

    public GraphicsPath MoveTo(PointD p)
    {
        _commands.Add(new PathCommand(PathCommandKind.MoveTo, p));
        _subpathStart = CurrentPoint = p;
        return this;
    }

    public GraphicsPath MoveTo(double x, double y) => MoveTo(new PointD(x, y));

    public GraphicsPath LineTo(PointD p)
    {
        if (_commands.Count == 0) return MoveTo(p);
        _commands.Add(new PathCommand(PathCommandKind.LineTo, p));
        CurrentPoint = p;
        return this;
    }

    public GraphicsPath LineTo(double x, double y) => LineTo(new PointD(x, y));

    public GraphicsPath CubicTo(PointD c1, PointD c2, PointD p)
    {
        if (_commands.Count == 0) MoveTo(c1);
        _commands.Add(new PathCommand(PathCommandKind.CubicTo, p, c1, c2));
        CurrentPoint = p;
        return this;
    }

    public GraphicsPath Close()
    {
        if (_commands.Count == 0 || _commands[^1].Kind == PathCommandKind.Close) return this;
        _commands.Add(new PathCommand(PathCommandKind.Close, _subpathStart));
        CurrentPoint = _subpathStart;
        return this;
    }

    /// <summary>CGPath addLines(between:): a move to the first point and lines to the rest (not closed).</summary>
    public GraphicsPath AddLines(IReadOnlyList<PointD> points)
    {
        if (points.Count == 0) return this;
        MoveTo(points[0]);
        for (int i = 1; i < points.Count; i++) LineTo(points[i]);
        return this;
    }

    public GraphicsPath AddRect(RectD r)
    {
        if (r.IsNull) return this;
        r = r.Standardized();
        MoveTo(r.MinX, r.MinY).LineTo(r.MaxX, r.MinY).LineTo(r.MaxX, r.MaxY).LineTo(r.MinX, r.MaxY);
        return Close();
    }

    public GraphicsPath AddEllipse(RectD r)
    {
        if (r.IsNull) return this;
        r = r.Standardized();
        double cx = r.MidX, cy = r.MidY, rx = r.Width / 2, ry = r.Height / 2;
        double kx = rx * Kappa, ky = ry * Kappa;
        MoveTo(cx + rx, cy);
        CubicTo(new(cx + rx, cy + ky), new(cx + kx, cy + ry), new(cx, cy + ry));
        CubicTo(new(cx - kx, cy + ry), new(cx - rx, cy + ky), new(cx - rx, cy));
        CubicTo(new(cx - rx, cy - ky), new(cx - kx, cy - ry), new(cx, cy - ry));
        CubicTo(new(cx + kx, cy - ry), new(cx + rx, cy - ky), new(cx + rx, cy));
        return Close();
    }

    /// <summary>Rounded rectangle with elliptical corners (CGPath(roundedRect:cornerWidth:cornerHeight:)).</summary>
    public GraphicsPath AddRoundedRect(RectD r, double cornerWidth, double cornerHeight)
    {
        if (r.IsNull) return this;
        r = r.Standardized();
        double rx = Math.Min(Math.Max(cornerWidth, 0), r.Width / 2), ry = Math.Min(Math.Max(cornerHeight, 0), r.Height / 2);
        if (rx <= 0 || ry <= 0) return AddRect(r);
        double kx = rx * Kappa, ky = ry * Kappa;
        double x0 = r.MinX, y0 = r.MinY, x1 = r.MaxX, y1 = r.MaxY;
        MoveTo(x0 + rx, y0);
        LineTo(x1 - rx, y0);
        CubicTo(new(x1 - rx + kx, y0), new(x1, y0 + ry - ky), new(x1, y0 + ry));
        LineTo(x1, y1 - ry);
        CubicTo(new(x1, y1 - ry + ky), new(x1 - rx + kx, y1), new(x1 - rx, y1));
        LineTo(x0 + rx, y1);
        CubicTo(new(x0 + rx - kx, y1), new(x0, y1 - ry + ky), new(x0, y1 - ry));
        LineTo(x0, y0 + ry);
        CubicTo(new(x0, y0 + ry - ky), new(x0 + rx - kx, y0), new(x0 + rx, y0));
        return Close();
    }

    public GraphicsPath AddPath(GraphicsPath other)
    {
        foreach (var c in other._commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.MoveTo: MoveTo(c.Point); break;
                case PathCommandKind.LineTo: LineTo(c.Point); break;
                case PathCommandKind.CubicTo: CubicTo(c.Control1, c.Control2, c.Point); break;
                case PathCommandKind.Close: Close(); break;
            }
        }
        return this;
    }

    public static GraphicsPath Rect(RectD r) => new GraphicsPath().AddRect(r);
    public static GraphicsPath Ellipse(RectD r) => new GraphicsPath().AddEllipse(r);
    public static GraphicsPath RoundedRect(RectD r, double rx, double ry) => new GraphicsPath().AddRoundedRect(r, rx, ry);

    public GraphicsPath Transformed(AffineTransform t)
    {
        var p = new GraphicsPath();
        foreach (var c in _commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.MoveTo: p.MoveTo(t.Apply(c.Point)); break;
                case PathCommandKind.LineTo: p.LineTo(t.Apply(c.Point)); break;
                case PathCommandKind.CubicTo: p.CubicTo(t.Apply(c.Control1), t.Apply(c.Control2), t.Apply(c.Point)); break;
                case PathCommandKind.Close: p.Close(); break;
            }
        }
        return p;
    }

    /// <summary>Tight bounding box of the path (CGPath boundingBoxOfPath); the null rectangle when empty.</summary>
    public RectD Bounds
    {
        get
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            foreach (var poly in Flatten(AffineTransform.Identity, 0.001))
            {
                foreach (var p in poly.Points)
                {
                    x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y);
                    x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y);
                }
            }
            return double.IsPositiveInfinity(x0) ? RectD.Null : new RectD(x0, y0, x1 - x0, y1 - y0);
        }
    }

    /// <summary>
    /// Subpaths transformed by <paramref name="t"/> and flattened so curves deviate less than
    /// <paramref name="tolerance"/> (in transformed units) from the true curve.
    /// </summary>
    public List<Polyline> Flatten(AffineTransform t, double tolerance = 0.1)
    {
        var result = new List<Polyline>();
        List<PointD>? current = null;
        PointD last = default;
        foreach (var c in _commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.MoveTo:
                    if (current is { Count: > 0 }) result.Add(new Polyline(current, false));
                    last = t.Apply(c.Point);
                    current = [last];
                    break;
                case PathCommandKind.LineTo:
                    current ??= [last];
                    last = t.Apply(c.Point);
                    current.Add(last);
                    break;
                case PathCommandKind.CubicTo:
                {
                    current ??= [last];
                    var p1 = t.Apply(c.Control1);
                    var p2 = t.Apply(c.Control2);
                    var p3 = t.Apply(c.Point);
                    FlattenCubic(current, last, p1, p2, p3, tolerance);
                    last = p3;
                    break;
                }
                case PathCommandKind.Close:
                    if (current is { Count: > 0 })
                    {
                        result.Add(new Polyline(current, true));
                        last = current[0];
                    }
                    current = null;
                    break;
            }
        }
        if (current is { Count: > 0 }) result.Add(new Polyline(current, false));
        return result;
    }

    private static void FlattenCubic(List<PointD> output, PointD p0, PointD p1, PointD p2, PointD p3, double tolerance)
    {
        // Segment count from the second-difference bound: error <= (3/4)·max|second difference| / n².
        double ddx = Math.Max(Math.Abs(p0.X - 2 * p1.X + p2.X), Math.Abs(p1.X - 2 * p2.X + p3.X));
        double ddy = Math.Max(Math.Abs(p0.Y - 2 * p1.Y + p2.Y), Math.Abs(p1.Y - 2 * p2.Y + p3.Y));
        double dd = Math.Sqrt(ddx * ddx + ddy * ddy);
        int n = (int)Math.Ceiling(Math.Sqrt(0.75 * dd / Math.Max(tolerance, 1e-6)));
        n = Math.Clamp(n, 1, 4096);
        for (int i = 1; i <= n; i++)
        {
            double s = (double)i / n, u = 1 - s;
            double a = u * u * u, b = 3 * u * u * s, c = 3 * u * s * s, d = s * s * s;
            output.Add(new PointD(a * p0.X + b * p1.X + c * p2.X + d * p3.X, a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y));
        }
    }
}
