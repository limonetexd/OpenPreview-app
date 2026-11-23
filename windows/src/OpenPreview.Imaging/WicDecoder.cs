using System.Runtime.InteropServices;
using OpenPreview.Imaging.Wic;
using PreviewCore;
using PreviewCore.Metadata;
using Windows.Win32;
using Windows.Win32.Graphics.Imaging;

namespace OpenPreview.Imaging;

/// <summary>Decoding (ImageCodec.decode in ImageCodec.swift): all frames, orientation baked in, sRGB, ImageIO-style metadata.</summary>
internal static unsafe class WicDecoder
{
    public const string NotAnImage = "The file is not an image that can be opened.";
    public const string NoFrames = "The image contains no readable frames.";

    public static ComPtr<IWICBitmapDecoder> Open(ComPtr<Windows.Win32.System.Com.IStream> stream, byte[] data)
    {
        try
        {
            return new ComPtr<IWICBitmapDecoder>(
                WicApi.Factory->CreateDecoderFromStream(stream.Ptr, null, WICDecodeOptions.WICDecodeMetadataCacheOnDemand));
        }
        catch (COMException e)
        {
            throw new PreviewException(PreviewErrorKind.Unreadable, Formats.MissingCodecMessage(data) ?? NotAnImage, e);
        }
    }

    /// <param name="applyOrientation">False keeps the stored pixel orientation (used by the lossless rotation fallback).</param>
    public static DecodedImage Decode(byte[] data, bool applyOrientation = true)
    {
        if (data.Length == 0) throw new PreviewException(PreviewErrorKind.Unreadable, NotAnImage);
        using var stream = WicApi.StreamFrom(data);
        using var decoder = Open(stream, data);
        Guid container;
        decoder.Ptr->GetContainerFormat(&container);
        uint count;
        decoder.Ptr->GetFrameCount(&count);
        string? uti = Formats.UtiFor(container, data);
        var containerProps = new ImageProperties { ["FileSize"] = (long)data.Length };

        var frames = container == PInvoke.GUID_ContainerFormatGif
            ? GifFrames(decoder.Ptr, count, containerProps)
            : Frames(decoder.Ptr, count, uti, data, applyOrientation);
        if (frames.Count == 0)
            throw new PreviewException(PreviewErrorKind.Unreadable, Formats.MissingCodecMessage(data) ?? NoFrames);
        return new DecodedImage(frames, uti, containerProps);
    }

    /// <summary>EXIF orientation of the first frame as stored in the file (1 when absent).</summary>
    public static int FileOrientation(byte[] data)
    {
        using var stream = WicApi.StreamFrom(data);
        using var decoder = Open(stream, data);
        Guid container;
        decoder.Ptr->GetContainerFormat(&container);
        var uti = Formats.UtiFor(container, data);
        if (FileMetadata.DecoderAppliesOrientation(uti)) return 1;
        if (FileMetadata.Read(data, uti) is { Count: > 0 } metas) return metas[0].Orientation;
        if (container == PInvoke.GUID_ContainerFormatGif) return 1;
        IWICBitmapFrameDecode* f;
        decoder.Ptr->GetFrame(0, &f);
        using var frame = new ComPtr<IWICBitmapFrameDecode>(f);
        return FileMetadata.FromWic(frame.Ptr).Orientation;
    }

    private static List<DecodedFrame> Frames(IWICBitmapDecoder* decoder, uint count, string? uti, byte[] data, bool applyOrientation)
    {
        var metas = FileMetadata.Read(data, uti);
        var frames = new List<DecodedFrame>();
        for (uint i = 0; i < count; i++)
        {
            try
            {
                IWICBitmapFrameDecode* f;
                decoder->GetFrame(i, &f);
                using var frame = new ComPtr<IWICBitmapFrameDecode>(f);
                var meta = metas != null && i < metas.Count ? metas[(int)i] : FileMetadata.FromWic(frame.Ptr);
                if (FileMetadata.DecoderAppliesOrientation(uti)) meta.Orientation = 1;
                frames.Add(Frame(frame.Ptr, meta, applyOrientation));
            }
            catch (COMException)
            {
                // Unreadable frame: skipped, like CGImageSourceCreateImageAtIndex returning nil.
            }
        }
        return frames;
    }

    private static DecodedFrame Frame(IWICBitmapFrameDecode* frame, FrameMetadata meta, bool applyOrientation)
    {
        var source = (IWICBitmapSource*)frame;
        Guid format;
        source->GetPixelFormat(&format);
        var info = WicBitmaps.Describe(format);
        var (icc, exifSpace) = WicBitmaps.ColorInfo(frame);
        bool hasAlpha = info.Indexed ? WicBitmaps.PaletteHasAlpha(source) : info.Transparency;
        var pixels = WicBitmaps.ReadSrgb(source, format, icc, exifSpace, hasAlpha);
        var upright = applyOrientation ? ImageOps.ApplyingOrientation(pixels, meta.Orientation) : pixels;

        var props = meta.Properties.Clone();
        props[ImageProperties.Orientation] = 1;
        if (props.Nested(ImageProperties.TiffDictionary) is { } tiff) tiff[ImageProperties.TiffOrientation] = 1;
        props[ImageProperties.PixelWidth] = upright.Width;
        props[ImageProperties.PixelHeight] = upright.Height;
        props[ImageProperties.Depth] = meta.Depth ?? info.Depth;
        props[ImageProperties.ColorModel] = (icc != null ? Icc.ColorModel(icc) : null) ?? info.Model;
        props[ImageProperties.HasAlpha] = hasAlpha;
        if (icc != null && Icc.Description(icc) is { Length: > 0 } name) props[ImageProperties.ProfileName] = name;
        else if (icc == null && exifSpace == 1) props[ImageProperties.ProfileName] = "sRGB IEC61966-2.1";   // inferred
        return new DecodedFrame(upright, props);
    }

