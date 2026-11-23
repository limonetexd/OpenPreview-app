using PreviewCore.Drawing;

namespace PreviewCore;

/// <summary>
/// Preview's model↔slider mapping (PVCIRangeTransformer): piecewise power curve around a neutral value.
/// Observed: exponent = 1 + 4·smoothing (reference/current/behavior-spec.md "Adjust Color"). Port of ColorAdjustments.swift.
/// </summary>
public sealed class RangeTransformer
{
    public double ModelMin { get; }
    public double ModelNeutral { get; }
    public double ModelMax { get; }
    public double UIMin { get; }
    public double UINeutral { get; }
    public double UIMax { get; }
    public double Exponent { get; }

    public RangeTransformer((double Min, double Neutral, double Max) model, (double Min, double Neutral, double Max) ui, double smoothing)
    {
        (ModelMin, ModelNeutral, ModelMax) = model;
        (UIMin, UINeutral, UIMax) = ui;
        Exponent = 1 + 4 * smoothing;
    }

    public double ToUI(double m)
    {
        if (m < ModelNeutral)
            return UINeutral - (UINeutral - UIMin) * Math.Pow(Math.Abs((ModelNeutral - m) / (ModelNeutral - ModelMin)), 1 / Exponent);
        return UINeutral + (UIMax - UINeutral) * Math.Pow((m - ModelNeutral) / (ModelMax - ModelNeutral), 1 / Exponent);
    }

    public double ToModel(double u)
    {
        if (u < UINeutral)
            return ModelNeutral - (ModelNeutral - ModelMin) * Math.Pow(Math.Abs((UINeutral - u) / (UINeutral - UIMin)), Exponent);
        return ModelNeutral + (ModelMax - ModelNeutral) * Math.Pow((u - UINeutral) / (UIMax - UINeutral), Exponent);
    }

    /// <summary>Values registered by -[PVAdjustColor init].</summary>
    public static readonly RangeTransformer Contrast = new((0.3, 1, 4), (-1, 0, 1), 0.6);
    public static readonly RangeTransformer Gamma = new((0.1, 1, 3), (0, 0.5, 1), 0);
    public static readonly RangeTransformer SmoothScalar = new((-1, 0, 1), (-1, 0, 1), 0.6);
}

/// <summary>
/// Non-destructive colour settings of one image (PVCIFilterStack). Values are Core Image model values.
/// <para>
/// Core Image is not available on Windows, so <see cref="Apply"/> reproduces the filter chain of the macOS port as pixel
/// math. Like Core Image's default context, every filter runs on linear-light, extended-range sRGB values (no clamping
/// between filters); the result is clamped and encoded back to sRGB once. Each formula's source is noted next to it:
/// "Apple docs" = formula published in Apple's Core Image filter reference; "inferred" = Apple does not publish it and
/// the formula is our approximation (to be checked against macOS reference renders, see docs/PROGRESS.md).
/// </para>
/// </summary>
public sealed record ColorAdjustments
{
    /// <summary>CIExposureAdjust.inputEV, slider -2...2.</summary>
    public double Exposure { get; init; }
    /// <summary>CIColorControls.inputContrast, model 0.3...4.</summary>
    public double Contrast { get; init; } = 1;
    /// <summary>CIColorControls.inputSaturation, 0...2.</summary>
    public double Saturation { get; init; } = 1;
    /// <summary>CIHighlightShadowAdjust.inputHighlightAmount, 0.3...1.</summary>
    public double Highlights { get; init; } = 1;
    /// <summary>CIHighlightShadowAdjust.inputShadowAmount, 0...1.</summary>
    public double Shadows { get; init; }
    /// <summary>Kelvin, slider 3500...6500, neutral 5000.</summary>
    public double Temperature { get; init; } = 5000;
    /// <summary>-150...150.</summary>
    public double Tint { get; init; }
    /// <summary>CISepiaTone.inputIntensity, 0...1.</summary>
    public double Sepia { get; init; }
    /// <summary>Model -1...1 (negative softens).</summary>
    public double Sharpness { get; init; }
    /// <summary>Black point 0...1.</summary>
    public double LevelsLow { get; init; }
    /// <summary>White point 0...1.</summary>
    public double LevelsHigh { get; init; } = 1;
    /// <summary>CIGammaAdjust.inputPower, 0.1...3.</summary>
    public double Gamma { get; init; } = 1;

