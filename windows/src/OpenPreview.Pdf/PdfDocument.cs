using System.Runtime.InteropServices;
using PreviewCore;

namespace OpenPreview.Pdf;

/// <summary>
/// A PDF open in MuPDF (PDFKit's PDFDocument). The whole file is held in memory, so the file on disk can be replaced
/// while the document is open. All members may be called from any thread; they run on the MuPDF thread.
/// </summary>
public sealed partial class PdfDocument : IDisposable
{
    private sealed class Handle : SafeHandle
    {
        public Handle(nint doc) : base(0, true) => SetHandle(doc);
        public override bool IsInvalid => handle == 0;

        protected override bool ReleaseHandle()
        {
            var doc = handle;
            MuPdfThread.Shared.Post(o => Native.opdf_close(o, doc));
            return true;
        }
    }

    private readonly Handle handle;

    // Asked once when opening: pdf_needs_password tries the empty password, which would undo an authentication.
    private readonly bool needsPassword;
    private string? password;

    private PdfDocument(nint doc, bool needsPassword)
    {
        handle = new Handle(doc);
        this.needsPassword = needsPassword;
    }

    public void Dispose() => handle.Dispose();

    private T Run<T>(Func<nint, nint, T> call)
    {
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        return MuPdfThread.Shared.Run(o => call(o, handle.DangerousGetHandle()));
    }

    private void Run(Action<nint, nint> call) => Run((o, d) => { call(o, d); return true; });

    private static void Check(nint o, int status) => MuPdfThread.Check(o, status);

    // ---------------------------------------------------------------- opening and security

    /// <summary>Opens a file. Throws <see cref="PdfException"/> when it is not a readable PDF.</summary>
    public static PdfDocument Open(string path) => Load(File.ReadAllBytes(path));

    public static unsafe PdfDocument Load(ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        var (handle, locked) = MuPdfThread.Shared.Run(o =>
        {
            fixed (byte* p = copy)
            {
                Check(o, Native.opdf_open(o, p, (nuint)copy.Length, out var doc));
                int status = Native.opdf_needs_password(o, doc, out var needs);
                if (status != 0) Native.opdf_close(o, doc);
                Check(o, status);
                return (doc, needs != 0);
            }
        });
        return new PdfDocument(handle, locked);
    }

    /// <summary>A new document without pages.</summary>
    public static PdfDocument CreateEmpty() => new(MuPdfThread.Shared.Run(o =>
    {
        Check(o, Native.opdf_new_document(o, out var doc));
        return doc;
    }), needsPassword: false);

    /// <summary>A password is needed before the content can be read (PDFDocument.isLocked).</summary>
    public bool IsLocked => needsPassword && password is null;

    public bool IsEncrypted => Security().Encrypted;

    /// <summary>What the person who opened it may do; everything after opening with the owner password.</summary>
    public PdfPermissions Permissions => Security().Permissions;

    private (bool Encrypted, PdfPermissions Permissions) Security() => Run((o, d) =>
    {
        Check(o, Native.opdf_security(o, d, out var encrypted, out var permissions));
        return (encrypted != 0, (PdfPermissions)permissions);
    });

    /// <summary>Tries a user or owner password. The password is kept to save a protected copy later.</summary>
    public bool Unlock(string candidate)
    {
        bool ok = Run((o, d) =>
        {
            Check(o, Native.opdf_authenticate(o, d, candidate, out var result));
            // A failed attempt discards MuPDF's keys, so put back the access that worked before.
            if (result == 0 && (password is not null || !needsPassword))
                Check(o, Native.opdf_authenticate(o, d, password ?? "", out _));
            return result != 0;
        });
        if (ok) password = candidate;
        return ok;
    }

    // ---------------------------------------------------------------- metadata

    /// <summary>An /Info entry such as "Title", "Author", "Subject", "Keywords", "Creator" or "Producer".</summary>
    public string? GetInfo(string key) => Run((o, d) =>
    {
        Check(o, Native.opdf_get_info(o, d, key, out var value));
        return value == 0 ? null : MuPdfThread.TakeString(o, value);
    });

