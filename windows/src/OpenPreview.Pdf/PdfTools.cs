using PreviewCore;

namespace OpenPreview.Pdf;

/// <summary>PDF operations shared by the app and tests (macos/Sources/PreviewCore/PDFTools.swift).</summary>
public static class PdfTools
{
    /// <summary>US Letter in points.</summary>
    public static readonly SizeD Letter = new(612, 792);

    /// <summary>
    /// A redaction mark: a /Redact annotation, drawn solid black on screen; saving removes what it covers.
    /// No author, ever, unless the app adds one.
    /// </summary>
    public static PdfAnnotation MakeRedaction(RectD bounds) => new()
    {
        Type = PdfAnnotationType.Redact,
        Bounds = bounds,
        Color = RGBAColor.Black,
    };

    /// <summary>Redaction marks on all pages (PDFKit's adoptRedactions counts them the same way).</summary>
    public static int CountRedactions(PdfDocument document) =>
        Enumerable.Range(0, document.PageCount).Sum(p => document.GetAnnotations(p).Count(a => a.IsRedaction));

    /// <summary>A blank page the size of <paramref name="reference"/> (or US Letter) at index <paramref name="at"/>.</summary>
    public static void InsertBlankPage(PdfDocument document, int at, int? reference = null) =>
        document.InsertBlankPage(at, reference is { } r && r >= 0 && r < document.PageCount
            ? document.GetPageInfo(r).MediaBox.Size
            : Letter);

    /// <summary>One page per image, sized by the image resolution (72 dpi = 1 pt per pixel).</summary>
    public static PdfDocument FromImages(IEnumerable<(RGBABuffer Image, double Dpi)> images)
    {
        var document = PdfDocument.CreateEmpty();
        try
        {
            int i = 0;
            foreach (var (image, dpi) in images) document.InsertImagePage(i++, image, dpi);
            if (i == 0) throw new ArgumentException("No images.", nameof(images));
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>The PDF bytes of <see cref="FromImages"/> (pdfData(from:)).</summary>
    public static byte[] PdfData(IEnumerable<(RGBABuffer Image, double Dpi)> images)
    {
        using var document = FromImages(images);
        return document.SaveToBytes();
    }

    /// <summary>
    /// The standard font a free text annotation can use: MuPDF writes appearances with Helvetica, Times or Courier
    /// only, so other families fall back to the closest of those.
    /// </summary>
    public static string AnnotationFont(string? family)
    {
        var f = family ?? "";
        if (f.Contains("Courier", StringComparison.OrdinalIgnoreCase) || f.Contains("Consolas", StringComparison.OrdinalIgnoreCase)
            || f.Contains("Mono", StringComparison.OrdinalIgnoreCase)) return "Cour";
        if (f.Contains("Times", StringComparison.OrdinalIgnoreCase) || f.Contains("Georgia", StringComparison.OrdinalIgnoreCase)
            || f.Contains("serif", StringComparison.OrdinalIgnoreCase) && !f.Contains("sans", StringComparison.OrdinalIgnoreCase)) return "TiRo";
        return "Helv";
    }
}
