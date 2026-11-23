using PreviewCore;
using PreviewCore.Metadata;

namespace PreviewCore.Tests;

/// <summary>
/// EXIF/TIFF structure, JPEG/PNG container rewriting and XMP edits used by the lossless save paths (M2).
/// Not ports of Swift tests: on macOS ImageIO did this.
/// </summary>
public class MetadataTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static ExifData PhotoExif()
    {
        var (segments, _) = JpegFile.Parse(Fixture("photo.jpg"))!.Value;
        return ExifData.Parse(segments.Single(s => s.IsExif).ExifBlob)!;
    }

    [Fact]
    public void ParsesFixtureExifAndGps()
    {
        var props = new ImageProperties();
        ExifDictionary.AddTo(props, PhotoExif());
        var tiff = props.Nested(ImageProperties.TiffDictionary)!;
        var exif = props.Nested(ImageProperties.ExifDictionary)!;
        var gps = props.Nested(ImageProperties.GpsDictionary)!;
        Assert.Equal(6, tiff["Orientation"]);
        Assert.Equal("Fixture Lens", exif["LensModel"]);
        Assert.Equal(1200L, exif["PixelXDimension"]);
        Assert.Equal("N", gps["LatitudeRef"]);
        Assert.Equal(37 + 19 / 60.0 + 48 / 3600.0, (double)gps["Latitude"]!, 9);
        Assert.Equal("W", gps["LongitudeRef"]);
        Assert.Equal(122 + 1 / 60.0 + 48 / 3600.0, (double)gps["Longitude"]!, 9);
    }

    [Fact]
    public void BuildAndParseRoundTrip()
    {
        var props = new ImageProperties
        {
            [ImageProperties.TiffDictionary] = new ImageProperties { ["Make"] = "Maker", ["Orientation"] = 6 },
            [ImageProperties.ExifDictionary] = new ImageProperties { ["ExposureTime"] = 1 / 125.0, ["DateTimeOriginal"] = "2026:01:02 03:04:05", ["ISOSpeedRatings"] = new[] { 200 } },
            [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 37.3, ["LatitudeRef"] = "N", ["TimeStamp"] = "12:34:56" },
        };
        foreach (bool big in new[] { false, true })
        {
            var blob = ExifData.Serialize(ExifDictionary.Build(props, 640, 480, 144, big), big);
            var back = new ImageProperties();
            ExifDictionary.AddTo(back, ExifData.Parse(blob)!);
            var tiff = back.Nested(ImageProperties.TiffDictionary)!;
            Assert.Equal("Maker", tiff["Make"]);
            Assert.Equal(1, tiff["Orientation"]);            // pixels are written upright
            Assert.Equal(144.0, tiff["XResolution"]);
            var exif = back.Nested(ImageProperties.ExifDictionary)!;
            Assert.Equal(1 / 125.0, (double)exif["ExposureTime"]!, 12);
            Assert.Equal("2026:01:02 03:04:05", exif["DateTimeOriginal"]);
            Assert.Equal(new[] { 200 }, exif["ISOSpeedRatings"]);
            Assert.Equal(640L, exif["PixelXDimension"]);
            Assert.Equal(new[] { 2, 3, 2 }, exif["ExifVersion"]);
            var gps = back.Nested(ImageProperties.GpsDictionary)!;
            Assert.Equal(37.3, (double)gps["Latitude"]!, 9);
            Assert.Equal("N", gps["LatitudeRef"]);
            Assert.Equal("12:34:56", gps["TimeStamp"]);
            Assert.Equal(new[] { 2, 2, 0, 0 }, gps["GPSVersion"]);
        }
    }

    [Fact]
    public void OrientationPatchKeepsSize()
    {
        var exif = PhotoExif();
        var patched = exif.WithShortInPlace(274, 3)!;
        Assert.Equal(exif.Source.Length, patched.Length);
        Assert.Equal(3, ExifData.DecodeValue(ExifData.Parse(patched)!.Ifd0[274]!, exif.BigEndian));
        Assert.Null(exif.WithShortInPlace(999, 1));
    }

    [Fact]
    public void GpsRemovalZeroesValuesInPlace()
    {
        var exif = PhotoExif();
        var latitude = exif.GpsIfd![2]!.Data;
        var stripped = exif.WithoutGpsInPlace();
        Assert.Equal(exif.Source.Length, stripped.Length);
        Assert.False(stripped.AsSpan().IndexOf(latitude) >= 0, "latitude bytes still present");
        var props = new ImageProperties();
        ExifDictionary.AddTo(props, ExifData.Parse(stripped)!);
        Assert.Null(props.Nested(ImageProperties.GpsDictionary));
        Assert.Equal("Fixture Lens", props.Nested(ImageProperties.ExifDictionary)!["LensModel"]);
    }

    [Fact]
    public void LosslessJpegKeepsScanDataAndSize()
    {
        var original = Fixture("photo.jpg");
        var (_, scan) = JpegFile.Parse(original)!.Value;
        var noGps = LosslessEdit.Jpeg(original, removeGps: true, orientation: null)!;
        Assert.Equal(original.Length, noGps.Length);
        Assert.Equal(scan, JpegFile.Parse(noGps)!.Value.Scan);
        var rotated = LosslessEdit.Jpeg(original, removeGps: false, orientation: 3)!;
        Assert.Equal(original.Length, rotated.Length);
        var (segs, scan2) = JpegFile.Parse(rotated)!.Value;
        Assert.Equal(scan, scan2);
        var exif = ExifData.Parse(segs.Single(s => s.IsExif).ExifBlob)!;
        Assert.True(exif.BigEndian);   // the fixture was written by ImageIO in Motorola order
        Assert.Equal(3, exif.Value(exif.Ifd0[274]!));
    }

    [Fact]
    public void LosslessJpegAddsExifWhenMissing()
    {
        var (segments, scan) = JpegFile.Parse(Fixture("photo.jpg"))!.Value;
        var bare = JpegFile.Build(segments.Where(s => !s.IsExif), scan)!;
        var rotated = LosslessEdit.Jpeg(bare, removeGps: false, orientation: 6)!;
        var (segs, scan2) = JpegFile.Parse(rotated)!.Value;
        Assert.Equal(scan, scan2);
        var exif = ExifData.Parse(segs.Single(s => s.IsExif).ExifBlob)!;
        Assert.Equal(6, ExifData.DecodeValue(exif.Ifd0[274]!, exif.BigEndian));
        Assert.Equal(JpegSegment.App0, segs[0].Marker);   // EXIF goes after JFIF
    }

    [Fact]
    public void PngGpsRemovalRewritesChunksWithValidCrc()
    {
        var gpsProps = new ImageProperties { [ImageProperties.GpsDictionary] = new ImageProperties { ["Latitude"] = 10.5, ["LatitudeRef"] = "S" } };
        var exifBlob = ExifData.Serialize(ExifDictionary.Build(gpsProps, 800, 600, 72));
        var chunks = PngFile.Parse(Fixture("transparent.png"))!;
        chunks.RemoveAll(c => c.Type == "eXIf");
        chunks.Insert(1, new PngChunk("eXIf", exifBlob));
        chunks.Insert(2, PngFile.XmpChunk("<x:xmpmeta><rdf:Description exif:GPSLatitude=\"10,30S\" tiff:Make=\"M\"/></x:xmpmeta>"));
        var png = PngFile.Build(chunks);

        var cleaned = LosslessEdit.PngRemoveGps(png)!;
        var back = PngFile.Parse(cleaned)!;   // parse succeeds only with consistent lengths
        var props = new ImageProperties();
        ExifDictionary.AddTo(props, ExifData.Parse(back.Single(c => c.Type == "eXIf").Data)!);
        Assert.Null(props.Nested(ImageProperties.GpsDictionary));
        var xmp = PngFile.XmpText(back.Single(c => c.IsXmp))!;
        Assert.DoesNotContain("GPS", xmp);
        Assert.Contains("tiff:Make=\"M\"", xmp);
        Assert.Equal(chunks.Where(c => c.Type == "IDAT").SelectMany(c => c.Data), back.Where(c => c.Type == "IDAT").SelectMany(c => c.Data));
        Assert.Equal(png.Length - "exif:GPSLatitude=\"10,30S\" ".Length, cleaned.Length);
    }

    [Fact]
    public void XmpEdits()
    {
        const string attr = "<rdf:Description exif:GPSLatitude='1,2N' exif:GPSLongitude=\"3,4E\" tiff:Orientation=\"6\" dc:x=\"y\"/>";
        var a = Xmp.RemoveGps(attr);
        Assert.False(Xmp.ContainsGps(a));
        Assert.Contains("dc:x=\"y\"", a);
        Assert.Contains("tiff:Orientation=\"1\"", Xmp.SetOrientation(a, 1));
        const string elem = "<exif:GPSAltitude>12/1</exif:GPSAltitude><exif:GPSTimeStamp/><tiff:Orientation>8</tiff:Orientation>";
        var e = Xmp.RemoveGps(elem);
        Assert.Equal("<tiff:Orientation>8</tiff:Orientation>", e);
        Assert.Equal("<tiff:Orientation>3</tiff:Orientation>", Xmp.SetOrientation(e, 3));
    }

    [Fact]
    public void Crc32AndRationals()
    {
        Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));
        Assert.Equal((1u, 125u), ExifData.ToRational(1 / 125.0));
        Assert.Equal((373u, 10u), ExifData.ToRational(37.3));
        Assert.Equal((72u, 1u), ExifData.ToRational(72));
        Assert.Equal((unchecked((uint)-3), 2u), ExifData.ToSRational(-1.5));
    }

    [Fact]
    public void RejectsGarbage()
    {
        Assert.Null(ExifData.Parse([1, 2, 3]));
        Assert.Null(ExifData.Parse("XX\0*\0\0\0\b"u8));
        Assert.Null(JpegFile.Parse([0xFF, 0xD8, 0xFF, 0xE1, 0xFF, 0xFF]));   // segment longer than the data
        Assert.Null(PngFile.Parse([1, 2, 3, 4]));
        Assert.Null(LosslessEdit.Jpeg([0, 1, 2, 3], true, null));
        // A damaged directory pointer is skipped, not fatal.
        var blob = ExifData.Serialize(ExifDictionary.Build(new ImageProperties(), 1, 1, 72));
        blob[4] = 0xF0;
        Assert.NotNull(ExifData.Parse(blob));
    }
}

