using PreviewCore;

namespace OpenPreview.Pdf.Tests;

/// <summary>Engine features the PDF window needs (M6): forms, crop, annotation sprites, cached and async rendering.</summary>
public class ViewerSupportTests
{
    private static PdfWidget Widget(PdfDocument doc, string name, int index = 0) =>
        doc.GetWidgets(0).Where(w => w.Name == name).ElementAt(index);

    [Fact]
    public void WidgetsAreListedWithTheirFields()
    {
        using var doc = PdfDocument.Load(TestPdf.Form());
        var widgets = doc.GetWidgets(0);
        Assert.Equal(["name", "agree", "colour", "colour", "size", "ref", "tags"], widgets.Select(w => w.Name));
        Assert.Equal(
            [PdfWidgetType.Text, PdfWidgetType.CheckBox, PdfWidgetType.RadioButton, PdfWidgetType.RadioButton,
             PdfWidgetType.ComboBox, PdfWidgetType.Text, PdfWidgetType.ListBox],
            widgets.Select(w => w.Type));

        var name = widgets[0];
        Assert.Equal("Your name", name.Label);
        Assert.Equal("", name.Value);
        Assert.Equal(40, name.MaxLength);
        Assert.False(name.ReadOnly);
        Assert.Equal(72, name.Bounds.X, 1);
        Assert.Equal(700, name.Bounds.Y, 1);
        Assert.Equal(200, name.Bounds.Width, 1);
        Assert.False(widgets[1].IsOn);
        Assert.Equal("Small", widgets[4].Value);
        Assert.Equal(["Small", "Medium", "Large"], widgets[4].Options.Select(o => o.Label));
        Assert.True(widgets[5].ReadOnly);
        Assert.Equal("A-1", widgets[5].Value);
        Assert.True(widgets[6].MultiSelect);
        Assert.Equal(["r", "g", "b"], widgets[6].Options.Select(o => o.Value));
        // Widgets are not annotations.
        Assert.Empty(doc.GetAnnotations(0));
    }

    [Fact]
    public void TextFieldsKeepTheirValueAfterSaving()
    {
        using var doc = PdfDocument.Load(TestPdf.Form());
        var field = Widget(doc, "name");
        var before = doc.GetWidgetState(0, field.Id);
        doc.SetWidgetText(0, field.Id, "Ada Lovelace");
        Assert.Equal("Ada Lovelace", Widget(doc, "name").Value);

        var rendered = doc.Render(0);
        bool drawn = false;
        for (int x = 74; x < 150 && !drawn; x++)
            for (int y = 702; y < 718 && !drawn; y++)
                drawn = TestPdf.Pixel(rendered, x, y).R < 128;
        Assert.True(drawn, "the value is drawn in the field");

        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal("Ada Lovelace", Widget(saved, "name").Value);

        doc.SetWidgetState(0, field.Id, before);
        Assert.Equal("", Widget(doc, "name").Value);
    }

    [Fact]
    public void CheckBoxesAndRadiosToggleAndRestore()
    {
        using var doc = PdfDocument.Load(TestPdf.Form());
        var agree = Widget(doc, "agree");
        var off = doc.GetWidgetState(0, agree.Id);
        doc.ToggleWidget(0, agree.Id);
        Assert.True(Widget(doc, "agree").IsOn);
        Assert.Equal((0, 0, 0), TestPdf.Pixel(doc.Render(0), 81, 669));
        using (var saved = PdfDocument.Load(doc.SaveToBytes())) Assert.True(Widget(saved, "agree").IsOn);
        doc.SetWidgetState(0, agree.Id, off);
        Assert.False(Widget(doc, "agree").IsOn);
        Assert.Equal((255, 255, 255), TestPdf.Pixel(doc.Render(0), 81, 669));

        var red = Widget(doc, "colour");
        var green = Widget(doc, "colour", 1);
        doc.ToggleWidget(0, red.Id);
        var redOn = doc.GetWidgetState(0, red.Id);
        doc.ToggleWidget(0, green.Id);
        Assert.False(Widget(doc, "colour").IsOn);
        Assert.True(Widget(doc, "colour", 1).IsOn);
        doc.SetWidgetState(0, green.Id, redOn);
        Assert.True(Widget(doc, "colour").IsOn);
        Assert.False(Widget(doc, "colour", 1).IsOn);
    }

    [Fact]
    public void ChoicesAreStored()
    {
        using var doc = PdfDocument.Load(TestPdf.Form());
        var size = Widget(doc, "size");
        doc.SetWidgetChoice(0, size.Id, ["Large"]);
        Assert.Equal("Large", Widget(doc, "size").Value);

        var tags = Widget(doc, "tags");
        doc.SetWidgetChoice(0, tags.Id, ["r", "b"]);
        Assert.Equal(["r", "b"], Widget(doc, "tags").Selected);
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal("Large", Widget(saved, "size").Value);
        Assert.Equal(["r", "b"], Widget(saved, "tags").Selected);
    }

