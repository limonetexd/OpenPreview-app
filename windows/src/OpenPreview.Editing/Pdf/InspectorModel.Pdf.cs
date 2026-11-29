using System.Globalization;
using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>One row of the PDF Annotations tab.</summary>
public sealed record PdfAnnotationRow(int Page, int Id, string Type, string Author, DateTimeOffset? Modified, string Contents);

// Show Inspector for PDF documents: General Info, Keywords, Encryption, Crop and Annotations (Inspector.swift).
public static partial class InspectorModel
{
    public static IReadOnlyList<string> PdfTabs { get; } = ["General Info", "Keywords", "Encryption", "Crop", "Annotations"];

    public static IReadOnlyList<(string Key, string Value)> PdfGeneral(PdfDocumentModel document, FileFacts? file,
        int currentPage, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var rows = new List<(string, string)>
        {
            ("File name:", document.FilePath is { } p ? Path.GetFileName(p) : document.DisplayName),
            ("Document type:", TypeDescription("com.adobe.pdf")),
        };
        if (file is not null)
        {
            rows.Add(("File size:", ByteSize.Format(file.Size, culture)));
            if (file.Created is { } c) rows.Add(("Creation date:", c.ToString("g", culture)));
            if (file.Modified is { } m) rows.Add(("Modification date:", m.ToString("g", culture)));
        }
        string Info(string key) => document.Info(key) is { Length: > 0 } v ? v : "-";
        rows.Add(("Title:", Info("Title")));
        rows.Add(("Author:", Info("Author")));
        rows.Add(("Subject:", Info("Subject")));
        rows.Add(("Content creator:", Info("Creator")));
        rows.Add(("PDF Producer:", Info("Producer")));
        if (!document.IsLocked)
        {
            var (major, minor) = document.Pdf.Version;
            rows.Add(("PDF version:", $"{major}.{minor}"));
            rows.Add(("Page count:", document.PageCount.ToString(culture)));
            if (currentPage >= 0 && currentPage < document.PageCount)
            {
                var size = document.Pages[currentPage].MediaBox.Size;
                rows.Add(("Page size:", string.Format(culture, "{0:F2} × {1:F2} cm ({2} × {3} pt)",
                    size.Width / 72 * 2.54, size.Height / 72 * 2.54, (int)size.Width, (int)size.Height)));
            }
        }
        bool encrypted = document.IsEncrypted;
        rows.Add(("Encrypted:", encrypted ? (document.IsLocked ? "Yes (locked)" : "Yes") : "No"));
        if (encrypted)
        {
            rows.Add(("Printing:", Allowed(document, PdfPermissions.Print)));
            rows.Add(("Copying:", Allowed(document, PdfPermissions.Copy)));
        }
        return rows;
    }

    private static string Allowed(PdfDocumentModel document, PdfPermissions permission) =>
        document.Permissions.HasFlag(permission) ? "Allowed" : "Not allowed";

    public static IReadOnlyList<(string Key, string Value)> PdfEncryptionRows(PdfDocumentModel document)
    {
        bool encrypted = document.IsEncrypted;
        var rows = new List<(string, string)> { ("Encrypt:", encrypted ? "Yes" : "No") };
        if (encrypted)
        {
            rows.Add(("Viewing:", document.IsLocked ? "Password required" : "Allowed"));
            rows.Add(("Printing:", Allowed(document, PdfPermissions.Print)));
            rows.Add(("Copying:", Allowed(document, PdfPermissions.Copy)));
        }
        return rows;
    }

    /// <summary>Media and crop box of the page, and the rectangular selection.</summary>
    public static IReadOnlyList<(string Key, string Value)> PdfCrop(PdfDocumentModel document, int page, RectD? selection,
        CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var rows = new List<(string, string)>();
        if (page < 0 || page >= document.PageCount) return rows;
        var info = document.Pages[page];
        foreach (var (name, r) in new[] { ("Media Box:", info.MediaBox), ("Crop Box:", info.CropBox) })
        {
            string Points(double v) => string.Format(culture, "{0:F1} pt", v);
            rows.Add((name, ""));
            rows.Add(("  Left:", Points(r.MinX)));
            rows.Add(("  Top:", Points(r.MaxY)));
            rows.Add(("  Width:", Points(r.Width)));
            rows.Add(("  Height:", Points(r.Height)));
        }
        if (selection is { } m)
            rows.Add(("Selection", string.Format(culture, "{0:F0} × {1:F0} pt at ({2:F0}, {3:F0})", m.Width, m.Height, m.MinX, m.MinY)));
        return rows;
    }

    private static string PdfTypeName(PdfAnnotationType type) => type switch
    {
        PdfAnnotationType.Square => "Rectangle",
        PdfAnnotationType.Circle => "Oval",
        PdfAnnotationType.StrikeOut => "Strike Through",
        PdfAnnotationType.FreeText => "Text",
        PdfAnnotationType.Text => "Note",
        PdfAnnotationType.Ink => "Sketch",
        _ => type.ToString(),
    };

    public static IReadOnlyList<PdfAnnotationRow> PdfAnnotations(PdfDocumentModel document) =>
        Enumerable.Range(0, document.PageCount)
            .SelectMany(p => document.Annotations(p).Where(PdfGeometry.IsEditable)
                .Select(a => new PdfAnnotationRow(p, a.Id, PdfTypeName(a.Type), a.Author ?? "", a.Modified, a.Contents)))
            .ToList();

    // MARK: Keywords (PDF documents keep them in the Info dictionary)

    public static KeywordResult AddKeyword(PdfDocumentModel document, string keyword)
    {
        var name = keyword.Trim();
        if (name.Length == 0) return KeywordResult.Unchanged;
        var list = document.Keywords.ToList();
        if (list.Contains(name)) return KeywordResult.Duplicate;
        list.Add(name);
        document.SetKeywords(list, "Add Keyword");
        return KeywordResult.Changed;
    }

    public static KeywordResult RenameKeyword(PdfDocumentModel document, int index, string newName)
    {
        var list = document.Keywords.ToList();
        if (index < 0 || index >= list.Count) return KeywordResult.Unchanged;
        var name = newName.Trim();
        if (name == list[index]) return KeywordResult.Unchanged;
        if (name.Length == 0) list.RemoveAt(index);
        else if (list.Where((k, i) => i != index).Contains(name)) return KeywordResult.Duplicate;
        else list[index] = name;
        document.SetKeywords(list, "Rename Keyword");
        return KeywordResult.Changed;
    }

    public static bool RemoveKeywords(PdfDocumentModel document, IEnumerable<int> indexes)
    {
        var list = document.Keywords.ToList();
        var remove = indexes.Where(i => i >= 0 && i < list.Count).Distinct().OrderDescending().ToList();
        if (remove.Count == 0) return false;
        foreach (var i in remove) list.RemoveAt(i);
        document.SetKeywords(list, remove.Count > 1 ? "Remove Keywords" : "Remove Keyword");
        return true;
    }
}
