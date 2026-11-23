using PreviewCore;
using PreviewCore.Metadata;
using static PreviewCore.Tests.TestImages;

namespace OpenPreview.Imaging.Tests;

/// <summary>
/// Ports of the ImageIO-based Swift tests (CodecAndPDFTests, FixtureTests, LosslessSaveTests, ImageCanvasTests)
/// run against the WIC codec.
/// </summary>
public class SwiftCodecTests
{
    private static readonly WicImageCodec Codec = WicImageCodec.Shared;

    internal static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void PngRoundTripKeepsAlphaAndJpegFlattens()
    {
        var img = ImageOps.Clear(Make(8, 8, RGBAColor.Red), new RectD(0, 0, 4, 8), elliptical: false, inverted: false);
        var frame = new DecodedFrame(img, new ImageProperties());
        var png = Codec.Encode([frame], "public.png");
        var back = Codec.Decode(png);
        Assert.Equal(0, Pixel(back.Frames[0].Image, 1, 1)[3]);
        var jpg = Codec.Encode([frame], "public.jpeg", 0.9);
        var j = Codec.Decode(jpg);
        Assert.True(Pixel(j.Frames[0].Image, 1, 1)[1] > 240, "transparent areas become white in JPEG");
    }

    [Fact]
    public void OrientedJpegHasOpaqueEdges()
    {
        var d = Codec.Decode(Fixture("photo.jpg"));
        var img = d.Frames[0].Image;
        Assert.Equal(800, img.Width);
        Assert.Equal(1200, img.Height);
        foreach (var (x, y) in new[] { (0, 0), (799, 0), (0, 1199), (799, 1199), (400, 1199), (799, 600) })
            Assert.True(Pixel(img, x, y)[3] == 255, $"alpha at {x},{y}");
        // The white block drawn at stored (20...140, 700...780) must land near the top-right after orientation 6.
        Assert.True(Pixel(img, 760, 1150)[2] > 240);
    }

    [Fact]
    public void CopyLosslesslyDropsGpsAndKeepsPixels()
    {
        var img = Make(64, 48, new RGBAColor(0.3, 0.6, 0.9), (new RectD(5, 5, 20, 10), RGBAColor.Red));
        var gps = new ImageProperties { ["Latitude"] = 37.3, ["LatitudeRef"] = "N" };
        var jpeg = Codec.Encode([new DecodedFrame(img, new ImageProperties { [ImageProperties.GpsDictionary] = gps })], "public.jpeg", 0.7);
        var stripped = Codec.CopyLosslessly(jpeg, removingGps: true);
        var before = Codec.Decode(jpeg);
        var after = Codec.Decode(stripped);
        Assert.NotNull(before.Frames[0].Properties.Nested(ImageProperties.GpsDictionary));
        Assert.Null(after.Frames[0].Properties.Nested(ImageProperties.GpsDictionary));
        // Not re-encoded: decoded pixels are bit-identical (a JPEG re-encode would change them).
        Assert.Equal(before.Frames[0].Image.Pixels, after.Frames[0].Image.Pixels);
    }

    [Fact]
    public void WritingTheComposedOrientationReproducesTheRotation()
    {
        // Second half of testOrientationDetectionAndComposition (the first half is in PreviewCore.Tests).
        var img = Make(40, 20, RGBAColor.White, (new RectD(0, 15, 5, 5), RGBAColor.Red));
        var png = Codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.png");
        var rotated = Codec.CopyLosslessly(png, removingGps: false, orientation: 6);
        Assert.Equal(20, Codec.Decode(rotated).Frames[0].Image.Width);
    }

    [Fact]
    public void PastedImageShapeRendersIntoFlattenedImage()
    {
        var baseImage = Make(20, 20, new RGBAColor(1, 1, 1));
        var pic = Make(4, 4, new RGBAColor(0, 0, 1));
        var shape = new MarkupShape(MarkupKind.Rectangle, new RectD(5, 5, 8, 8))
        {
            ImageData = Codec.Encode([new DecodedFrame(pic, new ImageProperties())], "public.png"),
            LineWidth = 0,
        };
        var output = MarkupRenderer.Flatten([shape], baseImage, Codec);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(output, 8, 8));
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, Pixel(output, 1, 1));
    }
}

