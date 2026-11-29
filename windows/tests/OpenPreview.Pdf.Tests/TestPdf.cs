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

    /// <summary>Writes objects numbered from 1 (object 1 is the catalog) with an xref table.</summary>
    public static byte[] Assemble(IReadOnlyList<string> objects)
    {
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

    private static string Stream(string dictionary, string content) =>
        $"<< {dictionary} /Length {content.Length} >>\nstream\n{content}\nendstream";

    /// <summary>
    /// One US Letter page with a form: text field "name" at (72, 700, 200 × 20), read-only text field "ref" at
    /// (300, 700), check box "agree" at (72, 660, 18 × 18), radio buttons "colour" (Red at (72, 620), Green at
    /// (120, 620)), combo box "size" (Small, Medium, Large) at (72, 580) and multi-select list "tags" at (72, 500).
    /// </summary>
    public static byte[] Form()
    {
        const string box = "/Type /XObject /Subtype /Form /BBox [0 0 18 18]";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R 8 0 R 11 0 R 12 0 R 15 0 R] /DR << /Font << /Helv 3 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [4 0 R] /Count 1 >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents 5 0 R /Annots [6 0 R 7 0 R 9 0 R 10 0 R 11 0 R 12 0 R 15 0 R] >>",
            Stream("", "BT /F1 12 Tf 72 740 Td (Form) Tj ET"),
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /TU (Your name) /Rect [72 700 272 720] /DA (/Helv 12 Tf 0 g) /MaxLen 40 /F 4 /P 4 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /Rect [72 660 90 678] /V /Off /AS /Off /AP << /N << /Yes 13 0 R /Off 14 0 R >> >> /F 4 /P 4 0 R >>",
            "<< /FT /Btn /Ff 49152 /T (colour) /V /Off /Kids [9 0 R 10 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 8 0 R /Rect [72 620 90 638] /AS /Off /AP << /N << /Red 13 0 R /Off 14 0 R >> >> /F 4 /P 4 0 R >>",
            "<< /Type /Annot /Subtype /Widget /Parent 8 0 R /Rect [120 620 138 638] /AS /Off /AP << /N << /Green 13 0 R /Off 14 0 R >> >> /F 4 /P 4 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Ch /Ff 131072 /T (size) /Opt [(Small) (Medium) (Large)] /V (Small) /Rect [72 580 172 598] /DA (/Helv 10 Tf 0 g) /F 4 /P 4 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /Ff 1 /T (ref) /V (A-1) /Rect [300 700 400 720] /DA (/Helv 12 Tf 0 g) /F 4 /P 4 0 R >>",
            Stream(box, "0 g 4 4 10 10 re f"),
            Stream(box, ""),
            "<< /Type /Annot /Subtype /Widget /FT /Ch /Ff 2097152 /T (tags) /Opt [[(r) (Red)] [(g) (Green)] [(b) (Blue)]] /Rect [72 500 172 560] /DA (/Helv 10 Tf 0 g) /F 4 /P 4 0 R >>",
        };
        return Assemble(objects);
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
