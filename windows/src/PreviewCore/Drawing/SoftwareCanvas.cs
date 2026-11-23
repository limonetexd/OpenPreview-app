namespace PreviewCore.Drawing;

/// <summary>
/// <see cref="IDrawingContext"/> that renders into an <see cref="RGBABuffer"/> in place, like a Core Graphics bitmap
/// context: user space has its origin at the bottom-left, compositing is source-over in the buffer's (sRGB-encoded)
/// values, paths are anti-aliased. Pass a copy of a shared buffer: the target is modified.
/// Image drawing samples bilinearly after a Lanczos pre-reduction when minifying (Core Graphics' "high"
/// interpolation kernel is not documented; inferred equivalent).
/// </summary>
public sealed class SoftwareCanvas : IDrawingContext
{
    private readonly RGBABuffer _target;
    private readonly Stack<State> _stack = new();
    private State _state;

    private sealed class State
    {
        public AffineTransform Transform;
        public byte[]? Clip;   // full-canvas coverage, null = no clip

        public State Clone() => new() { Transform = Transform, Clip = Clip };
    }

    public SoftwareCanvas(RGBABuffer target, ITextRasterizer? textRasterizer = null)
    {
        _target = target;
        TextRasterizer = textRasterizer;
        _state = new State { Transform = new AffineTransform(1, 0, 0, -1, 0, target.Height) };
    }

    public RGBABuffer Target => _target;
    public int Width => _target.Width;
    public int Height => _target.Height;
    public ITextRasterizer? TextRasterizer { get; set; }

    /// <summary>Current user-space to device-space transform (device: row 0 at the top).</summary>
    public AffineTransform CurrentTransform => _state.Transform;

    public void SaveState() => _stack.Push(_state.Clone());

    public void RestoreState()
    {
        if (_stack.Count > 0) _state = _stack.Pop();
    }

    public void ConcatTransform(AffineTransform transform) => _state.Transform = transform.Concatenating(_state.Transform);

    public void ClipToPath(GraphicsPath path, FillRule rule = FillRule.NonZero)
    {
        var polys = path.Flatten(_state.Transform, 0.05);
        var mask = Rasterizer.CoverageMask(polys, rule, antialias: true, Width, Height);
        if (_state.Clip is { } old)
        {
            for (int i = 0; i < mask.Length; i++) mask[i] = (byte)((mask[i] * old[i] + 127) / 255);
        }
        _state.Clip = mask;
    }

    public void FillPath(GraphicsPath path, RGBAColor color, FillRule rule = FillRule.NonZero)
    {
        if (!color.IsVisible) return;
        FillDevice(path.Flatten(_state.Transform, 0.05), rule, color);
    }

    public void StrokePath(GraphicsPath path, RGBAColor color, double lineWidth, LineCap cap = LineCap.Round, LineJoin join = LineJoin.Round)
    {
        if (!color.IsVisible) return;
        // Width 0 draws the thinnest visible line (one device pixel), as in Core Graphics.
        double deviceWidth = lineWidth > 0 ? lineWidth * _state.Transform.LengthScale : 1;
        var device = path.Flatten(_state.Transform, 0.05);
        FillDevice(Stroker.StrokeRound(device, deviceWidth), FillRule.NonZero, color);
    }

    /// <summary>Fills device-space polygons with a solid colour (used by text rasterizers too).</summary>
    public void FillDevice(IReadOnlyList<Polyline> devicePolys, FillRule rule, RGBAColor color)
    {
        float sa = (float)Math.Clamp(color.A, 0, 1);
        float sr = (float)Math.Clamp(color.R, 0, 1) * sa, sg = (float)Math.Clamp(color.G, 0, 1) * sa, sb = (float)Math.Clamp(color.B, 0, 1) * sa;
        var clip = _state.Clip;
        var px = _target.Pixels;
        int w = Width;
        Rasterizer.Fill(devicePolys, rule, antialias: true, w, Height, (row, x0, cov) =>
        {
            for (int i = 0; i < cov.Length; i++)
            {
                float c = cov[i];
                if (c <= 0) continue;
                int x = x0 + i;
                if (clip != null) { c *= clip[row * w + x] / 255f; if (c <= 0) continue; }
                CompositePremultiplied(px, (row * w + x) * 4, sr * c, sg * c, sb * c, sa * c);
            }
        });
    }

