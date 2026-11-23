using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using PreviewCore.Drawing;

namespace PreviewCore;

/// <summary>Kinds of vector markup that can be placed on an image (Preview's Annotate menu). Port of Markup.swift.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MarkupKind>))]
public enum MarkupKind
{
    Rectangle, RoundedRectangle, Oval, Line, Arrow, Star, SpeechBubble, Text, Sketch, Mask, Loupe,
}

public static class MarkupKindExtensions
{
    public static string Title(this MarkupKind kind) => kind switch
    {
        MarkupKind.Rectangle => "Rectangle",
        MarkupKind.RoundedRectangle => "Rounded Rectangle",
        MarkupKind.Oval => "Oval",
        MarkupKind.Line => "Line",
        MarkupKind.Arrow => "Arrow",
        MarkupKind.Star => "Star",
        MarkupKind.SpeechBubble => "Speech Bubble",
        MarkupKind.Text => "Text",
        MarkupKind.Sketch => "Sketch",
        MarkupKind.Mask => "Mask",
        MarkupKind.Loupe => "Loupe",
        _ => kind.ToString(),
    };

    /// <summary>Shapes defined by two end points rather than a box.</summary>
    public static bool IsLinear(this MarkupKind kind) => kind is MarkupKind.Line or MarkupKind.Arrow;

    public static bool HasText(this MarkupKind kind) => kind is MarkupKind.Text or MarkupKind.SpeechBubble;
}

