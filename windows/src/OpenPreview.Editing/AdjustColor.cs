using PreviewCore;
using PreviewCore.Drawing;

namespace OpenPreview.Editing;

/// <summary>One slider of the Adjust Color panel: label, undo name, range and the mapping between model and slider.</summary>
public sealed record AdjustColorRow(string Label, string UndoName, double Minimum, double Maximum,
    Func<ColorAdjustments, double> Get, Func<ColorAdjustments, double, ColorAdjustments> Set);

/// <summary>
/// Tools › Adjust Color (AdjustColorController in AdjustColor.swift; Preview's PVAdjustColor). Slider ranges and
/// transformers follow PVAdjustColor.nib (behavior-spec.md); the levels knobs of the histogram are display-referred.
/// </summary>
public static class AdjustColorModel
{
    public const string LevelsUndoName = "Levels Change";

    public static IReadOnlyList<AdjustColorRow> Rows { get; } =
    [
        new("Exposure:", "Exposure Change", -2, 2, a => a.Exposure, (a, v) => a with { Exposure = v }),
        new("Contrast:", "Contrast Change", -1, 1, a => RangeTransformer.Contrast.ToUI(a.Contrast), (a, v) => a with { Contrast = RangeTransformer.Contrast.ToModel(v) }),
        // Preview's highlights slider runs -1...-0.3 and is negated into inputHighlightAmount 1...0.3.
        new("Highlights:", "Highlights Change", -1, -0.3, a => -a.Highlights, (a, v) => a with { Highlights = -v }),
        new("Shadows:", "Shadows Change", 0, 1, a => a.Shadows, (a, v) => a with { Shadows = v }),
        new("Saturation:", "Saturation Change", 0, 2, a => a.Saturation, (a, v) => a with { Saturation = v }),
        new("Temperature:", "Temperature Change", 3500, 6500, a => a.Temperature, (a, v) => a with { Temperature = v }),
        new("Tint:", "Tint Change", -150, 150, a => a.Tint, (a, v) => a with { Tint = v }),
        new("Sepia:", "Sepia Change", 0, 1, a => a.Sepia, (a, v) => a with { Sepia = v }),
        new("Sharpness:", "Sharpness Change", -1, 1, a => RangeTransformer.SmoothScalar.ToUI(a.Sharpness), (a, v) => a with { Sharpness = RangeTransformer.SmoothScalar.ToModel(v) }),
    ];

    /// <summary>
    /// PVAdjustColor's _inputLevelsTransformer is a PVExponentiationTransformer(2.2): threshold = knob^2.2 (the
    /// thresholds are linear light, the knobs display-referred).
    /// </summary>
    public static double Threshold(double knob) => Math.Pow(Math.Clamp(knob, 0, 1), 2.2);

    public static double Knob(double threshold) => Math.Pow(Math.Clamp(threshold, 0, 1), 1 / 2.2);

    /// <summary>Knob positions 0...1: black point, midtone (relative position between them, 0.5 = neutral), white point.</summary>
    public static ColorAdjustments WithLevels(ColorAdjustments a, double low, double mid, double high) =>
        a with { LevelsLow = Threshold(low), LevelsHigh = Threshold(high), Gamma = RangeTransformer.Gamma.ToModel(mid) };

    public static (double Low, double Mid, double High) Levels(ColorAdjustments a) =>
        (Knob(a.LevelsLow), RangeTransformer.Gamma.ToUI(a.Gamma), Knob(a.LevelsHigh));

