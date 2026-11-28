using System.Globalization;
using System.IO.Compression;
using System.Text;
using PreviewCore;

namespace OpenPreview.Pdf.Tests;

/// <summary>Hand-written PDFs with known text and drawings (the Swift tests draw them with Core Graphics).</summary>
internal static class TestPdf
{
    public static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.pdf");

    /// <summary>One US Letter page per content stream; /F1 is Helvetica.</summary>
    public static byte[] Build(params string[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "", // pages, filled below
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var kids = new List<string>();
        foreach (var content in pages)
        {
            int page = objects.Count + 1;
            kids.Add($"{page} 0 R");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {page + 1} 0 R >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', kids)}] /Count {kids.Count} >>";

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    public static string Text(string text, double x, double y, double size = 24) =>
        string.Create(CultureInfo.InvariantCulture, $"BT /F1 {size} Tf {x} {y} Td ({text}) Tj ET\n");

    public static string Fill(RGBAColor c, RectD r) =>
        string.Create(CultureInfo.InvariantCulture, $"{c.R} {c.G} {c.B} rg {r.X} {r.Y} {r.Width} {r.Height} re f\n");

    /// <summary>The file's bytes followed by every deflated stream inflated, to look for leftover content.</summary>
    public static string Inflated(byte[] pdf)
    {
        var all = new StringBuilder(Encoding.Latin1.GetString(pdf));
        var text = Encoding.Latin1.GetString(pdf);
        for (int at = text.IndexOf("stream", StringComparison.Ordinal); at >= 0; at = text.IndexOf("stream", at + 6, StringComparison.Ordinal))
        {
            int start = at + 6;
            if (start < text.Length && text[start] == '\r') start++;
            if (start >= text.Length || text[start] != '\n') continue;
            start++;
            int end = text.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end < 0) break;
            try
            {
                using var zip = new ZLibStream(new MemoryStream(pdf, start, end - start), CompressionMode.Decompress);
                var output = new MemoryStream();
                zip.CopyTo(output);
                all.Append(Encoding.Latin1.GetString(output.ToArray()));
            }
            catch (InvalidDataException)
            {
                // not deflated
            }
        }
        return all.ToString();
    }

    /// <summary>RGB of pixel (x, y) of a rendering at 1 px/pt, y measured from the bottom of a 792 pt page.</summary>
    public static (int R, int G, int B) Pixel(RGBABuffer image, double x, double y)
    {
        int row = image.Height - 1 - (int)y, i = image.Offset((int)x, row);
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }
}
