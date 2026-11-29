using System.Text;
using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

public enum PdfChangeKind { Annotations, Fields, Pages, Info, Unlocked, Saved }

/// <summary>What changed; <see cref="Page"/> is -1 when it is not about one page.</summary>
public sealed record PdfDocumentChange(PdfChangeKind Kind, int Page = -1);

/// <summary>
/// The PDF document behind a window (PDFContainer.swift, Preview's PVPDFPageContainer): every edit is one named undo
/// step, redaction marks stay reversible until the file is written, passwords and permissions apply when saving, and
/// annotations carry a name only when "Add name to annotations" is on. Page data is cached until it changes.
/// </summary>
public sealed class PdfDocumentModel : IDisposable
{
    private readonly Prefs _prefs;
    private readonly IImageCodec? _codec;
    private IReadOnlyList<PdfPageInfo>? _pages;
    private readonly Dictionary<int, IReadOnlyList<PdfAnnotation>> _annotations = [];
    private readonly Dictionary<int, IReadOnlyList<PdfWidget>> _widgets = [];
    private readonly Dictionary<int, IReadOnlyList<PdfLink>> _links = [];
    private readonly Dictionary<int, PdfTextIndex> _text = [];
    private readonly Dictionary<int, int> _pageRevisions = [];
    private int _revision;
    private (bool Changed, PdfEncryption? Value) _security;
    private int _changeCount;

