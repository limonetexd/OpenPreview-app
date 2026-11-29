using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

// Text selection, search and data detectors.
public sealed partial class PdfEditor
{
    /// <summary>Matches shown at most (search in PDFContent.swift).</summary>
    public const int SearchLimit = 2000;

    private (int Page, int Index)? _anchor, _focus;
    private readonly Dictionary<int, IReadOnlyList<PdfDetection>> _detections = [];
    private IReadOnlyList<PdfSearchHit> _results = [];

    // MARK: Text selection

    /// <summary>Selected characters per page, [From, To).</summary>
    private IEnumerable<(int Page, int From, int To)> SelectedRanges()
    {
        if (_anchor is not { } a || _focus is not { } f) yield break;
        var (start, end) = a.Page < f.Page || (a.Page == f.Page && a.Index <= f.Index) ? (a, f) : (f, a);
        for (int page = start.Page; page <= end.Page; page++)
        {
            int from = page == start.Page ? start.Index : 0;
            int to = page == end.Page ? end.Index : _document.Text(page).Count;
            if (to > from) yield return (page, from, to);
        }
    }

    public bool HasTextSelection => SelectedRanges().Any();

    public string SelectedText => string.Join("\n", SelectedRanges()
        .Select(r => _document.Text(r.Page).Substring(r.From, r.To)).Where(t => t.Length > 0));

    /// <summary>One quad per selected line of the page.</summary>
    public IReadOnlyList<PdfQuad> TextQuads(int page) => SelectedRanges().Where(r => r.Page == page)
        .SelectMany(r => _document.Text(r.Page).Lines(r.From, r.To)).Select(l => l.Quad).ToList();

    /// <summary>Bounds of the selection on its first page.</summary>
    private (int Page, RectD Rect)? TextSelectionBounds()
    {
        foreach (var r in SelectedRanges())
        {
            var bounds = _document.Text(r.Page).Lines(r.From, r.To).Aggregate(RectD.Null, (b, l) => b.Union(l.Quad.Bounds));
            if (!bounds.IsNull) return (r.Page, bounds);
        }
        return null;
    }

    private void ClearTextSelection()
    {
        if (_anchor is null && _focus is null) return;
        _anchor = _focus = null;
        SelectionDidChange();
    }

    private void SetTextSelection((int Page, int Index) anchor, (int Page, int Index) focus)
    {
        _anchor = anchor;
        _focus = focus;
        SelectionDidChange();
    }

    /// <summary>Select All: the page in the rectangular selection tool, otherwise all text.</summary>
    public void SelectAll()
    {
        if (_viewport.PageCount == 0) return;
        EndEditing();
        _selected = null;
        if (_tools.Tool.Kind == ToolKind.RectangularSelection)
        {
            int page = _viewport.CurrentPage;
            SetMarquee((page, _document.Pages[page].CropBox));
            return;
        }
        int last = _viewport.PageCount - 1;
        SetTextSelection((0, 0), (last, _document.Text(last).Count));
    }

    // MARK: Search

    public IReadOnlyList<PdfSearchHit> SearchResults => _results;
    public int SearchIndex { get; private set; } = -1;
    public string SearchQuery { get; private set; } = "";

    /// <summary>Matches in the whole document, ignoring case and diacritics. Safe to call from a background thread.</summary>
    public IReadOnlyList<PdfSearchHit> FindAll(string query, int pageCount, CancellationToken cancel = default)
    {
        var hits = new List<PdfSearchHit>();
        if (string.IsNullOrEmpty(query)) return hits;
        for (int page = 0; page < pageCount && hits.Count < SearchLimit; page++)
        {
            cancel.ThrowIfCancellationRequested();
            hits.AddRange(_document.Pdf.Search(query, page).Take(SearchLimit - hits.Count));
        }
        return hits;
    }

    public void Search(string query) => ShowSearchResults(query, FindAll(query, _viewport.PageCount));

    /// <summary>Highlights the results of <see cref="FindAll"/> and goes to the first.</summary>
    public void ShowSearchResults(string query, IReadOnlyList<PdfSearchHit> hits)
    {
        SearchQuery = query;
        _results = hits;
        SearchIndex = -1;
        if (hits.Count > 0) ShowResult(0);
        else SelectionDidChange();
    }

