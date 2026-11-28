using PreviewCore;

namespace OpenPreview.Pdf;

/// <summary>
/// Adds PDF to another image codec's export formats. ImageIO writes PDF on macOS; WIC can't, so MuPDF does it: one page
/// per frame, sized by the frame's resolution (ImageDocument.data(ofType:) uses PDFTools.pdfData the same way).
/// </summary>
public sealed class PdfExportCodec(IImageCodec inner) : IImageCodec
{
    public const string PdfType = "com.adobe.pdf";

    private static readonly ExportFormat s_pdf = new(PdfType, "PDF", SupportsQuality: false, SupportsAlpha: true, SupportsMultipleFrames: true);

    // Preview's order: HEIC, JPEG, (JPEG 2000, OpenEXR,) PDF, PNG, ...
    public IReadOnlyList<ExportFormat> ExportFormats
    {
        get
        {
            var formats = inner.ExportFormats.ToList();
            formats.Insert(formats.FindLastIndex(f => f.Identifier is "public.heic" or "public.jpeg") + 1, s_pdf);
            return formats;
        }
    }

    public DecodedImage Decode(byte[] data) => inner.Decode(data);

    public byte[] Encode(IReadOnlyList<DecodedFrame> frames, string typeIdentifier, double? quality = null, ImageProperties? container = null)
    {
        if (typeIdentifier != PdfType) return inner.Encode(frames, typeIdentifier, quality, container);
        if (frames.Count == 0) throw new PreviewException(PreviewErrorKind.Unwritable, "Nothing to save.");
        try
        {
            return PdfTools.PdfData(frames.Select(f => (f.Image, ImageCodec.Dpi(f.Properties))));
        }
        catch (PdfException e)
        {
            throw new PreviewException(PreviewErrorKind.Unwritable, $"The PDF couldn't be created. {e.Message}");
        }
    }

    public byte[] CopyLosslessly(byte[] data, bool removingGps, int? orientation = null) => inner.CopyLosslessly(data, removingGps, orientation);

    public bool CanWrite(string typeIdentifier) => typeIdentifier == PdfType || inner.CanWrite(typeIdentifier);

    public int FileOrientation(byte[] data) => inner.FileOrientation(data);
}
