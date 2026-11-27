using System.Globalization;
using PreviewCore;

namespace OpenPreview.Editing;

public enum SizeUnit { Pixels, Percent, Inches, Centimeters, Millimeters, Points }

public enum ResolutionUnit { PixelsPerInch, PixelsPerCentimeter }

/// <summary>
/// Tools › Adjust Size (AdjustSizeSheet in Panels.swift; Preview's PVImageSizer): fit-into presets, width/height in six
/// units, resolution, "Scale proportionally", "Resample image", the resulting size and the alternate size button.
/// The view shows <see cref="WidthText"/> etc. and forwards edits; <see cref="Apply"/> makes the one undo step.
/// </summary>
public sealed class AdjustSizeModel
{
    /// <summary>Fit-into presets (behavior-spec.md); the menu has a separator before 1280 × 720 and "Custom" last.</summary>
    public static IReadOnlyList<SizeD> Presets { get; } =
        [new(320, 240), new(640, 480), new(800, 600), new(1024, 768), new(1280, 1024), new(1280, 720), new(1920, 1080)];

    public const int FirstWidePreset = 5;
    public static IReadOnlyList<string> UnitNames { get; } = ["pixels", "percent", "inches", "cm", "mm", "points"];
    public static IReadOnlyList<string> ResolutionUnitNames { get; } = ["pixels/inch", "pixels/cm"];

    private readonly long _fileSize;
    private SizeUnit _unit;
    private ResolutionUnit _resolutionUnit;
    private bool _resample = true;
    private SizeUnit _alternate = SizeUnit.Pixels;

    public AdjustSizeModel(SizeD originalPixels, double originalDpi, long? fileSize)
    {
        Original = originalPixels;
        WidthPixels = originalPixels.Width;
        HeightPixels = originalPixels.Height;
        Dpi = originalDpi > 0 ? originalDpi : 72;
        // Preview encodes the result to measure it; the macOS port scales the file size (or the RGBA size) instead.
        _fileSize = fileSize ?? (long)(originalPixels.Width * originalPixels.Height * 4);
        UpdateAlternate();
    }

    /// <summary>Number formatting of the fields (decimal separator); parsing accepts both "," and ".".</summary>
    public CultureInfo Culture { get; init; } = CultureInfo.CurrentCulture;

    public SizeD Original { get; }
    public double WidthPixels { get; private set; }
    public double HeightPixels { get; private set; }
    public double Dpi { get; private set; }
    /// <summary>Selected fit-into preset, or -1 for Custom.</summary>
    public int Preset { get; private set; } = -1;
    public bool ScaleProportionally { get; set; } = true;

    public SizeUnit Unit
    {
        get => _unit;
        set
        {
            if (!IsUnitEnabled(value)) return;
            _unit = value;
            UpdateAlternate();
        }
    }

    public ResolutionUnit ResolutionUnit { get => _resolutionUnit; set => _resolutionUnit = value; }

    /// <summary>setResample: without resampling only the print size can change, so pixels and percent are disabled.</summary>
    public bool Resample
    {
        get => _resample;
        set
        {
            _resample = value;
            if (!value)
            {
                WidthPixels = Original.Width;
                HeightPixels = Original.Height;
                if (_unit < SizeUnit.Inches) _unit = SizeUnit.Inches;
            }
            UpdateAlternate();
        }
    }

    public bool IsUnitEnabled(SizeUnit unit) => _resample || unit >= SizeUnit.Inches;

    public SizeD ResultPixels => new(Math.Round(WidthPixels), Math.Round(HeightPixels));
    public string UndoName => _resample ? "Size Change" : "Resolution Change";

    public string WidthText => Format(ToUnit(WidthPixels, Original.Width, _unit));
    public string HeightText => Format(ToUnit(HeightPixels, Original.Height, _unit));
    public string ResolutionText => Format(_resolutionUnit == ResolutionUnit.PixelsPerCentimeter ? Dpi / 2.54 : Dpi);

    /// <summary>updateDataSizesString: "%@ (was %@)".</summary>
    public string ResultText
    {
        get
        {
            var r = ResultPixels;
            long estimate = (long)(_fileSize * (r.Width * r.Height) / Math.Max(Original.Width * Original.Height, 1));
            return $"{ByteSize.Format(estimate, Culture)} (was {ByteSize.Format(_fileSize, Culture)})";
        }
    }

    /// <summary>alternateSizeString: "W × H unit" in a unit other than the fields' one; clicking cycles it.</summary>
    public SizeUnit AlternateUnit => _alternate;

    public string AlternateText =>
        $"{Format(ToUnit(WidthPixels, Original.Width, _alternate))} × {Format(ToUnit(HeightPixels, Original.Height, _alternate))} {UnitNames[(int)_alternate]}";

