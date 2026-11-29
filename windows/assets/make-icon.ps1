# Draws the OpenPreview icon and writes OpenPreview.ico next to this script, with PNG images at the sizes Windows asks
# for. Every pixel is computed here (no image or icon file of anyone's is used): Apple's continuous-corner squircle, the
# four squares of the Windows logo and a glass loupe seen from above that bends them. It carries Microsoft's logo and
# recalls Preview's loupe, so it is for personal use: replace it before distributing the app.
#   powershell -ExecutionPolicy Bypass -File windows\assets\make-icon.ps1 [-Theme blue|white] [-Preview <png>] [-NoIcon]
[CmdletBinding()]
param([ValidateSet('blue', 'white')][string]$Theme = 'blue', [string]$Preview, [switch]$NoIcon)
$ErrorActionPreference = 'Stop'

# C# 5 (the compiler of Windows PowerShell).
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

public static class IconArt
{
    const int N = 1024;                                                    // size of the design and of the master image
    const double Side = 944, Half = Side / 2, Radius = Side * 0.225;      // Apple's icon grid: radius 22.5 % of the side
    const double Reach = 1.52866483 * Radius;
    const double LogoX = 458, LogoY = 458, LogoSize = 524;                // the four squares
    const double Cx = 620, Cy = 620, Outer = 298, RingOut = 208, RingIn = 132;   // loupe

    struct C
    {
        public double R, G, B, A;
        public C(double r, double g, double b, double a) { R = r; G = g; B = b; A = a; }
    }

    static C Rgb(int r, int g, int b) { return new C(r / 255.0, g / 255.0, b / 255.0, 1); }
    static readonly C White = Rgb(255, 255, 255);
    static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    static double Smooth(double from, double to, double v) { double t = Clamp((v - from) / (to - from)); return t * t * (3 - 2 * t); }
    static double Bell(double v, double centre, double width) { double d = (v - centre) / width; return Math.Exp(-d * d); }
    static C Lerp(C a, C b, double t) { return new C(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A); }

    // ---------------------------------------------------------------- Apple's continuous corner

    // The Bezier segments of UIBezierPath's continuous rounded rectangle, as published by PaintCode ("Drawing code for
    // iOS 7 rounded rectangles"): distances from the two edges of the corner, in radii, from one edge to the other.
    static readonly List<double> s_x = new List<double>(), s_y = new List<double>();

    static IconArt()
    {
        Bezier(1.52866471, 0, 1.08849323, 0, 0.86840689, 0, 0.66993427, 0.06549600);
        s_x.Add(0.63149399); s_y.Add(0.07491100);
        Bezier(0.63149399, 0.07491100, 0.37282392, 0.16905899, 0.16906013, 0.37282401, 0.07491176, 0.63149399);
        Bezier(0.07491176, 0.63149399, 0, 0.86840701, 0, 1.08849299, 0, 1.52866483);
    }

    static void Bezier(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        for (int i = 0; i <= 14; i++)
        {
            double t = i / 14.0, u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            s_x.Add(a * x0 + b * x1 + c * x2 + d * x3);
            s_y.Add(a * y0 + b * y1 + c * y2 + d * y3);
        }
    }

    // How deep inside the squircle a point is, in design pixels; negative outside.
    static double Depth(double x, double y)
    {
        double qx = Half - Math.Abs(x - 512), qy = Half - Math.Abs(y - 512);
        if (qx >= Reach || qy >= Reach) return Math.Min(qx, qy);
        double best = double.MaxValue, edge = double.NaN;
        for (int i = 1; i < s_x.Count; i++)
        {
            double ax = s_x[i - 1] * Radius, ay = s_y[i - 1] * Radius, bx = s_x[i] * Radius, by = s_y[i] * Radius;
            double dx = bx - ax, dy = by - ay, length = dx * dx + dy * dy;
            double t = length > 0 ? Clamp(((qx - ax) * dx + (qy - ay) * dy) / length) : 0;
            double ex = qx - ax - t * dx, ey = qy - ay - t * dy;
            best = Math.Min(best, ex * ex + ey * ey);
            if (double.IsNaN(edge) && qx <= ax && qx >= bx && ax > bx) edge = ay + (by - ay) * (ax - qx) / (ax - bx);
        }
        bool inside = qx > 0 && qy > 0 && !double.IsNaN(edge) && qy >= edge;
        return inside ? Math.Sqrt(best) : -Math.Sqrt(best);
    }