    /// <summary>
    /// HistogramLevelsView.computeHistogram: 256 bins per channel over visible pixels, scaled by the peak of all
    /// channels and square-rooted. Index 0 red, 1 green, 2 blue.
    /// </summary>
    public static double[][] Histogram(RGBABuffer image)
    {
        var counts = new long[3][];
        for (int c = 0; c < 3; c++) counts[c] = new long[256];
        var px = image.Pixels;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) continue;
            counts[0][px[i]]++;
            counts[1][px[i + 1]]++;
            counts[2][px[i + 2]]++;
        }
        double peak = Math.Max(1, counts.Max(c => c.Max()));
        return counts.Select(c => c.Select(n => Math.Sqrt(n / peak)).ToArray()).ToArray();
    }

    /// <summary>syncControls: the histogram shows the adjusted image at 256 pixels wide.</summary>
    public static RGBABuffer HistogramSource(ImageFrame frame, RGBABuffer? reducedBase = null) =>
        frame.Adjustments.Apply(reducedBase ?? HistogramBase(frame.Base));

    /// <summary>The base image at 256 pixels wide (callers may keep it while the base stays the same).</summary>
    public static RGBABuffer HistogramBase(RGBABuffer b)
    {
        int w = Math.Min(256, b.Width), h = Math.Max(1, (int)Math.Round(w * (double)b.Height / Math.Max(b.Width, 1)));
        return w == b.Width && h == b.Height ? b : Resampler.AreaAverage(b, w, h);
    }

    /// <param name="reducedBase">The frame's base already reduced (<see cref="HistogramBase"/>), to skip reducing it again.</param>
    public static bool AutoLevels(ImageDocument document, RGBABuffer? reducedBase = null)
    {
        if (document.CurrentFrame is not { } f) return false;
        var (lo, hi) = ColorAdjustments.AutoLevels(reducedBase ?? f.Base);   // bin / 255 = knob position
        return document.Edit("Auto Levels Change", fr =>
        {
            fr.Adjustments = fr.Adjustments with { LevelsLow = Threshold(lo), LevelsHigh = Threshold(hi) };
            return true;
        });
    }

    public static bool ResetAll(ImageDocument document) => document.Edit("Reset All", fr =>
    {
        if (fr.Adjustments.IsNeutral) return false;
        fr.Adjustments = ColorAdjustments.Neutral;
        return true;
    });

    /// <summary>
    /// White point dropper (setWhiteBalance(from:) in the macOS port, -[PVImageElement setWhiteBalanceFromPoint:]): the
    /// 5×5 average around the clicked image point (origin bottom-left), with temperature and tint neutral, becomes
    /// neutral. False when no visible pixel is there.
    /// </summary>
    public static bool SetWhitePoint(ImageDocument document, PointD point)
    {
        if (document.CurrentFrame is not { } f) return false;
        var neutral = f.Adjustments with { Temperature = 5000, Tint = 0 };
        var img = neutral.Apply(f.Base);
        int cx = (int)Math.Floor(point.X), cy = img.Height - 1 - (int)Math.Floor(point.Y);
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = Math.Max(0, cy - 2); y <= Math.Min(img.Height - 1, cy + 2); y++)
        {
            for (int x = Math.Max(0, cx - 2); x <= Math.Min(img.Width - 1, cx + 2); x++)
            {
                int o = img.Offset(x, y);
                if (img.Pixels[o + 3] == 0) continue;
                r += ColorMath.SrgbToLinear(img.Pixels[o] / 255.0);
                g += ColorMath.SrgbToLinear(img.Pixels[o + 1] / 255.0);
                b += ColorMath.SrgbToLinear(img.Pixels[o + 2] / 255.0);
                n++;
            }
        }
        if (n == 0) return false;
        var (t, tint) = WhiteBalance.Solve(r / n, g / n, b / n);
        return document.Edit("White Balance Change", fr =>
        {
            fr.Adjustments = fr.Adjustments with { Temperature = t, Tint = tint };
            return true;
        });
    }
}

/// <summary>
/// A slider or knob drag: live updates without undo, then one undo step named after the control when the drag ends
/// (sliderMoved/levelsChanged with dragStart in AdjustColor.swift).
/// </summary>
public sealed class AdjustmentSession
{
    private ColorAdjustments? _start;

    public bool IsDragging => _start is not null;

    public void Change(ImageDocument document, Func<ColorAdjustments, ColorAdjustments> change, string undoName, bool done)
    {
        if (document.CurrentFrame is not { } f)
        {
            _start = null;
            return;
        }
        _start ??= f.Adjustments;
        var next = change(f.Adjustments);
        if (next != f.Adjustments) document.SetAdjustmentsLive(next);
        if (!done) return;
        document.CommitAdjustments(_start, undoName);
        _start = null;
    }
}