/// <summary>IPTC, ICC, XMP in-place blanking and multi-page TIFF directories (M2).</summary>
public class MetadataExtraTests
{
    [Fact]
    public void IptcRoundTripThroughPhotoshopResources()
    {
        var iptc = new ImageProperties
        {
            ["Keywords"] = new[] { "sea", "café", "日本" },
            ["ObjectName"] = "Title",
            ["By-line"] = new[] { "Someone" },
            ["Unknown"] = "ignored",
        };
        var irb = PhotoshopResources.Build([new PhotoshopResource(0x03ED, "", [1, 2, 3]), new PhotoshopResource(PhotoshopResources.IptcId, "", Iptc.Build(iptc))]);
        var resources = PhotoshopResources.Parse(irb);
        Assert.Equal([0x03ED, PhotoshopResources.IptcId], resources.Select(r => r.Id));
        Assert.Equal([1, 2, 3], resources[0].Data);
        var back = Iptc.Parse(resources[1].Data)!;
        Assert.Equal(new[] { "sea", "café", "日本" }, back["Keywords"]);
        Assert.Equal("Title", back["ObjectName"]);
        Assert.Equal(new[] { "Someone" }, back["By-line"]);
        Assert.False(back.ContainsKey("Unknown"));
        Assert.True(Iptc.HasValues(iptc));
        Assert.False(Iptc.HasValues(new ImageProperties { ["Unknown"] = "x" }));
        Assert.Null(Iptc.Parse([0x1C, 1, 90, 0, 3, 0x1B, 0x25, 0x47]));   // envelope only
    }

