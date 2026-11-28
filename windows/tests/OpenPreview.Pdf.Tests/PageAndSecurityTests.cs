using PreviewCore;

namespace OpenPreview.Pdf.Tests;

public class PageOperationTests
{
    private static PdfDocument Four() =>
        PdfDocument.Load(TestPdf.Build(Enumerable.Range(1, 4).Select(i => TestPdf.Text($"P{i}", 100, 700)).ToArray()));

    private static string Order(PdfDocument d) =>
        string.Join(' ', Enumerable.Range(0, d.PageCount).Select(p => d.GetText(p).Trim() is { Length: > 0 } t ? t : "blank"));

    private static string SavedOrder(PdfDocument d)
    {
        using var saved = PdfDocument.Load(d.SaveToBytes());
        return Order(saved);
    }

    [Fact]
    public void RemoveAndRestore()
    {
        using var doc = Four();
        var removed = doc.RemovePage(1);
        Assert.Equal("P1 P3 P4", SavedOrder(doc));
        Assert.DoesNotContain("(P2)", TestPdf.Inflated(doc.SaveToBytes())); // gone from the file, kept in memory
        doc.RestorePage(removed);
        Assert.Equal("P1 P2 P3 P4", SavedOrder(doc));
        using var one = PdfDocument.Load(TestPdf.Build(""));
        Assert.Throws<InvalidOperationException>(() => one.RemovePage(0));
    }

    [Fact]
    public void MoveUsesTheGapIndexBeforeTheMove()
    {
        using var doc = Four();
        Assert.Equal(2, doc.MovePage(0, 3));
        Assert.Equal("P2 P3 P1 P4", Order(doc));
        Assert.Equal(0, doc.MovePage(3, 0));
        Assert.Equal("P4 P2 P3 P1", SavedOrder(doc));
        Assert.Equal(3, doc.MovePage(0, 4));
        Assert.Equal("P2 P3 P1 P4", Order(doc));
    }

    [Fact]
    public void RotateNormalisesAndSurvivesSaving()
    {
        using var doc = Four();
        doc.RotatePage(0, 90);
        doc.RotatePage(1, -90);
        doc.RotatePage(1, -180);
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal(90, saved.GetPageInfo(0).Rotation);
        Assert.Equal(90, saved.GetPageInfo(1).Rotation);
        Assert.Equal(new SizeD(792, 612), saved.GetPageInfo(0).DisplaySize);
        Assert.Equal(0, saved.GetPageInfo(2).Rotation);
    }

    [Fact]
    public void InsertBlankImageAndPagesFromAnotherDocument()
    {
        using var doc = Four();
        doc.InsertBlankPage(1, new SizeD(300, 400));
        doc.InsertImagePage(doc.PageCount, RGBABuffer.Filled(100, 50, new RGBAColor(0, 1, 0)), 100);
        using var other = PdfDocument.Open(TestPdf.Fixture);
        other.AddAnnotation(1, new PdfAnnotation { Type = PdfAnnotationType.Square, Bounds = new RectD(50, 50, 40, 40), Color = RGBAColor.Black });
        doc.InsertPages(0, other, from: 1, count: 2);

        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.Equal(8, saved.PageCount);
        Assert.StartsWith("Chapter 2", saved.GetText(0));
        Assert.StartsWith("Chapter 3", saved.GetText(1));
        Assert.Equal("P1", saved.GetText(2).Trim());
        Assert.Equal(new SizeD(300, 400), saved.GetPageInfo(3).MediaBox.Size);
        var image = saved.GetPageInfo(7).MediaBox;
        Assert.Equal(72, image.Width, 3);
        Assert.Equal(36, image.Height, 3);
        var copied = Assert.Single(saved.GetAnnotations(0));
        Assert.Equal(PdfAnnotationType.Square, copied.Type);
        Assert.Equal(4, other.PageCount);
    }
}

public class SecurityTests
{
    private static byte[] Protected(string owner, string user, PdfPermissions permissions)
    {
        using var doc = PdfDocument.Open(TestPdf.Fixture);
        return doc.SaveToBytes(new PdfSaveOptions { Encryption = new PdfEncryption(owner, user, permissions) });
    }

    private const PdfPermissions PrintOnly = PdfPermissions.Print | PdfPermissions.Accessibility;

    [Fact]
    public void EncryptionRoundTrip()
    {
        var data = Protected("owner-pw", "user-pw", PrintOnly);
        using var doc = PdfDocument.Load(data);
        Assert.True(doc.IsLocked);
        Assert.True(doc.IsEncrypted);
        Assert.Throws<PdfException>(() => doc.SaveToBytes());
        Assert.False(doc.Unlock("wrong"));
        Assert.True(doc.Unlock("user-pw"));
        Assert.False(doc.IsLocked);
        Assert.Equal(4, doc.PageCount);
        Assert.StartsWith("Chapter 1", doc.GetText(0));
        Assert.Equal(PrintOnly, doc.Permissions);

        // Saving again keeps the protection.
        using var again = PdfDocument.Load(doc.SaveToBytes());
        Assert.True(again.IsLocked);
        Assert.True(again.Unlock("user-pw"));
        Assert.Equal(PrintOnly, again.Permissions);
        Assert.True(again.Unlock("owner-pw"));
        Assert.Equal(PdfPermissions.All, again.Permissions);

        using var open = PdfDocument.Load(doc.SaveToBytes(new PdfSaveOptions { RemoveEncryption = true }));
        Assert.False(open.IsLocked);
        Assert.False(open.IsEncrypted);
        Assert.StartsWith("Chapter 1", open.GetText(0));
    }

    [Fact]
    public void OwnerPasswordAloneOpensWithoutAsking()
    {
        using var doc = PdfDocument.Load(Protected("owner-pw", "", PdfPermissions.Copy | PdfPermissions.Accessibility));
        Assert.False(doc.IsLocked);
        Assert.True(doc.IsEncrypted);
        Assert.Equal(PdfPermissions.Copy | PdfPermissions.Accessibility, doc.Permissions);
        Assert.True(doc.Unlock("owner-pw"));
        Assert.Equal(PdfPermissions.All, doc.Permissions);
    }

    [Fact]
    public void RedactingAProtectedFileKeepsItProtected()
    {
        using var doc = PdfDocument.Load(Protected("owner-pw", "user-pw", PdfPermissions.All));
        Assert.True(doc.Unlock("user-pw"));
        var hit = doc.Search("Chapter", 0)[0];
        doc.AddAnnotation(0, PdfTools.MakeRedaction(hit.Bounds));
        using var saved = PdfDocument.Load(doc.SaveToBytes());
        Assert.True(saved.IsLocked);
        Assert.True(saved.Unlock("user-pw"));
        Assert.Empty(saved.Search("Chapter 1", 0));
        Assert.NotEmpty(saved.Search("Chapter", 1));
    }
}
