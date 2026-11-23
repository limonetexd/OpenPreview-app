namespace PreviewCore.Drawing;

/// <summary>Separable image resampling on premultiplied float values (edges clamped).</summary>
public static class Resampler
{
    /// <summary>Lanczos-3, widened by the reduction factor when downsampling (high quality, used by Adjust Size).</summary>
    public static RGBABuffer Lanczos3(RGBABuffer src, int width, int height) =>
        Resample(src, width, height, BuildKernel(src.Width, width, Lanczos, 3), BuildKernel(src.Height, height, Lanczos, 3));

    /// <summary>Area-weighted box filter (exact pixel overlap), for downsampling without ringing.</summary>
    public static RGBABuffer AreaAverage(RGBABuffer src, int width, int height) =>
        Resample(src, width, height, BuildBoxKernel(src.Width, width), BuildBoxKernel(src.Height, height));

    private static double Lanczos(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-12) return 1;
        if (x >= 3) return 0;
        double px = Math.PI * x;
        return 3 * Math.Sin(px) * Math.Sin(px / 3) / (px * px);
    }

    /// <summary>Taps per destination index: source indices (clamped) and normalised weights.</summary>
    private sealed class Kernel(int[] start, int[] count, int[] index, float[] weight)
    {
        public int[] Start = start, Count = count, Index = index;
        public float[] Weight = weight;
    }

    private static Kernel BuildKernel(int srcSize, int dstSize, Func<double, double> f, double support)
    {
        double scale = (double)dstSize / srcSize;
        double filterScale = scale < 1 ? 1 / scale : 1;
        double radius = support * filterScale;
        var start = new int[dstSize];
        var count = new int[dstSize];
        var index = new List<int>();
        var weight = new List<float>();
        for (int i = 0; i < dstSize; i++)
        {
            double centre = (i + 0.5) / scale - 0.5;
            int j0 = (int)Math.Ceiling(centre - radius), j1 = (int)Math.Floor(centre + radius);
            double sum = 0;
            int first = index.Count;
            for (int j = j0; j <= j1; j++)
            {
                double wgt = f((j - centre) / filterScale);
                if (wgt == 0) continue;
                index.Add(Math.Clamp(j, 0, srcSize - 1));
                weight.Add((float)wgt);
                sum += wgt;
            }
            if (index.Count == first)
            {
                index.Add(Math.Clamp((int)Math.Round(centre), 0, srcSize - 1));
                weight.Add(1);
                sum = 1;
            }
            for (int k = first; k < index.Count; k++) weight[k] = (float)(weight[k] / sum);
            start[i] = first;
            count[i] = index.Count - first;
        }
        return new Kernel(start, count, index.ToArray(), weight.ToArray());
    }

    private static Kernel BuildBoxKernel(int srcSize, int dstSize)
    {
        double step = (double)srcSize / dstSize;
        var start = new int[dstSize];
        var count = new int[dstSize];
        var index = new List<int>();
        var weight = new List<float>();
        for (int i = 0; i < dstSize; i++)
        {
            double a = i * step, b = (i + 1) * step;
            int first = index.Count;
            for (int j = (int)Math.Floor(a); j < Math.Ceiling(b) && j < srcSize; j++)
            {
                double overlap = Math.Min(b, j + 1) - Math.Max(a, j);
                if (overlap <= 0) continue;
                index.Add(j);
                weight.Add((float)(overlap / step));
            }
            start[i] = first;
            count[i] = index.Count - first;
        }
        return new Kernel(start, count, index.ToArray(), weight.ToArray());
    }

    private static RGBABuffer Resample(RGBABuffer src, int dw, int dh, Kernel kx, Kernel ky)
    {
        int sw = src.Width, sh = src.Height;
        var sp = src.Pixels;
        var pm = new float[sw * sh * 4];
        for (int i = 0; i < pm.Length; i += 4)
        {
            float a = sp[i + 3] / 255f;
            pm[i] = sp[i] / 255f * a;
            pm[i + 1] = sp[i + 1] / 255f * a;
            pm[i + 2] = sp[i + 2] / 255f * a;
            pm[i + 3] = a;
        }
        // Horizontal pass: sw x sh -> dw x sh.
        var tmp = new float[dw * sh * 4];
        Parallel.For(0, sh, row =>
        {
            int srow = row * sw * 4, trow = row * dw * 4;
            for (int x = 0; x < dw; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                int s0 = kx.Start[x], n = kx.Count[x];
                for (int k = 0; k < n; k++)
                {
                    int o = srow + kx.Index[s0 + k] * 4;
                    float wgt = kx.Weight[s0 + k];
                    r += pm[o] * wgt; g += pm[o + 1] * wgt; b += pm[o + 2] * wgt; a += pm[o + 3] * wgt;
                }
                int t = trow + x * 4;
                tmp[t] = r; tmp[t + 1] = g; tmp[t + 2] = b; tmp[t + 3] = a;
            }
        });
        // Vertical pass: dw x sh -> dw x dh, then un-premultiply.
        var dst = new RGBABuffer(dw, dh);
        var dp = dst.Pixels;
        Parallel.For(0, dh, row =>
        {
            int s0 = ky.Start[row], n = ky.Count[row];
            for (int x = 0; x < dw; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int k = 0; k < n; k++)
                {
                    int o = (ky.Index[s0 + k] * dw + x) * 4;
                    float wgt = ky.Weight[s0 + k];
                    r += tmp[o] * wgt; g += tmp[o + 1] * wgt; b += tmp[o + 2] * wgt; a += tmp[o + 3] * wgt;
                }
                int d = (row * dw + x) * 4;
                a = Math.Clamp(a, 0f, 1f);
                if (a <= 0) { dp[d] = dp[d + 1] = dp[d + 2] = dp[d + 3] = 0; continue; }
                dp[d] = ColorMath.To8(Math.Clamp(r, 0f, a) / a);
                dp[d + 1] = ColorMath.To8(Math.Clamp(g, 0f, a) / a);
                dp[d + 2] = ColorMath.To8(Math.Clamp(b, 0f, a) / a);
                dp[d + 3] = ColorMath.To8(a);
            }
        });
        return dst;
    }
}
