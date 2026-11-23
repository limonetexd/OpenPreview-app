using System.Runtime.InteropServices;
using System.Text;
using OpenPreview.Imaging.Wic;
using PreviewCore;
using PreviewCore.Metadata;
using Windows.Win32;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com.StructuredStorage;

namespace OpenPreview.Imaging;

/// <summary>Encoding (ImageCodec.encode in ImageCodec.swift): WIC writes the pixels, metadata is added to the bytes.</summary>
internal static unsafe class WicEncoder
{
    public static byte[] Encode(IReadOnlyList<DecodedFrame> frames, string uti, double? quality, ImageProperties? container)
    {
        if (frames.Count == 0) throw new PreviewException(PreviewErrorKind.Unwritable, "Nothing to save.");
        if (Formats.ContainerFor(uti) is not { } format) throw new PreviewException(PreviewErrorKind.Unwritable, "This format can't be written.");
        var fmt = Formats.Export(uti);
        bool multi = fmt?.SupportsMultipleFrames ?? false;
        IReadOnlyList<DecodedFrame> list = multi ? frames : [frames[0]];
        bool flatten = !(fmt?.SupportsAlpha ?? true);
        double? q = quality is double v && (fmt?.SupportsQuality ?? false) ? v : null;
        var prepared = list.Select(f => new DecodedFrame(flatten ? ImageOps.Flattened(f.Image, RGBAColor.White) : f.Image, f.Properties)).ToList();
        byte[] pixels = EncodePixels(prepared, format, q, multi ? container : null);
        return AddMetadata(pixels, uti, prepared);
    }

    /// <summary>
    /// WIC encode without the metadata pass (also used to probe which encoders really work). WIC failures become
    /// <see cref="PreviewException"/>s with the messages of ImageCodec.swift.
    /// </summary>
    public static byte[] EncodePixels(IReadOnlyList<DecodedFrame> frames, Guid format, double? quality, ImageProperties? container)
    {
        using var stream = WicApi.EmptyStream();
        ComPtr<IWICBitmapEncoder> encoder;
        try
        {
            encoder = new ComPtr<IWICBitmapEncoder>(WicApi.Factory->CreateEncoder(&format, null));
        }
        catch (COMException e)
        {
            throw new PreviewException(PreviewErrorKind.Unwritable, "This format can't be written.", e);
        }
        using (encoder)
        {
            try
            {
                encoder.Ptr->Initialize(stream.Ptr, WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache);
                bool gif = format == PInvoke.GUID_ContainerFormatGif;
                if (gif) GifContainer(encoder.Ptr, frames, container);
                foreach (var f in frames) WriteFrame(encoder.Ptr, f, format, quality, gif, frames.Count > 1);
                encoder.Ptr->Commit();
            }
            catch (COMException e)
            {
                throw new PreviewException(PreviewErrorKind.Unwritable, "The image couldn't be saved in this format.", e);
            }
            return WicApi.ReadAll(stream.Ptr);
        }
    }