/// <summary>
/// One editable markup object, stored in image pixel coordinates (origin bottom-left). Immutable: edit with
/// <c>with</c> expressions, so undo snapshots of a shape list stay independent (value semantics of the Swift struct).
/// </summary>
public sealed record MarkupShape
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public MarkupKind Kind { get; init; }
    public RectD Bounds { get; init; }
    public PointD Start { get; init; }
    public PointD End { get; init; }
    public IReadOnlyList<IReadOnlyList<PointD>> Strokes { get; init; } = [];
    public RGBAColor StrokeColor { get; init; } = RGBAColor.Red;
    public RGBAColor FillColor { get; init; } = RGBAColor.Clear;
    public double LineWidth { get; init; } = 3;
    public string Text { get; init; } = "";
    public string FontName { get; init; } = "Helvetica";
    public double FontSize { get; init; } = 18;
    public RGBAColor TextColor { get; init; } = RGBAColor.Black;
    public double Magnification { get; init; } = 2;
    /// <summary>Encoded image (PNG): a <see cref="MarkupKind.Rectangle"/> carrying image data is a pasted picture (Preview's image annotation).</summary>
    public byte[]? ImageData { get; init; }

    [JsonConstructor]
    public MarkupShape() { }

    public MarkupShape(MarkupKind kind, RectD bounds)
    {
        Kind = kind;
        Bounds = bounds;
        Start = new PointD(bounds.MinX, bounds.MinY);
        End = new PointD(bounds.MaxX, bounds.MaxY);
    }

    /// <summary>Line or arrow from <paramref name="a"/> to <paramref name="b"/>.</summary>
    public static MarkupShape Linear(MarkupKind kind, PointD a, PointD b) =>
        new() { Kind = kind, Bounds = RectD.FromCorners(a, b), Start = a, End = b };

    public static MarkupShape Sketch(IReadOnlyList<IReadOnlyList<PointD>> strokes) =>
        new() { Kind = MarkupKind.Sketch, Strokes = strokes, Bounds = BoundingBox(strokes) };

    internal static RectD BoundingBox(IReadOnlyList<IReadOnlyList<PointD>> strokes)
    {
        RectD? r = null;
        foreach (var s in strokes)
            foreach (var p in s)
                r = r is { } box ? box.Union(new RectD(p.X, p.Y, 0, 0)) : new RectD(p.X, p.Y, 0, 0);
        return r ?? RectD.Zero;
    }

    /// <summary>Box used for selection handles and hit testing.</summary>
    [JsonIgnore]
    public RectD Frame
    {
        get
        {
            var b = Kind.IsLinear() ? RectD.FromCorners(Start, End) : Bounds;
            return b.Inset(-LineWidth / 2, -LineWidth / 2);
        }
    }

    public bool HitTest(PointD p, double tolerance)
    {
        double slack = tolerance + LineWidth / 2;
        switch (Kind)
        {
            case MarkupKind.Line:
            case MarkupKind.Arrow:
                return p.DistanceToSegment(Start, End) <= slack;
            case MarkupKind.Sketch:
                foreach (var s in Strokes)
                {
                    if (s.Count == 1 && p.DistanceTo(s[0]) <= slack) return true;
                    for (int i = 0; i + 1 < s.Count; i++)
                        if (p.DistanceToSegment(s[i], s[i + 1]) <= slack) return true;
                }
                return false;
            default:
                return Bounds.Inset(-slack, -slack).Contains(p);
        }
    }

    /// <summary>The shape mapped through <paramref name="t"/> (used for rotate, flip, crop and resize).</summary>
    public MarkupShape Applying(AffineTransform t)
    {
        double k = t.LengthScale;
        return this with
        {
            Bounds = Bounds.Applying(t),
            Start = t.Apply(Start),
            End = t.Apply(End),
            Strokes = MapStrokes(t),
            LineWidth = LineWidth * k,
            FontSize = FontSize * k,
        };
    }

    /// <summary>Moves or resizes the shape so that its box becomes <paramref name="newBounds"/>.</summary>
    public MarkupShape FittedTo(RectD newBounds)
    {
        var old = Kind.IsLinear() ? RectD.FromCorners(Start, End) : Bounds;
        if (!(old.Width > 0.0001 || old.Height > 0.0001)) return this with { Bounds = newBounds };
        double sx = old.Width > 0.0001 ? newBounds.Width / old.Width : 1;
        double sy = old.Height > 0.0001 ? newBounds.Height / old.Height : 1;
        var t = AffineTransform.Translation(newBounds.MinX, newBounds.MinY)
            .ScaledBy(sx, sy)
            .TranslatedBy(-old.MinX, -old.MinY);
        return this with
        {
            Bounds = Bounds.Applying(t),
            Start = t.Apply(Start),
            End = t.Apply(End),
            Strokes = MapStrokes(t),
        };
    }

    private IReadOnlyList<IReadOnlyList<PointD>> MapStrokes(AffineTransform t) =>
        Strokes.Select(s => (IReadOnlyList<PointD>)s.Select(t.Apply).ToArray()).ToArray();

    public bool Equals(MarkupShape? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Id == other.Id && Kind == other.Kind && Bounds == other.Bounds && Start == other.Start && End == other.End
            && StrokeColor == other.StrokeColor && FillColor == other.FillColor && LineWidth == other.LineWidth
            && Text == other.Text && FontName == other.FontName && FontSize == other.FontSize && TextColor == other.TextColor
            && Magnification == other.Magnification
            && StrokesEqual(Strokes, other.Strokes)
            && (ImageData ?? []).AsSpan().SequenceEqual(other.ImageData ?? [])
            && (ImageData is null) == (other.ImageData is null);
    }

    private static bool StrokesEqual(IReadOnlyList<IReadOnlyList<PointD>> a, IReadOnlyList<IReadOnlyList<PointD>> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Count != b[i].Count) return false;
            for (int j = 0; j < a[i].Count; j++) if (a[i][j] != b[i][j]) return false;
        }
        return true;
    }

    public override int GetHashCode() => HashCode.Combine(Id, Kind, Bounds, Start, End, LineWidth, Text);
}