    public PdfDocumentModel(PdfDocument pdf, Prefs prefs, IImageCodec? codec = null)
    {
        Pdf = pdf;
        _prefs = prefs;
        _codec = codec;
        UndoManager.Changed += (_, change) =>
        {
            _changeCount = change switch
            {
                UndoChange.Done or UndoChange.Redone => _changeCount + 1,
                UndoChange.Undone => _changeCount - 1,
                _ => 0,
            };
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public static PdfDocumentModel Open(string path, Prefs prefs, IImageCodec? codec = null) =>
        new(PdfDocument.Open(path), prefs, codec) { FilePath = Path.GetFullPath(path) };

    public void Dispose() => Pdf.Dispose();

    public PdfDocument Pdf { get; }
    public Prefs Prefs => _prefs;
    public UndoManager UndoManager { get; } = new();
    public string? FilePath { get; private set; }
    public string DisplayName => FilePath is { } p ? Path.GetFileName(p) : "Untitled";
    public bool IsEdited => _changeCount != 0;

    /// <summary>Content of the document changed (redraw, reload panels).</summary>
    public event EventHandler<PdfDocumentChange>? Changed;

    /// <summary>The edited state or the undo menu titles may have changed.</summary>
    public event EventHandler? StateChanged;

    // MARK: Reading

    public bool IsLocked => Pdf.IsLocked;

    /// <summary>Renames or moves the file (File › Rename…, Move To…); never replaces another file.</summary>
    public void Relocate(string newPath)
    {
        if (FilePath is not { } old) throw new InvalidOperationException("The document has no file.");
        newPath = Path.GetFullPath(newPath);
        File.Move(old, newPath);
        FilePath = newPath;
        Notify(PdfChangeKind.Saved);
    }
    public bool IsEncrypted => Pdf.IsEncrypted;
    public PdfPermissions Permissions => Pdf.Permissions;

    public IReadOnlyList<PdfPageInfo> Pages
    {
        get
        {
            if (IsLocked) return [];
            return _pages ??= Enumerable.Range(0, Pdf.PageCount).Select(Pdf.GetPageInfo).ToList();
        }
    }

    public int PageCount => Pages.Count;
    public string PageLabel(int page) => page >= 0 && page < PageCount ? Pdf.PageLabel(page) : "";
    public string? Info(string key) => Pdf.GetInfo(key);

    private IReadOnlyList<T> PageData<T>(Dictionary<int, IReadOnlyList<T>> cache, int page, Func<int, IReadOnlyList<T>> read)
    {
        if (page < 0 || page >= PageCount) return [];
        if (!cache.TryGetValue(page, out var list)) cache[page] = list = read(page);
        return list;
    }

    public IReadOnlyList<PdfAnnotation> Annotations(int page) => PageData(_annotations, page, Pdf.GetAnnotations);
    public PdfAnnotation? Annotation(int page, int id) => Annotations(page).FirstOrDefault(a => a.Id == id);
    public IReadOnlyList<PdfWidget> Widgets(int page) => PageData(_widgets, page, Pdf.GetWidgets);
    public IReadOnlyList<PdfLink> Links(int page) => PageData(_links, page, Pdf.GetLinks);

    public PdfTextIndex Text(int page)
    {
        if (page < 0 || page >= PageCount) return new PdfTextIndex([]);
        if (!_text.TryGetValue(page, out var index)) _text[page] = index = new PdfTextIndex(Pdf.GetCharacters(page));
        return index;
    }

    /// <summary>Changes whenever the page's look changes (cached page images are keyed by it).</summary>
    public (int Document, int Page) Revision(int page) => (_revision, _pageRevisions.GetValueOrDefault(page));

    public bool HasPendingRedactions =>
        Enumerable.Range(0, PageCount).Any(p => Annotations(p).Any(a => a.IsRedaction));

    // MARK: Invalidation

    private void Notify(PdfChangeKind kind, int page = -1) => Changed?.Invoke(this, new PdfDocumentChange(kind, page));

    private void AnnotationsChanged(int page)
    {
        _annotations.Remove(page);
        _pageRevisions[page] = _pageRevisions.GetValueOrDefault(page) + 1;
        Notify(PdfChangeKind.Annotations, page);
    }

    private void FieldsChanged()
    {
        _widgets.Clear(); // a field can be shown on several pages
        // Every page may look different, but none changed its size: cached images are stale, not unusable.
        for (int p = 0; p < PageCount; p++) _pageRevisions[p] = _pageRevisions.GetValueOrDefault(p) + 1;
        Notify(PdfChangeKind.Fields);
    }

    private void PagesChanged(PdfChangeKind kind = PdfChangeKind.Pages)
    {
        _pages = null;
        _annotations.Clear();
        _widgets.Clear();
        _links.Clear();
        _text.Clear();
        _pageRevisions.Clear();
        _revision++;
        Notify(kind);
    }

    // MARK: Password

    public bool Unlock(string password)
    {
        if (!Pdf.Unlock(password)) return false;
        PagesChanged(PdfChangeKind.Unlocked);
        return true;
    }

    // MARK: Annotations

    private PdfAnnotation Create(int page, PdfAnnotation annotation) => Pdf.AddAnnotation(page,
        annotation with { Id = 0, Author = _prefs.AnnotationAuthor, Modified = annotation.Modified ?? DateTimeOffset.UtcNow });

    public PdfAnnotation Add(int page, PdfAnnotation annotation, string name)
    {
        var added = Create(page, annotation);
        UndoManager.Register(name, () => Remove(page, added.Id, name));
        AnnotationsChanged(page);
        return added;
    }

    /// <summary>Adds several annotations as one undo step (a highlight over several lines).</summary>
    public IReadOnlyList<PdfAnnotation> AddAll(IReadOnlyList<(int Page, PdfAnnotation Annotation)> items, string name)
    {
        var added = items.Select(i => (i.Page, Annotation: Create(i.Page, i.Annotation))).ToList();
        if (added.Count == 0) return [];
        var ids = added.Select(a => (a.Page, a.Annotation.Id)).ToList();
        UndoManager.Register(name, () => RemoveAll(ids, name));
        foreach (var page in added.Select(a => a.Page).Distinct()) AnnotationsChanged(page);
        return added.Select(a => a.Annotation).ToList();
    }

    public void Remove(int page, int id, string name = "Delete")
    {
        var removed = Pdf.RemoveAnnotation(page, id);
        UndoManager.Register(name, () => Restore(removed, name));
        AnnotationsChanged(page);
    }

    private void Restore(PdfRemovedAnnotation removed, string name)
    {
        Pdf.RestoreAnnotation(removed);
        UndoManager.Register(name, () => Remove(removed.Page, removed.Id, name));
        AnnotationsChanged(removed.Page);
    }

    private void RemoveAll(List<(int Page, int Id)> ids, string name)
    {
        var removed = Enumerable.Reverse(ids).Select(x => Pdf.RemoveAnnotation(x.Page, x.Id)).ToList();
        UndoManager.Register(name, () => RestoreAll(removed, name));
        foreach (var page in ids.Select(x => x.Page).Distinct()) AnnotationsChanged(page);
    }

    private void RestoreAll(List<PdfRemovedAnnotation> removed, string name)
    {
        // Last removed first, so every index is right again.
        for (int i = removed.Count - 1; i >= 0; i--) Pdf.RestoreAnnotation(removed[i]);
        var ids = Enumerable.Reverse(removed).Select(r => (r.Page, r.Id)).ToList();
        UndoManager.Register(name, () => RemoveAll(ids, name));
        foreach (var page in removed.Select(r => r.Page).Distinct()) AnnotationsChanged(page);
    }

    /// <summary>Writes the changed properties of an annotation (same id) as one undo step.</summary>
    public PdfAnnotation Change(int page, PdfAnnotation updated, string name) =>
        Apply(page, updated with { Modified = DateTimeOffset.UtcNow }, name);

    private PdfAnnotation Apply(int page, PdfAnnotation snapshot, string name)
    {
        var old = Pdf.GetAnnotation(page, snapshot.Id);
        var now = Pdf.SetAnnotation(page, snapshot);
        UndoManager.Register(name, () => Apply(page, old, name));
        AnnotationsChanged(page);
        return now;
    }

    // MARK: Forms

    public void ToggleField(int page, int id)
    {
        if (Pdf.GetWidget(page, id).ReadOnly) return;
        var before = Pdf.GetWidgetState(page, id);
        Pdf.ToggleWidget(page, id);
        FieldDone(page, id, before);
    }

    public void SetFieldText(int page, int id, string text)
    {
        var widget = Pdf.GetWidget(page, id);
        if (widget.ReadOnly || widget.Value == text) return;
        var before = Pdf.GetWidgetState(page, id);
        Pdf.SetWidgetText(page, id, text);
        FieldDone(page, id, before);
    }

    public void SetFieldChoice(int page, int id, IReadOnlyList<string> values)
    {
        var widget = Pdf.GetWidget(page, id);
        if (widget.ReadOnly || widget.Selected.SequenceEqual(values)) return;
        var before = Pdf.GetWidgetState(page, id);
        Pdf.SetWidgetChoice(page, id, values);
        FieldDone(page, id, before);
    }

    private void FieldDone(int page, int id, PdfFieldState before)
    {
        if (!Pdf.GetWidgetState(page, id).Values.SequenceEqual(before.Values))
            UndoManager.Register("Fill Form", () => RestoreField(page, id, before));
        FieldsChanged();
    }

    private void RestoreField(int page, int id, PdfFieldState state)
    {
        var now = Pdf.GetWidgetState(page, id);
        Pdf.SetWidgetState(page, id, state);
        UndoManager.Register("Fill Form", () => RestoreField(page, id, now));
        FieldsChanged();
    }

    // MARK: Document information

    public IReadOnlyList<string> Keywords => (Pdf.GetInfo("Keywords") ?? "")
        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public void SetKeywords(IReadOnlyList<string> keywords, string name) =>
        SetInfo("Keywords", keywords.Count == 0 ? null : string.Join(", ", keywords), name);

    private void SetInfo(string key, string? value, string name)
    {
        var old = Pdf.GetInfo(key);
        Pdf.SetInfo(key, value);
        UndoManager.Register(name, () => SetInfo(key, old, name));
        Notify(PdfChangeKind.Info);
    }

    // MARK: Security (Edit Permissions…)

    /// <summary>The protection chosen with Edit Permissions, applied by every later save.</summary>
    public (bool Changed, PdfEncryption? Value) Security => _security;

    /// <summary>New passwords and permissions for the next saves; null removes protection.</summary>
    public void SetSecurity(PdfEncryption? encryption) => ApplySecurity((true, encryption));

    private void ApplySecurity((bool, PdfEncryption?) value)
    {
        var old = _security;
        _security = value;
        UndoManager.Register("Permissions Change", () => ApplySecurity(old));
        Notify(PdfChangeKind.Info);
    }

    private PdfSaveOptions SaveOptions => !_security.Changed ? new PdfSaveOptions()
        : _security.Value is { } e ? new PdfSaveOptions { Encryption = e }
        : new PdfSaveOptions { RemoveEncryption = true };

    // MARK: Saving

    /// <summary>Writes the file; redaction marks delete their content in the written copy only.</summary>
    public void Save() => SaveAs(FilePath ?? throw new InvalidOperationException("The document has no file."));

    public void SaveAs(string path)
    {
        Pdf.Save(path, SaveOptions);
        FilePath = Path.GetFullPath(path);
        _changeCount = 0;
        StateChanged?.Invoke(this, EventArgs.Empty);
        Notify(PdfChangeKind.Saved);
    }

    /// <summary>Writes a copy without changing the open document (Export).</summary>
    public void Export(string path, PdfSaveOptions options) => Pdf.Save(path, options);

    // MARK: Pages

    public void RotatePages(IReadOnlyList<int> pages, int degrees) =>
        Rotate(pages.Where(p => p >= 0 && p < PageCount).ToList(), degrees, degrees < 0 ? "Rotate Left" : "Rotate Right");

    private void Rotate(List<int> pages, int degrees, string name)
    {
        if (pages.Count == 0) return;
        foreach (var p in pages) Pdf.RotatePage(p, degrees);
        UndoManager.Register(name, () => Rotate(pages, -degrees, name));
        PagesChanged();
    }

    /// <summary>Removes pages; false (nothing happens) when that would leave none.</summary>
    public bool RemovePages(IEnumerable<int> indexes, string name = "Delete Page")
    {
        var list = indexes.Where(i => i >= 0 && i < PageCount).Distinct().Order().ToList();
        if (list.Count == 0 || list.Count >= PageCount) return false;
        var removed = Enumerable.Reverse(list).Select(Pdf.RemovePage).ToList();
        UndoManager.Register(name, () => RestorePages(removed, name));
        PagesChanged();
        return true;
    }

    private void RestorePages(List<PdfRemovedPage> removed, string name)
    {
        // Removed from the highest index down: put back from the lowest up.
        for (int i = removed.Count - 1; i >= 0; i--) Pdf.RestorePage(removed[i]);
        var indexes = removed.Select(r => r.Index).ToList();
        UndoManager.Register(name, () => RemovePages(indexes, name));
        PagesChanged();
    }

    /// <summary>Moves a page to the gap before <paramref name="to"/> (counted before the move).</summary>
    public bool MovePage(int from, int to)
    {
        if (from < 0 || from >= PageCount || to < 0 || to > PageCount) return false;
        int now = Pdf.MovePage(from, to);
        if (now == from) return false;
        UndoManager.Register("Move Page", () => MovePage(now, from > now ? from + 1 : from));
        PagesChanged();
        return true;
    }

    /// <summary>
    /// Moves several pages (keeping their order) to the gap before <paramref name="before"/>, as one undo step
    /// (dragging thumbnails).
    /// </summary>
    public bool MovePages(IReadOnlyList<int> pages, int before)
    {
        var moving = pages.Where(p => p >= 0 && p < PageCount).Distinct().Order().ToList();
        if (moving.Count == 0 || before < 0 || before > PageCount) return false;
        var order = Enumerable.Range(0, PageCount).Where(i => !moving.Contains(i)).ToList();
        order.InsertRange(order.Count(i => i < before), moving);
        return Reorder(order, "Move Page");
    }

    /// <summary>Rearranges the pages: <paramref name="order"/>[new index] = old index.</summary>
    private bool Reorder(List<int> order, string name)
    {
        var current = Enumerable.Range(0, PageCount).ToList();
        if (order.SequenceEqual(current)) return false;
        for (int target = 0; target < order.Count; target++)
        {
            int from = current.IndexOf(order[target]);
            if (from == target) continue;
            Pdf.MovePage(from, target);
            current.RemoveAt(from);
            current.Insert(target, order[target]);
        }
        var inverse = new int[order.Count];
        for (int i = 0; i < order.Count; i++) inverse[order[i]] = i;
        UndoManager.Register(name, () => Reorder([.. inverse], name));
        PagesChanged();
        return true;
    }

    public void InsertBlankPage(int at, int? reference = null)
    {
        int index = Math.Clamp(at, 0, PageCount);
        PdfTools.InsertBlankPage(Pdf, index, reference);
        Inserted(index, 1, "Insert Blank Page");
    }

    /// <summary>
    /// Inserts every page of PDF files and one page per image of image files before <paramref name="at"/>. A file that
    /// can't be read leaves the document unchanged. Returns the number of pages added.
    /// </summary>
    public int InsertFiles(int at, IReadOnlyList<string> paths)
    {
        var sources = new List<object>();
        try
        {
            foreach (var path in paths) sources.Add(ReadSource(path));
            int index = Math.Clamp(at, 0, PageCount), count = 0;
            foreach (var source in sources)
            {
                if (source is PdfDocument document)
                {
                    int pages = document.PageCount;
                    Pdf.InsertPages(index + count, document);
                    count += pages;
                }
                else
                {
                    foreach (var frame in ((DecodedImage)source).Frames)
                        Pdf.InsertImagePage(index + count++, frame.Image, ImageCodec.Dpi(frame.Properties));
                }
            }
            if (count > 0) Inserted(index, count, "Insert Page from File");
            return count;
        }
        finally
        {
            foreach (var document in sources.OfType<PdfDocument>()) document.Dispose();
        }
    }

    private object ReadSource(string path)
    {
        var data = File.ReadAllBytes(path);
        // The header may follow some other bytes.
        if (data.AsSpan(0, Math.Min(data.Length, 1024)).IndexOf("%PDF-"u8) >= 0)
        {
            var document = PdfDocument.Load(data);
            if (!document.IsLocked) return document;
            document.Dispose();
            throw new PdfException($"“{Path.GetFileName(path)}” is password protected.");
        }
        var codec = _codec ?? ImageCodec.Default ?? throw new PdfException("Images can't be read here.");
        return codec.Decode(data);
    }

    private void Inserted(int index, int count, string name)
    {
        UndoManager.Register(name, () => TakeOut(index, count, name));
        PagesChanged();
    }

    private void TakeOut(int index, int count, string name)
    {
        var removed = Enumerable.Range(index, count).Reverse().Select(Pdf.RemovePage).ToList();
        UndoManager.Register(name, () =>
        {
            for (int i = removed.Count - 1; i >= 0; i--) Pdf.RestorePage(removed[i]);
            Inserted(index, count, name);
        });
        PagesChanged();
    }

    public void SetCropBox(int page, RectD? box)
    {
        if (page < 0 || page >= PageCount) return;
        var old = Pages[page];
        Pdf.SetCropBox(page, box);
        RectD? restore = old.CropBox == old.MediaBox ? null : old.CropBox;
        UndoManager.Register("Crop", () => SetCropBox(page, restore));
        PagesChanged();
    }
}