    private static void WriteFrame(IWICBitmapEncoder* encoder, DecodedFrame f, Guid format, double? quality, bool gif, bool animated)
    {
        IWICBitmapFrameEncode* fe;
        IPropertyBag2* bag;
        encoder->CreateNewFrame(&fe, &bag);
        using var frame = new ComPtr<IWICBitmapFrameEncode>(fe);
        using var options = new ComPtr<IPropertyBag2>(bag);
        var img = f.Image;
        bool alpha = img.HasTransparency();
        if (quality is double q) WicBitmaps.WriteOption(bag, "ImageQuality", WicBitmaps.Float((float)Math.Clamp(q, 0, 1)));
        if (format == PInvoke.GUID_ContainerFormatTiff) WicBitmaps.WriteOption(bag, "TiffCompressionMethod", WicBitmaps.Byte((byte)TiffCompression(f.Properties)));
        if (format == PInvoke.GUID_ContainerFormatBmp && alpha) WicBitmaps.WriteOption(bag, "EnableV5Header32bppBGRA", WicBitmaps.Bool(true));
        frame.Ptr->Initialize(bag);
        frame.Ptr->SetSize((uint)img.Width, (uint)img.Height);
        double dpi = ImageCodec.Dpi(f.Properties);
        frame.Ptr->SetResolution(dpi, dpi);
        if (format == PInvoke.GUID_ContainerFormatHeif && HasExif(f.Properties)) WriteExifQueries(frame.Ptr, f);
        using var bitmap = WicBitmaps.FromRgba(img);
        var source = (IWICBitmapSource*)bitmap.Ptr;
        if (gif)
        {
            GifFrame(frame.Ptr, source, alpha, f.Properties, animated);
        }
        else
        {
            // Opaque images are written without an alpha channel (pixel values are identical either way).
            Guid pf = alpha ? PInvoke.GUID_WICPixelFormat32bppBGRA : PInvoke.GUID_WICPixelFormat24bppBGR;
            frame.Ptr->SetPixelFormat(&pf);
            using var converted = WicBitmaps.Convert(source, pf);
            frame.Ptr->WriteSource((IWICBitmapSource*)converted.Ptr, null);
        }
        frame.Ptr->Commit();
    }

    /// <summary>
    /// TIFF compression from {TIFF} Compression (ImageIO honours it when writing); uncompressed when absent
    /// (inferred ImageIO default).
    /// </summary>
    private static WICTiffCompressionOption TiffCompression(ImageProperties props) =>
        props.Nested(ImageProperties.TiffDictionary)?.GetValueOrDefault("Compression") switch
        {
            5 => WICTiffCompressionOption.WICTiffCompressionLZW,
            32773 => WICTiffCompressionOption.WICTiffCompressionRLE,
            8 or 32946 => WICTiffCompressionOption.WICTiffCompressionZIP,
            _ => WICTiffCompressionOption.WICTiffCompressionNone,
        };

    /// <summary>
    /// EXIF for formats whose bytes this code doesn't rewrite (HEIF): every entry of the built directories is set
    /// through the frame's metadata query writer ("/ifd/...", "/ifd/exif/...", "/ifd/gps/..."). Returns how many were
    /// accepted.
    /// </summary>
    internal static int WriteExifQueries(IWICBitmapFrameEncode* frame, DecodedFrame f)
    {
        IWICMetadataQueryWriter* w;
        try { frame->GetMetadataQueryWriter(&w); }
        catch (COMException) { return 0; }
        using var writer = new ComPtr<IWICMetadataQueryWriter>(w);
        var ifd0 = ExifDictionary.Build(f.Properties, f.Image.Width, f.Image.Height, ImageCodec.Dpi(f.Properties));
        int written = 0;
        void Put(string prefix, TiffIfd ifd)
        {
            foreach (var e in ifd.Entries)
                if (PropVariants.FromTiffEntry(e, false) is { } v && PropVariants.Set(writer.Ptr, $"{prefix}/{{ushort={e.Tag}}}", v)) written++;
        }
        Put("/ifd", ifd0);
        if (ifd0.SubIfds.GetValueOrDefault(ExifData.ExifIfdPointer) is { } exif) Put("/ifd/exif", exif);
        if (ifd0.SubIfds.GetValueOrDefault(ExifData.GpsIfdPointer) is { } gps) Put("/ifd/gps", gps);
        return written;
    }

    // MARK: GIF

    private static void GifContainer(IWICBitmapEncoder* encoder, IReadOnlyList<DecodedFrame> frames, ImageProperties? container)
    {
        IWICMetadataQueryWriter* w;
        try { encoder->GetMetadataQueryWriter(&w); }
        catch (COMException) { return; }
        using var writer = new ComPtr<IWICMetadataQueryWriter>(w);
        PropVariants.Set(writer.Ptr, "/logscrdesc/Width", PropVariants.UI2((ushort)Math.Min(frames.Max(f => f.Image.Width), ushort.MaxValue)));
        PropVariants.Set(writer.Ptr, "/logscrdesc/Height", PropVariants.UI2((ushort)Math.Min(frames.Max(f => f.Image.Height), ushort.MaxValue)));
        if (container?.Nested("{GIF}")?.GetValueOrDefault("LoopCount") is IConvertible loop)
        {
            int n = Math.Clamp(loop.ToInt32(null), 0, ushort.MaxValue);
            PropVariants.Set(writer.Ptr, "/appext/Application", PropVariants.VectorUI1("NETSCAPE2.0"u8));
            PropVariants.Set(writer.Ptr, "/appext/Data", PropVariants.VectorUI1([3, 1, (byte)n, (byte)(n >> 8), 0]));
        }
    }

