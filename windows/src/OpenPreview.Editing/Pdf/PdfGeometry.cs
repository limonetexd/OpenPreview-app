using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>What annotations allow and how they move (isEditable/isResizable and trackMove in PDFContent.swift).</summary>
public static class PdfGeometry
{
    public static bool IsEditable(PdfAnnotation a) =>
        a.Type is not (PdfAnnotationType.Link or PdfAnnotationType.Popup or PdfAnnotationType.Widget or PdfAnnotationType.Unknown);

    /// <summary>
    /// Annotations that can be dragged. Text markup stays on its text (unlike PDFKit, which lets its rectangle drift),
    /// and polygons have no editable geometry here.
    /// </summary>
    public static bool IsMovable(PdfAnnotation a) => a.Type is PdfAnnotationType.Text or PdfAnnotationType.FreeText
        or PdfAnnotationType.Square or PdfAnnotationType.Circle or PdfAnnotationType.Line or PdfAnnotationType.Ink
        or PdfAnnotationType.Redact or PdfAnnotationType.Stamp or PdfAnnotationType.Caret or PdfAnnotationType.FileAttachment
        or PdfAnnotationType.Sound;

    public static bool IsResizable(PdfAnnotation a) => a.Type is PdfAnnotationType.Square or PdfAnnotationType.Circle
        or PdfAnnotationType.FreeText or PdfAnnotationType.Redact;

    /// <summary>Corner handles of a rectangle: (minX, minY), (maxX, minY), (minX, maxY), (maxX, maxY).</summary>
    public static PointD[] Corners(RectD r) =>
        [new(r.MinX, r.MinY), new(r.MaxX, r.MinY), new(r.MinX, r.MaxY), new(r.MaxX, r.MaxY)];

    /// <summary>The eight marquee handles as (point, x side -1/0/1, y side -1/0/1).</summary>
    public static IReadOnlyList<(PointD Point, int X, int Y)> MarqueeHandles(RectD r)
    {
        var handles = new List<(PointD, int, int)>();
        for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
                if (x != 0 || y != 0) handles.Add((new PointD(r.MidX + x * r.Width / 2, r.MidY + y * r.Height / 2), x, y));
        return handles;
    }

    public static PdfAnnotation Moved(PdfAnnotation a, PointD by)
    {
        PdfQuad Move(PdfQuad q) => new(q.TopLeft + by, q.TopRight + by, q.BottomLeft + by, q.BottomRight + by);
        return a with
        {
            Bounds = a.Bounds.Offset(by.X, by.Y),
            LineStart = a.LineStart + by,
            LineEnd = a.LineEnd + by,
            Strokes = a.Strokes.Select(s => (IReadOnlyList<PointD>)s.Select(p => p + by).ToList()).ToList(),
            Quads = a.Quads.Select(Move).ToList(),
        };
    }

    public static PdfAnnotation Resized(PdfAnnotation a, RectD bounds) =>
        a with { Bounds = bounds, Quads = a.Quads.Count > 0 ? [PdfQuad.FromRect(bounds)] : [] };

    /// <summary>
    /// Snaps edges and centre of a moved rectangle to those of other annotations within <paramref name="threshold"/>
    /// points (snapping in PDFContent.swift). The guides run along the aligned lines.
    /// </summary>
    public static (PointD Offset, IReadOnlyList<PdfGuide> Guides) Snap(RectD r, IReadOnlyList<RectD> others, double threshold)
    {
        var guides = new List<PdfGuide>();
        double Best(IEnumerable<double> values, IEnumerable<double> targets, bool vertical)
        {
            double best = threshold, delta = 0;
            double? at = null;
            foreach (var v in values)
                foreach (var t in targets)
                    if (Math.Abs(t - v) < best) (best, delta, at) = (Math.Abs(t - v), t - v, t);
            if (at is { } position) guides.Add(new PdfGuide(vertical, position));
            return delta;
        }
        double dx = Best([r.MinX, r.MidX, r.MaxX], others.SelectMany(o => new[] { o.MinX, o.MidX, o.MaxX }).ToList(), true);
        double dy = Best([r.MinY, r.MidY, r.MaxY], others.SelectMany(o => new[] { o.MinY, o.MidY, o.MaxY }).ToList(), false);
        return (new PointD(dx, dy), guides);
    }
}