    public void DrawImage(RGBABuffer image, RectD destination)
    {
        if (destination.IsNull || destination.Width == 0 || destination.Height == 0) return;
        var dest = destination.Standardized();
        // Image pixel space (u right, v down from the top-left) -> user space -> device space.
        var imageToUser = new AffineTransform(dest.Width / image.Width, 0, 0, -dest.Height / image.Height, dest.MinX, dest.MaxY);
        var m = imageToUser.Concatenating(_state.Transform);
        double sx = Math.Sqrt(m.A * m.A + m.B * m.B), sy = Math.Sqrt(m.C * m.C + m.D * m.D);
        var src = image;
        if (sx < 0.99 || sy < 0.99)
        {
            int nw = Math.Max(1, (int)Math.Round(image.Width * Math.Min(sx, 1))), nh = Math.Max(1, (int)Math.Round(image.Height * Math.Min(sy, 1)));
            if (nw != image.Width || nh != image.Height)
            {
                src = ImageOps.Resize(image, new SizeD(nw, nh)).Image;
                m = AffineTransform.Scale((double)image.Width / nw, (double)image.Height / nh).Concatenating(m);
            }
        }
        var inv = m.Inverted();
        var srcPx = src.Pixels;
        int sw = src.Width, sh = src.Height;
        var clip = _state.Clip;
        var px = _target.Pixels;
        int w = Width;
        var rect = GraphicsPath.Rect(dest).Flatten(_state.Transform, 0.05);
        Rasterizer.Fill(rect, FillRule.NonZero, antialias: true, w, Height, (row, x0, cov) =>
        {
            for (int i = 0; i < cov.Length; i++)
            {
                float c = cov[i];
                if (c <= 0) continue;
                int x = x0 + i;
                if (clip != null) { c *= clip[row * w + x] / 255f; if (c <= 0) continue; }
                var uv = inv.Apply(new PointD(x + 0.5, row + 0.5));
                SampleBilinear(srcPx, sw, sh, uv.X - 0.5, uv.Y - 0.5, out float r, out float g, out float b, out float a);
                CompositePremultiplied(px, (row * w + x) * 4, r * c, g * c, b * c, a * c);
            }
        });
    }

    public void DrawText(string text, RectD frame, string fontName, double fontSize, RGBAColor color) =>
        TextRasterizer?.DrawText(this, text, frame, fontName, fontSize, color);

    /// <summary>Premultiplied bilinear sample with clamp-to-edge; coordinates in source pixel centres.</summary>
    private static void SampleBilinear(byte[] px, int w, int h, double fx, double fy, out float r, out float g, out float b, out float a)
    {
        if (fx < 0) fx = 0; else if (fx > w - 1) fx = w - 1;
        if (fy < 0) fy = 0; else if (fy > h - 1) fy = h - 1;
        int x0 = (int)fx, y0 = (int)fy;
        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
        float tx = (float)(fx - x0), ty = (float)(fy - y0);
        r = g = b = a = 0;
        Accumulate(px, (y0 * w + x0) * 4, (1 - tx) * (1 - ty), ref r, ref g, ref b, ref a);
        Accumulate(px, (y0 * w + x1) * 4, tx * (1 - ty), ref r, ref g, ref b, ref a);
        Accumulate(px, (y1 * w + x0) * 4, (1 - tx) * ty, ref r, ref g, ref b, ref a);
        Accumulate(px, (y1 * w + x1) * 4, tx * ty, ref r, ref g, ref b, ref a);
    }

    private static void Accumulate(byte[] px, int o, float k, ref float r, ref float g, ref float b, ref float a)
    {
        if (k == 0) return;
        float pa = px[o + 3] / 255f;
        float ka = k * pa;
        r += px[o] / 255f * ka;
        g += px[o + 1] / 255f * ka;
        b += px[o + 2] / 255f * ka;
        a += ka;
    }

    /// <summary>Source-over of a premultiplied source onto a straight-alpha pixel.</summary>
    internal static void CompositePremultiplied(byte[] px, int o, float sr, float sg, float sb, float sa)
    {
        if (sa <= 0 && sr <= 0 && sg <= 0 && sb <= 0) return;
        float da = px[o + 3] / 255f;
        float dr = px[o] / 255f * da, dg = px[o + 1] / 255f * da, db = px[o + 2] / 255f * da;
        float k = 1 - sa;
        float oa = sa + da * k;
        if (oa <= 0) { px[o] = px[o + 1] = px[o + 2] = px[o + 3] = 0; return; }
        float or = sr + dr * k, og = sg + dg * k, ob = sb + db * k;
        px[o] = ColorMath.To8(or / oa);
        px[o + 1] = ColorMath.To8(og / oa);
        px[o + 2] = ColorMath.To8(ob / oa);
        px[o + 3] = ColorMath.To8(oa);
    }
}
