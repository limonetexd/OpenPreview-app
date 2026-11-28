using System.Runtime.InteropServices;
using PreviewCore;

namespace OpenPreview.Pdf;

public sealed partial class PdfDocument
{
    private const int StringContents = 0, StringAuthor = 1, StringIcon = 2, StringFont = 3;

    /// <summary>Annotations of a page in drawing order (popups and form fields are not listed).</summary>
    public IReadOnlyList<PdfAnnotation> GetAnnotations(int page)
    {
        CheckPage(page);
        return Run((o, d) => Ids(o, d, page).Select(id => Read(o, d, page, id)).ToList());
    }

    public PdfAnnotation GetAnnotation(int page, int id)
    {
        CheckPage(page);
        return Run((o, d) => Read(o, d, page, id));
    }

    /// <summary>
    /// Adds an annotation and returns it as stored. Like PDFContainer.add it carries no author unless one is given,
    /// and it gets a modification date. Text markup without quads covers its bounds.
    /// </summary>
    public PdfAnnotation AddAnnotation(int page, PdfAnnotation annotation)
    {
        CheckPage(page);
        var want = annotation with { Modified = annotation.Modified ?? DateTimeOffset.UtcNow };
        if ((want.IsTextMarkup) && want.Quads.Count == 0) want = want with { Quads = [PdfQuad.FromRect(want.Bounds)] };
        return Run((o, d) =>
        {
            Check(o, Native.opdf_annot_create(o, d, page, (int)want.Type, out var id));
            Write(o, d, page, Read(o, d, page, id), want);
            return Read(o, d, page, id);
        });
    }

