using OpenPreview.Pdf;
using OpenPreview.Pdf.Tests;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

public class SidebarRowsTests
{
    [Fact]
    public void AnnotationsListsOnlyMarkupAndNotesWithMarkedText()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var hello = kit.Find("Hello world");
        kit.Document.Add(0, new PdfAnnotation { Type = PdfAnnotationType.Square, Bounds = new RectD(10, 10, 20, 20) }, "Add");
        kit.Document.Add(1, new PdfAnnotation { Type = PdfAnnotationType.Text, Bounds = new RectD(50, 700, 20, 20), Contents = " a note " }, "Add");
        var quad = new PdfQuad(new PointD(hello.MinX, hello.MaxY), new PointD(hello.MaxX, hello.MaxY),
            new PointD(hello.MinX, hello.MinY), new PointD(hello.MaxX, hello.MinY));
        kit.Document.Add(0, new PdfAnnotation { Type = PdfAnnotationType.Highlight, Bounds = hello, Quads = [quad], Contents = "why" }, "Add");

        var rows = SidebarRows.Annotations(kit.Document);

        Assert.Equal(2, rows.Count);
        Assert.Equal((0, "Hello world", "why", "1"), (rows[0].Page, rows[0].Body, rows[0].Note, rows[0].Right));
        Assert.Equal((1, "a note", ""), (rows[1].Page, rows[1].Body, rows[1].Note));
    }

    [Fact]
    public void BookmarksShowPageTextOrNoContent()
    {
        using var kit = new PdfKit(TestPdf.Build(TestPdf.Text("First   page", 72, 700), ""));
        var rows = SidebarRows.Bookmarks(kit.Document, [1, 0, 7]);
        Assert.Equal(["First page", "No Content"], rows.Select(r => r.Body));
        Assert.Equal([0, 1], rows.Select(r => r.Page));
    }

    [Fact]
    public void SearchGroupsByPageWithCountAndBoldTerm()
    {
        using var kit = new PdfKit(PdfKit.TwoPages());
        var hits = kit.Document.Pdf.Search("e");
        var rows = SidebarRows.Search(kit.Document, hits, "e");
        Assert.Equal([0, 1], rows.Select(r => r.Page));
        Assert.Equal("Page 1", rows[0].Title);
        Assert.Equal($"{hits.Count(h => h.Page == 0)} matches", rows[0].Right);
        Assert.Equal("Hello world of previews", rows[0].Body);
        Assert.Equal((1, 1), rows[0].Bold[0]);
        Assert.Equal(0, rows[0].HitIndex);
    }
}

public class DocumentGroupTests
{
    private static GroupMember Pdf(int pages) =>
        new(new PdfDocumentModel(PdfDocument.Load(PdfKit.Blank(pages)), new Prefs(new MemorySettingsStore())));

    [Fact]
    public void SubtitleCountsDocumentsAndPages()
    {
        var group = new DocumentGroup();
        group.Add(Pdf(2));
        Assert.Null(group.Subtitle);
        group.Add(Pdf(3));
        Assert.Equal("2 documents, 5 total pages", group.Subtitle);
    }

    [Fact]
    public void ItemsContinueIntoNeighbouringDocuments()
    {
        var group = new DocumentGroup();
        group.Add(Pdf(2));
        group.Add(Pdf(3));
        Assert.Null(group.PreviousItem(0));
        Assert.Equal((0, 1), group.NextItem(0));
        Assert.Equal((1, 0), group.NextItem(1));
        group.Select(1);
        Assert.Equal((0, 1), group.PreviousItem(0));
        Assert.Null(group.NextItem(2));
    }

    [Fact]
    public void RemovingTheCurrentMemberShowsItsNeighbour()
    {
        var group = new DocumentGroup();
        GroupMember a = Pdf(1), b = Pdf(1), c = Pdf(1);
        group.Add(a);
        group.Add(b);
        group.Add(c);
        group.Select(1);
        group.Remove(b);
        Assert.Same(c, group.Current);
        group.Remove(c);
        Assert.Same(a, group.Current);
        group.Remove(a);
        Assert.Null(group.Current);
    }
}

public class VersionStoreTests
{
    [Fact]
    public void RestoreBringsBackTheKeptCopyOnce()
    {
        var root = Path.Combine(Path.GetTempPath(), $"op-versions-{Guid.NewGuid():N}");
        using var file = PdfKit.Temp([1, 2, 3], ".bin");
        var store = new VersionStore(root);
        try
        {
            store.Keep(file.Path);
            File.WriteAllBytes(file.Path, [4]);
            store.Keep(file.Path);   // the first copy stays
            Assert.True(store.Has(file.Path));
            Assert.True(store.Restore(file.Path));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(file.Path));
            Assert.False(store.Has(file.Path));
            Assert.False(store.Restore(file.Path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PruneDropsOnlyOldCopies()
    {
        var root = Path.Combine(Path.GetTempPath(), $"op-versions-{Guid.NewGuid():N}");
        using var file = PdfKit.Temp([1], ".bin");
        var store = new VersionStore(root);
        try
        {
            store.Keep(file.Path);
            store.Prune(TimeSpan.FromDays(1));
            Assert.True(store.Has(file.Path));
            store.Prune(TimeSpan.FromDays(-1));
            Assert.False(store.Has(file.Path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

public class MovePagesTests
{
    private static string Order(PdfKit kit) =>
        string.Concat(Enumerable.Range(0, kit.Document.PageCount).Select(p => kit.Document.Pdf.GetText(p).Trim()));

    [Fact]
    public void MovesPagesTogetherAsOneUndoStep()
    {
        using var kit = new PdfKit(TestPdf.Build(TestPdf.Text("A", 72, 700), TestPdf.Text("B", 72, 700),
            TestPdf.Text("C", 72, 700), TestPdf.Text("D", 72, 700)));
        Assert.True(kit.Document.MovePages([0, 2], 4));
        Assert.Equal("BDAC", Order(kit));
        kit.Document.UndoManager.Undo();
        Assert.Equal("ABCD", Order(kit));
        kit.Document.UndoManager.Redo();
        Assert.Equal("BDAC", Order(kit));
        Assert.False(kit.Document.MovePages([0], 0));
    }
}