/// <summary>
/// Draws markup through <see cref="IDrawingContext"/>; shared by the on-screen canvas and file export (port of
/// MarkupRenderer in Markup.swift). All strokes use round caps and joins, as on macOS.
/// </summary>
public static class MarkupRenderer
{
    /// <param name="canvas">Full drawing area in shape coordinates (needed by masks).</param>
    /// <param name="source">Image under the markup (needed by loupes).</param>
    /// <param name="codec">Decoder for pasted pictures; defaults to <see cref="ImageCodec.Default"/>.</param>
    public static void Draw(MarkupShape shape, IDrawingContext ctx, RectD canvas, RGBABuffer? source, IImageCodec? codec = null)
    {
        ctx.SaveState();
        try
        {
            var r = shape.Bounds;
            switch (shape.Kind)
            {
                case MarkupKind.Rectangle:
                    if (shape.ImageData is not null)
                    {
                        // Pasted picture (image annotation).
                        if (DecodedImage(shape, codec) is { } img) ctx.DrawImage(img, r);
                        break;
                    }
                    FillAndStroke(GraphicsPath.Rect(r), shape, ctx);
                    break;
                case MarkupKind.RoundedRectangle:
                {
                    double radius = Math.Min(r.Width, r.Height) * 0.18;
                    FillAndStroke(GraphicsPath.RoundedRect(r, radius, radius), shape, ctx);
                    break;
                }
                case MarkupKind.Oval:
                    FillAndStroke(GraphicsPath.Ellipse(r), shape, ctx);
                    break;
                case MarkupKind.Star:
                    FillAndStroke(StarPath(r), shape, ctx);
                    break;
                case MarkupKind.SpeechBubble:
                    FillAndStroke(BubblePath(r), shape, ctx);
                    DrawText(shape, r.Inset(r.Width * 0.1, r.Height * 0.12).Offset(0, r.Height * 0.08), ctx);
                    break;
                case MarkupKind.Line:
                case MarkupKind.Arrow:
                    ctx.StrokePath(new GraphicsPath().MoveTo(shape.Start).LineTo(shape.End), shape.StrokeColor, shape.LineWidth);
                    if (shape.Kind == MarkupKind.Arrow) DrawArrowHead(shape, ctx);
                    break;
                case MarkupKind.Sketch:
                    foreach (var stroke in shape.Strokes)
                    {
                        if (stroke.Count == 0) continue;
                        if (stroke.Count == 1)
                        {
                            double d = shape.LineWidth;
                            ctx.FillPath(GraphicsPath.Ellipse(new RectD(stroke[0].X - d / 2, stroke[0].Y - d / 2, d, d)), shape.StrokeColor);
                            continue;
                        }
                        ctx.StrokePath(new GraphicsPath().AddLines(stroke), shape.StrokeColor, shape.LineWidth);
                    }
                    break;
                case MarkupKind.Text:
                    if (shape.FillColor.IsVisible) ctx.FillPath(GraphicsPath.Rect(r), shape.FillColor);
                    DrawText(shape, r.Inset(3, 3), ctx);
                    break;
                case MarkupKind.Mask:
                {
                    var path = new GraphicsPath().AddRect(canvas).AddEllipse(r);
                    ctx.FillPath(path, RGBAColor.Gray(0, 0.55), FillRule.EvenOdd);
                    break;
                }
                case MarkupKind.Loupe:
                    DrawLoupe(shape, ctx, canvas, source);
                    break;
            }
        }
        finally
        {
            ctx.RestoreState();
        }
    }

    public static void Draw(IEnumerable<MarkupShape> shapes, IDrawingContext ctx, RectD canvas, RGBABuffer? source, IImageCodec? codec = null)
    {
        foreach (var s in shapes) Draw(s, ctx, canvas, source, codec);
    }

    /// <summary>Image with all markup burned in, same pixel size as <paramref name="image"/>.</summary>
    public static RGBABuffer Flatten(IReadOnlyList<MarkupShape> shapes, RGBABuffer image, IImageCodec? codec = null, ITextRasterizer? text = null)
    {
        if (shapes.Count == 0) return image;
        var output = image.Clone();
        var ctx = new SoftwareCanvas(output, text);
        Draw(shapes, ctx, image.Bounds, image, codec);
        return output;
    }

    private static readonly ConditionalWeakTable<byte[], RGBABuffer> s_imageCache = new();

