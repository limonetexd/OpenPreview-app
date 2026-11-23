using System.Runtime.InteropServices;
using PreviewCore;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace OpenPreview.Imaging.Wic;

/// <summary>What a WIC pixel format holds.</summary>
internal readonly record struct PixelInfo(int BitsPerPixel, int Channels, bool Transparency, bool Indexed, string Model)
{
    /// <summary>Bits per sample, as ImageIO's "Depth".</summary>
    public int Depth => Indexed ? BitsPerPixel : Math.Max(1, BitsPerPixel / Math.Max(Channels, 1));
}

/// <summary>Pixel transfer between WIC bitmap sources and <see cref="RGBABuffer"/>, colour management, encoder options.</summary>
internal static unsafe class WicBitmaps
{
    private static readonly HashSet<Guid> s_cmyk =
    [
        PInvoke.GUID_WICPixelFormat32bppCMYK, PInvoke.GUID_WICPixelFormat64bppCMYK,
        PInvoke.GUID_WICPixelFormat40bppCMYKAlpha, PInvoke.GUID_WICPixelFormat80bppCMYKAlpha,
    ];

    private static readonly HashSet<Guid> s_gray =
    [
        PInvoke.GUID_WICPixelFormatBlackWhite, PInvoke.GUID_WICPixelFormat2bppGray, PInvoke.GUID_WICPixelFormat4bppGray,
        PInvoke.GUID_WICPixelFormat8bppGray, PInvoke.GUID_WICPixelFormat16bppGray, PInvoke.GUID_WICPixelFormat16bppGrayFixedPoint,
        PInvoke.GUID_WICPixelFormat16bppGrayHalf, PInvoke.GUID_WICPixelFormat32bppGrayFloat, PInvoke.GUID_WICPixelFormat32bppGrayFixedPoint,
    ];

    public static bool IsCmyk(Guid format) => s_cmyk.Contains(format);

    public static PixelInfo Describe(Guid format)
    {
        string model = s_cmyk.Contains(format) ? "CMYK" : s_gray.Contains(format) ? "Gray" : "RGB";
        try
        {
            IWICComponentInfo* ci;
            WicApi.Factory->CreateComponentInfo(&format, &ci);
            using var info = new ComPtr<IWICComponentInfo>(ci);
            using var pf = info.As<IWICPixelFormatInfo2>();
            if (pf.IsNull) return new(32, 4, true, false, model);
            uint bpp, channels;
            BOOL transparency;
            WICPixelFormatNumericRepresentation rep;
            pf.Ptr->GetBitsPerPixel(&bpp);
            pf.Ptr->GetChannelCount(&channels);
            pf.Ptr->SupportsTransparency(&transparency);
            pf.Ptr->GetNumericRepresentation(&rep);
            return new((int)bpp, (int)channels, transparency, rep == WICPixelFormatNumericRepresentation.WICPixelFormatNumericRepresentationIndexed, model);
        }
        catch (COMException)
        {
            return new(32, 4, true, false, model);
        }
    }

    /// <summary>True when the palette of an indexed source has a (partly) transparent colour.</summary>
    public static bool PaletteHasAlpha(IWICBitmapSource* source)
    {
        try
        {
            IWICPalette* p;
            WicApi.Factory->CreatePalette(&p);
            using var palette = new ComPtr<IWICPalette>(p);
            source->CopyPalette(palette.Ptr);
            BOOL alpha;
            palette.Ptr->HasAlpha(&alpha);
            return alpha;
        }
        catch (COMException)
        {
            return false;
        }
    }

    /// <summary>Converter from <paramref name="source"/> to <paramref name="format"/> (straight alpha).</summary>
    public static ComPtr<IWICFormatConverter> Convert(IWICBitmapSource* source, Guid format, IWICPalette* palette = null,
        WICBitmapDitherType dither = WICBitmapDitherType.WICBitmapDitherTypeNone, double alphaThreshold = 0)
    {
        IWICFormatConverter* c;
        WicApi.Factory->CreateFormatConverter(&c);
        var converter = new ComPtr<IWICFormatConverter>(c);
        converter.Ptr->Initialize(source, &format, dither, palette, alphaThreshold,
            palette == null ? WICBitmapPaletteType.WICBitmapPaletteTypeMedianCut : WICBitmapPaletteType.WICBitmapPaletteTypeCustom);
        return converter;
    }