    public static ColorAdjustments Neutral { get; } = new();
    public bool IsNeutral => Equals(Neutral);

    /// <summary>CISharpenLuminance inputRadius default (Apple docs); used as the Gaussian sigma of the unsharp mask (inferred).</summary>
    internal const double SharpenRadius = 1.69;

    /// <summary>
    /// Applies the stack in Preview's order: colour controls, levels, then the remaining filters
    /// (exposure, white balance, highlights/shadows, gamma, sepia, sharpness). Returns the input when neutral.
    /// </summary>
    public RGBABuffer Apply(RGBABuffer input)
    {
        if (IsNeutral) return input;
        var img = LinearImage.FromSrgb(input);
        if (Contrast != 1 || Saturation != 1) img.ColorControls(Saturation, Contrast);
        if (LevelsLow != 0 || LevelsHigh != 1)
        {
            double span = Math.Max(LevelsHigh - LevelsLow, 0.001);
            img.ScaleBias((float)(1 / span), (float)(-LevelsLow / span));
        }
        if (Exposure != 0) img.ScaleBias((float)Math.Pow(2, Exposure), 0);
        if (Temperature != 5000 || Tint != 0) img.Matrix(WhiteBalance.Matrix(Temperature, Tint));
        if (Highlights != 1 || Shadows != 0) img.HighlightShadow(Highlights, Shadows);
        if (Gamma != 1) img.Gamma(Gamma);
        if (Sepia != 0) img.SepiaTone(Sepia);
        if (Sharpness > 0) img.SharpenLuminance(Sharpness * 2, SharpenRadius);
        else if (Sharpness < 0) img.GaussianBlur(-Sharpness * 2);
        return img.ToSrgb();
    }

    /// <summary>Auto Levels: 256-bin histogram, clipping 0.7% at each end (AutoLevels*Threshold = 0.007).</summary>
    public static (double Low, double High) AutoLevels(RGBABuffer image, double threshold = 0.007)
    {
        const int side = 256;
        double scale = Math.Min(1, (double)side / Math.Max(image.Width, image.Height));
        int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
        var small = w == image.Width && h == image.Height ? image : Resampler.AreaAverage(image, w, h);
        var hist = new int[256];
        long total = 0;
        var px = small.Pixels;
        for (int i = 0; i < px.Length; i += 4)
        {
            int a = px[i + 3];
            if (a == 0) continue;
            // The macOS port histograms premultiplied values (it draws into a premultiplied bitmap).
            for (int c = 0; c < 3; c++) hist[a == 255 ? px[i + c] : (px[i + c] * a + 127) / 255]++;
            total += 3;
        }
        if (total == 0) return (0, 1);
        double limit = total * threshold;
        long acc = 0;
        int lo = 0;
        while (lo < 255) { acc += hist[lo]; if (acc >= limit) break; lo++; }
        acc = 0;
        int hi = 255;
        while (hi > 0) { acc += hist[hi]; if (acc >= limit) break; hi--; }
        if (hi <= lo) return (0, 1);
        return (lo / 255.0, hi / 255.0);
    }
}

/// <summary>
/// Float RGBA working image: straight (un-premultiplied) linear-light sRGB plus alpha, extended range.
/// Spatial filters premultiply internally.
/// </summary>
internal sealed class LinearImage
{
    public readonly int Width, Height;
    public readonly float[] Data;

    private LinearImage(int width, int height, float[] data) { Width = width; Height = height; Data = data; }

    // Rec. 709 / sRGB luminance weights for linear values (inferred: Core Image's exact weights are not published).
    private const float Wr = 0.2126f, Wg = 0.7152f, Wb = 0.0722f;

    public static LinearImage FromSrgb(RGBABuffer src)
    {
        var d = new float[src.Width * src.Height * 4];
        var p = src.Pixels;
        Parallel.For(0, src.Height, row =>
        {
            int o = row * src.Width * 4, end = o + src.Width * 4;
            for (int i = o; i < end; i += 4)
            {
                d[i] = ColorMath.SrgbToLinear8(p[i]);
                d[i + 1] = ColorMath.SrgbToLinear8(p[i + 1]);
                d[i + 2] = ColorMath.SrgbToLinear8(p[i + 2]);
                d[i + 3] = p[i + 3] / 255f;
            }
        });
        return new LinearImage(src.Width, src.Height, d);
    }

