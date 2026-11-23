using PreviewCore.Drawing;

namespace PreviewCore;

/// <summary>
/// Preview's Lasso (-[PVIKImageView2 _trackSelectLasso:]): the freehand path is closed and becomes the selection.
/// Preview keeps it as a path selection; like the macOS port we rasterise it into a <see cref="SelectionMask"/>
/// (so it moves, clears and crops like Instant Alpha). Port of Lasso.swift.
/// </summary>
public static class Lasso
{
    /// <summary>Points closer than this (image pixels) to the previous point are dropped while tracking.</summary>
    public const double MinPointDistance = 1;

    /// <summary>Fills the points (image coordinates, origin bottom-left) as a closed even-odd polygon; pixels whose centres lie inside are selected.</summary>
    public static SelectionMask Mask(IReadOnlyList<PointD> points, int width, int height)
    {
        if (points.Count < 3) return SelectionMask.Empty(width, height);
        var path = new GraphicsPath().AddLines(points).Close();
        return Raster(width, height, path.Flatten(ImageOps.DeviceTransform(height), 0.05), FillRule.EvenOdd);
    }

    /// <summary>Device-space polygons to a 0/255 mask without anti-aliasing.</summary>
    internal static SelectionMask Raster(int width, int height, IReadOnlyList<Polyline> devicePolys, FillRule rule)
    {
        var bits = new byte[width * height];
        Rasterizer.Fill(devicePolys, rule, antialias: false, width, height, (row, x0, cov) =>
        {
            int o = row * width + x0;
            for (int i = 0; i < cov.Length; i++) if (cov[i] > 0.5f) bits[o + i] = 255;
        });
        return new SelectionMask(width, height, bits);
    }
}

/// <summary>
/// Preview's Smart Lasso (-[PVIKImageView2 _trackSelectSmartLasso:], TRPenOutline + TRExtraction). Port of SmartLasso in
/// Lasso.swift, which documents it as an approximation with the same inputs and outputs (the matting solver is not
/// reproduced):
/// <list type="bullet">
/// <item>the stroke (round caps and joins, width <c>penSize</c>) is the unknown band;</item>
/// <item>the closed outline's interior minus the band is known foreground, everything outside minus the band is known background;</item>
/// <item>each unknown pixel takes the class whose local mean colour (over known pixels in a window around it, grown until it
///   holds samples) is nearer; ties go to foreground;</item>
/// <item>only the connected foreground region touching the known foreground is kept.</item>
/// </list>
/// </summary>
public static class SmartLasso
{
    public const double PenSizeMin = 7, PenSizeMax = 45, PenSizeStep = 2, DefaultPenSize = 15;

