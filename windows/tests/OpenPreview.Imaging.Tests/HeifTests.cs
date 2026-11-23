using OpenPreview.Imaging.Wic;
using PreviewCore;
using Windows.Win32;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com.StructuredStorage;
using static PreviewCore.Tests.TestImages;

namespace OpenPreview.Imaging.Tests;

/// <summary>
/// HEIC needs the optional HEIF + HEVC codecs. With them every test checks the real behaviour; without them it checks
/// that the user gets the missing-codec message instead.
/// </summary>
public unsafe class HeifTests
{
    private static readonly WicImageCodec Codec = WicImageCodec.Shared;
    private static readonly byte[] FakeHeic = [0, 0, 0, 0x18, .. "ftypheic"u8, 0, 0, 0, 0, .. "mif1heic"u8];

    private static bool HeicAvailable()
    {
        if (Codec.Format("public.heic") != null) return true;
        Assert.Contains("HEVC Video Extensions", Formats.MissingCodecMessage(FakeHeic));
        return false;
    }

    [Fact]
    public void HeicMetadataRoundTripAndInPlaceGpsRemoval()
    {
        if (!HeicAvailable()) return;
        var props = new ImageProperties
        {
            [ImageProperties.TiffDictionary] = new ImageProperties { ["Make"] = "Maker" },
            [ImageProperties.ExifDictionary] = new ImageProperties { ["DateTimeOriginal"] = "2026:01:02 03:04:05" },
            [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 10.5, ["LatitudeRef"] = "S" },
        };
        var img = Make(48, 32, new RGBAColor(0.2, 0.5, 0.8), (new RectD(4, 4, 12, 10), new RGBAColor(1, 0, 0)));
        var heic = Codec.Encode([new DecodedFrame(img, props)], "public.heic", 0.9);
        var before = Codec.Decode(heic).Frames[0];
        Assert.Equal("Maker", before.Properties.Nested(ImageProperties.TiffDictionary)!["Make"]);
        Assert.Equal("2026:01:02 03:04:05", before.Properties.Nested(ImageProperties.ExifDictionary)!["DateTimeOriginal"]);
        Assert.Equal(10.5, (double)before.Properties.Nested(ImageProperties.GpsDictionary)!["Latitude"]!, 6);
        Assert.Equal(8, before.Properties[ImageProperties.Depth]);   // from 'pixi', not the decoder's 10-bit output format

        var stripped = Codec.CopyLosslessly(heic, removingGps: true);
        Assert.Equal(heic.Length, stripped.Length);
        var after = Codec.Decode(stripped).Frames[0];
        Assert.Null(after.Properties.Nested(ImageProperties.GpsDictionary));
        Assert.Equal("Maker", after.Properties.Nested(ImageProperties.TiffDictionary)!["Make"]);
        Assert.Equal(before.Image.Pixels, after.Image.Pixels);

        // Lossless rotation of HEIC (rewriting irot/imir) is not implemented: the caller has to re-encode.
        var e = Assert.Throws<PreviewException>(() => Codec.CopyLosslessly(heic, removingGps: false, orientation: 6));
        Assert.Equal(PreviewErrorKind.Unwritable, e.Kind);
    }

    /// <summary>
    /// Evidence for FileMetadata.DecoderAppliesOrientation: a HEIC whose orientation is stored as an irot property comes
    /// out of the WIC decoder already rotated, with orientation 1.
    /// </summary>
    [Fact]
    public void WicHeifDecoderAppliesIrot()
    {
        if (!HeicAvailable()) return;
        var img = Make(40, 20, RGBAColor.White, (new RectD(0, 15, 5, 5), new RGBAColor(1, 0, 0)));
        using var stream = WicApi.EmptyStream();
        Guid heif = PInvoke.GUID_ContainerFormatHeif;
        using var encoder = new ComPtr<IWICBitmapEncoder>(WicApi.Factory->CreateEncoder(&heif, null));
        encoder.Ptr->Initialize(stream.Ptr, WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache);
        IWICBitmapFrameEncode* fe;
        IPropertyBag2* bag;
        encoder.Ptr->CreateNewFrame(&fe, &bag);
        using var frame = new ComPtr<IWICBitmapFrameEncode>(fe);
        using var options = new ComPtr<IPropertyBag2>(bag);
        frame.Ptr->Initialize(bag);
        IWICMetadataQueryWriter* w;
        frame.Ptr->GetMetadataQueryWriter(&w);
        using (var writer = new ComPtr<IWICMetadataQueryWriter>(w))
            Assert.True(PropVariants.Set(writer.Ptr, "/heifProps/Orientation", PropVariants.UI2(6)));
        frame.Ptr->SetSize(40, 20);
        Guid pf = PInvoke.GUID_WICPixelFormat24bppBGR;
        frame.Ptr->SetPixelFormat(&pf);
        using var bitmap = WicBitmaps.FromRgba(img);
        using var converted = WicBitmaps.Convert((IWICBitmapSource*)bitmap.Ptr, pf);
        frame.Ptr->WriteSource((IWICBitmapSource*)converted.Ptr, null);
        frame.Ptr->Commit();
        encoder.Ptr->Commit();
        var data = WicApi.ReadAll(stream.Ptr);
        Assert.True(data.AsSpan().IndexOf("irot"u8) > 0, "orientation stored as an irot property");

        var decoded = Codec.Decode(data).Frames[0];
        Assert.Equal(20, decoded.Image.Width);    // rotated clockwise once, by the decoder
        Assert.Equal(40, decoded.Image.Height);
        Assert.Equal(1, decoded.Properties[ImageProperties.Orientation]);
        Assert.Equal(1, Codec.FileOrientation(data));
        var corner = Pixel(decoded.Image, 18, 38);   // the red block (stored top-left) is now top-right
        Assert.True(corner[0] > 200 && corner[1] < 90, $"top-right {corner[0]},{corner[1]},{corner[2]}");
        Assert.True(Pixel(decoded.Image, 1, 38)[1] > 200, "top-left is white");
    }
}