    /// <summary>Bitmap holding a copy of the buffer (32bpp RGBA, straight alpha).</summary>
    public static ComPtr<IWICBitmap> FromRgba(RGBABuffer image)
    {
        Guid format = PInvoke.GUID_WICPixelFormat32bppRGBA;
        IWICBitmap* b;
        fixed (byte* p = image.Pixels)
            WicApi.Factory->CreateBitmapFromMemory((uint)image.Width, (uint)image.Height, &format, (uint)image.Width * 4, (uint)image.Pixels.Length, p, &b);
        return new ComPtr<IWICBitmap>(b);
    }

    /// <summary>Pixels of a 32-bit-per-pixel source, rows top to bottom.</summary>
    public static void Copy32(IWICBitmapSource* source, int width, int height, byte[] target)
    {
        fixed (byte* p = target) source->CopyPixels(null, (uint)width * 4, (uint)target.Length, p);
    }

    /// <summary>Straight RGBA8 copy of any source, without colour management.</summary>
    public static RGBABuffer ReadRgba(IWICBitmapSource* source)
    {
        uint w, h;
        source->GetSize(&w, &h);
        var buffer = new RGBABuffer((int)w, (int)h);
        using var rgba = Convert(source, PInvoke.GUID_WICPixelFormat32bppRGBA);
        Copy32((IWICBitmapSource*)rgba.Ptr, (int)w, (int)h, buffer.Pixels);
        return buffer;
    }

    // MARK: Colour

