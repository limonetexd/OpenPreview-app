using System.Globalization;
using OpenPreview.Imaging;
using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>
/// Tools › Show Inspector for images (InspectorController in Inspector.swift): General Info, More Info groups, Keywords
/// with Preview's undo names, Annotations, and the location actions.
/// </summary>
public class InspectorTests
{
    private static ImageDocument Doc(ImageProperties? props = null, int w = 300, int h = 200)
    {
        var doc = ImageDocument.FromImage(TestImages.Make(w, h, RGBAColor.White), WicImageCodec.Shared, props, "photo.jpg");
        doc.FileType = "public.jpeg";
        return doc;
    }

    private static ImageProperties WithIptc(params string[] keywords) => new()
    {
        [ImageProperties.IptcDictionary] = new ImageProperties { ["Keywords"] = keywords, ["ObjectName"] = "Title" },
    };

    [Fact]
    public void GeneralInfoForAnImage()
    {
        var props = ImageCodec.SettingDpi(144, new ImageProperties { [ImageProperties.ColorModel] = "RGB", [ImageProperties.ProfileName] = "sRGB IEC61966-2.1" });
        var doc = Doc(props);
        var created = new DateTime(2026, 3, 4, 10, 5, 0);
        var rows = InspectorModel.General(doc, new InspectorModel.FileFacts(33734, created, created.AddDays(1)), CultureInfo.InvariantCulture);
        var d = rows.ToDictionary(r => r.Key, r => r.Value);
        Assert.Equal("photo.jpg", d["File name:"]);
        Assert.Equal("JPEG image", d["Document type:"]);
        Assert.Equal("32.9 KB", d["File size:"]);
        Assert.Equal(created.ToString("g", CultureInfo.InvariantCulture), d["Creation date:"]);
        Assert.Equal("300 × 200 pixels", d["Image size:"]);
        Assert.Equal("144 pixels/inch", d["Image DPI:"]);
        Assert.Equal("RGB", d["Color model:"]);
        Assert.Equal("sRGB IEC61966-2.1", d["Color profile:"]);
        Assert.Equal(["File name:", "Document type:", "File size:", "Creation date:", "Modification date:", "Image size:",
            "Image DPI:", "Color model:", "Color profile:"], rows.Select(r => r.Key));
        // A new document has no file facts.
        var untitled = InspectorModel.General(ImageDocument.FromImage(TestImages.Make(2, 2, RGBAColor.White), WicImageCodec.Shared), null, CultureInfo.InvariantCulture);
        Assert.DoesNotContain(untitled, r => r.Key == "File size:");
        Assert.Contains(untitled, r => r.Key == "Color profile:" && r.Value == "-");
    }

    [Theory]
    [InlineData("public.jpeg", "JPEG image")]
    [InlineData("public.png", "PNG image")]
    [InlineData("public.tiff", "TIFF image")]
    [InlineData("com.compuserve.gif", "GIF image")]
    [InlineData("com.microsoft.bmp", "Windows BMP image")]
    [InlineData("public.heic", "HEIC image")]
    [InlineData("org.webmproject.webp", "WebP image")]
    [InlineData(null, "-")]
    public void DocumentTypeDescriptions(string? uti, string text) => Assert.Equal(text, InspectorModel.TypeDescription(uti));

    [Fact]
    public void MoreInfoGroupsNestedDictionariesInPreviewsOrder()
    {
        var props = new ImageProperties
        {
            ["PixelWidth"] = 300, ["DPIWidth"] = 72.0,
            ["{GPS}"] = new ImageProperties { ["Latitude"] = 40.5, ["LatitudeRef"] = "N" },
            ["{MakerZ}"] = new ImageProperties { ["X"] = 1 },
            ["{TIFF}"] = new ImageProperties { ["Model"] = "Cam", ["Make"] = "Maker" },
            ["{Exif}"] = new ImageProperties { ["ISOSpeedRatings"] = new[] { 100, 200 }, ["ExposureTime"] = 0.01 },
            ["{IPTC}"] = new ImageProperties { ["Keywords"] = new[] { "a", "b" } },
        };
        var f = new ImageFrame(new RGBABuffer(1, 1), props);
        Assert.Equal(["General", "Exif", "TIFF", "GPS", "IPTC", "MakerZ"], InspectorModel.MetadataGroups(f));
        Assert.Equal([("DPIWidth", "72"), ("PixelWidth", "300")], InspectorModel.MetadataRows(f, "General"));
        Assert.Equal([("ExposureTime", "0.01"), ("ISOSpeedRatings", "100, 200")], InspectorModel.MetadataRows(f, "Exif"));
        Assert.Equal([("Make", "Maker"), ("Model", "Cam")], InspectorModel.MetadataRows(f, "TIFF"));
        Assert.Empty(InspectorModel.MetadataRows(f, "Nope"));
    }