    private static RGBABuffer? DecodedImage(MarkupShape shape, IImageCodec? codec)
    {
        var data = shape.ImageData!;
        if (s_imageCache.TryGetValue(data, out var hit)) return hit;
        var c = codec ?? ImageCodec.Default;
        if (c is null) return null;
        try
        {
            var img = c.Decode(data).Frames[0].Image;
            s_imageCache.AddOrUpdate(data, img);
            return img;
        }
        catch (PreviewException)
        {
            return null;
        }
    }

    private static void FillAndStroke(GraphicsPath path, MarkupShape shape, IDrawingContext ctx)
    {
        if (shape.FillColor.IsVisible) ctx.FillPath(path, shape.FillColor);
        if (shape.StrokeColor.IsVisible && shape.LineWidth > 0) ctx.StrokePath(path, shape.StrokeColor, shape.LineWidth);
    }

    public static GraphicsPath StarPath(RectD r)
    {
        var path = new GraphicsPath();
        var c = r.Center;
        double outerX = r.Width / 2, outerY = r.Height / 2;
        for (int i = 0; i < 10; i++)
        {
            double k = i % 2 == 0 ? 1 : 0.42;
            double angle = Math.PI / 2 + i * Math.PI / 5;
            var p = new PointD(c.X + Math.Cos(angle) * outerX * k, c.Y + Math.Sin(angle) * outerY * k);
            if (i == 0) path.MoveTo(p); else path.LineTo(p);
        }
        return path.Close();
    }

    public static GraphicsPath BubblePath(RectD r)
    {
        var body = new RectD(r.MinX, r.MinY + r.Height * 0.22, r.Width, r.Height * 0.78);
        double radius = Math.Min(body.Width, body.Height) * 0.25;
        var path = new GraphicsPath().AddRoundedRect(body, radius, radius);
        path.MoveTo(body.MinX + body.Width * 0.2, body.MinY + 1);
        path.LineTo(r.MinX + r.Width * 0.1, r.MinY);
        path.LineTo(body.MinX + body.Width * 0.38, body.MinY + 1);
        return path.Close();
    }

    private static void DrawArrowHead(MarkupShape shape, IDrawingContext ctx)
    {
        double angle = Math.Atan2(shape.End.Y - shape.Start.Y, shape.End.X - shape.Start.X);
        double size = shape.LineWidth * 4 + 6;
        const double spread = Math.PI / 7;
        var p1 = new PointD(shape.End.X - size * Math.Cos(angle - spread), shape.End.Y - size * Math.Sin(angle - spread));
        var p2 = new PointD(shape.End.X - size * Math.Cos(angle + spread), shape.End.Y - size * Math.Sin(angle + spread));
        ctx.FillPath(new GraphicsPath().MoveTo(shape.End).LineTo(p1).LineTo(p2).Close(), shape.StrokeColor);
    }

    private static void DrawText(MarkupShape shape, RectD rect, IDrawingContext ctx)
    {
        if (string.IsNullOrEmpty(shape.Text) || rect.IsNull || rect.Width <= 1 || rect.Height <= 1) return;
        ctx.DrawText(shape.Text, rect, shape.FontName, shape.FontSize, shape.TextColor);
    }

    private static void DrawLoupe(MarkupShape shape, IDrawingContext ctx, RectD canvas, RGBABuffer? source)
    {
        var r = shape.Bounds;
        var circle = GraphicsPath.Ellipse(r);
        if (source is not null)
        {
            ctx.SaveState();
            ctx.ClipToPath(circle);
            double m = Math.Max(shape.Magnification, 1);
            var c = r.Center;
            // Source covers the canvas; magnify it by m around the loupe centre.
            var full = new RectD(c.X + (canvas.MinX - c.X) * m, c.Y + (canvas.MinY - c.Y) * m, canvas.Width * m, canvas.Height * m);
            ctx.DrawImage(source, full);
            ctx.RestoreState();
        }
        ctx.StrokePath(circle, shape.StrokeColor, Math.Max(shape.LineWidth, 2));
    }
}
