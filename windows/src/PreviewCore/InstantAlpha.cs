using PreviewCore.Drawing;

namespace PreviewCore;

/// <summary>
/// 8-bit coverage mask (0 or 255), row 0 at the top, same size as the image it was computed from
/// (SelectionMask in InstantAlpha.swift). Operations return new masks; do not mutate <see cref="Bits"/> of a shared mask.
/// </summary>
public sealed class SelectionMask : IEquatable<SelectionMask>
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Bits { get; }

    public SelectionMask(int width, int height, byte[] bits)
    {
        if (bits.Length != width * height) throw new ArgumentException("Mask size does not match its dimensions.", nameof(bits));
        Width = width;
        Height = height;
        Bits = bits;
    }

    public static SelectionMask Empty(int width, int height) => new(width, height, new byte[width * height]);

    public bool IsEmpty => Array.IndexOf(Bits, (byte)255) < 0;

    public int Count
    {
        get
        {
            int n = 0;
            foreach (var b in Bits) if (b > 0) n++;
            return n;
        }
    }

    /// <summary>Bounding box in image coordinates (origin bottom-left); the null rectangle when empty.</summary>
    public RectD Bounds
    {
        get
        {
            int minX = Width, minRow = Height, maxX = -1, maxRow = -1;
            for (int row = 0; row < Height; row++)
            {
                int b = row * Width;
                for (int x = 0; x < Width; x++)
                {
                    if (Bits[b + x] == 0) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (row < minRow) minRow = row;
                    if (row > maxRow) maxRow = row;
                }
            }
            if (maxX < 0) return RectD.Null;
            return new RectD(minX, Height - 1 - maxRow, maxX - minX + 1, maxRow - minRow + 1);
        }
    }

    public SelectionMask Inverted()
    {
        var bits = new byte[Bits.Length];
        for (int i = 0; i < bits.Length; i++) bits[i] = Bits[i] == 0 ? (byte)255 : (byte)0;
        return new SelectionMask(Width, Height, bits);
    }

    /// <summary>Mask moved by whole pixels (<paramref name="dx"/> right, <paramref name="dy"/> up); pixels shifted out are dropped.</summary>
    public SelectionMask Shifted(int dx, int dy)
    {
        var output = new byte[Width * Height];
        for (int row = 0; row < Height; row++)
        {
            int nr = row - dy;
            if (nr < 0 || nr >= Height) continue;
            for (int x = 0; x < Width; x++)
            {
                if (Bits[row * Width + x] == 0) continue;
                int nx = x + dx;
                if (nx >= 0 && nx < Width) output[nr * Width + nx] = 255;
            }
        }
        return new SelectionMask(Width, Height, output);
    }

    /// <summary>
    /// Boundary between selected and unselected pixels as pixel-edge segments (image coordinates, origin bottom-left),
    /// for drawing marching ants around the actual region instead of its bounding box.
    /// </summary>
    public GraphicsPath OutlinePath()
    {
        var path = new GraphicsPath();
        bool On(int x, int row) => x >= 0 && x < Width && row >= 0 && row < Height && Bits[row * Width + x] != 0;
        for (int row = 0; row < Height; row++)
        {
            double yTop = Height - row, yBottom = yTop - 1;
            int x = 0;
            while (x < Width)
            {
                if (!On(x, row)) { x++; continue; }
                int e = x;
                while (On(e + 1, row)) e++;
                int s = x;
                while (s <= e)
                {
                    if (!On(s, row - 1))
                    {
                        int t = s;
                        while (t + 1 <= e && !On(t + 1, row - 1)) t++;
                        path.MoveTo(s, yTop).LineTo(t + 1, yTop);
                        s = t + 1;
                    }
                    else s++;
                }
                s = x;
                while (s <= e)
                {
                    if (!On(s, row + 1))
                    {
                        int t = s;
                        while (t + 1 <= e && !On(t + 1, row + 1)) t++;
                        path.MoveTo(s, yBottom).LineTo(t + 1, yBottom);
                        s = t + 1;
                    }
                    else s++;
                }
                path.MoveTo(x, yBottom).LineTo(x, yTop);
                path.MoveTo(e + 1, yBottom).LineTo(e + 1, yTop);
                x = e + 1;
            }
        }
        return path;
    }

    /// <summary>Pixels whose centres lie inside the rectangle (or its inscribed ellipse) — SelectionMask.rectangle in Swift.</summary>
    public static SelectionMask FromRect(RectD r, int width, int height, bool elliptical)
    {
        var bits = new byte[width * height];
        double cx = r.MidX, cy = r.MidY, rx = r.Width / 2, ry = r.Height / 2;
        for (int row = 0; row < height; row++)
        {
            double y = height - 1 - row + 0.5;
            if (y < r.MinY || y > r.MaxY) continue;
            for (int x = 0; x < width; x++)
            {
                double px = x + 0.5;
                if (px < r.MinX || px > r.MaxX) continue;
                if (elliptical)
                {
                    double dx = (px - cx) / Math.Max(rx, 0.5), dy = (y - cy) / Math.Max(ry, 0.5);
                    if (dx * dx + dy * dy > 1) continue;
                }
                bits[row * width + x] = 255;
            }
        }
        return new SelectionMask(width, height, bits);
    }

    public bool Equals(SelectionMask? other) =>
        other is not null && other.Width == Width && other.Height == Height && Bits.AsSpan().SequenceEqual(other.Bits);

    public override bool Equals(object? obj) => Equals(obj as SelectionMask);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Width);
        h.Add(Height);
        h.AddBytes(Bits);
        return h.ToHashCode();
    }
}