    /// <summary>Writes every property that differs from the stored annotation (matched by id).</summary>
    public PdfAnnotation SetAnnotation(int page, PdfAnnotation annotation)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            var now = Read(o, d, page, annotation.Id);
            if (now.Type != annotation.Type) throw new ArgumentException("The annotation type can't change.", nameof(annotation));
            Write(o, d, page, now, annotation);
            return Read(o, d, page, annotation.Id);
        });
    }

    public PdfRemovedAnnotation RemoveAnnotation(int page, int id)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_annot_delete(o, d, page, id, out var index));
            return new PdfRemovedAnnotation(page, id, index);
        });
    }

    public void RestoreAnnotation(PdfRemovedAnnotation removed)
    {
        CheckPage(removed.Page);
        Run((o, d) => Check(o, Native.opdf_annot_restore(o, d, removed.Page, removed.Id, removed.Index)));
    }

    /// <summary>Any page still carries a redaction mark (PDFContainer.hasPendingRedactions).</summary>
    public bool HasPendingRedactions =>
        Enumerable.Range(0, PageCount).Any(p => GetAnnotations(p).Any(a => a.IsRedaction));

    private static unsafe int[] Ids(nint o, nint d, int page)
    {
        Check(o, Native.opdf_annot_ids(o, d, page, out var ids, out var count));
        var result = new ReadOnlySpan<int>(ids, count).ToArray();
        Native.opdf_free(o, ids);
        return result;
    }

    private static unsafe PdfAnnotation Read(nint o, nint d, int page, int id)
    {
        Check(o, Native.opdf_annot_get(o, d, page, id, out var info));
        var type = (PdfAnnotationType)info.Type;

        var quads = new PdfQuad[info.QuadCount];
        if (quads.Length > 0)
        {
            var q = new float[quads.Length * 8];
            fixed (float* p = q)
            {
                Check(o, Native.opdf_annot_get_quads(o, d, page, id, p, quads.Length));
                for (int i = 0; i < quads.Length; i++) quads[i] = ToQuad(p + i * 8);
            }
        }

        var strokes = new IReadOnlyList<PointD>[info.StrokeCount];
        for (int s = 0; s < strokes.Length; s++)
        {
            Check(o, Native.opdf_annot_get_stroke_length(o, d, page, id, s, out var length));
            var xy = new float[length * 2];
            fixed (float* p = xy) Check(o, Native.opdf_annot_get_stroke(o, d, page, id, s, p, length));
            var points = new PointD[length];
            for (int i = 0; i < length; i++) points[i] = new PointD(xy[i * 2], xy[i * 2 + 1]);
            strokes[s] = points;
        }

        string GetString(int which)
        {
            Check(o, Native.opdf_annot_get_string(o, d, page, id, which, out var s));
            return MuPdfThread.TakeString(o, s);
        }

        var author = GetString(StringAuthor);
        bool freeText = type == PdfAnnotationType.FreeText;
        return new PdfAnnotation
        {
            Id = id,
            Type = type,
            Bounds = ToRect(info.Rect),
            Color = ToColor(info.Color, info.ColorN),
            InteriorColor = ToColor(info.Interior, info.InteriorN),
            BorderWidth = SupportsBorder(type) ? info.BorderWidth : null,
            Opacity = info.Opacity,
            Contents = GetString(StringContents),
            Author = author.Length > 0 ? author : null,
            Quads = quads,
            Strokes = strokes,
            LineStart = new PointD(info.Line[0], info.Line[1]),
            LineEnd = new PointD(info.Line[2], info.Line[3]),
            StartStyle = (PdfLineEnding)info.LineStartStyle,
            EndStyle = (PdfLineEnding)info.LineEndStyle,
            FontName = freeText ? GetString(StringFont) : null,
            FontSize = freeText ? info.FontSize : 12,
            FontColor = freeText ? ToColor(info.FontColor, info.FontColorN) : null,
            Alignment = (PdfTextAlignment)info.Quadding,
            Icon = SupportsIcon(type) ? GetString(StringIcon) : null,
            Flags = info.Flags,
            Modified = info.Modified > 0 ? DateTimeOffset.FromUnixTimeSeconds(info.Modified) : null,
        };
    }

    private static unsafe void Write(nint o, nint d, int page, PdfAnnotation now, PdfAnnotation want)
    {
        int id = now.Id;
        var type = now.Type;

        if (type == PdfAnnotationType.FreeText)
        {
            string font = want.FontName ?? now.FontName ?? "Helv";
            var fontColor = want.FontColor ?? now.FontColor ?? RGBAColor.Black;
            if (font != now.FontName || !Same(want.FontSize, now.FontSize) || !Same(fontColor, now.FontColor))
            {
                var c = Components(fontColor);
                fixed (float* p = c) Check(o, Native.opdf_annot_set_font(o, d, page, id, font, (float)want.FontSize, c.Length, p));
            }
            if (want.Alignment != now.Alignment) Check(o, Native.opdf_annot_set_quadding(o, d, page, id, (int)want.Alignment));
        }

        // Before the geometry: changing the width grows or shrinks /Rect, so the bounds are written again after it.
        bool widthChanged = false;
        if (SupportsBorder(type) && want.BorderWidth is { } width && !Same(width, now.BorderWidth ?? -1))
        {
            Check(o, Native.opdf_annot_set_border_width(o, d, page, id, (float)width));
            widthChanged = true;
        }

        if (type == PdfAnnotationType.Line &&
            (!Same(want.LineStart, now.LineStart) || !Same(want.LineEnd, now.LineEnd) || want.StartStyle != now.StartStyle || want.EndStyle != now.EndStyle))
        {
            float* line = stackalloc float[4]
            {
                (float)want.LineStart.X, (float)want.LineStart.Y, (float)want.LineEnd.X, (float)want.LineEnd.Y,
            };
            Check(o, Native.opdf_annot_set_line(o, d, page, id, line, (int)want.StartStyle, (int)want.EndStyle));
        }

        if (type == PdfAnnotationType.Ink && want.Strokes.Count > 0 && !Same(want.Strokes, now.Strokes))
        {
            var lengths = want.Strokes.Select(s => s.Count).ToArray();
            var xy = want.Strokes.SelectMany(s => s).SelectMany(p => new[] { (float)p.X, (float)p.Y }).ToArray();
            fixed (int* l = lengths)
            fixed (float* p = xy)
                Check(o, Native.opdf_annot_set_ink(o, d, page, id, lengths.Length, l, p));
        }

        if (SupportsQuads(type) && want.Quads.Count > 0 && !Same(want.Quads, now.Quads))
        {
            var q = want.Quads.SelectMany(v => new[] { v.TopLeft, v.TopRight, v.BottomLeft, v.BottomRight })
                .SelectMany(p => new[] { (float)p.X, (float)p.Y }).ToArray();
            fixed (float* p = q) Check(o, Native.opdf_annot_set_quads(o, d, page, id, want.Quads.Count, p));
        }

        if (SupportsRect(type) && !want.Bounds.IsEmpty && (widthChanged || !Same(want.Bounds, now.Bounds)))
        {
            var r = want.Bounds.Standardized();
            float* rect = stackalloc float[4] { (float)r.MinX, (float)r.MinY, (float)r.MaxX, (float)r.MaxY };
            Check(o, Native.opdf_annot_set_rect(o, d, page, id, rect));
        }

        if (!Same(want.Color, now.Color))
        {
            var c = Components(want.Color);
            fixed (float* p = c) Check(o, Native.opdf_annot_set_color(o, d, page, id, c.Length, p));
        }

        if (SupportsInterior(type) && !Same(want.InteriorColor, now.InteriorColor))
        {
            var c = Components(want.InteriorColor);
            fixed (float* p = c) Check(o, Native.opdf_annot_set_interior_color(o, d, page, id, c.Length, p));
        }

        if (!Same(want.Opacity, now.Opacity)) Check(o, Native.opdf_annot_set_opacity(o, d, page, id, (float)want.Opacity));

        if (SupportsIcon(type) && want.Icon is { Length: > 0 } icon && icon != now.Icon)
            Check(o, Native.opdf_annot_set_string(o, d, page, id, StringIcon, icon));

        if (want.Contents != now.Contents) Check(o, Native.opdf_annot_set_string(o, d, page, id, StringContents, want.Contents));

        if (IsMarkupType(type) && want.Author != now.Author)
            Check(o, Native.opdf_annot_set_string(o, d, page, id, StringAuthor, want.Author));

        if (want.Flags is { } flags && flags != now.Flags) Check(o, Native.opdf_annot_set_flags(o, d, page, id, flags));

        if (want.Modified is { } modified)
            Check(o, Native.opdf_annot_set_modified(o, d, page, id, modified.ToUnixTimeSeconds()));
    }

    // Which properties MuPDF accepts for which subtype (pdf-annot.c).
    private static bool SupportsRect(PdfAnnotationType t) => t is PdfAnnotationType.Text or PdfAnnotationType.FreeText
        or PdfAnnotationType.Square or PdfAnnotationType.Circle or PdfAnnotationType.Redact or PdfAnnotationType.Stamp
        or PdfAnnotationType.Caret or PdfAnnotationType.FileAttachment or PdfAnnotationType.Sound;

    private static bool SupportsBorder(PdfAnnotationType t) => t is PdfAnnotationType.Circle or PdfAnnotationType.FreeText
        or PdfAnnotationType.Ink or PdfAnnotationType.Line or PdfAnnotationType.Polygon or PdfAnnotationType.PolyLine
        or PdfAnnotationType.Square;

    private static bool SupportsInterior(PdfAnnotationType t) => t is PdfAnnotationType.Circle or PdfAnnotationType.Line
        or PdfAnnotationType.PolyLine or PdfAnnotationType.Polygon or PdfAnnotationType.Square;

    private static bool SupportsQuads(PdfAnnotationType t) => t is PdfAnnotationType.Highlight or PdfAnnotationType.Underline
        or PdfAnnotationType.StrikeOut or PdfAnnotationType.Squiggly or PdfAnnotationType.Redact;

    private static bool SupportsIcon(PdfAnnotationType t) => t is PdfAnnotationType.Text or PdfAnnotationType.Stamp
        or PdfAnnotationType.FileAttachment or PdfAnnotationType.Sound;

    private static bool IsMarkupType(PdfAnnotationType t) => t is not (PdfAnnotationType.Link or PdfAnnotationType.Popup
        or PdfAnnotationType.Widget or PdfAnnotationType.Screen or PdfAnnotationType.PrinterMark
        or PdfAnnotationType.TrapNet or PdfAnnotationType.Watermark or PdfAnnotationType.ThreeD
        or PdfAnnotationType.Movie or PdfAnnotationType.RichMedia or PdfAnnotationType.Projection or PdfAnnotationType.Unknown);

    private static unsafe RGBAColor? ToColor(float* c, int n) => n switch
    {
        1 => RGBAColor.Gray(c[0]),
        3 => new RGBAColor(c[0], c[1], c[2]),
        4 => new RGBAColor((1 - c[0]) * (1 - c[3]), (1 - c[1]) * (1 - c[3]), (1 - c[2]) * (1 - c[3])),
        _ => null,
    };

    /// <summary>RGB components; no components (= no colour) for null or fully transparent.</summary>
    private static float[] Components(RGBAColor? color) =>
        color is { } c && c.IsVisible ? [(float)c.R, (float)c.G, (float)c.B] : [];

    // Values come back from MuPDF as single precision, so compare with a tolerance.
    private static bool Same(double a, double b) => Math.Abs(a - b) < 0.001;
    private static bool Same(PointD a, PointD b) => Same(a.X, b.X) && Same(a.Y, b.Y);
    private static bool Same(RectD a, RectD b) => Same(a.X, b.X) && Same(a.Y, b.Y) && Same(a.Width, b.Width) && Same(a.Height, b.Height);

    private static bool Same(RGBAColor? a, RGBAColor? b)
    {
        var x = Components(a);
        var y = Components(b);
        return x.Length == y.Length && x.Zip(y).All(p => Same(p.First, p.Second));
    }

    private static bool Same(IReadOnlyList<PdfQuad> a, IReadOnlyList<PdfQuad> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Same(p.First.TopLeft, p.Second.TopLeft) && Same(p.First.TopRight, p.Second.TopRight)
            && Same(p.First.BottomLeft, p.Second.BottomLeft) && Same(p.First.BottomRight, p.Second.BottomRight));

    private static bool Same(IReadOnlyList<IReadOnlyList<PointD>> a, IReadOnlyList<IReadOnlyList<PointD>> b) =>
        a.Count == b.Count && a.Zip(b).All(s => s.First.Count == s.Second.Count && s.First.Zip(s.Second).All(p => Same(p.First, p.Second)));
}