    public RGBABuffer ToSrgb()
    {
        var output = new RGBABuffer(Width, Height);
        var p = output.Pixels;
        var d = Data;
        Parallel.For(0, Height, row =>
        {
            int o = row * Width * 4, end = o + Width * 4;
            for (int i = o; i < end; i += 4)
            {
                byte a = ColorMath.To8(d[i + 3]);
                if (a == 0) { p[i] = p[i + 1] = p[i + 2] = p[i + 3] = 0; continue; }
                p[i] = Encode(d[i]);
                p[i + 1] = Encode(d[i + 1]);
                p[i + 2] = Encode(d[i + 2]);
                p[i + 3] = a;
            }
        });
        return output;
    }

    private const int LutSize = 16384;
    private static readonly byte[] s_encodeLut = BuildEncodeLut();

    private static byte[] BuildEncodeLut()
    {
        var t = new byte[LutSize + 1];
        for (int i = 0; i <= LutSize; i++) t[i] = ColorMath.To8(ColorMath.LinearToSrgb((double)i / LutSize));
        return t;
    }

    private static byte Encode(float v)
    {
        if (!(v > 0)) return 0;
        if (v >= 1) return 255;
        return s_encodeLut[(int)(v * LutSize + 0.5f)];
    }

    private void ForEachPixel(Action<float[], int> f)
    {
        var d = Data;
        Parallel.For(0, Height, row =>
        {
            int o = row * Width * 4, end = o + Width * 4;
            for (int i = o; i < end; i += 4) f(d, i);
        });
    }

    /// <summary>
    /// CIColorControls with brightness 0 (Apple docs): saturation mixes a greyscale image with the original
    /// (extrapolating above 1); contrast is (rgb − 0.5)·contrast + 0.5. Greyscale weights: inferred (Rec. 709).
    /// </summary>
    public void ColorControls(double saturation, double contrast)
    {
        float s = (float)saturation, k = (float)contrast;
        ForEachPixel((d, i) =>
        {
            float lum = Wr * d[i] + Wg * d[i + 1] + Wb * d[i + 2];
            for (int c = 0; c < 3; c++)
            {
                float v = lum + s * (d[i + c] - lum);
                d[i + c] = (v - 0.5f) * k + 0.5f;
            }
        });
    }

    /// <summary>rgb·scale + bias on un-premultiplied values (levels kernel from behavior-spec.md; CIExposureAdjust rgb·2^EV, Apple docs).</summary>
    public void ScaleBias(float scale, float bias) => ForEachPixel((d, i) =>
    {
        d[i] = d[i] * scale + bias;
        d[i + 1] = d[i + 1] * scale + bias;
        d[i + 2] = d[i + 2] * scale + bias;
    });

    /// <summary>Row-major 3×3 colour matrix on RGB (CIColorMatrix with zero bias, as the white balance uses it).</summary>
    public void Matrix(double[] m)
    {
        float m0 = (float)m[0], m1 = (float)m[1], m2 = (float)m[2], m3 = (float)m[3], m4 = (float)m[4], m5 = (float)m[5],
              m6 = (float)m[6], m7 = (float)m[7], m8 = (float)m[8];
        ForEachPixel((d, i) =>
        {
            float r = d[i], g = d[i + 1], b = d[i + 2];
            d[i] = m0 * r + m1 * g + m2 * b;
            d[i + 1] = m3 * r + m4 * g + m5 * b;
            d[i + 2] = m6 * r + m7 * g + m8 * b;
        });
    }

