using PreviewCore.Drawing;

namespace PreviewCore;

/// <summary>
/// One page of an image document (PVImageElement): pixels, colour settings, markup and metadata (port of ImageFrame.swift).
/// The Swift type is a value type; here use <see cref="Clone"/> for undo snapshots (pixels are shared, never mutated).
/// Not ported yet: Assign Profile (needs colour-managed buffers, M2/M4) and Remove Background (no Vision on Windows,
/// decision in M3).
/// </summary>
public sealed class ImageFrame
{
    public RGBABuffer Base { get; set; }
    public ColorAdjustments Adjustments { get; set; } = ColorAdjustments.Neutral;
    public List<MarkupShape> Markup { get; set; } = [];
    public ImageProperties Properties { get; set; }

    public ImageFrame(RGBABuffer baseImage, ImageProperties? properties = null)
    {
        Base = baseImage;
        Properties = properties ?? new ImageProperties();
    }

    public ImageFrame(DecodedFrame decoded) : this(decoded.Image, decoded.Properties) { }

    public SizeD PixelSize => new(Base.Width, Base.Height);
    public RectD Bounds => new(0, 0, Base.Width, Base.Height);
    public double Dpi => ImageCodec.Dpi(Properties);
    public bool HasEdits => !Adjustments.IsNeutral || Markup.Count > 0;

    public ImageFrame Clone() => new(Base, Properties.Clone()) { Adjustments = Adjustments, Markup = [.. Markup] };

    /// <summary>Pixels with colour adjustments applied (no markup).</summary>
    public RGBABuffer Adjusted() => Adjustments.Apply(Base);

    /// <summary>Final pixels as written to disk: adjustments plus flattened markup.</summary>
    public RGBABuffer Rendered(IImageCodec? codec = null, ITextRasterizer? text = null) =>
        MarkupRenderer.Flatten(Markup, Adjusted(), codec, text);

    public DecodedFrame DecodedForExport(IImageCodec? codec = null, ITextRasterizer? text = null) =>
        new(Rendered(codec, text), Properties);

    // MARK: Geometry

    private void ReplaceBase(RGBABuffer image, AffineTransform transform)
    {
        Base = image;
        Markup = Markup.Select(s => s.Applying(transform)).ToList();
        Properties = Properties.Clone();
        Properties[ImageProperties.PixelWidth] = image.Width;
        Properties[ImageProperties.PixelHeight] = image.Height;
    }

    public bool Rotate(bool clockwise)
    {
        var (img, t) = ImageOps.Rotate(Base, clockwise);
        ReplaceBase(img, t);
        return true;
    }

    public bool Flip(bool horizontal)
    {
        var (img, t) = ImageOps.Flip(Base, horizontal);
        ReplaceBase(img, t);
        return true;
    }

    public bool Crop(ImageSelection selection)
    {
        if (ImageOps.Crop(Base, selection) is not { } result) return false;
        ReplaceBase(result.Image, result.Transform);
        var visible = Bounds;
        Markup.RemoveAll(s => !s.Frame.Intersects(visible));
        return true;
    }

    /// <summary>Adjust Size. Without resampling only the resolution changes, keeping the pixel count.</summary>
    public bool Resize(SizeD newPixels, double newDpi, bool resample)
    {
        if (resample && newPixels != PixelSize)
        {
            var (img, t) = ImageOps.Resize(Base, newPixels);
            ReplaceBase(img, t);
        }
        Properties = ImageCodec.SettingDpi(newDpi, Properties);
        return true;
    }

    /// <summary>
    /// Assign Profile: the pixel values are reinterpreted in <paramref name="profile"/> (converted into the sRGB buffer,
    /// see <see cref="ColorProfiles"/>). False when the profile does not apply (a grey space on a colour image).
    /// </summary>
    public bool Assign(ColorProfile profile)
    {
        if (ColorProfiles.Reinterpret(Base, profile) is not { } img) return false;
        Base = img;
        Properties[ImageProperties.ProfileName] = profile.Name;
        return true;
    }

    public bool Clear(ImageSelection selection, bool inverted)
    {
        if (ImageOps.Clear(Base, selection, inverted) is not { } img) return false;
        Base = img;
        return true;
    }
}