/// <summary>M2 acceptance (docs/WINDOWS_PLAN.md) and Windows-specific codec behaviour.</summary>
public class CodecTests
{
    private static readonly WicImageCodec Codec = WicImageCodec.Shared;
    private static byte[] Fixture(string name) => SwiftCodecTests.Fixture(name);

    /// <summary>Colours, a soft (semi-transparent) edge and a cleared corner (transparent pixels have zero RGB).</summary>
    private static RGBABuffer Sample(int w = 48, int h = 32)
    {
        var img = Make(w, h, new RGBAColor(0.2, 0.5, 0.8), (new RectD(4, 4, 12, 10), RGBAColor.Red), (new RectD(20, 6, 10, 20), RGBAColor.Yellow));
        var px = img.Pixels;
        for (int x = 0; x < w; x++)   // top row: alpha ramp
        {
            px[x * 4 + 3] = (byte)(x * 255 / (w - 1));
        }
        return ImageOps.Clear(img, new RectD(w - 8, 0, 8, 8), elliptical: false, inverted: false);
    }

    [Theory]
    [InlineData("public.png")]
    [InlineData("public.tiff")]
    [InlineData("com.microsoft.bmp")]
    public void LosslessFormatsRoundTripExactly(string type)
    {
        var img = Sample();
        var back = Codec.Decode(Codec.Encode([new DecodedFrame(img, new ImageProperties())], type));
        Assert.Equal(type, back.Type);
        Assert.Equal(img.Width, back.Frames[0].Image.Width);
        Assert.Equal(img.Pixels, back.Frames[0].Image.Pixels);
        Assert.Equal(true, back.Frames[0].Properties[ImageProperties.HasAlpha]);
    }

    [Fact]
    public void OpaqueImagesRoundTripWithoutAlpha()
    {
        var img = Make(30, 20, new RGBAColor(0.1, 0.9, 0.4), (new RectD(3, 3, 5, 5), RGBAColor.Black));
        foreach (var type in new[] { "public.png", "public.tiff", "com.microsoft.bmp", "com.compuserve.gif" })
        {
            var back = Codec.Decode(Codec.Encode([new DecodedFrame(img, new ImageProperties())], type));
            Assert.Equal(img.Pixels, back.Frames[0].Image.Pixels);
            Assert.Equal(false, back.Frames[0].Properties[ImageProperties.HasAlpha]);
        }
    }