    /// <summary>
    /// CIHighlightShadowAdjust with its default radius. Apple does not publish the algorithm (inferred): pointwise luminance
    /// tone curve of GPUImage's GPUImageHighlightShadowFilter (BSD; same parameter ranges and neutral values:
    /// shadows 0, highlights 1), with Rec. 709 luminance, colour scaled by the luminance ratio.
    /// </summary>
    public void HighlightShadow(double highlights, double shadows)
    {
        double sExp = 1 / (shadows + 1), hExp = 1 / (2 - highlights);
        ForEachPixel((d, i) =>
        {
            float lum = Wr * d[i] + Wg * d[i + 1] + Wb * d[i + 2];
            if (lum <= 0) return;
            double l = Math.Min(lum, 1);
            double shadow = Math.Clamp(Math.Pow(l, sExp) - 0.76 * Math.Pow(l, 2 * sExp) - l, 0, 1);
            double highlight = Math.Clamp(1 - (Math.Pow(1 - l, hExp) - 0.8 * Math.Pow(1 - l, 2 * hExp)) - l, -1, 0);
            float k = (float)((lum + shadow + highlight) / lum);
            d[i] *= k; d[i + 1] *= k; d[i + 2] *= k;
        });
    }

    /// <summary>CIGammaAdjust: pow(rgb, power) (Apple docs); negative extended values keep their sign.</summary>
    public void Gamma(double power)
    {
        ForEachPixel((d, i) =>
        {
            for (int c = 0; c < 3; c++)
            {
                float v = d[i + c];
                d[i + c] = v >= 0 ? (float)Math.Pow(v, power) : -(float)Math.Pow(-v, power);
            }
        });
    }

    /// <summary>
    /// CISepiaTone: Apple docs say intensity 1 gives a monochrome sepia image and 0 has no effect; the tone itself is
    /// not published (inferred): luminance (Rec. 601) times the sepia colour (1.2, 1.0, 0.8), mixed by intensity.
    /// </summary>
    public void SepiaTone(double intensity)
    {
        float t = (float)intensity;
        ForEachPixel((d, i) =>
        {
            float lum = 0.299f * d[i] + 0.587f * d[i + 1] + 0.114f * d[i + 2];
            d[i] += t * (1.2f * lum - d[i]);
            d[i + 1] += t * (lum - d[i + 1]);
            d[i + 2] += t * (0.8f * lum - d[i + 2]);
        });
    }

    /// <summary>
    /// CISharpenLuminance: Apple docs say it sharpens luminance only and leaves chrominance unchanged. Kernel inferred:
    /// unsharp mask on luminance, L' = L + amount·(L − gauss(L, radius)), added equally to R, G, B.
    /// </summary>
    public void SharpenLuminance(double amount, double radius)
    {
        int n = Width * Height;
        var lum = new float[n];
        var d = Data;
        for (int p = 0; p < n; p++) lum[p] = Wr * d[p * 4] + Wg * d[p * 4 + 1] + Wb * d[p * 4 + 2];
        var blurred = Gaussian.Blur(lum, Width, Height, 1, radius);
        float k = (float)amount;
        Parallel.For(0, n, p =>
        {
            float delta = k * (lum[p] - blurred[p]);
            d[p * 4] += delta; d[p * 4 + 1] += delta; d[p * 4 + 2] += delta;
        });
    }

    /// <summary>
    /// Gaussian blur with edges clamped (CIImage.clampedToExtent().applyingGaussianBlur(sigma:), as the macOS port softens
    /// negative sharpness; Preview's own softening filter is not established). Premultiplied while blurring.
    /// </summary>
    public void GaussianBlur(double sigma)
    {
        var d = Data;
        int n = Width * Height;
        for (int p = 0; p < n; p++)
        {
            float a = d[p * 4 + 3];
            d[p * 4] *= a; d[p * 4 + 1] *= a; d[p * 4 + 2] *= a;
        }
        var blurred = Gaussian.Blur(d, Width, Height, 4, sigma);
        Array.Copy(blurred, d, d.Length);
        for (int p = 0; p < n; p++)
        {
            float a = d[p * 4 + 3];
            if (a > 0) { d[p * 4] /= a; d[p * 4 + 1] /= a; d[p * 4 + 2] /= a; }
            else d[p * 4] = d[p * 4 + 1] = d[p * 4 + 2] = 0;
        }
    }
}

