namespace PreviewCore;

/// <summary>
/// Straight (non-premultiplied) 8-bit RGBA pixels in sRGB, row 0 at the top, stride = Width·4
/// (RGBABuffer in ImageOps.swift; on Windows it is also the image type PreviewCore works on, in place of CGImage).
/// Treat a buffer as immutable once it is shared: every operation in PreviewCore returns a new buffer.
/// </summary>
public sealed class RGBABuffer
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RGBABuffer(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Pixels = new byte[checked(width * height * 4)];
    }

    public RGBABuffer(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != checked(width * height * 4))
            throw new ArgumentException($"Expected {width * height * 4} bytes, got {pixels.Length}.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public SizeD Size => new(Width, Height);
    public RectD Bounds => new(0, 0, Width, Height);

    /// <summary>Byte offset of pixel (x, row) with row 0 at the top.</summary>
    public int Offset(int x, int row) => (row * Width + x) * 4;

    public RGBABuffer Clone() => new(Width, Height, (byte[])Pixels.Clone());

    /// <summary>True when any pixel is not fully opaque.</summary>
    public bool HasTransparency()
    {
        var px = Pixels;
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 255) return true;
        return false;
    }

    public bool PixelsEqual(RGBABuffer other) =>
        other.Width == Width && other.Height == Height && Pixels.AsSpan().SequenceEqual(other.Pixels);

    /// <summary>Solid colour buffer.</summary>
    public static RGBABuffer Filled(int width, int height, RGBAColor color)
    {
        var b = new RGBABuffer(width, height);
        byte r = ColorMath.To8(color.R), g = ColorMath.To8(color.G), bl = ColorMath.To8(color.B), a = ColorMath.To8(color.A);
        var px = b.Pixels;
        for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = bl; px[i + 3] = a; }
        return b;
    }
}

/// <summary>Small numeric helpers shared by the pixel algorithms.</summary>
public static class ColorMath
{
    /// <summary>0...1 to a byte, rounding half away from zero like Core Graphics' colour conversion.</summary>
    public static byte To8(double v)
    {
        if (!(v > 0)) return 0;          // also maps NaN to 0
        if (v >= 1) return 255;
        return (byte)(v * 255 + 0.5);
    }

    /// <summary>Same as <see cref="To8(double)"/> for float values.</summary>
    public static byte To8(float v)
    {
        if (!(v > 0)) return 0;
        if (v >= 1) return 255;
        return (byte)(v * 255f + 0.5f);
    }

    /// <summary>sRGB-encoded 0...1 to linear light (IEC 61966-2-1).</summary>
    public static double SrgbToLinear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    /// <summary>Linear light to sRGB-encoded (IEC 61966-2-1). Negative values are mirrored, like extended sRGB.</summary>
    public static double LinearToSrgb(double v)
    {
        if (v < 0) return -LinearToSrgb(-v);
        return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
    }

    private static readonly float[] s_srgbToLinear8 = BuildSrgbTable();

    private static float[] BuildSrgbTable()
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++) t[i] = (float)SrgbToLinear(i / 255.0);
        return t;
    }

    /// <summary>Lookup for 8-bit sRGB to linear float.</summary>
    public static float SrgbToLinear8(byte v) => s_srgbToLinear8[v];
}