    [Fact]
    public void CroppingChangesTheShownArea()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(TestPdf.Fill(new RGBAColor(1, 0, 0), new RectD(100, 100, 50, 50))));
        Assert.Equal(612, doc.Render(0).Width); // fills the display list cache
        doc.SetCropBox(0, new RectD(100, 100, 200, 100));
        Assert.Equal(new RectD(100, 100, 200, 100), doc.GetPageInfo(0).CropBox);
        var page = doc.Render(0);
        Assert.Equal((200, 100), (page.Width, page.Height));
        Assert.Equal(255, page.Pixels[page.Offset(25, 75)]);
        Assert.Equal(0, page.Pixels[page.Offset(25, 75) + 1]);
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal(new RectD(100, 100, 200, 100), saved.GetPageInfo(0).CropBox);
    }

    [Fact]
    public void RotationRedrawsCachedPages()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(TestPdf.Fill(RGBAColor.Black, new RectD(0, 0, 100, 100))));
        var upright = doc.Render(0);
        Assert.Equal(0, upright.Pixels[upright.Offset(50, upright.Height - 50)]);
        doc.RotatePage(0, 90);
        var turned = doc.Render(0);
        Assert.Equal((792, 612), (turned.Width, turned.Height));
        Assert.Equal(0, turned.Pixels[turned.Offset(50, 50)]);          // the corner is now top-left
        Assert.Equal(255, turned.Pixels[turned.Offset(50, 562)]);
        doc.RotatePage(0, -90);
        var back = doc.Render(0);
        Assert.Equal(upright.Pixels, back.Pixels);
    }

    [Fact]
    public void AnnotationTextIsNotPartOfThePageText()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(TestPdf.Text("quick fox", 72, 700)));
        doc.AddAnnotation(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.FreeText, Bounds = new RectD(100, 300, 200, 30), Contents = "zebra", FontName = "Helv",
            FontSize = 14, FontColor = RGBAColor.Black,
        });
        Assert.Empty(doc.Search("zebra"));
        Assert.DoesNotContain("zebra", doc.GetText(0));
        Assert.Equal("quickfox", string.Concat(doc.GetCharacters(0).Select(c => char.ConvertFromUtf32(c.CodePoint))).Replace(" ", ""));
    }

    [Fact]
    public void InfoCanBeAddedToAFileWithoutOne()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(""));
        Assert.Null(doc.GetInfo("Title"));
        doc.SetInfo("Title", "Report");
        doc.SetInfo("Keywords", "a, b");
        Assert.Equal("Report", doc.GetInfo("Title"));
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal("a, b", saved.GetInfo("Keywords"));
        Assert.Equal((1, 7), saved.Version);
        Assert.Equal("", saved.PageLabel(0));
    }

    [Fact]
    public void ColoursCanBeRemoved()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(""));
        var square = doc.AddAnnotation(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Square, Bounds = new RectD(10, 10, 20, 20), Color = RGBAColor.Black, InteriorColor = RGBAColor.Black,
        });
        var cleared = doc.SetAnnotation(0, square with { Color = null, InteriorColor = null });
        Assert.Null(cleared.Color);
        Assert.Null(cleared.InteriorColor);
        var note = doc.AddAnnotation(0, new PdfAnnotation { Type = PdfAnnotationType.Text, Bounds = new RectD(50, 50, 20, 20) });
        Assert.Null(note.Color);
    }

    [Fact]
    public void RendersOneAnnotationAsASprite()
    {
        using var doc = PdfDocument.Load(TestPdf.Build(""));
        var square = doc.AddAnnotation(0, new PdfAnnotation
        {
            Type = PdfAnnotationType.Square, Bounds = new RectD(100, 100, 50, 40), Color = new RGBAColor(1, 0, 0),
            InteriorColor = new RGBAColor(0, 0, 1), BorderWidth = 2,
        });
        var sprite = doc.RenderAnnotation(0, square.Id, 2);
        Assert.InRange(sprite.X, 198, 200);
        Assert.InRange(sprite.Y, (792 - 140) * 2 - 2, (792 - 140) * 2);
        Assert.InRange(sprite.Width, 100, 104);
        Assert.InRange(sprite.Height, 80, 84);
        int center = (sprite.Height / 2 * sprite.Width + sprite.Width / 2) * 4;
        Assert.Equal([255, 0, 0, 255], sprite.Bgra.Skip(center).Take(4).Select(b => (int)b)); // blue, opaque
        Assert.Equal(sprite.Width * sprite.Height * 4, sprite.Bgra.Length);

        // Rendering the page without it leaves the area white.
        var without = doc.Render(0, 1, new PdfRenderOptions { Skip = [square.Id] });
        Assert.Equal((255, 255, 255), TestPdf.Pixel(without, 125, 120));
    }

    [Fact]
    public async Task RendersTilesAsynchronously()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var sync = new byte[256 * 128 * 4];
        doc.RenderBgra(1, 1.5, 100, 50, 256, 128, sync);
        var tile = await doc.RenderTileAsync(1, 1.5, 100, 50, 256, 128, new PdfRenderOptions());
        Assert.Equal(sync, tile);
    }

    [Fact]
    public async Task AsyncRenderingAfterDisposeFails()
    {
        var doc = PdfDocument.Open(TestPdf.Fixture);
        doc.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => doc.RenderTileAsync(0, 1, 0, 0, 8, 8, new PdfRenderOptions()));
    }
}