/// <summary>Separable Gaussian blur with clamp-to-edge borders.</summary>
internal static class Gaussian
{
    public static float[] Blur(float[] src, int width, int height, int channels, double sigma)
    {
        if (sigma <= 0) return (float[])src.Clone();
        int radius = Math.Max(1, (int)Math.Ceiling(3 * sigma));
        var kernel = new float[2 * radius + 1];
        double sum = 0;
        for (int i = -radius; i <= radius; i++) sum += kernel[i + radius] = (float)Math.Exp(-(i * i) / (2 * sigma * sigma));
        for (int i = 0; i < kernel.Length; i++) kernel[i] = (float)(kernel[i] / sum);

        var tmp = new float[src.Length];
        Parallel.For(0, height, y =>
        {
            int rowBase = y * width;
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < channels; c++)
                {
                    float acc = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Math.Clamp(x + k, 0, width - 1);
                        acc += src[(rowBase + sx) * channels + c] * kernel[k + radius];
                    }
                    tmp[(rowBase + x) * channels + c] = acc;
                }
            }
        });
        var output = new float[src.Length];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < channels; c++)
                {
                    float acc = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Math.Clamp(y + k, 0, height - 1);
                        acc += tmp[(sy * width + x) * channels + c] * kernel[k + radius];
                    }
                    output[(y * width + x) * channels + c] = acc;
                }
            }
        });
        return output;
    }
}

/// <summary>White balance matrix reconstructed from Preview's sub_100101754 and helpers (port of WhiteBalance in ColorAdjustments.swift).</summary>
public static class WhiteBalance
{
    /// <summary>CIE xy of the white for a colour temperature (Kelvin) as computed by Preview.</summary>
    public static (double X, double Y) LocusXY(double temperature)
    {
        double t = Math.Min(Math.Max(temperature, 2000), 50000);
        double w = 1000 / (t * 1.4388 / 1.438);
        double x;
        if (t < 4500) x = -0.6734 * w * w + 1.0874 * w + 0.15259;
        else if (t < 7000) x = -4.607 * w * w * w + 2.9678 * w * w + 0.09911 * w + 0.244063;
        else x = -2.0064 * w * w * w + 1.9018 * w * w + 0.24748 * w + 0.23704;
        double y = x > 0.35
            ? -1.3295 * x * x * x - 1.05 * x * x + 2 * x - 0.15247
            : -3 * x * x + 2.87 * x - 0.2751;
        return (x, y);
    }

    /// <summary>White point including tint: offset perpendicular to the locus in CIE 1960 uv (DNG scale -3000).</summary>
    public static (double X, double Y) WhiteXY(double temperature, double tint)
    {
        var p = LocusXY(temperature);
        double tn = Math.Min(Math.Max(tint, -150), 150);
        if (tn == 0) return p;
        static (double U, double V) Uv((double X, double Y) xy)
        {
            double dd = -2 * xy.X + 12 * xy.Y + 3;
            return (4 * xy.X / dd, 6 * xy.Y / dd);
        }
        var (u, v) = Uv(p);
        var (u2, v2) = Uv(LocusXY(temperature * 1.01));
        double du = u2 - u, dv = v2 - v;
        double len = Math.Max(Math.Sqrt(du * du + dv * dv), 1e-12);
        du /= len; dv /= len;
        // Normal oriented towards green (+v side) for positive offsets; offset = tint / -3000 like DNG.
        double nu = -dv, nv = du;
        if (nv < 0) { nu = -nu; nv = -nv; }
        double k = tn / -3000;
        double uu = u - k * nu, vv = v - k * nv;
        double d = 2 * uu - 8 * vv + 4;
        return (3 * uu / d, 2 * vv / d);
    }