    /// <summary>
    /// 8-bit palette frame: optimal (median-cut) palette with a transparent entry when needed, error diffusion
    /// (exact for images with 256 colours or fewer), alpha below 50 % becomes transparent (inferred threshold).
    /// Animated frames are full pictures, so they are disposed to background.
    /// </summary>
    private static void GifFrame(IWICBitmapFrameEncode* frame, IWICBitmapSource* source, bool alpha, ImageProperties props, bool animated)
    {
        IWICPalette* p;
        WicApi.Factory->CreatePalette(&p);
        using var palette = new ComPtr<IWICPalette>(p);
        palette.Ptr->InitializeFromBitmap(source, 256, alpha);

        // The graphic control extension has to be requested before the pixels are written.
        IWICMetadataQueryWriter* w = null;
        try { frame->GetMetadataQueryWriter(&w); }
        catch (COMException) { w = null; }
        using (var writer = new ComPtr<IWICMetadataQueryWriter>(w))
        {
            if (!writer.IsNull)
            {
                if (alpha && TransparentIndex(palette.Ptr) is int t)
                {
                    PropVariants.Set(writer.Ptr, "/grctlext/TransparencyFlag", PropVariants.Bool(true));
                    PropVariants.Set(writer.Ptr, "/grctlext/TransparentColorIndex", PropVariants.UI1((byte)t));
                }
                var gif = props.Nested("{GIF}");
                object? delay = gif?.GetValueOrDefault("UnclampedDelayTime") ?? gif?.GetValueOrDefault("DelayTime");
                if (delay is IConvertible d)
                    PropVariants.Set(writer.Ptr, "/grctlext/Delay", PropVariants.UI2((ushort)Math.Clamp(Math.Round(d.ToDouble(null) * 100), 0, ushort.MaxValue)));
                if (animated) PropVariants.Set(writer.Ptr, "/grctlext/Disposal", PropVariants.UI1(2));
            }
        }

        Guid indexed = PInvoke.GUID_WICPixelFormat8bppIndexed;
        frame->SetPixelFormat(&indexed);
        frame->SetPalette(palette.Ptr);
        using var converted = WicBitmaps.Convert(source, indexed, palette.Ptr, WICBitmapDitherType.WICBitmapDitherTypeErrorDiffusion, 50);
        frame->WriteSource((IWICBitmapSource*)converted.Ptr, null);
    }

    private static int? TransparentIndex(IWICPalette* palette)
    {
        uint n;
        palette->GetColorCount(&n);
        var colors = new uint[Math.Max(n, 1)];
        fixed (uint* c = colors) palette->GetColors(n, c, &n);
        for (int i = 0; i < n; i++)
            if (colors[i] >> 24 == 0) return i;
        return null;
    }

    // MARK: Metadata

    /// <summary>True when the properties carry EXIF-level metadata worth writing.</summary>
    private static bool HasExif(ImageProperties p) =>
        p.Nested(ImageProperties.TiffDictionary) is { Count: > 0 } || p.Nested(ImageProperties.ExifDictionary) is { Count: > 0 }
        || p.Nested(ImageProperties.GpsDictionary) is { Count: > 0 };

    private static ImageProperties? IptcOf(ImageProperties p) =>
        p.Nested(ImageProperties.IptcDictionary) is { } iptc && Iptc.HasValues(iptc) ? iptc : null;

