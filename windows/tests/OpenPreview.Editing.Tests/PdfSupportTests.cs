using System.Globalization;
using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Search, data detectors, links, Inspector rows and PDF settings.</summary>
public class PdfSupportTests
{
    [Fact]
    public void SearchHighlightsAndStepsThroughResults()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        kit.Editor.Search("line");
        Assert.Equal(1, kit.Editor.SearchResults.Count);
        kit.Editor.Search("e");
        int count = kit.Editor.SearchResults.Count;
        Assert.True(count > 3);
        Assert.Equal(0, kit.Editor.SearchIndex);
        kit.Editor.FindNext();
        Assert.Equal(1, kit.Editor.SearchIndex);
        kit.Editor.FindPrevious();
        kit.Editor.FindPrevious();
        Assert.Equal(count - 1, kit.Editor.SearchIndex);
        Assert.Equal(kit.Editor.SearchResults[^1].Page, kit.Viewport.CurrentPage);
        Assert.NotEmpty(kit.Editor.TextQuads(kit.Editor.SearchResults[^1].Page)); // the current match is selected
        kit.Editor.Search("");
        Assert.Empty(kit.Editor.SearchResults);
        Assert.Equal(-1, kit.Editor.SearchIndex);

        var world = kit.Find("world");
        kit.Click(world.MidX, world.MidY, clicks: 2);
        Assert.Equal("world", kit.Editor.SelectionForFind);
    }

    [Fact]
    public void DetectsAddressesNumbersAndDates()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var found = kit.Editor.Detections(0);
        Assert.Equal(
            [(PdfDetectionKind.Link, "https://example.com"), (PdfDetectionKind.Email, "me@test.org"),
             (PdfDetectionKind.Phone, "+1 (555) 010-2233"), (PdfDetectionKind.Date, "2026-03-05")],
            found.Select(d => (d.Kind, d.Text)));
        Assert.Equal("https://example.com", found[0].Uri);
        Assert.Equal("mailto:me@test.org", found[1].Uri);
        Assert.Equal("tel:+15550102233", found[2].Uri);
        Assert.Null(found[3].Uri);
        Assert.All(found, d => Assert.NotEmpty(d.Rects));
    }

    [Theory]
    [InlineData("see www.example.org/a?b=1.", PdfDetectionKind.Link, "www.example.org/a?b=1", "http://www.example.org/a?b=1")]
    [InlineData("(http://x.test/p)", PdfDetectionKind.Link, "http://x.test/p", "http://x.test/p")]
    [InlineData("on March 5, 2026 at noon", PdfDetectionKind.Date, "March 5, 2026", null)]
    [InlineData("on 5 March 2026.", PdfDetectionKind.Date, "5 March 2026", null)]
    [InlineData("call 555-010-2233 now", PdfDetectionKind.Phone, "555-010-2233", "tel:5550102233")]
    public void DetectorPatterns(string text, PdfDetectionKind kind, string match, string? uri)
    {
        var d = Assert.Single(PdfDetectors.Find(text));
        Assert.Equal((kind, match, uri), (d.Kind, text.Substring(d.Start, d.Length), d.Uri));
    }

    [Theory]
    [InlineData("pages 12-15 of 2000")]
    [InlineData("version 1.28.6")]
    [InlineData("12345678")]
    public void DetectorsIgnorePlainNumbers(string text) => Assert.Empty(PdfDetectors.Find(text));

    [Fact]
    public void ClickingDetectedTextOffersActionsWithoutOpening()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var web = kit.Find("example.com");
        kit.Editor.PointerMoved(kit.V(web.MidX, web.MidY));
        Assert.Equal("https://example.com", kit.Editor.Hovered!.Text);
        Assert.Equal(PdfCursor.PointingHand, kit.Editor.CursorAt(kit.V(web.MidX, web.MidY)));
        kit.Click(web.MidX, web.MidY);
        Assert.Equal(PdfDetectionKind.Link, kit.Host.Menu!.Kind);
        Assert.Empty(kit.Host.OpenedLinks);
        // A drag over it selects text instead.
        kit.Host.Menu = null;
        kit.DragView(kit.V(web.MinX + 0.5, web.MidY), kit.V(web.MaxX - 0.5, web.MidY));
        Assert.Null(kit.Host.Menu);
        Assert.Contains("example", kit.Editor.SelectedText);
    }

    [Fact]
    public void LinksAreFollowedOnAClick()
    {
        using var kit = new PdfKit(PdfKit.Links());
        Assert.Equal(PdfCursor.PointingHand, kit.Editor.CursorAt(kit.V(100, 710)));
        kit.Click(100, 710);
        Assert.Equal(["https://example.org/x"], kit.Host.OpenedLinks);
        kit.Click(100, 610);
        Assert.Equal(1, kit.Viewport.CurrentPage);
        Assert.Equal(8, kit.Viewport.ToView(1, new PointD(0, 400)).Y, 0);
        kit.Editor.GoBack();
        Assert.Equal(0, kit.Viewport.CurrentPage);
        kit.Editor.GoForward();
        Assert.Equal(1, kit.Viewport.CurrentPage);

        // A drag starting on a link draws a marquee instead of following it.
        kit.Viewport.GoToPage(0);
        kit.Drag(100, 710, 300, 500);
        Assert.Single(kit.Host.OpenedLinks);
        Assert.NotNull(kit.Editor.Marquee);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    public void OnlyWebAndContactLinksOpen(string uri) => Assert.False(PdfDetectors.CanOpen(uri));

    [Theory]
    [InlineData("https://example.org")]
    [InlineData("http://example.org")]
    [InlineData("mailto:a@example.org")]
    [InlineData("tel:+15550100")]
    public void WebAndContactLinksOpen(string uri) => Assert.True(PdfDetectors.CanOpen(uri));

    [Fact]
    public void InspectorShowsDocumentFacts()
    {
        using var kit = new PdfKit(PdfKit.Blank(2));
        kit.Document.Pdf.SetInfo("Title", "Report");
        kit.Document.Pdf.SetInfo("Producer", "A tool");
        var rows = InspectorModel.PdfGeneral(kit.Document, null, 0, CultureInfo.InvariantCulture);
        Assert.Equal(
            ["File name:", "Document type:", "Title:", "Author:", "Subject:", "Content creator:", "PDF Producer:",
             "PDF version:", "Page count:", "Page size:", "Encrypted:"],
            rows.Select(r => r.Key));
        var values = rows.ToDictionary(r => r.Key, r => r.Value);
        Assert.Equal("PDF document", values["Document type:"]);
        Assert.Equal("Report", values["Title:"]);
        Assert.Equal("-", values["Author:"]);
        Assert.Equal("1.7", values["PDF version:"]);
        Assert.Equal("2", values["Page count:"]);
        Assert.Equal("21.59 × 27.94 cm (612 × 792 pt)", values["Page size:"]);
        Assert.Equal("No", values["Encrypted:"]);
    }

    [Fact]
    public void InspectorShowsEncryptionBoxesAndAnnotations()
    {
        using var kit = new PdfKit(PdfKit.Blank(2));
        Assert.Equal([("Encrypt:", "No")], InspectorModel.PdfEncryptionRows(kit.Document));
        var crop = InspectorModel.PdfCrop(kit.Document, 0, new RectD(10, 20, 30, 40), CultureInfo.InvariantCulture);
        Assert.Contains(("  Top:", "792.0 pt"), crop);
        Assert.Contains(("Selection", "30 × 40 pt at (10, 20)"), crop);

        kit.Document.Add(1, new PdfAnnotation { Type = PdfAnnotationType.Text, Bounds = new RectD(10, 10, 20, 20), Contents = "note" }, "Add Note");
        kit.Document.Add(0, new PdfAnnotation { Type = PdfAnnotationType.Square, Bounds = new RectD(10, 10, 20, 20), Color = RGBAColor.Black }, "Add");
        var rows = InspectorModel.PdfAnnotations(kit.Document);
        Assert.Equal([(0, "Rectangle", ""), (1, "Note", "note")], rows.Select(r => (r.Page, r.Type, r.Contents)));
        Assert.All(rows, r => Assert.NotNull(r.Modified));
    }

    [Fact]
    public void PdfSettingsDefaults()
    {
        var prefs = new Prefs(new MemorySettingsStore());
        Assert.Equal(0, prefs.PdfDefaultPageViewMode);
        Assert.True(prefs.PdfRememberPage);
        Assert.False(prefs.PdfLogicalPages);
        Assert.False(prefs.PdfRespectScreenDpi);
        Assert.False(prefs.UseUserName);
        Assert.Null(prefs.AnnotationAuthor);
        Assert.False(prefs.SuppressRedactionAlert);
        prefs.UseUserName = true;
        Assert.Equal(Environment.UserName, prefs.AnnotationAuthor);
    }

    [Fact]
    public void DefaultPageViewModeComesFromTheSettings()
    {
        var store = new MemorySettingsStore();
        var prefs = new Prefs(store) { PdfDefaultPageViewMode = 3 };
        var vp = new PdfViewport { ViewSize = new SizeD(628, 808) };
        using var doc = new PdfDocumentModel(PdfDocument.Load(PdfKit.Blank(2)), prefs);
        var editor = new PdfEditor(doc, vp, new ToolState(), new FakePdfHost());
        editor.RestoreViewState();
        Assert.Equal(PdfDisplayMode.TwoUp, vp.Mode);
    }
}