    // ---------------------------------------------------------------- background and Windows logo

    static double Box(double x, double y, double cx, double cy, double half, double radius)
    {
        double qx = Math.Abs(x - cx) - half + radius, qy = Math.Abs(y - cy) - half + radius;
        double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    static double Logo(double x, double y)
    {
        double gap = LogoSize * 0.05, side = (LogoSize - gap) / 2, offset = (side + gap) / 2;
        double best = double.MaxValue;
        for (int i = -1; i <= 1; i += 2)
            for (int j = -1; j <= 1; j += 2)
                best = Math.Min(best, Box(x, y, LogoX + i * offset, LogoY + j * offset, side / 2, 5));
        return best;
    }

    // What lies under the loupe.
    static C Scene(double x, double y, bool blue)
    {
        double d = Logo(x, y);
        if (d < 0)
        {
            double t = Clamp((x - LogoX + y - LogoY) / LogoSize * 0.6 + 0.5);
            if (blue) return Lerp(White, Rgb(224, 239, 255), t);
            return Lerp(Lerp(Rgb(38, 178, 250), Rgb(0, 94, 196), t), White, 0.45 * Smooth(-6, 0, d));
        }
        C c;
        if (blue)
        {
            c = Lerp(Rgb(62, 178, 255), Rgb(4, 74, 198), Clamp((x + y - 80) / (2 * Side)));
            double gx = x - 280, gy = y - 170;
            c = Lerp(c, White, 0.14 * Math.Exp(-(gx * gx + gy * gy) / 130000));
        }
        else
        {
            c = Lerp(White, Rgb(222, 230, 244), Clamp((y - 40) / Side));
        }
        double shadow = 1 - Smooth(-14, 40, Logo(x - 6, y - 18));
        return Lerp(c, Rgb(0, 34, 104), (blue ? 0.26 : 0.15) * shadow);
    }

    // ---------------------------------------------------------------- the loupe, seen from above

    static C Loupe(double x, double y, bool blue)
    {
        double dx = x - Cx, dy = y - Cy, d = Math.Sqrt(dx * dx + dy * dy);
        if (d >= Outer)
        {
            C around = Scene(x, y, blue);
            double s = Math.Sqrt((dx - 8) * (dx - 8) + (dy - 34) * (dy - 34));
            return Lerp(around, Rgb(0, 22, 72), (blue ? 0.36 : 0.22) * (1 - Smooth(Outer - 46, Outer + 52, s)));
        }
        double nx = dx / (d + 1e-9), ny = dy / (d + 1e-9);
        double light = -(nx + ny) * 0.7071;                                     // 1 at the top left, -1 at the bottom right
        double lit = Math.Min(1, Math.Pow(Math.Max(0, light), 2) + 0.85 * Math.Pow(Math.Max(0, -light), 2));
        if (d >= RingOut)
        {
            // The glass: towards its edge it bends hard and shows, compressed, what lies further in; red, green and
            // blue bend by slightly different amounts.
            double u = (d - RingOut) / (Outer - RingOut);
            C c = new C(0, 0, 0, 1);
            for (int channel = 0; channel < 3; channel++)
            {
                double k = 1 + (channel - 1) * 0.045;
                double radius = d * 0.95 - 158 * k * Math.Pow(Smooth(0.18, 1.0, u), 2.2);
                C seen = Scene(Cx + nx * radius, Cy + ny * radius, blue);
                if (channel == 0) c.R = seen.R; else if (channel == 1) c.G = seen.G; else c.B = seen.B;
            }
            c = Lerp(c, White, 0.09 + 0.09 * Smooth(0.5, 1.0, u));
            c = Lerp(c, Rgb(8, 44, 112), (blue ? 0.20 : 0.16) * Bell(u, 0.885, 0.05));
            c = Lerp(c, White, (0.30 + 0.70 * lit) * Smooth(0.935, 0.97, u));          // bright rim
            c = Lerp(c, White, 0.60 * lit * Bell(u, 0.74, 0.045));                     // second reflection inside
            if (!blue) c = Lerp(c, Rgb(110, 128, 168), 0.55 * Smooth(0.985, 1.0, u));
            return Lerp(c, Rgb(0, 12, 46), 0.26 * (1 - Smooth(0.0, 0.20, u)));         // shadow of the black ring
        }
        if (d >= RingIn)
        {
            // The black eyepiece.
            double u = (d - RingIn) / (RingOut - RingIn);
            C c = Lerp(Rgb(48, 50, 60), Rgb(9, 10, 13), Clamp((dx * 0.5 + dy + RingOut) / (2 * RingOut)));
            c = Lerp(c, Rgb(112, 118, 136), 0.55 * Math.Pow(Math.Max(0, -ny), 5) * Bell(u, 0.60, 0.17));
            c = Lerp(c, Rgb(214, 220, 234), (0.14 + 0.76 * lit) * Bell(u, 0.945, 0.032));
            c = Lerp(c, Rgb(182, 190, 212), (0.12 + 0.50 * lit) * Bell(u, 0.055, 0.036));
            return Lerp(c, Rgb(0, 0, 0), 0.5 * Bell(u, 0.82, 0.04));
        }
        // The lens: it brings up the middle of the logo, magnified.
        double v = d / RingIn;
        double zoom = 1.45 - 0.40 * Math.Pow(v, 6);
        C lens = Scene(LogoX + dx / zoom, LogoY + dy / zoom, blue);
        lens = Lerp(lens, Rgb(0, 18, 66), 0.52 * Smooth(0.74, 1.0, v));
        lens = Lerp(lens, White, 0.70 * Bell(v, 0.80, 0.055) * Math.Pow(Math.Max(0, light), 3));
        return Lerp(lens, White, 0.45 * Bell(v, 0.86, 0.04) * Math.Pow(Math.Max(0, -light), 4));
    }

    static C Pixel(double x, double y, bool blue, bool shadow)
    {
        double depth = Depth(x, y);
        if (depth < 0)
        {
            if (!shadow) return new C(0, 0, 0, 0);
            return new C(0.02, 0.06, 0.18, 0.30 * (1 - Smooth(-14, 30, -Depth(x, y - 14))));
        }
        C c = Loupe(x, y, blue);
        // The glass edge of the icon itself, lit from the top left and, weaker, from the bottom right.
        double ex = x - 512, ey = y - 512, light = -(ex + ey) / (Math.Sqrt(ex * ex + ey * ey) * 1.4142 + 1e-9);
        double lit = Math.Pow(Math.Max(0, light), 1.5) + 0.7 * Math.Pow(Math.Max(0, -light), 1.5);
        if (!blue) c = Lerp(c, Rgb(150, 165, 196), 0.55 * (1 - Smooth(1, 4, depth)));
        c = Lerp(c, White, (0.12 + 0.70 * Math.Min(1, lit)) * (1 - Smooth(3, 11, depth)) * (blue ? 1 : Smooth(1, 4, depth)));
        c.A = 1;
        return c;
    }

    // ---------------------------------------------------------------- rendering

    // "OPENPREVIEW 10x" engraved along the bottom of the black ring.
    static void Engrave(Bitmap bitmap)
    {
        string text = "OPENPREVIEW 10" + (char)0xD7;   // the multiplication sign
        double radius = (RingIn + RingOut) / 2 - 3;
        using (Graphics g = Graphics.FromImage(bitmap))
        using (Font font = new Font("Segoe UI", 31, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Brush ink = new SolidBrush(Color.FromArgb(225, 188, 194, 208)))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            StringFormat format = StringFormat.GenericTypographic;
            double[] widths = new double[text.Length];
            double total = 0, spacing = 3.5;
            for (int i = 0; i < text.Length; i++)
            {
                widths[i] = text[i] == ' ' ? 11 : g.MeasureString(text.Substring(i, 1), font, PointF.Empty, format).Width;
                total += widths[i] + spacing;
            }
            double angle = Math.PI / 2 + (total - spacing) / radius / 2;       // from the left end of the bottom arc
            for (int i = 0; i < text.Length; i++)
            {
                double middle = angle - widths[i] / 2 / radius;
                GraphicsState state = g.Save();
                g.TranslateTransform((float)(Cx + radius * Math.Cos(middle)), (float)(Cy + radius * Math.Sin(middle)));
                g.RotateTransform((float)(middle * 180 / Math.PI - 90));
                g.DrawString(text.Substring(i, 1), font, ink, (float)(-widths[i] / 2), -font.GetHeight(g) / 2, format);
                g.Restore(state);
                angle -= (widths[i] + spacing) / radius;
            }
        }
    }

    // The design at 1024 x 1024, 4 x 4 samples per pixel. zoom > 1 crops the margin, for the small sizes.
    public static Bitmap Render(bool blue, double zoom, bool large)
    {
        byte[] pixels = new byte[N * N * 4];
        Parallel.For(0, N, delegate(int row)
        {
            for (int column = 0; column < N; column++)
            {
                double r = 0, g = 0, b = 0, a = 0;
                for (int sample = 0; sample < 16; sample++)
                {
                    double x = column + 0.125 + 0.25 * (sample % 4), y = row + 0.125 + 0.25 * (sample / 4);
                    C c = Pixel(512 + (x - 512) / zoom, 512 + (y - 512) / zoom, blue, large);
                    r += Clamp(c.R) * c.A; g += Clamp(c.G) * c.A; b += Clamp(c.B) * c.A; a += c.A;
                }
                int o = (row * N + column) * 4;
                if (a > 0)
                {
                    pixels[o] = (byte)Math.Round(255 * b / a);
                    pixels[o + 1] = (byte)Math.Round(255 * g / a);
                    pixels[o + 2] = (byte)Math.Round(255 * r / a);
                }
                pixels[o + 3] = (byte)Math.Round(255 * a / 16);
            }
        });
        Bitmap bitmap = new Bitmap(N, N, PixelFormat.Format32bppArgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, N, N), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
        if (large) Engrave(bitmap);                 // lettering would be noise at the small sizes
        return bitmap;
    }

    // Area-averaged reduction to size x size (premultiplied), as PNG bytes.
    public static byte[] Png(Bitmap master, int size)
    {
        byte[] source = new byte[N * N * 4];
        BitmapData read = master.LockBits(new Rectangle(0, 0, N, N), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(read.Scan0, source, 0, source.Length);
        master.UnlockBits(read);

        double scale = (double)N / size;
        byte[] pixels = new byte[size * size * 4];
        Parallel.For(0, size, delegate(int row)
        {
            double y0 = row * scale, y1 = y0 + scale;
            for (int column = 0; column < size; column++)
            {
                double x0 = column * scale, x1 = x0 + scale, b = 0, g = 0, r = 0, a = 0;
                for (int y = (int)y0; y < Math.Min(N, (int)Math.Ceiling(y1)); y++)
                {
                    double wy = Math.Min(y + 1, y1) - Math.Max(y, y0);
                    for (int x = (int)x0; x < Math.Min(N, (int)Math.Ceiling(x1)); x++)
                    {
                        int i = (y * N + x) * 4;
                        double alpha = source[i + 3] * wy * (Math.Min(x + 1, x1) - Math.Max(x, x0));
                        b += source[i] * alpha; g += source[i + 1] * alpha; r += source[i + 2] * alpha; a += alpha;
                    }
                }
                int o = (row * size + column) * 4;
                if (a > 0)
                {
                    pixels[o] = (byte)Math.Round(b / a);
                    pixels[o + 1] = (byte)Math.Round(g / a);
                    pixels[o + 2] = (byte)Math.Round(r / a);
                }
                pixels[o + 3] = (byte)Math.Min(255, Math.Round(a / (scale * scale)));
            }
        });
        using (Bitmap bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        {
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            bitmap.UnlockBits(data);
            using (MemoryStream stream = new MemoryStream())
            {
                bitmap.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }
    }
}
'@

$blue = $Theme -eq 'blue'
$large = [IconArt]::Render($blue, 1.0, $true)
if ($Preview) { [System.IO.File]::WriteAllBytes($Preview, [IconArt]::Png($large, 1024)) }
if ($NoIcon) { return }

# Up to 40 px the margin, the shadow and the lettering go: the squircle fills the image.
$small = [IconArt]::Render($blue, 1.084, $false)
$sizes = 16, 20, 24, 32, 40, 48, 60, 64, 72, 80, 96, 128, 256
$images = @(foreach ($size in $sizes) { , [IconArt]::Png($(if ($size -le 40) { $small } else { $large }), $size) })

# ICONDIR, one ICONDIRENTRY per image, then the PNG data.
$file = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($file)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $byte = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$byte); $writer.Write([byte]$byte); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
$target = Join-Path $PSScriptRoot 'OpenPreview.ico'
[System.IO.File]::WriteAllBytes($target, $file.ToArray())
Write-Host "wrote $target ($($file.Length) bytes)"
