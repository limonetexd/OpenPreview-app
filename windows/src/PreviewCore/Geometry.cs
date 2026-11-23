using System.Text.Json.Serialization;

namespace PreviewCore;

// Port of macos/Sources/PreviewCore/Geometry.swift plus the Core Graphics value types it relies on.
// Image coordinates follow Core Graphics: pixels, origin at the bottom-left, y up. Rectangles keep CG semantics
// (null rectangle, half-open containment, bounding box under transforms) so ported code behaves the same.

/// <summary>Point in image coordinates (CGPoint).</summary>
public readonly record struct PointD(double X, double Y)
{
    public static readonly PointD Zero = new(0, 0);

    public double DistanceTo(PointD p) => Math.Sqrt((X - p.X) * (X - p.X) + (Y - p.Y) * (Y - p.Y));

    /// <summary>Distance from this point to the segment a-b.</summary>
    public double DistanceToSegment(PointD a, PointD b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 == 0) return DistanceTo(a);
        double t = Math.Max(0, Math.Min(1, ((X - a.X) * dx + (Y - a.Y) * dy) / len2));
        return DistanceTo(new PointD(a.X + t * dx, a.Y + t * dy));
    }

    public PointD Applying(AffineTransform t) => t.Apply(this);

    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
    public static PointD operator *(PointD a, double k) => new(a.X * k, a.Y * k);
}

/// <summary>Size (CGSize).</summary>
public readonly record struct SizeD(double Width, double Height)
{
    public static readonly SizeD Zero = new(0, 0);
}