    [Fact]
    public void KeywordsAddRenameAndRemoveWithUndoNames()
    {
        var doc = Doc();
        Assert.Empty(InspectorModel.Keywords(doc.CurrentFrame!));
        Assert.Equal(KeywordResult.Changed, InspectorModel.AddKeyword(doc, " sea "));
        Assert.Equal("Add Keyword", doc.UndoManager.UndoActionName);
        Assert.Equal(["sea"], InspectorModel.Keywords(doc.CurrentFrame!));
        Assert.Equal(KeywordResult.Duplicate, InspectorModel.AddKeyword(doc, "sea"));
        Assert.Equal(KeywordResult.Unchanged, InspectorModel.AddKeyword(doc, "  "));
        Assert.Equal(KeywordResult.Changed, InspectorModel.AddKeyword(doc, "sky"));
        Assert.Equal(KeywordResult.Changed, InspectorModel.RenameKeyword(doc, 0, "ocean"));
        Assert.Equal("Rename Keyword", doc.UndoManager.UndoActionName);
        Assert.Equal(["ocean", "sky"], InspectorModel.Keywords(doc.CurrentFrame!));
        Assert.Equal(KeywordResult.Duplicate, InspectorModel.RenameKeyword(doc, 0, "sky"));
        Assert.Equal(KeywordResult.Unchanged, InspectorModel.RenameKeyword(doc, 0, "ocean"));
        Assert.Equal(KeywordResult.Changed, InspectorModel.AddKeyword(doc, "sun"));
        Assert.True(InspectorModel.RemoveKeywords(doc, [0, 2]));
        Assert.Equal("Remove Keywords", doc.UndoManager.UndoActionName);
        Assert.Equal(["sky"], InspectorModel.Keywords(doc.CurrentFrame!));
        Assert.True(InspectorModel.RemoveKeywords(doc, [0]));
        Assert.Equal("Remove Keyword", doc.UndoManager.UndoActionName);
        Assert.False(doc.CurrentFrame!.Properties.Nested(ImageProperties.IptcDictionary)?.ContainsKey("Keywords") ?? false);
        Assert.False(InspectorModel.RemoveKeywords(doc, []));
        doc.Undo();
        Assert.Equal(["sky"], InspectorModel.Keywords(doc.CurrentFrame!));
    }

    [Fact]
    public void RenamingToNothingRemovesTheKeyword()
    {
        var doc = Doc(WithIptc("a", "b"));
        Assert.Equal(KeywordResult.Changed, InspectorModel.RenameKeyword(doc, 0, " "));
        Assert.Equal(["b"], InspectorModel.Keywords(doc.CurrentFrame!));
        Assert.Equal("Rename Keyword", doc.UndoManager.UndoActionName);
        Assert.Equal("Title", doc.CurrentFrame!.Properties.Nested(ImageProperties.IptcDictionary)!["ObjectName"]);
    }

    [Fact]
    public void LocationInfo()
    {
        var gps = new ImageProperties { ["Latitude"] = 40.4, ["LatitudeRef"] = "N", ["Longitude"] = 3.7, ["LongitudeRef"] = "W" };
        var doc = Doc(new ImageProperties { [ImageProperties.GpsDictionary] = gps });
        Assert.Equal((40.4, -3.7), InspectorModel.Location(doc.CurrentFrame!));
        Assert.True(InspectorModel.RemoveLocationInfo(doc));
        Assert.Equal("Remove Location Info", doc.UndoManager.UndoActionName);
        Assert.Null(InspectorModel.Location(doc.CurrentFrame!));
        Assert.False(doc.CurrentFrame!.Properties.ContainsKey(ImageProperties.GpsDictionary));
        Assert.False(InspectorModel.RemoveLocationInfo(doc));
        doc.Undo();
        Assert.NotNull(InspectorModel.Location(doc.CurrentFrame!));
    }

    [Fact]
    public void AnnotationRowsListTheMarkup()
    {
        var doc = Doc();
        Assert.Empty(InspectorModel.Annotations(doc.CurrentFrame!));
        doc.Edit("Add", f =>
        {
            f.Markup.Add(new MarkupShape(MarkupKind.Rectangle, new RectD(1, 1, 10, 10)));
            f.Markup.Add(new MarkupShape(MarkupKind.Text, new RectD(1, 1, 50, 20)) { Text = "hi" });
            return true;
        });
        Assert.Equal([("Rectangle", ""), ("Text", "hi")], InspectorModel.Annotations(doc.CurrentFrame!));
    }
}