    internal static double[] Mul(double[] a, double[] b)
    {
        var r = new double[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                for (int k = 0; k < 3; k++) r[i * 3 + j] += a[i * 3 + k] * b[k * 3 + j];
        return r;
    }

    internal static double[] Inv(double[] m)
    {
        double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
        double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
        double det = a * A + b * B + c * C;
        double[] r = [A, -(b * i - c * h), b * f - c * e, B, a * i - c * g, -(a * f - c * d), C, -(a * h - b * g), a * e - b * d];
        for (int k = 0; k < 9; k++) r[k] /= det;
        return r;
    }

    internal static double[] Apply(double[] m, double[] v) =>
        [m[0] * v[0] + m[1] * v[1] + m[2] * v[2], m[3] * v[0] + m[4] * v[1] + m[5] * v[2], m[6] * v[0] + m[7] * v[1] + m[8] * v[2]];

    internal static double[] Xyz((double X, double Y) xy) => [xy.X / xy.Y, 1, (1 - xy.X - xy.Y) / xy.Y];

    /// <summary>RGB→XYZ from Preview's primaries r(0.63,0.34) g(0.295,0.605) b(0.155,0.077), white D65.</summary>
    internal static readonly double[] RgbToXyz = BuildRgbToXyz();

    private static double[] BuildRgbToXyz()
    {
        (double, double)[] prim = [(0.63, 0.34), (0.295, 0.605), (0.155, 0.077)];
        var cols = prim.Select(Xyz).ToArray();
        var p = new double[9];
        for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) p[row * 3 + col] = cols[col][row];
        var s = Apply(Inv(p), Xyz((0.3127, 0.329)));
        var output = new double[9];
        for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) output[row * 3 + col] = p[row * 3 + col] * s[col];
        return output;
    }

    internal static readonly double[] Bradford = [0.8951, 0.2664, -0.1614, -0.7502, 1.7135, 0.0367, 0.0389, -0.0685, 1.0296];
    internal static readonly double[] D50 = [0.9642, 1.0, 0.8249];

    /// <summary>Row-major 3×3 RGB matrix: RGB→XYZ, Bradford adaptation from the chosen white to D50, XYZ→RGB.</summary>
    public static double[] Matrix(double temperature, double tint)
    {
        var src = Xyz(WhiteXY(temperature, tint));
        var s = Apply(Bradford, src);
        var d = Apply(Bradford, D50);
        double[] diag = [d[0] / s[0], 0, 0, 0, d[1] / s[1], 0, 0, 0, d[2] / s[2]];
        var invBradford = Inv(Bradford);
        var adapt = Mul(invBradford, Mul(diag, Bradford));
        // Normalise against the neutral (5000 K) so the neutral setting is exactly identity.
        var ns = Apply(Bradford, Xyz(WhiteXY(5000, 0)));
        double[] ndiag = [d[0] / ns[0], 0, 0, 0, d[1] / ns[1], 0, 0, 0, d[2] / ns[2]];
        var neutral = Mul(invBradford, Mul(ndiag, Bradford));
        return Mul(Inv(RgbToXyz), Mul(Mul(Inv(neutral), adapt), RgbToXyz));
    }

    /// <summary>
    /// Preview's -[PVImageElement setWhiteBalanceFromPoint:] samples a small neighbourhood (5×5) around the click and picks
    /// the temperature/tint whose white balance makes that colour neutral. Input is linear RGB (the working space the
    /// matrix runs in). The search stays inside the slider ranges (3500...6500 K, tint -150...150).
    /// </summary>
    public static (double Temperature, double Tint) Solve(double r, double g, double b)
    {
        double Error(double t, double n)
        {
            var m = Matrix(t, n);
            double rr = m[0] * r + m[1] * g + m[2] * b;
            double gg = m[3] * r + m[4] * g + m[5] * b;
            double bb = m[6] * r + m[7] * g + m[8] * b;
            double mean = Math.Max((rr + gg + bb) / 3, 1e-6);
            return ((rr - mean) * (rr - mean) + (gg - mean) * (gg - mean) + (bb - mean) * (bb - mean)) / (mean * mean);
        }
        (double T, double N) best = (5000, 0);
        double bestE = Error(5000, 0);
        for (double t = 3500; t <= 6500; t += 100)
        {
            for (double n = -150; n <= 150; n += 10)
            {
                double e = Error(t, n);
                if (e < bestE) { bestE = e; best = (t, n); }
            }
        }
        double st = 100, sn = 10;
        for (int iter = 0; iter < 24; iter++)
        {
            bool moved = false;
            foreach (var (dt, dn) in new[] { (st, 0.0), (-st, 0.0), (0.0, sn), (0.0, -sn) })
            {
                double t = Math.Min(Math.Max(best.T + dt, 3500), 6500), n = Math.Min(Math.Max(best.N + dn, -150), 150);
                double e = Error(t, n);
                if (e < bestE) { bestE = e; best = (t, n); moved = true; }
            }
            if (!moved) { st /= 2; sn /= 2; }
        }
        return best;
    }

    /// <summary>sRGB-encoded 0...1 to linear.</summary>
    public static double Linear(double v) => ColorMath.SrgbToLinear(v);
}
