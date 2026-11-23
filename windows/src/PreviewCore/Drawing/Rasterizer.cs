namespace PreviewCore.Drawing;

/// <summary>
/// Scanline polygon rasterizer in device space (x right, y down, pixel (c, r) covers [c, c+1] × [r, r+1]).
/// Replaces Core Graphics path filling for masks, clips and the software canvas.
/// <list type="bullet">
/// <item>Anti-aliased: 16 sub-scanlines per pixel row, exact horizontal coverage per span.</item>
/// <item>Aliased: one sample at the pixel centre, as Core Graphics does with anti-aliasing off
///   (a pixel is filled when its centre lies inside the path).</item>
/// </list>
/// Every subpath is treated as closed. Non-zero and even-odd fill rules are supported.
/// </summary>
public static class Rasterizer
{
    public const int SubScanlines = 16;

    /// <summary>Receives the coverage (0...1) of pixels <c>x0 .. x0 + coverage.Length - 1</c> of one row.</summary>
    public delegate void RowSink(int row, int x0, ReadOnlySpan<float> coverage);

    private struct Edge
    {
        public double YTop, YBottom, XAtTop, DxDy;
        public int Dir;
    }

    private struct Crossing : IComparable<Crossing>
    {
        public double X;
        public int Dir;
        public readonly int CompareTo(Crossing other) => X.CompareTo(other.X);
    }

    public static void Fill(IReadOnlyList<Polyline> polylines, FillRule rule, bool antialias, int width, int height, RowSink sink)
    {
        if (width <= 0 || height <= 0) return;
        var edges = new List<Edge>();
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        foreach (var poly in polylines)
        {
            var pts = poly.Points;
            int n = pts.Count;
            if (n < 2) continue;
            for (int i = 0; i < n; i++)
            {
                var p = pts[i];
                var q = pts[(i + 1) % n];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(q.X) || !double.IsFinite(q.Y)) continue;
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                if (p.Y == q.Y) continue;
                var e = p.Y < q.Y
                    ? new Edge { YTop = p.Y, YBottom = q.Y, XAtTop = p.X, Dir = 1 }
                    : new Edge { YTop = q.Y, YBottom = p.Y, XAtTop = q.X, Dir = -1 };
                e.DxDy = (q.X - p.X) / (q.Y - p.Y);
                minY = Math.Min(minY, e.YTop); maxY = Math.Max(maxY, e.YBottom);
                edges.Add(e);
            }
        }
        if (edges.Count == 0) return;

        int rowStart = Math.Max(0, (int)Math.Floor(minY));
        int rowEnd = Math.Min(height, (int)Math.Ceiling(maxY));
        int colStart = Math.Max(0, (int)Math.Floor(minX));
        int colEnd = Math.Min(width, (int)Math.Ceiling(maxX) + 1);
        if (rowStart >= rowEnd || colStart >= colEnd) return;
        int span = colEnd - colStart;

        edges.Sort((a, b) => a.YTop.CompareTo(b.YTop));
        var active = new List<int>();
        var crossings = new List<Crossing>();
        int nextEdge = 0;
        var acc = new float[span + 1];
        var delta = new float[span + 2];
        var coverage = new float[span];
        int samples = antialias ? SubScanlines : 1;
        float weight = 1f / samples;

        for (int row = rowStart; row < rowEnd; row++)
        {
            int touchedMin = int.MaxValue, touchedMax = int.MinValue;
            for (int k = 0; k < samples; k++)
            {
                double y = row + (k + 0.5) / samples;
                while (nextEdge < edges.Count && edges[nextEdge].YTop <= y) active.Add(nextEdge++);
                crossings.Clear();
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    var e = edges[active[i]];
                    if (e.YBottom <= y) { active.RemoveAt(i); continue; }
                    if (e.YTop > y) continue;
                    crossings.Add(new Crossing { X = e.XAtTop + (y - e.YTop) * e.DxDy, Dir = e.Dir });
                }
                if (crossings.Count < 2) continue;
                crossings.Sort();
                int wind = 0;
                for (int i = 0; i < crossings.Count - 1; i++)
                {
                    wind += crossings[i].Dir;
                    bool inside = rule == FillRule.NonZero ? wind != 0 : (wind & 1) != 0;
                    if (!inside) continue;
                    double xa = crossings[i].X, xb = crossings[i + 1].X;
                    if (antialias)
                    {
                        AddSpan(acc, delta, xa - colStart, xb - colStart, span, weight, ref touchedMin, ref touchedMax);
                    }
                    else
                    {
                        // Pixel c is inside when its centre c + 0.5 lies in [xa, xb).
                        int c0 = Math.Max(colStart, (int)Math.Ceiling(xa - 0.5));
                        int c1 = Math.Min(colEnd, (int)Math.Ceiling(xb - 0.5));
                        for (int c = c0; c < c1; c++) acc[c - colStart] = 1;
                        if (c1 > c0)
                        {
                            touchedMin = Math.Min(touchedMin, c0 - colStart);
                            touchedMax = Math.Max(touchedMax, c1 - 1 - colStart);
                        }
                    }
                }
            }
            if (touchedMin > touchedMax) continue;
            int first = touchedMin, last = Math.Min(touchedMax, span - 1);
            float running = 0;
            for (int i = 0; i <= first; i++) running += delta[i];
            for (int i = first; i <= last; i++)
            {
                if (i > first) running += delta[i];
                float v = acc[i] + running;
                coverage[i] = v <= 0 ? 0 : v >= 1 ? 1 : v;
            }
            sink(row, colStart + first, coverage.AsSpan(first, last - first + 1));
            Array.Clear(acc);
            Array.Clear(delta);
        }
    }

    /// <summary>Adds horizontal coverage of [xa, xb) (local pixel units) with the given weight.</summary>
    private static void AddSpan(float[] acc, float[] delta, double xa, double xb, int span, float weight, ref int touchedMin, ref int touchedMax)
    {
        if (xa < 0) xa = 0;
        if (xb > span) xb = span;
        if (xb <= xa) return;
        int ia = (int)xa, ib = (int)xb;
        if (ia == ib)
        {
            acc[ia] += (float)(xb - xa) * weight;
        }
        else
        {
            acc[ia] += (float)(ia + 1 - xa) * weight;
            delta[ia + 1] += weight;
            delta[ib] -= weight;
            if (ib < span) acc[ib] += (float)(xb - ib) * weight;
        }
        touchedMin = Math.Min(touchedMin, ia);
        touchedMax = Math.Max(touchedMax, Math.Min(ib, span - 1));
    }

    /// <summary>Coverage of a path as one byte per pixel (0...255), full canvas size.</summary>
    public static byte[] CoverageMask(IReadOnlyList<Polyline> polylines, FillRule rule, bool antialias, int width, int height)
    {
        var mask = new byte[width * height];
        Fill(polylines, rule, antialias, width, height, (row, x0, cov) =>
        {
            int o = row * width + x0;
            for (int i = 0; i < cov.Length; i++) mask[o + i] = ColorMath.To8(cov[i]);
        });
        return mask;
    }
}