    // MARK: GIF

    /// <summary>
    /// GIF frames composited onto the logical screen, honouring offsets, transparency and disposal, so every frame is a
    /// full picture (inferred: ImageIO returns composited frames). Delays go to {GIF} DelayTime/UnclampedDelayTime and
    /// the NETSCAPE loop count to the container's {GIF} LoopCount.
    /// </summary>
    private static List<DecodedFrame> GifFrames(IWICBitmapDecoder* decoder, uint count, ImageProperties containerProps)
    {
        int screenW = 0, screenH = 0;
        var gifContainer = new ImageProperties();
        try
        {
            IWICMetadataQueryReader* q;
            decoder->GetMetadataQueryReader(&q);
            using var reader = new ComPtr<IWICMetadataQueryReader>(q);
            screenW = Number(PropVariants.Get(reader.Ptr, "/logscrdesc/Width", false));
            screenH = Number(PropVariants.Get(reader.Ptr, "/logscrdesc/Height", false));
            if (PropVariants.Get(reader.Ptr, "/logscrdesc/GlobalColorTableFlag", false) is bool global) gifContainer["HasGlobalColorMap"] = global;
            if (PropVariants.Get(reader.Ptr, "/appext/Application", false) is byte[] app && app.AsSpan().SequenceEqual("NETSCAPE2.0"u8)
                && PropVariants.Get(reader.Ptr, "/appext/Data", false) is byte[] ext)
            {
                if (ext.Length >= 4 && ext[0] == 3 && ext[1] == 1) gifContainer["LoopCount"] = ext[2] | ext[3] << 8;
                else if (ext.Length >= 3 && ext[0] == 1) gifContainer["LoopCount"] = ext[1] | ext[2] << 8;
            }
        }
        catch (COMException)
        {
            // No container metadata: the canvas grows to fit the frames.
        }
        if (gifContainer.Count > 0) containerProps["{GIF}"] = gifContainer;

        var parts = new List<(RGBABuffer Pixels, int Left, int Top, int Disposal, double Delay)>();
        for (uint i = 0; i < count; i++)
        {
            try
            {
                IWICBitmapFrameDecode* f;
                decoder->GetFrame(i, &f);
                using var frame = new ComPtr<IWICBitmapFrameDecode>(f);
                IWICMetadataQueryReader* q;
                frame.Ptr->GetMetadataQueryReader(&q);
                using var reader = new ComPtr<IWICMetadataQueryReader>(q);
                int left = Number(PropVariants.Get(reader.Ptr, "/imgdesc/Left", false));
                int top = Number(PropVariants.Get(reader.Ptr, "/imgdesc/Top", false));
                int disposal = Number(PropVariants.Get(reader.Ptr, "/grctlext/Disposal", false));
                double delay = Number(PropVariants.Get(reader.Ptr, "/grctlext/Delay", false)) / 100.0;
                var pixels = WicBitmaps.ReadRgba((IWICBitmapSource*)frame.Ptr);
                parts.Add((pixels, left, top, disposal, delay));
            }
            catch (COMException)
            {
                // unreadable frame skipped
            }
        }
        if (parts.Count == 0) return [];
        if (screenW <= 0 || screenH <= 0)
        {
            screenW = parts.Max(p => p.Left + p.Pixels.Width);
            screenH = parts.Max(p => p.Top + p.Pixels.Height);
        }

        var canvas = new byte[screenW * screenH * 4];
        var frames = new List<DecodedFrame>();
        foreach (var (px, left, top, disposal, delay) in parts)
        {
            var saved = disposal == 3 ? (byte[])canvas.Clone() : null;
            for (int y = 0; y < px.Height; y++)
            {
                int cy = top + y;
                if (cy < 0 || cy >= screenH) continue;
                for (int x = 0; x < px.Width; x++)
                {
                    int cx = left + x;
                    if (cx < 0 || cx >= screenW) continue;
                    int s = (y * px.Width + x) * 4;
                    if (px.Pixels[s + 3] == 0) continue;
                    Buffer.BlockCopy(px.Pixels, s, canvas, (cy * screenW + cx) * 4, 4);
                }
            }
            var image = new RGBABuffer(screenW, screenH, (byte[])canvas.Clone());
            var props = new ImageProperties
            {
                [ImageProperties.PixelWidth] = screenW,
                [ImageProperties.PixelHeight] = screenH,
                [ImageProperties.Orientation] = 1,
                [ImageProperties.Depth] = 8,
                [ImageProperties.ColorModel] = "RGB",
                [ImageProperties.HasAlpha] = image.HasTransparency(),
                // Inferred clamp (as browsers do): delays of 10 ms or less play at 100 ms.
                ["{GIF}"] = new ImageProperties { ["DelayTime"] = delay < 0.011 ? 0.1 : delay, ["UnclampedDelayTime"] = delay },
            };
            frames.Add(new DecodedFrame(image, props));
            if (disposal == 2)
            {
                for (int y = Math.Max(0, top); y < Math.Min(screenH, top + px.Height); y++)
                    Array.Clear(canvas, (y * screenW + Math.Max(0, left)) * 4, Math.Max(0, Math.Min(screenW, left + px.Width) - Math.Max(0, left)) * 4);
            }
            else if (saved != null)
            {
                canvas = saved;
            }
        }
        return frames;
    }

    private static int Number(object? v) => v switch
    {
        byte b => b,
        ushort u => u,
        short s => s,
        uint u => (int)Math.Min(u, int.MaxValue),
        int i => i,
        _ => 0,
    };
}
