namespace PreviewCore.Drawing;

public enum LineCap { Butt, Round, Square }
public enum LineJoin { Miter, Round, Bevel }

/// <summary>
/// Converts flattened polylines into fillable outlines for a stroke with round caps and round joins: the union of
/// one quadrilateral per segment and one disc per vertex (the exact Minkowski sum of the polyline with a disc).
/// All pieces share one orientation, so filling them with <see cref="FillRule.NonZero"/> gives their union.
/// Markup in Preview/OpenPreview is always stroked with round caps and joins (MarkupRenderer); other cap/join
/// styles are drawn as round by the software canvas (the Direct2D canvas in the app honours them).
/// </summary>
public static class Stroker
{
    public static List<Polyline> StrokeRound(IReadOnlyList<Polyline> polylines, double width)
    {
        double r = Math.Max(width, 0) / 2;
        var output = new List<Polyline>();
        if (r <= 0) return output;
        int discSegments = DiscSegments(r);
        foreach (var poly in polylines)
        {
            var pts = Deduplicate(poly.Points);
            if (pts.Count == 0) continue;
            foreach (var p in pts) output.Add(Disc(p, r, discSegments));
            int segCount = poly.Closed ? pts.Count : pts.Count - 1;
            if (pts.Count < 2) continue;
            for (int i = 0; i < segCount; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-12) continue;
                double nx = -dy / len * r, ny = dx / len * r;
                // Counter-clockwise in device space (y down): a+n, a-n, b-n, b+n with n to the left of a->b.
                var quad = new List<PointD> { new(a.X - nx, a.Y - ny), new(b.X - nx, b.Y - ny), new(b.X + nx, b.Y + ny), new(a.X + nx, a.Y + ny) };
                if (SignedArea(quad) < 0) quad.Reverse();
                output.Add(new Polyline(quad, true));
            }
        }
        return output;
    }

    private static List<PointD> Deduplicate(List<PointD> points)
    {
        var result = new List<PointD>(points.Count);
        foreach (var p in points)
        {
            if (result.Count > 0 && Math.Abs(result[^1].X - p.X) < 1e-9 && Math.Abs(result[^1].Y - p.Y) < 1e-9) continue;
            result.Add(p);
        }
        return result;
    }

    /// <summary>Segments so a polygonal disc deviates less than 0.05 px from the circle.</summary>
    public static int DiscSegments(double radius)
    {
        if (radius <= 0.05) return 8;
        double step = 2 * Math.Acos(1 - 0.05 / radius);
        return Math.Clamp((int)Math.Ceiling(2 * Math.PI / step), 8, 256);
    }

    /// <summary>Disc polygon with positive signed area.</summary>
    public static Polyline Disc(PointD c, double r, int segments)
    {
        var pts = new List<PointD>(segments);
        for (int i = 0; i < segments; i++)
        {
            double a = 2 * Math.PI * i / segments;
            pts.Add(new PointD(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)));
        }
        if (SignedArea(pts) < 0) pts.Reverse();
        return new Polyline(pts, true);
    }

    public static double SignedArea(IReadOnlyList<PointD> pts)
    {
        double s = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var q = pts[(i + 1) % pts.Count];
            s += p.X * q.Y - q.X * p.Y;
        }
        return s / 2;
    }
}