    /// <summary>
    /// EXIF (TIFF, EXIF and GPS dictionaries; orientation 1, the pixels are upright), IPTC and PNG text, written into the
    /// file WIC produced. EXIF is Motorola byte order, as ImageIO writes it.
    /// </summary>
    private static byte[] AddMetadata(byte[] bytes, string uti, IReadOnlyList<DecodedFrame> frames)
    {
        switch (uti)
        {
            case Formats.Jpeg:
            {
                var f = frames[0];
                if (JpegFile.Parse(bytes) is not var (segments, scan)) return bytes;
                var extra = new List<JpegSegment>();
                if (HasExif(f.Properties))
                    extra.Add(JpegSegment.Exif(ExifData.Serialize(ExifDictionary.Build(f.Properties, f.Image.Width, f.Image.Height, ImageCodec.Dpi(f.Properties), true), true)));
                if (IptcOf(f.Properties) is { } iptc)
                    extra.Add(new JpegSegment(JpegSegment.App13, [.. PhotoshopResources.JpegHeader,
                        .. PhotoshopResources.Build([new PhotoshopResource(PhotoshopResources.IptcId, "", Iptc.Build(iptc))])]));
                extra.RemoveAll(s => s.Payload.Length > 65533);
                if (extra.Count == 0) return bytes;
                segments.RemoveAll(s => s.IsExif || s.Marker == JpegSegment.App13);
                segments.InsertRange(segments.FindLastIndex(s => s.Marker == JpegSegment.App0) + 1, extra);
                return JpegFile.Build(segments, scan) ?? bytes;
            }
            case Formats.Png:
            {
                var f = frames[0];
                if (PngFile.Parse(bytes) is not { } chunks || chunks.Count == 0) return bytes;
                var extra = new List<PngChunk>();
                if (HasExif(f.Properties))
                    extra.Add(new PngChunk("eXIf", ExifData.Serialize(ExifDictionary.Build(f.Properties, f.Image.Width, f.Image.Height, ImageCodec.Dpi(f.Properties), true), true)));
                if (f.Properties.Nested("{PNG}") is { } png)
                {
                    foreach (var (key, value) in png)
                    {
                        if (value is not string text || FileMetadata.PngKeyword(key) is not { } keyword) continue;
                        extra.Add(text.All(c => c <= 0xFF)
                            ? new PngChunk("tEXt", [.. Encoding.Latin1.GetBytes(keyword), 0, .. Encoding.Latin1.GetBytes(text)])
                            : new PngChunk("iTXt", [.. Encoding.Latin1.GetBytes(keyword), 0, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(text)]));
                    }
                }
                if (extra.Count == 0) return bytes;
                chunks.RemoveAll(c => c.Type is "eXIf" or "tEXt" or "iTXt" or "zTXt");
                chunks.InsertRange(1, extra);   // right after IHDR
                return PngFile.Build(chunks);
            }
            case Formats.Tiff:
            {
                for (int page = 0; page < frames.Count; page++)
                {
                    var f = frames[page];
                    bool big = bytes.Length > 1 && bytes[0] == (byte)'M';
                    var add = HasExif(f.Properties)
                        ? ExifDictionary.Build(f.Properties, f.Image.Width, f.Image.Height, ImageCodec.Dpi(f.Properties), big)
                        : new TiffIfd();
                    add.Entries.RemoveAll(e => e.Tag is 282 or 283 or 296);   // WIC wrote the resolution
                    if (IptcOf(f.Properties) is { } tiffIptc) add.Entries.Add(ExifData.Bytes(Iptc.TiffTag, TiffType.Undefined, Iptc.Build(tiffIptc)));
                    if (add.Entries.Count == 0 && add.SubIfds.Count == 0) continue;
                    // Values are built in the byte order of the file WIC wrote.
                    bytes = ExifData.AddingTags(bytes, page, add) ?? bytes;
                }
                return bytes;
            }
            default:
                // HEIC/BMP/GIF: no EXIF/IPTC written (BMP and GIF can't hold it; HEIC metadata writing is not implemented).
                return bytes;
        }
    }
}