    public static SelectionMask Mask(RGBABuffer buffer, IReadOnlyList<PointD> stroke, double penSize = DefaultPenSize)
    {
        int w = buffer.Width, h = buffer.Height;
        var empty = SelectionMask.Empty(w, h);
        if (stroke.Count < 3) return empty;
        double pen = Math.Min(Math.Max(penSize, PenSizeMin), PenSizeMax);
        var device = ImageOps.DeviceTransform(h);

        var open = new GraphicsPath().AddLines(stroke);
        var interior = Lasso.Mask(stroke, w, h).Bits;
        var closed = new GraphicsPath().AddLines(stroke).Close();
        var band = Lasso.Raster(w, h, Stroker.StrokeRound(closed.Flatten(device, 0.05), pen), FillRule.NonZero).Bits;

        // Work only inside the stroke's bounding box plus a margin for the sampling window.
        int margin = (int)(pen * 3);
        var bb = open.Bounds;
        int x0 = Math.Max(0, (int)bb.MinX - margin), x1 = Math.Min(w, (int)Math.Ceiling(bb.MaxX) + margin);
        int rowLo = Math.Max(0, h - (int)Math.Ceiling(bb.MaxY) - margin), rowHi = Math.Min(h, h - (int)bb.MinY + margin);
        if (x1 <= x0 || rowHi <= rowLo) return empty;
        int cw = x1 - x0, ch = rowHi - rowLo;
        var px = buffer.Pixels;

        // Integral images (wrapping uint; window sums stay far below 2^32) of known-colour sums and counts:
        // fg r g b n, bg r g b n.
        int stride = cw + 1;
        var sums = new uint[8][];
        for (int c = 0; c < 8; c++) sums[c] = new uint[stride * (ch + 1)];
        var run = new uint[8];
        for (int y = 0; y < ch; y++)
        {
            Array.Clear(run);
            for (int x = 0; x < cw; x++)
            {
                int i = (y + rowLo) * w + x + x0;
                if (band[i] == 0)
                {
                    int o = i * 4;
                    int k = interior[i] != 0 ? 0 : 4;
                    unchecked
                    {
                        run[k] += px[o]; run[k + 1] += px[o + 1]; run[k + 2] += px[o + 2]; run[k + 3] += 1;
                    }
                }
                for (int c = 0; c < 8; c++) sums[c][(y + 1) * stride + x + 1] = unchecked(sums[c][y * stride + x + 1] + run[c]);
            }
        }

        (double R, double G, double B, double N) Window(int cx, int cy, int r, int k)
        {
            int xa = Math.Max(0, cx - r), xb = Math.Min(cw, cx + r + 1), ya = Math.Max(0, cy - r), yb = Math.Min(ch, cy + r + 1);
            double S(int c) => unchecked(sums[c][yb * stride + xb] - sums[c][ya * stride + xb] - sums[c][yb * stride + xa] + sums[c][ya * stride + xa]);
            return (S(k), S(k + 1), S(k + 2), S(k + 3));
        }

        var fg = new bool[cw * ch];
        int penInt = (int)pen;
        for (int y = 0; y < ch; y++)
        {
            for (int x = 0; x < cw; x++)
            {
                int i = (y + rowLo) * w + x + x0;
                if (band[i] == 0) { fg[y * cw + x] = interior[i] != 0; continue; }
                int o = i * 4;
                double pr = px[o], pg = px[o + 1], pb = px[o + 2];
                int r = penInt;
                var f = Window(x, y, r, 0);
                var b = Window(x, y, r, 4);
                while ((f.N == 0 || b.N == 0) && r < penInt * 4)
                {
                    r *= 2;
                    f = Window(x, y, r, 0);
                    b = Window(x, y, r, 4);
                }
                if (f.N == 0 || b.N == 0) { fg[y * cw + x] = f.N > 0 || interior[i] != 0; continue; }
                double D((double R, double G, double B, double N) m)
                {
                    double dr = pr - m.R / m.N, dg = pg - m.G / m.N, db = pb - m.B / m.N;
                    return dr * dr + dg * dg + db * db;
                }
                fg[y * cw + x] = D(f) <= D(b);
            }
        }

        // Keep the foreground component(s) that contain known foreground (drops speckles across the band).
        var keep = new bool[cw * ch];
        var stack = new Stack<int>();
        for (int y = 0; y < ch; y++)
        {
            for (int x = 0; x < cw; x++)
            {
                int i = (y + rowLo) * w + x + x0;
                if (fg[y * cw + x] && band[i] == 0) { keep[y * cw + x] = true; stack.Push(y * cw + x); }
            }
        }
        while (stack.Count > 0)
        {
            int p = stack.Pop();
            int x = p % cw, y = p / cw;
            void Visit(int nx, int ny)
            {
                if (nx < 0 || nx >= cw || ny < 0 || ny >= ch) return;
                int q = ny * cw + nx;
                if (fg[q] && !keep[q]) { keep[q] = true; stack.Push(q); }
            }
            Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
        }
        var output = SelectionMask.Empty(w, h);
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
                if (keep[y * cw + x]) output.Bits[(y + rowLo) * w + x + x0] = 255;
        return output;
    }
}
