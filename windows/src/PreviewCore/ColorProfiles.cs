namespace PreviewCore;

/// <summary>A colour space offered by Tools › Assign Profile (CGColorSpace.assignableProfiles in the macOS port).</summary>
public sealed class ColorProfile
{
    internal ColorProfile(string name, Func<double, double> decode, (double X, double Y)[]? primaries, (double X, double Y) white, bool gray = false)
    {
        Name = name;
        Decode = decode;
        Primaries = primaries;
        White = white;
        IsGray = gray;
    }

    public string Name { get; }
    /// <summary>Encoded value 0...1 to linear light.</summary>
    internal Func<double, double> Decode { get; }
    /// <summary>xy of red, green, blue; null for grey spaces.</summary>
    internal (double X, double Y)[]? Primaries { get; }
    internal (double X, double Y) White { get; }
    internal bool IsGray { get; }
}

/// <summary>
/// Assign Profile reinterprets the pixel values in another colour space without converting them (Core Graphics
/// <c>copy(colorSpace:)</c> in the macOS port). Pixels here are always sRGB (<see cref="RGBABuffer"/>), so the values
/// are read as the chosen space and converted into sRGB: what a colour-managed viewer shows for the assigned file.
/// Colours outside sRGB are clipped (relative colorimetric). Primaries and transfer functions are the published ones of
/// each standard; how ColorSync renders them was not observed (inferred).
/// </summary>
public static class ColorProfiles
{
    private static readonly (double, double) D65 = (0.3127, 0.3290), D50 = (0.3457, 0.3585);
    private static readonly (double, double)[] SrgbPrimaries = [(0.64, 0.33), (0.30, 0.60), (0.15, 0.06)];

    public static IReadOnlyList<ColorProfile> Assignable { get; } =
    [
        new("sRGB IEC61966-2.1", ColorMath.SrgbToLinear, SrgbPrimaries, D65),
        new("Display P3", ColorMath.SrgbToLinear, [(0.680, 0.320), (0.265, 0.690), (0.150, 0.060)], D65),
        new("Adobe RGB (1998)", v => Math.Pow(v, 563 / 256.0), [(0.64, 0.33), (0.21, 0.71), (0.15, 0.06)], D65),
        // The macOS port assigns kCGColorSpaceGenericRGBLinear under this name: Apple's generic primaries, linear values.
        new("Generic RGB", v => v, [(0.63, 0.34), (0.295, 0.605), (0.155, 0.077)], D65),
        // ROMM RGB (ISO 22028-2): linear segment below 1/512, else gamma 1.8; D50 white.
        new("ROMM RGB", v => v < 16 / 512.0 ? v / 16 : Math.Pow(v, 1.8), [(0.7347, 0.2653), (0.1596, 0.8404), (0.0366, 0.0001)], D50),
        new("Rec. ITU-R BT.709", v => Bt709(v, 1.099, 0.018), SrgbPrimaries, D65),
        new("Rec. ITU-R BT.2020", v => Bt709(v, 1.09929682680944, 0.018053968510807), [(0.708, 0.292), (0.170, 0.797), (0.131, 0.046)], D65),
        new("Generic Gray Gamma 2.2", v => Math.Pow(v, 2.2), null, D65, gray: true),
    ];

    /// <summary>Inverse of the BT.709/BT.2020 camera curve V = α·L^0.45 − (α − 1), V = 4.5·L below β.</summary>
    private static double Bt709(double v, double alpha, double beta) =>
        v < 4.5 * beta ? v / 4.5 : Math.Pow((v + alpha - 1) / alpha, 1 / 0.45);

    /// <summary>The image with its values read as <paramref name="profile"/>, in sRGB; null when it does not apply.</summary>
    public static RGBABuffer? Reinterpret(RGBABuffer image, ColorProfile profile)
    {
        var src = image.Pixels;
        var result = new RGBABuffer(image.Width, image.Height);
        var dst = result.Pixels;
        if (ReferenceEquals(profile, Assignable[0]))
        {
            src.CopyTo(dst, 0);
            return result;
        }
        var decode = new double[256];
        for (int i = 0; i < 256; i++) decode[i] = profile.Decode(i / 255.0);
        var encode = EncodeTable;

        if (profile.IsGray)
        {
            // A grey colour space has one component; Core Graphics refuses it for colour images.
            for (int i = 0; i < src.Length; i += 4)
                if (src[i] != src[i + 1] || src[i + 1] != src[i + 2]) return null;
            for (int i = 0; i < src.Length; i += 4)
            {
                byte v = encode[Index(decode[src[i]])];
                dst[i] = dst[i + 1] = dst[i + 2] = v;
                dst[i + 3] = src[i + 3];
            }
            return result;
        }

        var m = ToSrgb(profile);
        for (int i = 0; i < src.Length; i += 4)
        {
            double r = decode[src[i]], g = decode[src[i + 1]], b = decode[src[i + 2]];
            dst[i] = encode[Index(m[0] * r + m[1] * g + m[2] * b)];
            dst[i + 1] = encode[Index(m[3] * r + m[4] * g + m[5] * b)];
            dst[i + 2] = encode[Index(m[6] * r + m[7] * g + m[8] * b)];
            dst[i + 3] = src[i + 3];
        }
        return result;
    }

    private const int EncodeSteps = 65535;

    /// <summary>Linear 0...1 in 1/65535 steps to sRGB-encoded 8-bit values.</summary>
    private static readonly byte[] EncodeTable = BuildEncodeTable();

    private static byte[] BuildEncodeTable()
    {
        var t = new byte[EncodeSteps + 1];
        for (int i = 0; i <= EncodeSteps; i++) t[i] = ColorMath.To8(ColorMath.LinearToSrgb(i / (double)EncodeSteps));
        return t;
    }

    private static int Index(double linear) => linear <= 0 ? 0 : linear >= 1 ? EncodeSteps : (int)(linear * EncodeSteps + 0.5);

    /// <summary>Row-major 3×3: linear RGB of <paramref name="p"/> → XYZ → (Bradford to D65 when needed) → linear sRGB.</summary>
    internal static double[] ToSrgb(ColorProfile p)
    {
        var toXyz = RgbToXyz(p.Primaries!, p.White);
        var srgb = RgbToXyz(SrgbPrimaries, D65);
        if (p.White != D65)
        {
            var b = WhiteBalance.Bradford;
            var s = WhiteBalance.Apply(b, WhiteBalance.Xyz(p.White));
            var d = WhiteBalance.Apply(b, WhiteBalance.Xyz(D65));
            double[] diag = [d[0] / s[0], 0, 0, 0, d[1] / s[1], 0, 0, 0, d[2] / s[2]];
            toXyz = WhiteBalance.Mul(WhiteBalance.Mul(WhiteBalance.Inv(b), WhiteBalance.Mul(diag, b)), toXyz);
        }
        return WhiteBalance.Mul(WhiteBalance.Inv(srgb), toXyz);
    }

    private static double[] RgbToXyz((double X, double Y)[] primaries, (double X, double Y) white)
    {
        var cols = primaries.Select(WhiteBalance.Xyz).ToArray();
        var p = new double[9];
        for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) p[row * 3 + col] = cols[col][row];
        var s = WhiteBalance.Apply(WhiteBalance.Inv(p), WhiteBalance.Xyz(white));
        var m = new double[9];
        for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) m[row * 3 + col] = p[row * 3 + col] * s[col];
        return m;
    }
}