/// <summary>Rectangle with Core Graphics semantics (CGRect), including the null rectangle.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public static readonly RectD Zero = new(0, 0, 0, 0);

    /// <summary>CGRectNull: the result of intersecting disjoint rectangles.</summary>
    public static readonly RectD Null = new(double.PositiveInfinity, double.PositiveInfinity, 0, 0);

    public RectD(PointD origin, SizeD size) : this(origin.X, origin.Y, size.Width, size.Height) { }

    /// <summary>Rectangle spanned by two corner points (CGRect(corner:_:)).</summary>
    public static RectD FromCorners(PointD a, PointD b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    [JsonIgnore] public bool IsNull => double.IsPositiveInfinity(X) || double.IsPositiveInfinity(Y);
    [JsonIgnore] public bool IsEmpty => IsNull || Width == 0 || Height == 0;

    [JsonIgnore] public double MinX => Width >= 0 ? X : X + Width;
    [JsonIgnore] public double MinY => Height >= 0 ? Y : Y + Height;
    [JsonIgnore] public double MaxX => Width >= 0 ? X + Width : X;
    [JsonIgnore] public double MaxY => Height >= 0 ? Y + Height : Y;
    [JsonIgnore] public double MidX => X + Width / 2;
    [JsonIgnore] public double MidY => Y + Height / 2;
    [JsonIgnore] public PointD Center => new(MidX, MidY);
    [JsonIgnore] public PointD Origin => new(X, Y);
    [JsonIgnore] public SizeD Size => new(Width, Height);

    /// <summary>Positive width and height.</summary>
    public RectD Standardized() => IsNull ? this : new RectD(MinX, MinY, Math.Abs(Width), Math.Abs(Height));

    /// <summary>Smallest rectangle with integral coordinates containing this one (CGRectIntegral).</summary>
    public RectD Integral()
    {
        if (IsNull) return this;
        double x0 = Math.Floor(MinX), y0 = Math.Floor(MinY);
        double x1 = Math.Ceiling(MaxX), y1 = Math.Ceiling(MaxY);
        return new RectD(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>CGRectIntersection: the null rectangle when the rectangles do not overlap.</summary>
    public RectD Intersection(RectD r)
    {
        if (IsNull || r.IsNull) return Null;
        double x0 = Math.Max(MinX, r.MinX), y0 = Math.Max(MinY, r.MinY);
        double x1 = Math.Min(MaxX, r.MaxX), y1 = Math.Min(MaxY, r.MaxY);
        if (x1 < x0 || y1 < y0) return Null;
        return new RectD(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>True when the rectangles share a region of positive area.</summary>
    public bool Intersects(RectD r)
    {
        var i = Intersection(r);
        return !i.IsNull && i.Width > 0 && i.Height > 0;
    }

    /// <summary>CGRectUnion: a null operand returns the other rectangle.</summary>
    public RectD Union(RectD r)
    {
        if (IsNull) return r;
        if (r.IsNull) return this;
        double x0 = Math.Min(MinX, r.MinX), y0 = Math.Min(MinY, r.MinY);
        double x1 = Math.Max(MaxX, r.MaxX), y1 = Math.Max(MaxY, r.MaxY);
        return new RectD(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>CGRectInset: negative values grow the rectangle; a negative result size gives the null rectangle.</summary>
    public RectD Inset(double dx, double dy)
    {
        if (IsNull) return this;
        var s = Standardized();
        double w = s.Width - 2 * dx, h = s.Height - 2 * dy;
        if (w < 0 || h < 0) return Null;
        return new RectD(s.X + dx, s.Y + dy, w, h);
    }

    public RectD Offset(double dx, double dy) => IsNull ? this : new RectD(X + dx, Y + dy, Width, Height);

    /// <summary>CGRectContainsPoint: min edges inclusive, max edges exclusive.</summary>
    public bool Contains(PointD p) => !IsNull && p.X >= MinX && p.X < MaxX && p.Y >= MinY && p.Y < MaxY;

    /// <summary>Bounding box of the transformed corners (CGRectApplyAffineTransform).</summary>
    public RectD Applying(AffineTransform t)
    {
        if (IsNull) return this;
        var p0 = t.Apply(new PointD(MinX, MinY));
        var p1 = t.Apply(new PointD(MaxX, MinY));
        var p2 = t.Apply(new PointD(MinX, MaxY));
        var p3 = t.Apply(new PointD(MaxX, MaxY));
        double x0 = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
        double x1 = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
        double y0 = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
        double y1 = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
        return new RectD(x0, y0, x1 - x0, y1 - y0);
    }
}

/// <summary>
/// Affine transform with CGAffineTransform semantics: x' = a·x + c·y + tx, y' = b·x + d·y + ty.
/// <see cref="Concatenating"/> applies this transform first, then the argument.
/// </summary>
public readonly record struct AffineTransform(double A, double B, double C, double D, double Tx, double Ty)
{
    public static readonly AffineTransform Identity = new(1, 0, 0, 1, 0, 0);

    public static AffineTransform Translation(double tx, double ty) => new(1, 0, 0, 1, tx, ty);
    public static AffineTransform Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);

    public PointD Apply(PointD p) => new(A * p.X + C * p.Y + Tx, B * p.X + D * p.Y + Ty);

    /// <summary>This transform followed by <paramref name="t"/> (CGAffineTransformConcat(self, t)).</summary>
    public AffineTransform Concatenating(AffineTransform t) => new(
        A * t.A + B * t.C, A * t.B + B * t.D,
        C * t.A + D * t.C, C * t.B + D * t.D,
        Tx * t.A + Ty * t.C + t.Tx, Tx * t.B + Ty * t.D + t.Ty);

    /// <summary>CGAffineTransformTranslate: translates first, then applies this transform.</summary>
    public AffineTransform TranslatedBy(double tx, double ty) => Translation(tx, ty).Concatenating(this);

    /// <summary>CGAffineTransformScale: scales first, then applies this transform.</summary>
    public AffineTransform ScaledBy(double sx, double sy) => Scale(sx, sy).Concatenating(this);

    public AffineTransform Inverted()
    {
        double det = A * D - B * C;
        if (det == 0) return this;
        double ia = D / det, ib = -B / det, ic = -C / det, id = A / det;
        return new AffineTransform(ia, ib, ic, id, -(Tx * ia + Ty * ic), -(Tx * ib + Ty * id));
    }

    /// <summary>Uniform scale factor this transform applies to lengths.</summary>
    public double LengthScale => Math.Sqrt(Math.Abs(A * D - B * C));

    public bool IsIdentity => this == Identity;
}

/// <summary>sRGB colour that can be stored in documents and preferences (RGBAColor in Geometry.swift).</summary>
public readonly record struct RGBAColor(double R, double G, double B, double A = 1)
{
    [JsonIgnore] public bool IsVisible => A > 0.001;

    public static readonly RGBAColor Black = new(0, 0, 0);
    public static readonly RGBAColor White = new(1, 1, 1);
    public static readonly RGBAColor Red = new(1, 0.23, 0.19);
    public static readonly RGBAColor Yellow = new(1, 0.85, 0.1);
    public static readonly RGBAColor Clear = new(0, 0, 0, 0);

    public static RGBAColor Gray(double white, double alpha = 1) => new(white, white, white, alpha);

    public RGBAColor WithAlpha(double alpha) => this with { A = alpha };
}