    public void CycleAlternate()
    {
        _alternate = (SizeUnit)(((int)_alternate + 1) % UnitNames.Count);
        UpdateAlternate();
    }

    private void UpdateAlternate()
    {
        if (_alternate == _unit) _alternate = (SizeUnit)(((int)_unit + 1) % UnitNames.Count);
    }

    /// <summary>updateUsingFitIntoPreset: constrained → fit inside the box, otherwise exactly W × H; resampling turns on.</summary>
    public void ChoosePreset(int index)
    {
        if (index < 0 || index >= Presets.Count) { Preset = -1; return; }
        var box = Presets[index];
        Resample = true;
        if (ScaleProportionally)
        {
            double k = Math.Min(box.Width / Original.Width, box.Height / Original.Height);
            WidthPixels = Original.Width * k;
            HeightPixels = Original.Height * k;
        }
        else
        {
            WidthPixels = box.Width;
            HeightPixels = box.Height;
        }
        Preset = index;
    }

    public void SetWidth(double value) => Edit(value, width: true);
    public void SetHeight(double value) => Edit(value, width: false);

    /// <summary>Parses a field ("," or "." as decimal separator); false when the text is not a positive number.</summary>
    public bool TryParse(string text, out double value) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0 && double.IsFinite(value);

    private void Edit(double value, bool width)
    {
        if (!(value > 0) || !double.IsFinite(value)) return;
        double ratio = Original.Height / Original.Width;
        if (!_resample)
        {
            // The new print size changes the resolution; the pixels stay.
            double px = width ? Original.Width : Original.Height;
            double inches = FromUnit(value, px, _unit) / Dpi;
            if (inches > 0) Dpi = px / inches;
        }
        else if (width)
        {
            WidthPixels = FromUnit(value, Original.Width, _unit);
            if (ScaleProportionally) HeightPixels = WidthPixels * ratio;
        }
        else
        {
            HeightPixels = FromUnit(value, Original.Height, _unit);
            if (ScaleProportionally) WidthPixels = HeightPixels / ratio;
        }
        Preset = -1;
    }

    public void SetResolution(double value)
    {
        if (!(value > 0) || !double.IsFinite(value)) return;
        double newDpi = _resolutionUnit == ResolutionUnit.PixelsPerCentimeter ? value * 2.54 : value;
        if (_resample)
        {
            // Keep the print size, change the pixel count.
            WidthPixels = WidthPixels / Dpi * newDpi;
            HeightPixels = HeightPixels / Dpi * newDpi;
        }
        Dpi = newDpi;
        Preset = -1;
    }

    public bool Apply(ImageDocument document)
    {
        var size = ResultPixels;
        if (size.Width < 1 || size.Height < 1) return false;
        bool resample = _resample;
        double dpi = Dpi;
        return document.Edit(UndoName, f => f.Resize(size, dpi, resample));
    }

    private double ToUnit(double px, double originalPx, SizeUnit unit) => unit switch
    {
        SizeUnit.Percent => px / originalPx * 100,
        SizeUnit.Inches => px / Dpi,
        SizeUnit.Centimeters => px / Dpi * 2.54,
        SizeUnit.Millimeters => px / Dpi * 25.4,
        SizeUnit.Points => px / Dpi * 72,
        _ => px,
    };

    private double FromUnit(double v, double originalPx, SizeUnit unit) => unit switch
    {
        SizeUnit.Percent => v / 100 * originalPx,
        SizeUnit.Inches => v * Dpi,
        SizeUnit.Centimeters => v / 2.54 * Dpi,
        SizeUnit.Millimeters => v / 25.4 * Dpi,
        SizeUnit.Points => v / 72 * Dpi,
        _ => v,
    };

    /// <summary>Whole numbers without decimals, otherwise two decimals (as the macOS sheet).</summary>
    private string Format(double v)
    {
        double rounded = Math.Round(v, 2, MidpointRounding.AwayFromZero);
        return rounded == Math.Round(rounded) ? ((long)Math.Round(rounded)).ToString(Culture) : rounded.ToString("0.00", Culture);
    }
}

/// <summary>File sizes as Windows shows them (StrFormatByteSize): 1024-based units, three significant digits, truncated.</summary>
public static class ByteSize
{
    public static string Format(long bytes, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (bytes < 1024) return $"{bytes.ToString(culture)} bytes";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double v = bytes / 1024.0;
        int u = 0;
        while (v >= 1000 && u < units.Length - 1) { v /= 1024; u++; }
        int decimals = v < 10 ? 2 : v < 100 ? 1 : 0;
        double scale = Math.Pow(10, decimals);
        double truncated = Math.Floor(v * scale + 1e-9) / scale;
        return $"{truncated.ToString("F" + decimals, culture)} {units[u]}";
    }
}
