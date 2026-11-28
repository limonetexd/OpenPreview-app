using PreviewCore;

namespace OpenPreview.Pdf.Tests;

/// <summary>The PDF tests of CodecAndPDFTests (macos/Tests/PreviewCoreTests) and the redaction rules around them.</summary>
public class PdfToolsTests
{
    [Fact] // testImagesToPDFUsesDPI
    public void ImagesToPdfUsesDpi()
    {
        var data = PdfTools.PdfData([(RGBABuffer.Filled(144, 72, RGBAColor.Red), 144)]);
        using var doc = PdfDocument.Load(data);
        var box = doc.GetPageInfo(0).MediaBox;
        Assert.Equal(72, box.Width, 3);
        Assert.Equal(36, box.Height, 3);
        var page = doc.Render(0);
        Assert.Equal((72, 36), (page.Width, page.Height));
        Assert.Equal((255, 59, 48), TestPdf.Pixel(page, 36, 18));
    }

    private static PdfDocument TwoLines() => PdfDocument.Load(TestPdf.Build(
        TestPdf.Text("SECRETWORD", 72, 700) + TestPdf.Text("PUBLICWORD", 72, 600)));

    private static readonly RectD Cover = new(60, 690, 400, 40);

    [Fact] // testRedactionRemovesOnlyCoveredText
    public void RedactionRemovesOnlyCoveredText()
    {
        using var doc = TwoLines();
        doc.AddAnnotation(0, PdfTools.MakeRedaction(Cover));
        var bytes = doc.SaveToBytes();

        using var saved = PdfDocument.Load(bytes);
        var text = saved.GetText(0);
        Assert.DoesNotContain("SECRET", text);
        Assert.Contains("PUBLICWORD", text); // text outside the redaction stays real text
        Assert.Equal(1, PdfTools.CountRedactions(saved));
        Assert.Contains(saved.GetAnnotations(0), a => a.IsRedaction);
        Assert.DoesNotContain("SECRET", TestPdf.Inflated(bytes));

        // The open document keeps everything: the mark stays reversible until it closes.
        Assert.Contains("SECRETWORD", doc.GetText(0));
        Assert.True(doc.HasPendingRedactions);
    }

    [Fact]
    public void SavedMarkIsGreyWithACrossAndBlackOnScreen()
    {
        using var doc = TwoLines();
        doc.AddAnnotation(0, PdfTools.MakeRedaction(Cover));
        var screen = doc.Render(0);
        Assert.Equal((0, 0, 0), TestPdf.Pixel(screen, 100, 710));

        using var saved = PdfDocument.Load(doc.SaveToBytes());
        var print = saved.Render(0, 1, new PdfRenderOptions { BlackRedactions = false });
        var (r, g, b) = TestPdf.Pixel(print, 100, 710); // between the two diagonals
        Assert.InRange(r, 163, 169);
        Assert.Equal((r, r), (g, b));
    }

    [Fact]
    public void RedactionDropsTheAnnotationsItTouches()
    {
        using var doc = TwoLines();
        var covered = new PdfAnnotation { Type = PdfAnnotationType.Square, Bounds = new RectD(80, 700, 40, 20), Color = RGBAColor.Red };
        doc.AddAnnotation(0, covered);
        doc.AddAnnotation(0, covered with { Bounds = new RectD(80, 100, 40, 20) });
        doc.AddAnnotation(0, new PdfAnnotation { Type = PdfAnnotationType.Highlight, Color = RGBAColor.Yellow, Bounds = new RectD(72, 695, 100, 20) });
        doc.AddAnnotation(0, PdfTools.MakeRedaction(Cover));

        using var saved = PdfDocument.Load(doc.SaveToBytes());
        var left = saved.GetAnnotations(0);
        Assert.Equal(2, left.Count);
        Assert.Contains(left, a => a.Type == PdfAnnotationType.Square && a.Bounds.Y < 200);
        Assert.Contains(left, a => a.IsRedaction);
        Assert.Equal(4, doc.GetAnnotations(0).Count);
    }

    [Fact]
    public void RedactionBlanksCoveredImagePixelsOnly()
    {
        using var doc = PdfTools.FromImages([(RGBABuffer.Filled(200, 100, new RGBAColor(0, 0, 1)), 72)]);
        doc.AddAnnotation(0, PdfTools.MakeRedaction(new RectD(0, 0, 80, 100)));
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        var page = saved.Render(0, 1, new PdfRenderOptions { Annotations = false });
        Assert.Equal((255, 255, 255), TestPdf.Pixel(page, 40, 50)); // MuPDF blanks covered pixels to white
        Assert.Equal((0, 0, 255), TestPdf.Pixel(page, 150, 50));
    }

    [Fact]
    public void RedactionRemovesDrawingsInsideItAndKeepsOnesThatOnlyCross()
    {
        var content = TestPdf.Fill(RGBAColor.Black, new RectD(100, 700, 50, 20))      // inside the mark
            + TestPdf.Fill(new RGBAColor(0, 0, 1), new RectD(150, 640, 100, 60));     // crosses its edge
        using var doc = PdfDocument.Load(TestPdf.Build(content));
        doc.AddAnnotation(0, PdfTools.MakeRedaction(new RectD(90, 690, 120, 40)));
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        var page = saved.Render(0, 1, new PdfRenderOptions { Annotations = false });
        Assert.Equal((255, 255, 255), TestPdf.Pixel(page, 125, 710));
        Assert.Equal((0, 0, 255), TestPdf.Pixel(page, 200, 660));
    }

    [Fact]
    public void BlankPageUsesTheReferenceSizeOrLetter()
    {
        using var doc = PdfDocument.Load(PdfTools.PdfData([(RGBABuffer.Filled(100, 50, RGBAColor.White), 72)]));
        PdfTools.InsertBlankPage(doc, 1, reference: 0);
        PdfTools.InsertBlankPage(doc, 2);
        Assert.Equal(new SizeD(100, 50), doc.GetPageInfo(1).MediaBox.Size);
        Assert.Equal(PdfTools.Letter, doc.GetPageInfo(2).MediaBox.Size);
    }

    [Theory]
    [InlineData("Helvetica", "Helv")]
    [InlineData("Arial", "Helv")]
    [InlineData("Times New Roman", "TiRo")]
    [InlineData("Courier New", "Cour")]
    [InlineData("Microsoft Sans Serif", "Helv")]
    public void FontFamiliesMapToStandardFonts(string family, string expected) =>
        Assert.Equal(expected, PdfTools.AnnotationFont(family));
}
