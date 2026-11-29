using OpenPreview.Imaging;
using OpenPreview.Pdf;
using OpenPreview.Pdf.Tests;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>The PDF document behind the window (PDFContainer.swift): undo, saving, passwords, pages and forms.</summary>
public class PdfDocumentModelTests
{
    private static PdfAnnotation Square() => new()
    {
        Type = PdfAnnotationType.Square, Bounds = new RectD(100, 100, 100, 50), Color = RGBAColor.Black, BorderWidth = 1,
    };

    [Fact]
    public void EditsCountAsChangesUntilSaved()
    {
        using var file = PdfKit.Temp(PdfKit.Blank());
        using var kit = new PdfKit([], file.Path);
        var doc = kit.Document;
        Assert.False(doc.IsEdited);
        Assert.Equal(Path.GetFileName(file.Path), doc.DisplayName);
        doc.Add(0, Square(), "Add Rectangle");
        Assert.True(doc.IsEdited);
        doc.UndoManager.Undo();
        Assert.False(doc.IsEdited);
        doc.UndoManager.Redo();
        doc.Save();
        Assert.False(doc.IsEdited);
        using var saved = PdfDocument.Open(file.Path);
        Assert.Single(saved.GetAnnotations(0));
    }

    [Fact]
    public void AuthorNamesOnlyWhenTheSettingIsOn()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        Assert.Null(kit.Document.Add(0, Square() with { Author = "Someone else" }, "Paste").Author);
        kit.Prefs.UseUserName = true;
        kit.Prefs.UserName = "Tester";
        Assert.Equal("Tester", kit.Document.Add(0, Square(), "Add Rectangle").Author);
    }

    [Fact]
    public void SavingRedactsTheCopyAndKeepsTheOpenDocument()
    {
        using var file = PdfKit.Temp(PdfKit.TwoPages());
        using var kit = new PdfKit([], file.Path);
        var secret = kit.Find("example");
        kit.Document.Add(0, PdfTools.MakeRedaction(secret.Inset(-1, -1)), "Redact");
        Assert.True(kit.Document.HasPendingRedactions);
        kit.Document.Save();
        Assert.Contains("example", kit.Document.Pdf.GetText(0));
        using var saved = PdfDocument.Open(file.Path);
        Assert.DoesNotContain("example.com", saved.GetText(0));
        Assert.Contains("today", saved.GetText(0));
        kit.Document.UndoManager.Undo();
        Assert.False(kit.Document.HasPendingRedactions);
        Assert.True(kit.Document.IsEdited);
    }

    [Fact]
    public void LockedDocumentsUnlockAndStayProtected()
    {
        byte[] locked;
        using (var plain = PdfDocument.Load(PdfKit.TwoPages()))
            locked = plain.SaveToBytes(new PdfSaveOptions { Encryption = new PdfEncryption("owner", "secret") });
        using var file = PdfKit.Temp(locked);
        using var kit = new PdfKit([], file.Path);
        Assert.True(kit.Document.IsLocked);
        Assert.Empty(kit.Document.Pages);
        Assert.False(kit.Document.Unlock("wrong"));
        Assert.True(kit.Document.Unlock("secret"));
        Assert.False(kit.Document.IsLocked);
        Assert.Equal(2, kit.Document.PageCount);
        Assert.Equal(2, kit.Viewport.PageCount);
        kit.Document.Add(0, Square(), "Add Rectangle");
        kit.Document.Save();
        using var saved = PdfDocument.Open(file.Path);
        Assert.True(saved.IsLocked);
        Assert.True(saved.Unlock("secret"));
        Assert.Single(saved.GetAnnotations(0));
    }

    [Fact]
    public void ChangingPermissionsAppliesToEverySave()
    {
        using var file = PdfKit.Temp(PdfKit.Blank());
        using var kit = new PdfKit([], file.Path);
        kit.Document.SetSecurity(new PdfEncryption("owner", "", PdfPermissions.Print));
        Assert.Equal("Permissions Change", kit.UndoName);
        Assert.True(kit.Document.IsEdited);
        kit.Document.Save();
        kit.Document.Add(0, Square(), "Add Rectangle");
        kit.Document.Save();
        using var saved = PdfDocument.Open(file.Path);
        Assert.True(saved.IsEncrypted);
        Assert.False(saved.IsLocked);
        Assert.False(saved.Permissions.HasFlag(PdfPermissions.Copy));
        kit.Document.UndoManager.Undo();
        kit.Document.UndoManager.Undo();
        kit.Document.Save();
        using var reverted = PdfDocument.Open(file.Path);
        Assert.False(reverted.IsEncrypted);
    }

    [Fact]
    public void ExportingWritesACopyWithoutChangingTheDocument()
    {
        using var kit = new PdfKit(PdfKit.Blank(2));
        var path = Path.Combine(Path.GetTempPath(), $"op-export-{Guid.NewGuid():N}.pdf");
        try
        {
            kit.Document.Export(path, new PdfSaveOptions { Encryption = new PdfEncryption("pw", "pw") });
            using var saved = PdfDocument.Open(path);
            Assert.True(saved.IsLocked);
            Assert.Null(kit.Document.FilePath);
            Assert.False(kit.Document.IsEdited);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PageOperationsAreUndoable()
    {
        using var kit = new PdfKit(TestPdf.Build(TestPdf.Text("one", 72, 700), TestPdf.Text("two", 72, 700), TestPdf.Text("three", 72, 700)));
        var doc = kit.Document;
        string[] Text() => Enumerable.Range(0, doc.PageCount).Select(p => doc.Pdf.GetText(p).Trim()).ToArray();

        Assert.True(doc.RemovePages([1]));
        Assert.Equal(["one", "three"], Text());
        Assert.Equal("Delete Page", kit.UndoName);
        Assert.Equal(2, kit.Viewport.PageCount);
        doc.UndoManager.Undo();
        Assert.Equal(["one", "two", "three"], Text());
        Assert.False(doc.RemovePages([0, 1, 2]));

        doc.MovePage(0, 3);
        Assert.Equal(["two", "three", "one"], Text());
        Assert.Equal("Move Page", kit.UndoName);
        doc.UndoManager.Undo();
        Assert.Equal(["one", "two", "three"], Text());

        doc.InsertBlankPage(1, 0);
        Assert.Equal(["one", "", "two", "three"], Text());
        Assert.Equal("Insert Blank Page", kit.UndoName);
        doc.UndoManager.Undo();
        Assert.Equal(3, doc.PageCount);
        doc.UndoManager.Redo();
        Assert.Equal(4, doc.PageCount);
        doc.UndoManager.Undo();

        using var other = PdfKit.Temp(TestPdf.Build(TestPdf.Text("extra", 72, 700), TestPdf.Text("more", 72, 700)));
        doc.InsertFiles(1, [other.Path]);
        Assert.Equal(["one", "extra", "more", "two", "three"], Text());
        Assert.Equal("Insert Page from File", kit.UndoName);
        doc.UndoManager.Undo();
        Assert.Equal(3, doc.PageCount);

        var png = WicImageCodec.Shared.Encode([new DecodedFrame(RedImage(), new ImageProperties())], "public.png");
        using var image = PdfKit.Temp(png, ".png");
        doc.InsertFiles(3, [image.Path]);
        Assert.Equal(4, doc.PageCount);
        Assert.Equal(40, doc.Pages[3].DisplaySize.Width, 1);
        doc.UndoManager.Undo();
        Assert.Equal(3, doc.PageCount);
    }

    private static RGBABuffer RedImage()
    {
        var image = new RGBABuffer(40, 30);
        for (int i = 0; i < image.Pixels.Length; i += 4) (image.Pixels[i], image.Pixels[i + 3]) = (200, 255);
        return image;
    }

    [Fact]
    public void FillingFieldsIsUndoable()
    {
        using var kit = new PdfKit(TestPdf.Form());
        var widgets = kit.Document.Widgets(0);
        var agree = widgets.Single(w => w.Name == "agree");
        kit.Document.ToggleField(0, agree.Id);
        Assert.True(kit.Document.Widgets(0).Single(w => w.Name == "agree").IsOn);
        Assert.Equal("Fill Form", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Assert.False(kit.Document.Widgets(0).Single(w => w.Name == "agree").IsOn);

        var name = widgets.Single(w => w.Name == "name");
        kit.Document.SetFieldText(0, name.Id, "Grace");
        kit.Document.SetFieldText(0, name.Id, "Grace"); // no second step
        kit.Document.UndoManager.Undo();
        Assert.Equal("", kit.Document.Widgets(0).Single(w => w.Name == "name").Value);
        Assert.False(kit.Document.UndoManager.CanUndo);
    }

    [Fact]
    public void ClickingFieldsFillsThem()
    {
        using var kit = new PdfKit(TestPdf.Form());
        kit.Click(81, 669);
        Assert.True(kit.Document.Widgets(0).Single(w => w.Name == "agree").IsOn);

        kit.Click(150, 710);
        Assert.Equal("name", kit.Host.FieldEditor!.Value.Widget.Name);
        kit.Host.FieldValues = ["Alan"];
        kit.Editor.EndEditing();
        Assert.Equal("Alan", kit.Document.Widgets(0).Single(w => w.Name == "name").Value);

        // Read-only fields do not open an editor.
        kit.Click(350, 710);
        Assert.Null(kit.Host.FieldEditor);

        kit.Click(100, 589);
        Assert.Equal("size", kit.Host.FieldEditor!.Value.Widget.Name);
        kit.Host.FieldValues = ["Large"];
        kit.Click(400, 400); // clicking elsewhere commits
        Assert.Equal("Large", kit.Document.Widgets(0).Single(w => w.Name == "size").Value);
    }

    [Fact]
    public void KeywordsAreStoredInTheInfoDictionary()
    {
        using var kit = new PdfKit(PdfKit.Blank());
        kit.Document.Pdf.SetInfo("Keywords", "alpha; beta,gamma");
        Assert.Equal(["alpha", "beta", "gamma"], kit.Document.Keywords);
        Assert.Equal(KeywordResult.Changed, InspectorModel.AddKeyword(kit.Document, "delta"));
        Assert.Equal(KeywordResult.Duplicate, InspectorModel.AddKeyword(kit.Document, "alpha"));
        Assert.Equal("alpha, beta, gamma, delta", kit.Document.Pdf.GetInfo("Keywords"));
        Assert.Equal("Add Keyword", kit.UndoName);
        Assert.Equal(KeywordResult.Changed, InspectorModel.RenameKeyword(kit.Document, 0, "omega"));
        Assert.True(InspectorModel.RemoveKeywords(kit.Document, [1, 2]));
        Assert.Equal(["omega", "delta"], kit.Document.Keywords);
        Assert.Equal("Remove Keywords", kit.UndoName);
        kit.Document.UndoManager.Undo();
        Assert.Equal(["omega", "beta", "gamma", "delta"], kit.Document.Keywords);
    }

    [Fact]
    public void SubtitleShowsThePageAndItsLabel()
    {
        using var kit = new PdfKit(PdfKit.Blank(3));
        Assert.Equal("Page 1 of 3", kit.Editor.Subtitle);
        kit.Viewport.GoToPage(2);
        Assert.Equal("Page 3 of 3", kit.Editor.Subtitle);
        kit.Prefs.PdfLogicalPages = true;
        Assert.Equal("Page 3 of 3", kit.Editor.Subtitle); // no labels in this document
    }

    [Fact]
    public void BookmarksAreKeptPerFile()
    {
        using var file = PdfKit.Temp(PdfKit.Blank(3));
        using var kit = new PdfKit([], file.Path);
        kit.Viewport.GoToPage(1);
        Assert.True(kit.Editor.CanBookmark);
        kit.Editor.ToggleBookmark();
        Assert.True(kit.Editor.IsBookmarked(1));
        Assert.Equal([1], new BookmarkStore(kit.Store).Pages(file.Path));
        kit.Editor.ToggleBookmark();
        Assert.False(kit.Editor.IsBookmarked(1));
    }

    [Fact]
    public void ViewStateComesBackOnTheNextOpening()
    {
        using var file = PdfKit.Temp(PdfKit.Blank(5));
        var store = new MemorySettingsStore();
        var prefs = new Prefs(store);
        var vp = new PdfViewport { ViewSize = new SizeD(628, 808) };
        using (var doc = PdfDocumentModel.Open(file.Path, prefs, WicImageCodec.Shared))
        {
            var editor = new PdfEditor(doc, vp, new ToolState(), new FakePdfHost());
            vp.Mode = PdfDisplayMode.SinglePage;
            vp.GoToPage(3);
            vp.SetZoom(2);
            editor.SaveViewState();
        }
        var again = new PdfViewport { ViewSize = new SizeD(628, 808) };
        using var reopened = PdfDocumentModel.Open(file.Path, prefs, WicImageCodec.Shared);
        var second = new PdfEditor(reopened, again, new ToolState(), new FakePdfHost());
        second.RestoreViewState();
        Assert.Equal(PdfDisplayMode.SinglePage, again.Mode);
        Assert.Equal(3, again.CurrentPage);
        Assert.Equal(2, again.Magnification);
        Assert.False(again.FitsWindow);

        prefs.PdfRememberPage = false;
        var third = new PdfViewport { ViewSize = new SizeD(628, 808) };
        var editor3 = new PdfEditor(reopened, third, new ToolState(), new FakePdfHost());
        editor3.RestoreViewState();
        Assert.Equal(0, third.CurrentPage);
    }
}