    public void ClearSearch()
    {
        SearchQuery = "";
        _results = [];
        SearchIndex = -1;
        _host.Invalidate();
    }

    public void ShowResult(int index)
    {
        if (index < 0 || index >= _results.Count) return;
        SearchIndex = index;
        var hit = _results[index];
        _selected = null;
        var text = _document.Text(hit.Page);
        var areas = hit.Quads.Select(q => q.Bounds.Inset(-0.5, -0.5)).ToList();
        var (from, to) = (int.MaxValue, 0);
        for (int i = 0; i < text.Count; i++)
        {
            var center = text.Quad(i).Bounds.Center;
            if (areas.Any(a => a.Contains(center))) (from, to) = (Math.Min(from, i), i + 1);
        }
        if (to > 0) SetTextSelection((hit.Page, from), (hit.Page, to));
        _viewport.Reveal(hit.Page, hit.Bounds);
        _host.Invalidate();
    }

    public void FindNext() => Step(1);
    public void FindPrevious() => Step(-1);

    private void Step(int by)
    {
        if (_results.Count == 0)
        {
            _host.Beep();
            return;
        }
        ShowResult(((SearchIndex + by) % _results.Count + _results.Count) % _results.Count);
    }

    /// <summary>Use Selection for Find.</summary>
    public string? SelectionForFind => SelectedText is { Length: > 0 } s ? s : null;

    // MARK: Data detectors

    public IReadOnlyList<PdfDetection> Detections(int page)
    {
        if (page < 0 || page >= _viewport.PageCount) return [];
        if (_detections.TryGetValue(page, out var found)) return found;
        var text = _document.Text(page);
        found = PdfDetectors.Find(text.Text).Select(d =>
        {
            var (start, end) = text.Characters(d.Start, d.Length);
            return d with { Page = page, Rects = text.Lines(start, end).Select(l => l.Quad.Bounds).ToList() };
        }).Where(d => d.Rects.Count > 0).ToList();
        return _detections[page] = found;
    }

    /// <summary>The detected item under the pointer (highlighted, with a pointing hand).</summary>
    public PdfDetection? Hovered { get; private set; }

    private PdfDetection? DetectionAt(int page, PointD p)
    {
        if (LinkAt(page, p) is not null || AnnotationAt(page, p) is not null) return null;
        return Detections(page).FirstOrDefault(d => d.Rects.Any(r => r.Inset(-1, -1).Contains(p)));
    }

    private PdfLink? LinkAt(int page, PointD p) => _document.Links(page).FirstOrDefault(l => l.Bounds.Contains(p));

    /// <summary>A link annotation: into the document, or to a web, mail or phone address.</summary>
    private void Follow(int page, PdfLink link, PointD view)
    {
        if (link.Page >= 0)
        {
            RememberPosition();
            _viewport.GoTo(link.Page, link.Destination);
        }
        else if (PdfDetectors.CanOpen(link.Uri))
        {
            _host.OpenLink(link.Uri);
        }
        else if (link.Uri.Length > 0)
        {
            // Anything else can only be copied.
            _host.ShowDetectorMenu(new PdfDetection(PdfDetectionKind.Link, 0, link.Uri.Length, link.Uri, null) { Page = page }, view);
        }
    }

    // MARK: Pointer without buttons

    /// <summary>Where the pointer is (the loupe follows it).</summary>
    public PointD? PointerLocation { get; private set; }

    public void PointerMoved(PointD view)
    {
        PointerLocation = view;
        PdfDetection? next = null;
        if (_tools.Tool.Kind == ToolKind.TextSelection && _viewport.PageAt(view) is var page && page >= 0)
            next = DetectionAt(page, _viewport.ToPage(page, view));
        if (!Equals(next, Hovered))
        {
            Hovered = next;
            _host.Invalidate();
        }
        else if (_magnifierOn)
        {
            _host.Invalidate();
        }
    }

    public void PointerExited()
    {
        PointerLocation = null;
        Hovered = null;
        _host.Invalidate();
    }
}