/// <summary>Preview's Instant Alpha: contiguous region of similar colour around a seed point (InstantAlpha.swift).</summary>
public static class InstantAlpha
{
    /// <summary>Preview maps drag distance to tolerance as min(1, distance / 150) (view points).</summary>
    public static double Tolerance(double dragDistance) => Math.Min(1, Math.Max(0, dragDistance) / 150);

    /// <param name="seed">Pixel in image coordinates (origin bottom-left).</param>
    /// <param name="tolerance">0...1, scaled to an integer per-channel threshold like Preview (trunc(t·255)).</param>
    public static SelectionMask Mask(RGBABuffer buffer, PointD seed, double tolerance)
    {
        int w = buffer.Width, h = buffer.Height;
        var output = SelectionMask.Empty(w, h);
        int sx = (int)Math.Floor(seed.X), sy = h - 1 - (int)Math.Floor(seed.Y);
        if (sx < 0 || sx >= w || sy < 0 || sy >= h) return output;
        int t = (int)(Math.Max(0, Math.Min(1, tolerance)) * 255);
        var px = buffer.Pixels;
        var bits = output.Bits;
        int s = (sy * w + sx) * 4;
        int r0 = px[s], g0 = px[s + 1], b0 = px[s + 2];

        bool Matches(int i)
        {
            int o = i * 4;
            return Math.Abs(px[o] - r0) <= t && Math.Abs(px[o + 1] - g0) <= t && Math.Abs(px[o + 2] - b0) <= t;
        }

        // Span fill: each stack entry is a seed pixel; fill its whole run, then queue runs above and below.
        var stack = new Stack<(int X, int Y)>();
        stack.Push((sx, sy));
        while (stack.Count > 0)
        {
            var (x0, y) = stack.Pop();
            int rowBase = y * w;
            if (bits[rowBase + x0] != 0 || !Matches(rowBase + x0)) continue;
            int l = x0, r = x0;
            while (l > 0 && bits[rowBase + l - 1] == 0 && Matches(rowBase + l - 1)) l--;
            while (r < w - 1 && bits[rowBase + r + 1] == 0 && Matches(rowBase + r + 1)) r++;
            for (int x = l; x <= r; x++) bits[rowBase + x] = 255;
            foreach (int ny in (ReadOnlySpan<int>)[y - 1, y + 1])
            {
                if (ny < 0 || ny >= h) continue;
                int nb = ny * w;
                int x = l;
                while (x <= r)
                {
                    // Push one seed per contiguous matching run in the neighbouring row.
                    if (bits[nb + x] == 0 && Matches(nb + x))
                    {
                        stack.Push((x, ny));
                        while (x <= r && bits[nb + x] == 0 && Matches(nb + x)) x++;
                    }
                    else x++;
                }
            }
        }
        return output;
    }
}

/// <summary>Region the user has selected on an image: rectangle, ellipse or pixel mask (ImageSelection in Swift).</summary>
public abstract record ImageSelection
{
    private ImageSelection() { }

    public sealed record Rectangle(RectD Rect) : ImageSelection;
    public sealed record Ellipse(RectD Rect) : ImageSelection;
    public sealed record Mask(SelectionMask Value) : ImageSelection;

    public RectD Bounds => this switch
    {
        Rectangle r => r.Rect.Standardized(),
        Ellipse e => e.Rect.Standardized(),
        Mask m => m.Value.Bounds,
        _ => RectD.Null,
    };

    public SelectionMask ToMask(int width, int height) => this switch
    {
        Rectangle r => SelectionMask.FromRect(r.Rect, width, height, elliptical: false),
        Ellipse e => SelectionMask.FromRect(e.Rect, width, height, elliptical: true),
        Mask m => m.Value,
        _ => SelectionMask.Empty(width, height),
    };
}

public static partial class ImageOps
{
    /// <summary>Delete key: makes the selected pixels (or with <paramref name="inverted"/>, the rest) transparent.</summary>
    public static RGBABuffer? Clear(RGBABuffer image, ImageSelection selection, bool inverted)
    {
        switch (selection)
        {
            case ImageSelection.Rectangle r: return Clear(image, r.Rect, elliptical: false, inverted);
            case ImageSelection.Ellipse e: return Clear(image, e.Rect, elliptical: true, inverted);
            case ImageSelection.Mask { Value: var m }:
            {
                if (m.Width != image.Width || m.Height != image.Height) return null;
                var output = image.Clone();
                for (int i = 0; i < m.Bits.Length; i++)
                    if ((m.Bits[i] != 0) != inverted) ClearPixel(output.Pixels, i);
                return output;
            }
            default: return null;
        }
    }

    /// <summary>Crop: to the selection's bounding box, with pixels outside an ellipse or mask made transparent.</summary>
    public static TransformedImage? Crop(RGBABuffer image, ImageSelection selection)
    {
        switch (selection)
        {
            case ImageSelection.Rectangle r: return Crop(image, r.Rect);
            case ImageSelection.Ellipse e: return Crop(image, e.Rect, elliptical: true);
            case ImageSelection.Mask { Value: var m }:
                var cleared = Clear(image, selection, inverted: true);
                return cleared is null ? null : Crop(cleared, m.Bounds);
            default: return null;
        }
    }
}
