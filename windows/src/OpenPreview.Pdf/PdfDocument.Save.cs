using System.Runtime.InteropServices;

namespace OpenPreview.Pdf;

public sealed partial class PdfDocument
{
    private const int EncryptKeep = 0, EncryptNone = 1, EncryptAes256 = 5; // pdf_write_options do_encrypt

    /// <summary>
    /// Deletes for good what every redaction mark covers and keeps the marks (grey box with an X), as PDFKit's writer
    /// does. Saving applies it to a copy, so the marks in the open document stay reversible. Returns the mark count.
    /// </summary>
    public int ApplyRedactions()
    {
        int total = 0;
        for (int page = 0, pages = PageCount; page < pages; page++)
        {
            var marks = GetAnnotations(page).Where(a => a.IsRedaction).ToList();
            if (marks.Count == 0) continue;
            int p = page;
            Run((o, d) => Check(o, Native.opdf_redact_page(o, d, p)));
            foreach (var mark in marks)
            {
                var restored = AddAnnotation(p, mark with { Id = 0 });
                Run((o, d) => Check(o, Native.opdf_annot_set_redaction_appearance(o, d, p, restored.Id)));
            }
            total += marks.Count;
        }
        return total;
    }

    /// <summary>The document as a new file image. The open document is not changed.</summary>
    public byte[] SaveToBytes(PdfSaveOptions? options = null)
    {
        options ??= new PdfSaveOptions();
        if (IsLocked) throw new PdfException("Enter the document's password before saving it.");

        // Work on a copy: redaction and re-encryption are destructive, and writing renumbers objects.
        using var copy = Load(Write(EncryptKeep, null, null, 0, garbage: 0, compress: false));
        if (copy.IsLocked && (password is null || !copy.Unlock(password)))
            throw new PdfException("The document couldn't be reopened for saving.");
        if (options.ApplyRedactions) copy.ApplyRedactions();

        var encryption = options.Encryption;
        int method = encryption is not null ? EncryptAes256 : options.RemoveEncryption ? EncryptNone : EncryptKeep;
        // garbage 2: drop unreferenced objects (redacted content, deleted pages) and renumber. Not 3, which would merge
        // identical annotations into one object.
        return copy.Write(method, encryption?.OwnerPassword, encryption?.UserPassword,
            (int)(encryption?.Permissions ?? PdfPermissions.All), garbage: 2, compress: true);
    }

    /// <summary>Writes the file atomically (a temporary file next to it, then a rename).</summary>
    public void Save(string path, PdfSaveOptions? options = null)
    {
        var data = SaveToBytes(options);
        var full = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, data);
        try
        {
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private unsafe byte[] Write(int encrypt, string? ownerPassword, string? userPassword, int permissions, int garbage,
        bool compress) => Run((o, d) =>
    {
        Check(o, Native.opdf_write(o, d, encrypt, ownerPassword, userPassword, permissions, garbage, compress ? 1 : 0,
            out var data, out var length));
        var result = new byte[checked((int)length)];
        Marshal.Copy((nint)data, result, 0, result.Length);
        Native.opdf_free(o, data);
        return result;
    });
}