    /// <summary>Sets an /Info entry; null or empty removes it.</summary>
    public void SetInfo(string key, string? value) => Run((o, d) => Check(o, Native.opdf_set_info(o, d, key, value)));

    /// <summary>The PDF version (header, or the catalog's /Version when later).</summary>
    public (int Major, int Minor) Version => Run((o, d) =>
    {
        Check(o, Native.opdf_version(o, d, out var version));
        return (version / 10, version % 10);
    });

    // ---------------------------------------------------------------- pages

    public int PageCount => Run((o, d) =>
    {
        Check(o, Native.opdf_page_count(o, d, out var count));
        return count;
    });

    private void CheckPage(int page)
    {
        if (page < 0 || page >= PageCount) throw new ArgumentOutOfRangeException(nameof(page));
    }

    public unsafe PdfPageInfo GetPageInfo(int page)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_page_get_info(o, d, page, out var info));
            return new PdfPageInfo(ToRect(info.Media), ToRect(info.Crop), info.Rotate);
        });
    }

    /// <summary>Logical page number ("iv", "12"); empty when the document has no page labels.</summary>
    public string PageLabel(int page)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_page_label(o, d, page, out var label));
            return MuPdfThread.TakeString(o, label);
        });
    }

    /// <summary>Rotates by a multiple of 90 degrees (positive = clockwise).</summary>
    public void RotatePage(int page, int degrees)
    {
        CheckPage(page);
        Run((o, d) => Check(o, Native.opdf_page_rotate(o, d, page, degrees)));
    }

    /// <summary>Sets the page's /CropBox (user space); null removes it.</summary>
    public unsafe void SetCropBox(int page, RectD? box)
    {
        CheckPage(page);
        Run((o, d) =>
        {
            if (box is { } b)
            {
                var r = b.Standardized();
                float* rect = stackalloc float[4] { (float)r.MinX, (float)r.MinY, (float)r.MaxX, (float)r.MaxY };
                Check(o, Native.opdf_page_set_crop(o, d, page, rect));
            }
            else
            {
                Check(o, Native.opdf_page_set_crop(o, d, page, null));
            }
        });
    }

    /// <summary>Removes a page, keeping it to restore. The last page can't be removed.</summary>
    public PdfRemovedPage RemovePage(int page)
    {
        CheckPage(page);
        if (PageCount <= 1) throw new InvalidOperationException("A document needs at least one page.");
        return Run((o, d) =>
        {
            Check(o, Native.opdf_page_remove(o, d, page, out var id));
            return new PdfRemovedPage(id, page);
        });
    }

    public void RestorePage(PdfRemovedPage removed, int? at = null)
    {
        int index = Math.Clamp(at ?? removed.Index, 0, PageCount);
        Run((o, d) => Check(o, Native.opdf_page_restore(o, d, index, removed.ObjectNumber)));
    }

    /// <summary>
    /// Moves page <paramref name="from"/> to the gap before index <paramref name="to"/> (as counted before the move),
    /// like PDFContainer.movePage. Returns the page's new index.
    /// </summary>
    public int MovePage(int from, int to)
    {
        CheckPage(from);
        if (from == to) return from;
        var removed = Run((o, d) =>
        {
            Check(o, Native.opdf_page_remove(o, d, from, out var id));
            return new PdfRemovedPage(id, from);
        });
        int dest = Math.Clamp(to > from ? to - 1 : to, 0, PageCount);
        RestorePage(removed, dest);
        return dest;
    }

    public void InsertBlankPage(int at, SizeD size)
    {
        int index = Math.Clamp(at, 0, PageCount);
        Run((o, d) => Check(o, Native.opdf_page_insert_blank(o, d, index, (float)size.Width, (float)size.Height)));
    }

    /// <summary>Adds a page showing the image, sized by its resolution (72 dpi = 1 point per pixel).</summary>
    public unsafe void InsertImagePage(int at, RGBABuffer image, double dpi = 72)
    {
        int index = Math.Clamp(at, 0, PageCount);
        double scale = 72 / Math.Max(dpi, 1);
        Run((o, d) =>
        {
            fixed (byte* p = image.Pixels)
                Check(o, Native.opdf_page_insert_image(o, d, index, p, image.Width, image.Height,
                    (float)(image.Width * scale), (float)(image.Height * scale)));
        });
    }

    /// <summary>Inserts pages of another document before index <paramref name="at"/>, with their annotations.</summary>
    public void InsertPages(int at, PdfDocument source, int from = 0, int? count = null)
    {
        ObjectDisposedException.ThrowIf(source.handle.IsClosed, source);
        if (source.IsLocked) throw new PdfException("The document to insert is password protected.");
        int available = source.PageCount;
        int n = count ?? available - from;
        if (from < 0 || n < 0 || from + n > available) throw new ArgumentOutOfRangeException(nameof(from));
        int index = Math.Clamp(at, 0, PageCount);
        Run((o, d) =>
        {
            for (int i = 0; i < n; i++)
                Check(o, Native.opdf_page_graft(o, d, index + i, source.handle.DangerousGetHandle(), from + i));
        });
    }

    // ---------------------------------------------------------------- rendering and text

    /// <summary>Renders a page (or a tile of it) at <paramref name="scale"/> pixels per point into BGRA rows.</summary>
    public unsafe void RenderBgra(int page, double scale, int x, int y, int width, int height, Span<byte> bgra,
        PdfRenderOptions? options = null)
    {
        CheckPage(page);
        options ??= new PdfRenderOptions();
        if (width <= 0 || height <= 0 || bgra.Length < checked(width * height * 4))
            throw new ArgumentException("The buffer does not match the tile size.", nameof(bgra));
        int flags = (options.Annotations ? 1 : 0) | (options.BlackRedactions ? 2 : 0);
        var skip = options.Skip.ToArray();
        var output = new byte[width * height * 4];
        Run((o, d) =>
        {
            fixed (byte* p = output)
            fixed (int* s = skip)
                Check(o, Native.opdf_render(o, d, page, (float)scale, x, y, width, height, flags, s, skip.Length, p));
        });
        output.CopyTo(bgra);
    }

    /// <summary>Like <see cref="RenderBgra"/> without blocking the caller (page tiles on screen).</summary>
    public async Task<byte[]> RenderTileAsync(int page, double scale, int x, int y, int width, int height,
        PdfRenderOptions options)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("Empty tile.", nameof(width));
        bool added = false;
        handle.DangerousAddRef(ref added); // keeps the document open until the tile is drawn
        return await DrawTile(page, scale, x, y, width, height, options).ConfigureAwait(false);
    }

    private Task<byte[]> DrawTile(int page, double scale, int x, int y, int width, int height, PdfRenderOptions options)
    {
        int flags = (options.Annotations ? 1 : 0) | (options.BlackRedactions ? 2 : 0);
        var skip = options.Skip.ToArray();
        return MuPdfThread.Shared.RunAsync(o =>
        {
            try
            {
                return Draw(o, handle.DangerousGetHandle(), page, (float)scale, x, y, width, height, flags, skip);
            }
            finally
            {
                handle.DangerousRelease();
            }
        });
    }

    private static unsafe byte[] Draw(nint o, nint d, int page, float scale, int x, int y, int width, int height, int flags,
        int[] skip)
    {
        var output = new byte[checked(width * height * 4)];
        fixed (byte* p = output)
        fixed (int* s = skip)
            Check(o, Native.opdf_render(o, d, page, scale, x, y, width, height, flags, s, skip.Length, p));
        return output;
    }

    /// <summary>One annotation alone, as it is drawn on the page at <paramref name="scale"/> pixels per point.</summary>
    public unsafe PdfSprite RenderAnnotation(int page, int id, double scale)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_annot_render(o, d, page, id, (float)scale, out int x, out int y, out int w, out int h, out var data));
            var bgra = new ReadOnlySpan<byte>(data, checked(w * h * 4)).ToArray();
            Native.opdf_free(o, data);
            return new PdfSprite(bgra, x, y, w, h);
        });
    }

    /// <summary>The displayed page (crop box, rotated) at <paramref name="scale"/> pixels per point, on white.</summary>
    public RGBABuffer Render(int page, double scale = 1, PdfRenderOptions? options = null)
    {
        options ??= new PdfRenderOptions();
        var size = GetPageInfo(page).DisplaySize;
        int w = options.TileWidth > 0 ? options.TileWidth : Math.Max(1, (int)(size.Width * scale));
        int h = options.TileHeight > 0 ? options.TileHeight : Math.Max(1, (int)(size.Height * scale));
        var image = new RGBABuffer(w, h);
        var px = image.Pixels;
        RenderBgra(page, scale, options.TileX, options.TileY, w, h, px, options);
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return image;
    }

    /// <summary>Plain text of a page, one line per text line.</summary>
    public string GetText(int page)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_page_text(o, d, page, out var text));
            return MuPdfThread.TakeString(o, text);
        });
    }

    /// <summary>Plain text of the whole document.</summary>
    public string Text => string.Concat(Enumerable.Range(0, PageCount).Select(GetText));

    public unsafe IReadOnlyList<PdfCharacter> GetCharacters(int page)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_page_chars(o, d, page, out var codes, out var quads, out var lines, out var count));
            var result = new PdfCharacter[count];
            for (int i = 0; i < count; i++) result[i] = new PdfCharacter(codes[i], ToQuad(quads + i * 8), lines[i]);
            Native.opdf_free(o, codes);
            Native.opdf_free(o, quads);
            Native.opdf_free(o, lines);
            return result;
        });
    }

    /// <summary>Matches on one page, ignoring case and diacritics (as the macOS app searches).</summary>
    public unsafe IReadOnlyList<PdfSearchHit> Search(string needle, int page)
    {
        CheckPage(page);
        if (string.IsNullOrEmpty(needle)) return [];
        return Run((o, d) =>
        {
            Check(o, Native.opdf_search_page(o, d, page, needle, out var quads, out var hits, out var count));
            var result = new List<PdfSearchHit>();
            for (int i = 0; i < count;)
            {
                int hit = hits[i];
                var parts = new List<PdfQuad>();
                for (; i < count && hits[i] == hit; i++) parts.Add(ToQuad(quads + i * 8));
                result.Add(new PdfSearchHit(page, parts));
            }
            Native.opdf_free(o, quads);
            Native.opdf_free(o, hits);
            return result;
        });
    }

    /// <summary>Matches in the whole document, in reading order.</summary>
    public IReadOnlyList<PdfSearchHit> Search(string needle) =>
        Enumerable.Range(0, PageCount).SelectMany(p => Search(needle, p)).ToList();

    // ---------------------------------------------------------------- outline and links

    public unsafe IReadOnlyList<PdfOutlineItem> Outline => Run((o, d) =>
    {
        Check(o, Native.opdf_outline(o, d, out var items, out var count));
        var result = new PdfOutlineItem[count];
        for (int i = 0; i < count; i++)
        {
            var item = items[i];
            result[i] = new PdfOutlineItem(Marshal.PtrToStringUTF8(item.Title) ?? "", item.Depth, item.Page,
                new PointD(item.X, item.Y), Marshal.PtrToStringUTF8(item.Uri) ?? "", item.Open != 0);
        }
        Native.opdf_outline_free(o, items, count);
        return result;
    });

    public unsafe IReadOnlyList<PdfLink> GetLinks(int page)
    {
        CheckPage(page);
        return Run((o, d) =>
        {
            Check(o, Native.opdf_links(o, d, page, out var items, out var count));
            var result = new PdfLink[count];
            for (int i = 0; i < count; i++)
            {
                var item = items[i];
                result[i] = new PdfLink(ToRect(item.Rect), item.Page, new PointD(item.X, item.Y),
                    Marshal.PtrToStringUTF8(item.Uri) ?? "");
            }
            Native.opdf_links_free(o, items, count);
            return result;
        });
    }

    private static unsafe RectD ToRect(float* r) =>
        RectD.FromCorners(new PointD(r[0], r[1]), new PointD(r[2], r[3]));

    private static unsafe PdfQuad ToQuad(float* q) => new(
        new PointD(q[0], q[1]), new PointD(q[2], q[3]), new PointD(q[4], q[5]), new PointD(q[6], q[7]));
}
