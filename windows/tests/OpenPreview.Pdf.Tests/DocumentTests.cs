using PreviewCore;

namespace OpenPreview.Pdf.Tests;

public class DocumentTests
{
    [Fact]
    public void OpensTheFixture()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        Assert.Equal(4, doc.PageCount);
        Assert.False(doc.IsLocked);
        Assert.False(doc.IsEncrypted);
        Assert.Equal(PdfPermissions.All, doc.Permissions);
        Assert.Equal("Sample Book", doc.GetInfo("Title"));
        Assert.Equal("OpenPreview", doc.GetInfo("Author"));
        Assert.Null(doc.GetInfo("Subject"));
        var info = doc.GetPageInfo(0);
        Assert.Equal(new RectD(0, 0, 612, 792), info.MediaBox);
        Assert.Equal(0, info.Rotation);
    }

    // Counted from the content streams independently of MuPDF (30 lines of text per page).
    [Theory]
    [InlineData("fox", 120)]
    [InlineData("brown fox", 120)] // also across line breaks
    [InlineData("PREVIEW", 116)]
    [InlineData("page 2", 29)]
    [InlineData("Chapter", 4)]
    [InlineData("zebra", 0)]
    public void SearchCountsEveryMatch(string needle, int count)
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        Assert.Equal(count, doc.Search(needle).Count);
    }

    [Fact]
    public void SearchHitsAreLocatedOnTheirPages()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var hits = doc.Search("Chapter");
        Assert.Equal([0, 1, 2, 3], hits.Select(h => h.Page));
        // The 36 pt heading sits at baseline y = 688 from x = 72.
        var r = hits[0].Bounds;
        Assert.InRange(r.X, 70, 74);
        Assert.InRange(r.Y, 670, 690);
        Assert.InRange(r.MaxY, 710, 730);
        Assert.Empty(doc.Search("", 0));
    }

    [Fact]
    public void ExtractsTextAndCharacterBoxes()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var text = doc.GetText(1);
        Assert.StartsWith("Chapter 2\n", text);
        Assert.Contains("Preview clone page 2", text);
        var chars = doc.GetCharacters(1);
        Assert.Equal('C', chars[0].CodePoint);
        Assert.InRange(chars[0].Quad.Bounds.X, 70, 74);
        Assert.Equal(0, chars[0].Line);
        Assert.True(chars[^1].Line >= 29);
    }

    [Fact]
    public void ReadsTheOutline()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var outline = doc.Outline;
        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3", "Chapter 4"], outline.Select(i => i.Title));
        Assert.Equal([0, 1, 2, 3], outline.Select(i => i.Page));
        Assert.All(outline, i => Assert.Equal(0, i.Level));
        Assert.Equal(792, outline[1].Destination.Y, 1);
    }

    [Fact]
    public void RendersPagesAndTiles()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        var page = doc.Render(0);
        Assert.Equal((612, 792), (page.Width, page.Height));
        Assert.NotEqual((255, 255, 255), TestPdf.Pixel(page, 60, 660)); // heading band
        Assert.Equal((255, 255, 255), TestPdf.Pixel(page, 10, 10));

        var big = doc.Render(0, 2);
        Assert.Equal((1224, 1584), (big.Width, big.Height));
        var tile = doc.Render(0, 2, new PdfRenderOptions { TileX = 100, TileY = 200, TileWidth = 64, TileHeight = 32 });
        for (int y = 0; y < 32; y++)
            Assert.True(tile.Pixels.AsSpan(y * 64 * 4, 64 * 4).SequenceEqual(big.Pixels.AsSpan(big.Offset(100, 200 + y), 64 * 4)), $"row {y}");
    }

    [Fact]
    public void EditsDocumentInfo()
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        doc.SetInfo("Keywords", "uno, dos — три");
        doc.SetInfo("Author", null);
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal("uno, dos — три", saved.GetInfo("Keywords"));
        Assert.Null(saved.GetInfo("Author"));
        Assert.Equal("Sample Book", saved.GetInfo("Title"));
    }

    [Fact]
    public void RejectsFilesThatAreNotPdf()
    {
        var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "transparent.png"));
        Assert.Throws<PdfException>(() => PdfDocument.Load(png));
        Assert.Throws<PdfException>(() => PdfDocument.Load("%PDF-1.7\ngarbage"u8));
    }

    [Fact]
    public void SaveWritesTheFileAndLeavesTheDocumentUsable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"opdf-{Guid.NewGuid():N}.pdf");
        try
        {
            using var doc = PdfDocument.Open(TestPdf.Fixture);
            doc.Save(path);
            doc.RotatePage(0, 90);
            doc.Save(path); // replaces the file while the document is open
            using var saved = PdfDocument.Open(path);
            Assert.Equal(4, saved.PageCount);
            Assert.Equal(90, saved.GetPageInfo(0).Rotation);
            Assert.StartsWith("Chapter 1", doc.GetText(0));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