    [Fact]
    public void IptcWithoutCharsetFallsBackToLatin1()
    {
        byte[] iim = [0x1C, 2, 5, 0, 4, (byte)'c', (byte)'a', (byte)'f', 0xE9];
        Assert.Equal("café", Iptc.Parse(iim)!["ObjectName"]);
    }

    private static byte[] Profile(string tagType, byte[] tagData, string space = "RGB ")
    {
        var p = new byte[132 + 12 + tagData.Length];
        "acsp"u8.CopyTo(p.AsSpan(36));
        System.Text.Encoding.ASCII.GetBytes(space).CopyTo(p, 16);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(128), 1);
        "desc"u8.CopyTo(p.AsSpan(132));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(136), 144);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(140), (uint)tagData.Length);
        tagData.CopyTo(p, 144);
        System.Text.Encoding.ASCII.GetBytes(tagType).CopyTo(p, 144);
        return p;
    }

    [Fact]
    public void IccDescriptionV2AndV4()
    {
        byte[] v2 = [.. "desc"u8, 0, 0, 0, 0, 0, 0, 0, 10, .. "Display P3"u8];
        Assert.Equal("Display P3", Icc.Description(Profile("desc", v2)));
        var text = System.Text.Encoding.BigEndianUnicode.GetBytes("Mon profil");
        byte[] mluc = [.. "mluc"u8, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 12, .. "fr"u8, .. "FR"u8, 0, 0, 0, (byte)text.Length, 0, 0, 0, 28, .. text];
        Assert.Equal("Mon profil", Icc.Description(Profile("mluc", mluc)));
        Assert.Equal("CMYK", Icc.ColorModel(Profile("desc", v2, "CMYK")));
        Assert.Null(Icc.Description([1, 2, 3]));
    }

    [Fact]
    public void BlankGpsKeepsByteLength()
    {
        var xmp = System.Text.Encoding.UTF8.GetBytes("<rdf:Description exif:GPSLatitude=\"1,2N\" dc:title=\"Été\"><exif:GPSAltitude>3/1</exif:GPSAltitude></rdf:Description>");
        var blanked = Xmp.BlankGps(xmp);
        Assert.Equal(xmp.Length, blanked.Length);
        var s = System.Text.Encoding.UTF8.GetString(blanked);
        Assert.False(Xmp.ContainsGps(s));
        Assert.Contains("dc:title=\"Été\"", s);
    }

    [Fact]
    public void TiffChainAndAddingTags()
    {
        // Three pages chained IFD0 -> IFD1 -> IFD2.
        var p2 = new TiffIfd();
        p2.Entries.Add(ExifData.Ascii(305, "Third"));
        var p1 = new TiffIfd { Next = p2 };
        p1.Entries.Add(ExifData.Ascii(305, "Second"));
        var blob = SerializeChain([p1, p2]);
        var exif = ExifData.Parse(blob)!;
        Assert.Equal(3, exif.Chain.Count());

        var extra = new TiffIfd();
        extra.Entries.Add(ExifData.Ascii(271, "Maker"));
        extra.Entries.Add(ExifData.Ascii(305, "ignored: page has it"));
        extra.SubIfds[ExifData.GpsIfdPointer] = new TiffIfd();
        extra.SubIfds[ExifData.GpsIfdPointer].Entries.Add(ExifData.Rationals(2, [1, 2, 3]));
        var added = ExifData.AddingTags(blob, 1, extra)!;
        var back = ExifData.Parse(added)!;
        var pages = back.Chain.ToList();
        Assert.Equal(3, pages.Count);
        Assert.Equal("Maker", back.Value(pages[1][271]!));
        Assert.Equal("Second", back.Value(pages[1][305]!));
        Assert.Equal("Third", back.Value(pages[2][305]!));
        Assert.True(back.HasGps);
        var cleaned = ExifData.Parse(back.WithoutGpsInPlace())!;
        Assert.False(cleaned.HasGps);
        Assert.Equal(3, cleaned.Chain.Count());
        Assert.Null(back.WithShortInPlace(274, 1));   // pages without an Orientation tag can't be patched in place
    }

    /// <summary>IFD0 (empty but valid) followed by the given pages, little-endian.</summary>
    private static byte[] SerializeChain(TiffIfd[] pages)
    {
        var ifd0 = new TiffIfd();
        ifd0.Entries.Add(ExifData.Ascii(305, "First"));
        var first = ExifData.Serialize(ifd0);
        // Append each page with AddingTags-style manual linking: serialise standalone, then rebase by appending.
        var buf = new List<byte>(first);
        int prevNextField = 8 + 2 + 12;   // IFD0 has one entry at offset 8
        foreach (var page in pages)
        {
            if (buf.Count % 2 == 1) buf.Add(0);
            int at = buf.Count;
            var entry = page.Entries[0];
            // count, one ASCII entry pointing to data after the directory, next = 0
            int dataAt = at + 2 + 12 + 4;
            buf.AddRange(BitConverter.GetBytes((ushort)1));
            buf.AddRange(BitConverter.GetBytes(entry.Tag));
            buf.AddRange(BitConverter.GetBytes((ushort)entry.Type));
            buf.AddRange(BitConverter.GetBytes(entry.Count));
            buf.AddRange(entry.Data.Length <= 4 ? [.. entry.Data, .. new byte[4 - entry.Data.Length]] : BitConverter.GetBytes((uint)dataAt));
            int nextField = buf.Count;
            buf.AddRange(BitConverter.GetBytes(0u));
            if (entry.Data.Length > 4) buf.AddRange(entry.Data);
            var arr = BitConverter.GetBytes((uint)at);
            for (int k = 0; k < 4; k++) buf[prevNextField + k] = arr[k];
            prevNextField = nextField;
        }
        return buf.ToArray();
    }
}