    [Fact]
    public void JpegRoundTripIsClose()
    {
        var img = Make(64, 64, new RGBAColor(0.3, 0.6, 0.9));
        var back = Codec.Decode(Codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.jpeg", 0.95)).Frames[0].Image;
        int maxDiff = img.Pixels.Zip(back.Pixels, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(maxDiff <= 3, $"max channel difference {maxDiff}");
        Assert.Equal("public.jpeg", Codec.Decode(Codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.jpeg")).Type);
    }

    [Fact]
    public void JpegQualityChangesSize()
    {
        var noise = new RGBABuffer(64, 64);
        var rng = new Random(7);
        rng.NextBytes(noise.Pixels);
        for (int i = 3; i < noise.Pixels.Length; i += 4) noise.Pixels[i] = 255;
        var frame = new DecodedFrame(noise, new ImageProperties());
        Assert.True(Codec.Encode([frame], "public.jpeg", 0.2).Length < Codec.Encode([frame], "public.jpeg", 0.95).Length);
    }

    [Fact]
    public void GpsRemovalOfFixtureIsInPlace()
    {
        var original = Fixture("photo.jpg");
        var stripped = Codec.CopyLosslessly(original, removingGps: true);
        Assert.Equal(original.Length, stripped.Length);
        var before = Codec.Decode(original).Frames[0];
        var after = Codec.Decode(stripped).Frames[0];
        Assert.NotNull(before.Properties.Nested(ImageProperties.GpsDictionary));
        Assert.Null(after.Properties.Nested(ImageProperties.GpsDictionary));
        Assert.Equal(before.Image.Pixels, after.Image.Pixels);
        Assert.Equal(before.Properties.Nested(ImageProperties.ExifDictionary)!["LensModel"], after.Properties.Nested(ImageProperties.ExifDictionary)!["LensModel"]);
    }

    [Theory]
    [InlineData("public.png")]
    [InlineData("public.tiff")]
    public void GpsRemovalKeepsPixelsBitIdentical(string type)
    {
        var props = new ImageProperties
        {
            [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 48.85, ["LatitudeRef"] = "N", ["Longitude"] = 2.35, ["LongitudeRef"] = "E" },
            [ImageProperties.TiffDictionary] = new ImageProperties { ["Make"] = "Maker" },
        };
        var data = Codec.Encode([new DecodedFrame(Sample(), props)], type);
        var before = Codec.Decode(data).Frames[0];
        Assert.Equal(48.85, (double)before.Properties.Nested(ImageProperties.GpsDictionary)!["Latitude"]!, 6);
        var stripped = Codec.CopyLosslessly(data, removingGps: true);
        var after = Codec.Decode(stripped).Frames[0];
        Assert.Null(after.Properties.Nested(ImageProperties.GpsDictionary));
        Assert.Equal("Maker", after.Properties.Nested(ImageProperties.TiffDictionary)!["Make"]);
        Assert.Equal(before.Image.Pixels, after.Image.Pixels);
        if (type == "public.tiff") Assert.Equal(data.Length, stripped.Length);   // zeroed in place
    }

    [Fact]
    public void TiffXmpGpsIsBlankedInPlace()
    {
        var tiff = Codec.Encode([new DecodedFrame(Sample(), new ImageProperties())], "public.tiff");
        const string xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF><rdf:Description exif:GPSLatitude=\"48,51.0N\" tiff:Make=\"M\"/></rdf:RDF></x:xmpmeta>";
        var extra = new TiffIfd();
        extra.Entries.Add(ExifData.Bytes(700, TiffType.Byte, System.Text.Encoding.UTF8.GetBytes(xmp)));
        var withXmp = ExifData.AddingTags(tiff, 0, extra)!;
        var stripped = Codec.CopyLosslessly(withXmp, removingGps: true);
        Assert.Equal(withXmp.Length, stripped.Length);
        var text = System.Text.Encoding.UTF8.GetString(ExifData.Parse(stripped)!.Ifd0[700]!.Data);
        Assert.DoesNotContain("GPS", text);
        Assert.Contains("tiff:Make=\"M\"", text);
    }

    [Fact]
    public void JpegRotationRewritesOnlyTheTag()
    {
        var original = Fixture("photo.jpg");
        var oriented = Codec.Decode(original).Frames[0].Image;
        int o = ImageCodec.ComposeOrientation(Codec.FileOrientation(original), 6);   // rotate the upright image clockwise
        var rotated = Codec.CopyLosslessly(original, removingGps: false, orientation: o);
        Assert.True(Math.Abs(rotated.Length - original.Length) <= 300, $"size changed by {rotated.Length - original.Length}");
        var back = Codec.Decode(rotated).Frames[0].Image;
        Assert.Equal(1200, back.Width);
        Assert.True(ImageOps.ApplyingOrientation(oriented, 6).PixelsEqual(back), "pixels are the clockwise rotation of the original");
        Assert.Equal(o, Codec.FileOrientation(rotated));
    }

    [Fact]
    public void JpegWithoutExifGetsAnOrientationTag()
    {
        var img = Make(40, 20, RGBAColor.White, (new RectD(0, 15, 5, 5), RGBAColor.Red));
        var jpeg = Codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.jpeg", 0.9);
        Assert.Equal(1, Codec.FileOrientation(jpeg));
        var rotated = Codec.CopyLosslessly(jpeg, removingGps: false, orientation: 8);
        Assert.True(Math.Abs(rotated.Length - jpeg.Length) <= 300);
        var before = Codec.Decode(jpeg).Frames[0].Image;
        var after = Codec.Decode(rotated).Frames[0].Image;
        Assert.True(ImageOps.ApplyingOrientation(before, 8).PixelsEqual(after));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void PngOrientationMatchesImageOps(int orientation)
    {
        var img = Sample();
        var png = Codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.png");
        var back = Codec.Decode(Codec.CopyLosslessly(png, removingGps: false, orientation: orientation)).Frames[0].Image;
        Assert.True(ImageOps.ApplyingOrientation(img, orientation).PixelsEqual(back));
    }

    [Fact]
    public void MultiFrameTiffRoundTrip()
    {
        var fixture = Codec.Decode(Fixture("frames.tiff"));
        Assert.True(fixture.Frames.Count > 1, "fixture has several pages");
        var back = Codec.Decode(Codec.Encode(fixture.Frames, "public.tiff"));
        Assert.Equal(fixture.Frames.Count, back.Frames.Count);
        for (int i = 0; i < back.Frames.Count; i++)
            Assert.True(fixture.Frames[i].Image.PixelsEqual(back.Frames[i].Image), $"page {i}");

        // Pages of different sizes and their own metadata.
        var pages = new[]
        {
            new DecodedFrame(Sample(), new ImageProperties { [ImageProperties.TiffDictionary] = new ImageProperties { ["Software"] = "One" } }),
            new DecodedFrame(Make(10, 70, RGBAColor.Black), new ImageProperties { [ImageProperties.TiffDictionary] = new ImageProperties { ["Software"] = "Two" } }),
            new DecodedFrame(Make(5, 5, RGBAColor.Yellow), new ImageProperties()),
        };
        var decoded = Codec.Decode(Codec.Encode(pages, "public.tiff"));
        Assert.Equal(3, decoded.Frames.Count);
        Assert.Equal(70, decoded.Frames[1].Image.Height);
        Assert.Equal(pages[0].Image.Pixels, decoded.Frames[0].Image.Pixels);
        Assert.Equal("One", decoded.Frames[0].Properties.Nested(ImageProperties.TiffDictionary)!["Software"]);
        Assert.Equal("Two", decoded.Frames[1].Properties.Nested(ImageProperties.TiffDictionary)!["Software"]);
        // Single-frame formats keep only the first frame, as on macOS.
        Assert.Single(Codec.Decode(Codec.Encode(pages, "public.png")).Frames);
    }

    [Fact]
    public void TiffCompressionIsKept()
    {
        var lzw = new ImageProperties { [ImageProperties.TiffDictionary] = new ImageProperties { ["Compression"] = 5 } };
        var plain = Codec.Encode([new DecodedFrame(Make(64, 64, RGBAColor.White), new ImageProperties())], "public.tiff");
        var packed = Codec.Encode([new DecodedFrame(Make(64, 64, RGBAColor.White), lzw)], "public.tiff");
        Assert.True(packed.Length < plain.Length / 4, $"{packed.Length} vs {plain.Length}");
        Assert.Equal(5, Codec.Decode(packed).Frames[0].Properties.Nested(ImageProperties.TiffDictionary)!["Compression"]);
        Assert.Equal(1, Codec.Decode(plain).Frames[0].Properties.Nested(ImageProperties.TiffDictionary)!["Compression"]);
    }

    private static ImageProperties RichMetadata() => new()
    {
        [ImageProperties.TiffDictionary] = new ImageProperties { ["Make"] = "Maker", ["Model"] = "Model 1", ["Orientation"] = 6 },
        [ImageProperties.ExifDictionary] = new ImageProperties
        {
            ["DateTimeOriginal"] = "2026:01:02 03:04:05", ["ExposureTime"] = 1 / 250.0, ["ISOSpeedRatings"] = new[] { 400 },
            ["UserComment"] = "Ünïcödé note",
        },
        [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 10.5, ["LatitudeRef"] = "S", ["Altitude"] = 12.0 },
        [ImageProperties.IptcDictionary] = new ImageProperties { ["Keywords"] = new[] { "sea", "café" }, ["ObjectName"] = "Title" },
    };

    [Theory]
    [InlineData("public.jpeg")]
    [InlineData("public.png")]
    [InlineData("public.tiff")]
    public void MetadataIsWrittenAndRead(string type)
    {
        var props = ImageCodec.SettingDpi(144, RichMetadata());
        var back = Codec.Decode(Codec.Encode([new DecodedFrame(Sample(), props)], type, 0.9)).Frames[0].Properties;
        Assert.Equal(144.0, back[ImageProperties.DpiWidth]);
        Assert.Equal(1, back[ImageProperties.Orientation]);
        var tiff = back.Nested(ImageProperties.TiffDictionary)!;
        Assert.Equal("Maker", tiff["Make"]);
        Assert.Equal("Model 1", tiff["Model"]);
        Assert.Equal(1, tiff["Orientation"]);   // pixels are written upright
        var exif = back.Nested(ImageProperties.ExifDictionary)!;
        Assert.Equal("2026:01:02 03:04:05", exif["DateTimeOriginal"]);
        Assert.Equal(1 / 250.0, (double)exif["ExposureTime"]!, 9);
        Assert.Equal(new[] { 400 }, exif["ISOSpeedRatings"]);
        Assert.Equal("Ünïcödé note", exif["UserComment"]);
        Assert.Equal((long)Sample().Width, exif["PixelXDimension"]);
        var gps = back.Nested(ImageProperties.GpsDictionary)!;
        Assert.Equal(10.5, (double)gps["Latitude"]!, 6);
        Assert.Equal("S", gps["LatitudeRef"]);
        Assert.Equal(12.0, (double)gps["Altitude"]!, 6);
        if (type != "public.png")   // PNG has no IPTC block (keywords in PNG: see PROGRESS.md)
        {
            var iptc = back.Nested(ImageProperties.IptcDictionary)!;
            Assert.Equal(new[] { "sea", "café" }, iptc["Keywords"]);
            Assert.Equal("Title", iptc["ObjectName"]);
        }
    }

    [Theory]
    [InlineData("public.jpeg")]
    [InlineData("public.png")]
    [InlineData("public.tiff")]
    [InlineData("com.microsoft.bmp")]
    public void DpiIsWrittenAndDefaultsTo72(string type)
    {
        var img = Make(20, 20, RGBAColor.White);
        var at300 = Codec.Decode(Codec.Encode([new DecodedFrame(img, ImageCodec.SettingDpi(300, new ImageProperties()))], type)).Frames[0];
        Assert.Equal(300.0, ImageCodec.Dpi(at300.Properties));
        var plain = Codec.Decode(Codec.Encode([new DecodedFrame(img, new ImageProperties())], type)).Frames[0];
        Assert.Equal(72.0, ImageCodec.Dpi(plain.Properties));
    }

    [Fact]
    public void FixtureMetadataMatchesImageIOKeys()
    {
        var f = Codec.Decode(Fixture("photo.jpg")).Frames[0].Properties;
        Assert.Equal(800, f[ImageProperties.PixelWidth]);
        Assert.Equal(1200, f[ImageProperties.PixelHeight]);
        Assert.Equal(1, f[ImageProperties.Orientation]);
        Assert.Equal(1, f.Nested(ImageProperties.TiffDictionary)!["Orientation"]);
        Assert.Equal("Fixture Lens", f.Nested(ImageProperties.ExifDictionary)!["LensModel"]);
        Assert.Equal("N", f.Nested(ImageProperties.GpsDictionary)!["LatitudeRef"]);
        Assert.Equal(8, f[ImageProperties.Depth]);
        Assert.Equal("RGB", f[ImageProperties.ColorModel]);
        Assert.Equal(false, f[ImageProperties.HasAlpha]);
        Assert.Equal(6, Codec.FileOrientation(Fixture("photo.jpg")));

        var png = Codec.Decode(Fixture("transparent.png"));
        Assert.Equal("public.png", png.Type);
        Assert.Equal(true, png.Frames[0].Properties[ImageProperties.HasAlpha]);
        // The fixture's eXIf chunk (written by ImageIO) holds only an EXIF directory: colour space and pixel size.
        var pngExif = png.Frames[0].Properties.Nested(ImageProperties.ExifDictionary)!;
        Assert.Equal(800L, pngExif["PixelXDimension"]);
        Assert.Equal(600L, pngExif["PixelYDimension"]);
        Assert.Null(png.Frames[0].Properties.Nested(ImageProperties.TiffDictionary));
    }

    [Fact]
    public void AnimatedGifRoundTrip()
    {
        var frames = new List<DecodedFrame>();
        for (int i = 0; i < 3; i++)
        {
            var img = ImageOps.Clear(Make(16, 12, i == 1 ? RGBAColor.Red : RGBAColor.Yellow, (new RectD(i * 4, 2, 4, 4), RGBAColor.Black)),
                new RectD(12, 8, 4, 4), elliptical: false, inverted: false);
            frames.Add(new DecodedFrame(img, new ImageProperties { ["{GIF}"] = new ImageProperties { ["DelayTime"] = 0.2 + i * 0.1 } }));
        }
        var container = new ImageProperties { ["{GIF}"] = new ImageProperties { ["LoopCount"] = 0 } };
        var back = Codec.Decode(Codec.Encode(frames, "com.compuserve.gif", null, container));
        Assert.Equal("com.compuserve.gif", back.Type);
        Assert.Equal(3, back.Frames.Count);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(frames[i].Image.PixelsEqual(back.Frames[i].Image), $"frame {i}");
            Assert.Equal(0.2 + i * 0.1, (double)back.Frames[i].Properties.Nested("{GIF}")!["DelayTime"]!, 6);
        }
        Assert.Equal(0, back.Container.Nested("{GIF}")!["LoopCount"]);
    }

    [Fact]
    public void ExportFormatsFollowPreviewOrder()
    {
        var ids = Codec.ExportFormats.Select(f => f.Identifier).Where(i => i != "public.heic").ToArray();
        Assert.Equal(new[] { "public.jpeg", "public.png", "public.tiff", "com.compuserve.gif", "com.microsoft.bmp" }, ids);
        var jpeg = Codec.Format("public.jpeg")!;
        Assert.True(jpeg.SupportsQuality);
        Assert.False(jpeg.SupportsAlpha);
        Assert.True(Codec.Format("public.tiff")!.SupportsMultipleFrames);
        Assert.True(Codec.CanWrite("public.png"));
        Assert.False(Codec.CanWrite("com.adobe.photoshop-image"));
        Assert.Throws<PreviewException>(() => Codec.Encode([], "public.png"));
        var e = Assert.Throws<PreviewException>(() => Codec.Encode([new DecodedFrame(Make(2, 2, RGBAColor.White), new ImageProperties())], "com.adobe.photoshop-image"));
        Assert.Equal(PreviewErrorKind.Unwritable, e.Kind);
    }

    private static readonly byte[] FakeHeic = [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0, (byte)'m', (byte)'i', (byte)'f', (byte)'1', (byte)'h', (byte)'e', (byte)'i', (byte)'c'];

    [Fact]
    public void HeicIsWrittenWhenTheCodecExistsElseExplained()
    {
        if (Codec.Format("public.heic") != null)
        {
            var img = Make(32, 32, new RGBAColor(0.2, 0.4, 0.6));
            var back = Codec.Decode(Codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.heic", 0.9));
            Assert.Equal("public.heic", back.Type);
            Assert.Equal(32, back.Frames[0].Image.Width);
        }
        else
        {
            var e = Assert.Throws<PreviewException>(() => Codec.Decode(FakeHeic));
            Assert.Equal(PreviewErrorKind.Unreadable, e.Kind);
            Assert.Contains("HEIF Image Extensions", e.Message);
        }
    }

    [Fact]
    public void UnreadableDataGivesPreviewErrors()
    {
        var e = Assert.Throws<PreviewException>(() => Codec.Decode([1, 2, 3, 4, 5, 6, 7, 8]));
        Assert.Equal(PreviewErrorKind.Unreadable, e.Kind);
        Assert.Equal("The file is not an image that can be opened.", e.Message);
        Assert.Throws<PreviewException>(() => Codec.Decode([]));
        Assert.Contains("Webp Image Extensions", Formats.MissingCodecMessage("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Contains("AV1", Formats.MissingCodecMessage([0, 0, 0, 0x18, .. "ftypavif"u8]));
        Assert.Null(Formats.MissingCodecMessage("GIF89a"u8));
    }

    [Fact]
    public void WebPMetadataIsPatchedInPlace()
    {
        // A WebP container with a placeholder bitstream: the lossless path never decodes pixels.
        var gps = new ImageProperties { [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 1.5, ["LatitudeRef"] = "N" } };
        var exifIfd = ExifDictionary.Build(gps, 1, 1, 72);
        var exif = ExifData.Serialize(exifIfd);
        var xmp = System.Text.Encoding.UTF8.GetBytes("<rdf:Description exif:GPSLatitude=\"1,30N\" dc:x=\"y\"/>");
        var body = new MemoryStream();
        void Chunk(string cc, byte[] d)
        {
            body.Write(System.Text.Encoding.ASCII.GetBytes(cc));
            body.Write(BitConverter.GetBytes(d.Length));
            body.Write(d);
            if (d.Length % 2 == 1) body.WriteByte(0);
        }
        Chunk("VP8L", [0x2F, 0, 0, 0, 0]);
        Chunk("EXIF", exif);
        Chunk("XMP ", xmp);
        var file = new MemoryStream();
        file.Write("RIFF"u8);
        file.Write(BitConverter.GetBytes((int)body.Length + 4));
        file.Write("WEBP"u8);
        file.Write(body.ToArray());
        var webp = file.ToArray();

        var stripped = Codec.CopyLosslessly(webp, removingGps: true);
        Assert.Equal(webp.Length, stripped.Length);
        var chunks = FileMetadata.RiffChunks(stripped).ToDictionary(c => c.FourCC);
        var exifBack = ExifData.Parse(stripped.AsSpan(chunks["EXIF"].Offset, chunks["EXIF"].Length))!;
        Assert.False(exifBack.HasGps);
        var xmpBack = System.Text.Encoding.UTF8.GetString(stripped, chunks["XMP "].Offset, chunks["XMP "].Length);
        Assert.DoesNotContain("GPS", xmpBack);
        Assert.Contains("dc:x=\"y\"", xmpBack);
        Assert.Equal(webp.AsSpan(chunks["VP8L"].Offset, 5).ToArray(), stripped.AsSpan(chunks["VP8L"].Offset, 5).ToArray());
        // The orientation tag exists (Build writes it), so rotation is a 2-byte patch too.
        var rotated = Codec.CopyLosslessly(webp, removingGps: false, orientation: 6);
        Assert.Equal(webp.Length, rotated.Length);
    }

    [Theory]
    [InlineData("public.png")]
    [InlineData("public.jpeg")]
    public void EmbeddedProfilesAreConvertedToSrgb(string type)
    {
        // A test profile whose red primary is sRGB's blue (and vice versa): stored pure red must display as blue.
        var profile = TestIcc.SwappedPrimaries("Swapped Test Profile");
        var red = Make(16, 16, new RGBAColor(1, 0, 0));   // pure red (RGBAColor.Red is the system red)
        var data = Codec.Encode([new DecodedFrame(red, new ImageProperties())], type, 1.0);
        data = type == "public.png" ? TestIcc.EmbedInPng(data, profile) : TestIcc.EmbedInJpeg(data, profile);
        var frame = Codec.Decode(data).Frames[0];
        var px = Pixel(frame.Image, 8, 8);
        // Not exactly (0, 0, 255): the test profile's gamma 2.2 curve and rounded colourants differ slightly from sRGB.
        Assert.True(px[0] < 64 && px[1] < 80 && px[2] > 215, $"pixel {px[0]},{px[1]},{px[2]}");
        var untagged = Pixel(Codec.Decode(Codec.Encode([new DecodedFrame(red, new ImageProperties())], type, 1.0)).Frames[0].Image, 8, 8);
        Assert.True(untagged[0] > 240 && untagged[2] < 16, "without a profile the pixel stays red");
        Assert.Equal("Swapped Test Profile", frame.Properties[ImageProperties.ProfileName]);
        Assert.Equal("RGB", frame.Properties[ImageProperties.ColorModel]);
    }
}
