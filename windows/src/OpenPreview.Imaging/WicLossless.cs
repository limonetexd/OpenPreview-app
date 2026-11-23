using System.Runtime.InteropServices;
using OpenPreview.Imaging.Wic;
using PreviewCore;
using PreviewCore.Metadata;
using Windows.Win32.Graphics.Imaging;

namespace OpenPreview.Imaging;

/// <summary>
/// ImageCodec.copyLosslessly (CGImageDestinationCopyImageSource with ShouldExcludeGPS / Orientation): rewrites metadata
/// without recompressing pixels. JPEG, TIFF and WebP are patched in place (same file size); PNG GPS removal rewrites
/// chunks only. Orientation changes that can't be expressed as a tag (PNG, BMP, GIF, TIFF without the tag) re-encode
/// the pixels, which is lossless for those formats at 8 bits per sample.
/// </summary>
internal static unsafe class WicLossless
{
    private const string CantRead = "The image couldn't be read for saving.";
    private const string CantRewrite = "The image couldn't be saved without re-encoding it.";

    public static byte[] Copy(byte[] data, bool removingGps, int? orientation)
    {
        string? uti = Formats.Sniff(data) ?? DecodedType(data);
        switch (uti)
        {
            case Formats.Jpeg:
                return LosslessEdit.Jpeg(data, removingGps, orientation) ?? throw new PreviewException(PreviewErrorKind.Unwritable, CantRead);
            case Formats.Png:
            {
                var d = removingGps ? LosslessEdit.PngRemoveGps(data) ?? throw new PreviewException(PreviewErrorKind.Unwritable, CantRead) : data;
                return orientation is int o ? Reencoded(d, o) : d;
            }
            case Formats.Tiff:
            {
                var d = removingGps ? TiffWithoutGps(data) : data;
                if (orientation is int o) d = ExifData.Parse(d)?.WithShortInPlace(274, (ushort)o, allIfds: true) ?? Reencoded(d, o);
                return d;
            }
            case Formats.WebP:
                return WebP(data, removingGps, orientation);
            case Formats.Heic or Formats.Heif or Formats.Avif:
                return Heif(data, removingGps, orientation);
            default:
                // BMP, GIF, ICO, ...: these formats carry no GPS metadata; orientation by re-encoding.
                return orientation is int other ? Reencoded(data, other) : data;
        }
    }

    private static string? DecodedType(byte[] data)
    {
        try
        {
            using var stream = WicApi.StreamFrom(data);
            using var decoder = WicDecoder.Open(stream, data);
            Guid container;
            decoder.Ptr->GetContainerFormat(&container);
            return Formats.UtiFor(container, data);
        }
        catch (PreviewException e)
        {
            throw new PreviewException(PreviewErrorKind.Unwritable, CantRead, e);
        }
    }

    /// <summary>
    /// Pixels transformed by <paramref name="orientation"/> (an absolute EXIF value: the stored pixels as a viewer would
    /// show them with that tag) and encoded again in the same format with the same metadata, orientation 1.
    /// </summary>
    private static byte[] Reencoded(byte[] data, int orientation)
    {
        var decoded = WicDecoder.Decode(data, applyOrientation: false);
        if (decoded.Type == null) throw new PreviewException(PreviewErrorKind.Unwritable, CantRewrite);
        var frames = decoded.Frames.Select(f =>
        {
            var img = ImageOps.ApplyingOrientation(f.Image, orientation);
            var props = f.Properties.Clone();
            props[ImageProperties.PixelWidth] = img.Width;
            props[ImageProperties.PixelHeight] = img.Height;
            return new DecodedFrame(img, props);
        }).ToList();
        return WicEncoder.Encode(frames, decoded.Type, null, decoded.Container);
    }

    /// <summary>TIFF: GPS directories of every page zeroed and GPS properties of embedded XMP (tag 700) blanked, in place.</summary>
    private static byte[] TiffWithoutGps(byte[] data)
    {
        if (ExifData.Parse(data) is not { } exif) throw new PreviewException(PreviewErrorKind.Unwritable, CantRead);
        var d = exif.WithoutGpsInPlace();
        foreach (var ifd in exif.Chain)
        {
            if (ifd[700] is { ValueOffset: >= 0 } xmp) Xmp.BlankGps(xmp.Data).CopyTo(d, xmp.ValueOffset);
        }
        return d;
    }

    /// <summary>WebP: EXIF chunk patched in place, XMP GPS blanked in place (Windows has no WebP encoder to fall back to).</summary>
    private static byte[] WebP(byte[] data, bool removingGps, int? orientation)
    {
        var d = (byte[])data.Clone();
        bool oriented = orientation == null;
        foreach (var (cc, off, len) in FileMetadata.RiffChunks(data))
        {
            if (cc == "EXIF")
            {
                int start = FileMetadata.WebPExifStart(data.AsSpan(off, len));
                if (ExifData.Parse(data.AsSpan(off + start, len - start)) is not { } exif) continue;
                var blob = removingGps ? exif.WithoutGpsInPlace() : exif.Source;
                if (orientation is int o && ExifData.Parse(blob)?.WithShortInPlace(274, (ushort)o) is { } patched)
                {
                    blob = patched;
                    oriented = true;
                }
                blob.CopyTo(d, off + start);
            }
            else if (cc == "XMP " && removingGps)
            {
                Xmp.BlankGps(data.AsSpan(off, len)).CopyTo(d, off);
            }
        }
        if (!oriented) throw new PreviewException(PreviewErrorKind.Unwritable, CantRewrite);
        return d;
    }

    /// <summary>
    /// HEIF family: GPS zeroed in place inside the EXIF item and blanked in XMP items (the WIC fast metadata encoder
    /// is unsupported for HEIF: 0x88982F81, observed). Orientation would mean rewriting the irot/imir properties,
    /// which is not implemented: callers re-encode instead.
    /// </summary>
    private static byte[] Heif(byte[] data, bool removingGps, int? orientation)
    {
        if (orientation != null) throw new PreviewException(PreviewErrorKind.Unwritable, CantRewrite);
        if (!removingGps) return data;
        if (HeifFile.Parse(data) is not { } heif) throw new PreviewException(PreviewErrorKind.Unwritable, CantRead);
        var d = (byte[])data.Clone();
        foreach (var (off, len) in heif.ExifBlobs(data))
            if (ExifData.Parse(data.AsSpan(off, len)) is { } exif) exif.WithoutGpsInPlace().CopyTo(d, off);
        foreach (var (off, len) in heif.XmpPackets(data.Length))
            Xmp.BlankGps(data.AsSpan(off, len)).CopyTo(d, off);
        return d;
    }
}