    /// <summary>
    /// Embedded ICC profile bytes and/or EXIF colour-space value of a frame. A profile wins when both exist.
    /// </summary>
    public static (byte[]? Icc, uint? ExifSpace) ColorInfo(IWICBitmapFrameDecode* frame)
    {
        uint count = 0;
        try { frame->GetColorContexts(0, null, &count); }
        catch (COMException) { return (null, null); }
        if (count == 0) return (null, null);
        var contexts = new nint[count];
        byte[]? icc = null;
        uint? exif = null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                IWICColorContext* c;
                WicApi.Factory->CreateColorContext(&c);
                contexts[i] = (nint)c;
            }
            fixed (nint* arr = contexts)
                frame->GetColorContexts(count, (IWICColorContext**)arr, &count);
            for (int i = 0; i < count; i++)
            {
                var c = (IWICColorContext*)contexts[i];
                WICColorContextType type;
                c->GetType(&type);
                if (type == WICColorContextType.WICColorContextProfile && icc == null)
                {
                    uint size;
                    c->GetProfileBytes(0, null, &size);
                    if (size == 0) continue;
                    var bytes = new byte[size];
                    fixed (byte* p = bytes) c->GetProfileBytes(size, p, &size);
                    icc = bytes;
                }
                else if (type == WICColorContextType.WICColorContextExifColorSpace && exif == null)
                {
                    uint v;
                    c->GetExifColorSpace(&v);
                    exif = v;
                }
            }
        }
        catch (COMException)
        {
            // Unreadable colour information: treat the image as sRGB.
        }
        finally
        {
            foreach (var c in contexts)
                if (c != 0) ((Windows.Win32.System.Com.IUnknown*)c)->Release();
        }
        return (icc, exif);
    }

    /// <summary>True when pixels need converting to sRGB (a non-sRGB profile, or EXIF colour space Adobe RGB).</summary>
    public static bool NeedsTransform(byte[]? icc, uint? exifSpace)
    {
        if (icc != null)
            return !(PreviewCore.Metadata.Icc.Description(icc) is { } d && d.StartsWith("sRGB", StringComparison.OrdinalIgnoreCase));
        return exifSpace == 2;
    }

    /// <summary>
    /// RGBA8 sRGB pixels of a frame: colour-managed through WIC when the frame has a non-sRGB profile (as
    /// RGBABuffer(image:) does on macOS by drawing into an sRGB context), else converted directly.
    /// </summary>
    public static RGBABuffer ReadSrgb(IWICBitmapSource* source, Guid format, byte[]? icc, uint? exifSpace, bool hasAlpha)
    {
        if (NeedsTransform(icc, exifSpace) && TryTransform(source, format, icc, exifSpace) is { } managed)
        {
            if (hasAlpha)
            {
                // The transform's alpha handling varies by pixel format: take alpha from the unmanaged conversion.
                var plain = ReadRgba(source);
                for (int i = 3; i < managed.Pixels.Length; i += 4) managed.Pixels[i] = plain.Pixels[i];
            }
            return managed;
        }
        return ReadRgba(source);
    }

    private static RGBABuffer? TryTransform(IWICBitmapSource* source, Guid format, byte[]? icc, uint? exifSpace)
    {
        uint w, h;
        source->GetSize(&w, &h);
        try
        {
            IWICColorContext* s;
            WicApi.Factory->CreateColorContext(&s);
            using var src = new ComPtr<IWICColorContext>(s);
            if (icc != null)
            {
                fixed (byte* p = icc) src.Ptr->InitializeFromMemory(p, (uint)icc.Length);
            }
            else
            {
                src.Ptr->InitializeFromExifColorSpace(exifSpace ?? 1);
            }
            IWICColorContext* d;
            WicApi.Factory->CreateColorContext(&d);
            using var dst = new ComPtr<IWICColorContext>(d);
            dst.Ptr->InitializeFromExifColorSpace(1);

            // The transform accepts a limited set of formats: try the frame as it is, then as BGRA.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ComPtr<IWICFormatConverter>? bgraSource = null;
                try
                {
                    var input = source;
                    if (attempt == 1)
                    {
                        if (IsCmyk(format)) break;
                        bgraSource = Convert(source, PInvoke.GUID_WICPixelFormat32bppBGRA);
                        input = (IWICBitmapSource*)bgraSource.Ptr;
                    }
                    IWICColorTransform* t;
                    WicApi.Factory->CreateColorTransformer(&t);
                    using var transform = new ComPtr<IWICColorTransform>(t);
                    Guid bgra = PInvoke.GUID_WICPixelFormat32bppBGRA;
                    transform.Ptr->Initialize(input, src.Ptr, dst.Ptr, &bgra);
                    var buffer = new RGBABuffer((int)w, (int)h);
                    Copy32((IWICBitmapSource*)transform.Ptr, (int)w, (int)h, buffer.Pixels);
                    var px = buffer.Pixels;
                    for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
                    return buffer;
                }
                catch (COMException)
                {
                    // try the next input format
                }
                finally
                {
                    bgraSource?.Dispose();
                }
            }
        }
        catch (COMException)
        {
            // Invalid profile: fall back to the unmanaged pixels.
        }
        return null;
    }

    // MARK: Encoder options (IPropertyBag2)

    public static void WriteOption(IPropertyBag2* bag, string name, VARIANT value)
    {
        if (bag == null) return;
        fixed (char* n = name)
        {
            var option = default(PROPBAG2);
            option.pstrName = new PWSTR(n);
            try { bag->Write(1, &option, &value); }
            catch (COMException) { /* this encoder doesn't have the option */ }
        }
    }

    public static VARIANT Float(float v)
    {
        var x = default(VARIANT);
        x.Anonymous.Anonymous.vt = VARENUM.VT_R4;
        x.Anonymous.Anonymous.Anonymous.fltVal = v;
        return x;
    }

    public static VARIANT Byte(byte v)
    {
        var x = default(VARIANT);
        x.Anonymous.Anonymous.vt = VARENUM.VT_UI1;
        x.Anonymous.Anonymous.Anonymous.bVal = v;
        return x;
    }

    public static VARIANT Bool(bool v)
    {
        var x = default(VARIANT);
        x.Anonymous.Anonymous.vt = VARENUM.VT_BOOL;
        x.Anonymous.Anonymous.Anonymous.boolVal = new VARIANT_BOOL(v);
        return x;
    }
}
