using System.Globalization;
using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>Sidebar contents (SidebarMode in DocumentWindowController.swift).</summary>
public enum SidebarMode { Thumbnails, Outline, Annotations, Bookmarks, Search }

/// <summary>A row of the Highlights and Notes, Bookmarks or Search Results list (SidebarRow in Sidebar.swift).</summary>
public sealed record SidebarRow(int Page)
{
    public string Title { get; init; } = "";
    public string Right { get; init; } = "";
    public string Body { get; init; } = "";
    public string Note { get; init; } = "";
    public RGBAColor? Color { get; init; }
    /// <summary>Annotation of the row (Highlights and Notes), else 0.</summary>
    public int AnnotationId { get; init; }
    /// <summary>First search hit of the page (Search Results), else -1.</summary>
    public int HitIndex { get; init; } = -1;
    /// <summary>Ranges of <see cref="Body"/> drawn in bold (the search term).</summary>
    public IReadOnlyList<(int Start, int Length)> Bold { get; init; } = [];
}

/// <summary>Builds the sidebar lists of a PDF (port of the list building in Sidebar.swift).</summary>
public static class SidebarRows
{
    public static string PageLabel(PdfDocumentModel pdf, int page) =>
        pdf.PageLabel(page) is { Length: > 0 } l ? l : (page + 1).ToString(CultureInfo.CurrentCulture);

    private static string Collapse(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Text-markup and note annotations only, ordered by page and then position (top first, then left).</summary>
    public static IReadOnlyList<SidebarRow> Annotations(PdfDocumentModel pdf)
    {
        var rows = new List<SidebarRow>();
        for (int page = 0; page < pdf.PageCount; page++)
        {
            var list = pdf.Annotations(page)
                .Where(a => a.Type is PdfAnnotationType.Highlight or PdfAnnotationType.Underline or PdfAnnotationType.StrikeOut or PdfAnnotationType.Text)
                .OrderByDescending(a => Math.Round(a.Bounds.MaxY))
                .ThenBy(a => a.Bounds.MinX);
            foreach (var a in list)
            {
                var note = a.Contents.Trim();
                var body = note;
                if (a.Type != PdfAnnotationType.Text)
                {
                    body = Collapse(MarkedText(pdf, page, a));
                    if (note == body) note = "";
                }
                else note = "";
                var title = a.Author ?? "";
                if (title.Length == 0 && body.Length == 0 && note.Length == 0)
                    title = a.Type == PdfAnnotationType.Text ? "Note" : a.Type.ToString();
                rows.Add(new SidebarRow(page)
                {
                    Title = title, Right = PageLabel(pdf, page), Body = body, Note = note, Color = a.Color, AnnotationId = a.Id,
                });
            }
        }
        return rows;
    }

    /// <summary>Characters whose centre lies inside one of the annotation's quads (or its bounds).</summary>
    private static string MarkedText(PdfDocumentModel pdf, int page, PdfAnnotation a)
    {
        var text = pdf.Text(page);
        var areas = a.Quads.Count > 0 ? a.Quads.Select(q => q.Bounds).ToList() : [a.Bounds];
        var parts = new List<string>();
        int start = -1;
        for (int i = 0; i <= text.Count; i++)
        {
            bool inside = false;
            if (i < text.Count)
            {
                var b = text.Quad(i).Bounds;
                var centre = new PointD((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2);
                inside = areas.Any(r => centre.X >= r.MinX && centre.X <= r.MaxX && centre.Y >= r.MinY && centre.Y <= r.MaxY);
            }
            if (inside && start < 0) start = i;
            if (!inside && start >= 0)
            {
                parts.Add(text.Substring(start, i));
                start = -1;
            }
        }
        return string.Join(' ', parts);
    }

    /// <summary>Page label plus the start of the page text (whitespace collapsed, at most 128 characters).</summary>
    public static IReadOnlyList<SidebarRow> Bookmarks(PdfDocumentModel pdf, IEnumerable<int> pages) =>
        pages.Where(p => p >= 0 && p < pdf.PageCount).Order().Select(page =>
        {
            var raw = pdf.Pdf.GetText(page);
            var text = Collapse(raw.Length > 1536 ? raw[..1536] : raw);
            if (text.Length > 128) text = text[..128];
            return new SidebarRow(page) { Right = PageLabel(pdf, page), Body = text.Length == 0 ? "No Content" : text };
        }).ToList();

    /// <summary>One row per page with a match, in page order: "Page <label>", the count and the first match's line.</summary>
    public static IReadOnlyList<SidebarRow> Search(PdfDocumentModel pdf, IReadOnlyList<PdfSearchHit> hits, string query)
    {
        var rows = new List<SidebarRow>();
        foreach (var group in hits.Select((h, i) => (Hit: h, Index: i)).GroupBy(x => x.Hit.Page).OrderBy(g => g.Key))
        {
            var first = group.First();
            int page = group.Key, count = group.Count();
            var line = Collapse(LineOf(pdf, page, first.Hit));
            rows.Add(new SidebarRow(page)
            {
                Title = $"Page {PageLabel(pdf, page)}",
                Right = count == 1 ? "1 match" : $"{count} matches",
                Body = line,
                Bold = Occurrences(line, query),
                HitIndex = first.Index,
            });
        }
        return rows;
    }

    private static string LineOf(PdfDocumentModel pdf, int page, PdfSearchHit hit)
    {
        var text = pdf.Text(page);
        if (text.Count == 0 || hit.Quads.Count == 0) return "";
        var b = hit.Quads[0].Bounds;
        // Just inside the left edge of the match, half way up.
        int at = text.CharAt(new PointD(b.MinX + Math.Min(1, b.Width / 4), (b.MinY + b.MaxY) / 2), Math.Max(2, b.Height / 2));
        if (at < 0) return "";
        var (start, end) = text.LineAt(at);
        return text.Substring(start, end);
    }

    private static List<(int, int)> Occurrences(string line, string query)
    {
        var found = new List<(int, int)>();
        if (query.Length == 0) return found;
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        for (int from = 0; from < line.Length;)
        {
            int at = compare.IndexOf(line.AsSpan(from), query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace, out int length);
            if (at < 0) break;
            found.Add((from + at, length));
            from += at + Math.Max(length, 1);
        }
        return found;
    }
}
