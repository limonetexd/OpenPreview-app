using System.Runtime.InteropServices;

namespace OpenPreview.Pdf;

/// <summary>Exports of openpreview_mupdf.dll (windows/native/shim/opdf.c). Call only on <see cref="MuPdfThread"/>.</summary>
internal static unsafe partial class Native
{
    private const string Dll = "openpreview_mupdf";

    [StructLayout(LayoutKind.Sequential)]
    internal struct AnnotInfo
    {
        public int Id;
        public int Type;
        public fixed float Rect[4];
        public fixed float Color[4];
        public int ColorN;
        public fixed float Interior[4];
        public int InteriorN;
        public float BorderWidth;
        public float Opacity;
        public int Flags;
        public int LineStartStyle;
        public int LineEndStyle;
        public fixed float Line[4];
        public int QuadCount;
        public int StrokeCount;
        public int Quadding;
        public float FontSize;
        public fixed float FontColor[4];
        public int FontColorN;
        public long Modified;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PageInfo
    {
        public fixed float Media[4];
        public fixed float Crop[4];
        public int Rotate;
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OutlineItem
    {
        public int Depth;
        public int Page;
        public float X;
        public float Y;
        public int Open;
        public nint Title;
        public nint Uri;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LinkItem
    {
        public fixed float Rect[4];
        public int Page;
        public float X;
        public float Y;
        public nint Uri;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WidgetInfo
    {
        public int Id;
        public int Type;
        public fixed float Rect[4];
        public int FieldFlags;
        public int Checked;
        public int MaxLength;
        public int Quadding;
        public float FontSize;
        public int OptionCount;
        public int SelectedCount;
    }

    [LibraryImport(Dll)] internal static partial nint opdf_create();
    [LibraryImport(Dll)] internal static partial nint opdf_error(nint o);
    [LibraryImport(Dll)] internal static partial void opdf_free(nint o, void* p);

    [LibraryImport(Dll)] internal static partial int opdf_open(nint o, byte* data, nuint len, out nint doc);
    [LibraryImport(Dll)] internal static partial int opdf_new_document(nint o, out nint doc);
    [LibraryImport(Dll)] internal static partial void opdf_close(nint o, nint doc);

    [LibraryImport(Dll)] internal static partial int opdf_needs_password(nint o, nint doc, out int needs);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_authenticate(nint o, nint doc, string password, out int result);
    [LibraryImport(Dll)] internal static partial int opdf_security(nint o, nint doc, out int encrypted, out int permissions);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_get_info(nint o, nint doc, string key, out nint value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_set_info(nint o, nint doc, string key, string? value);

    [LibraryImport(Dll)] internal static partial int opdf_version(nint o, nint doc, out int version);
    [LibraryImport(Dll)] internal static partial int opdf_page_count(nint o, nint doc, out int count);
    [LibraryImport(Dll)] internal static partial int opdf_page_get_info(nint o, nint doc, int page, out PageInfo info);
    [LibraryImport(Dll)] internal static partial int opdf_page_label(nint o, nint doc, int page, out nint label);
    [LibraryImport(Dll)] internal static partial int opdf_page_rotate(nint o, nint doc, int page, int degrees);
    [LibraryImport(Dll)] internal static partial int opdf_page_remove(nint o, nint doc, int page, out int id);
    [LibraryImport(Dll)] internal static partial int opdf_page_restore(nint o, nint doc, int at, int id);
    [LibraryImport(Dll)] internal static partial int opdf_page_insert_blank(nint o, nint doc, int at, float width, float height);
    [LibraryImport(Dll)]
    internal static partial int opdf_page_insert_image(nint o, nint doc, int at, byte* rgba, int w, int h, float width, float height);
    [LibraryImport(Dll)] internal static partial int opdf_page_graft(nint o, nint dst, int at, nint src, int from);
    [LibraryImport(Dll)] internal static partial int opdf_page_set_crop(nint o, nint doc, int page, float* rect);

    [LibraryImport(Dll)]
    internal static partial int opdf_render(nint o, nint doc, int page, float scale, int x, int y, int w, int h, int flags,
        int* skip, int nskip, byte* bgra);
    [LibraryImport(Dll)] internal static partial int opdf_page_text(nint o, nint doc, int page, out nint text);
    [LibraryImport(Dll)]
    internal static partial int opdf_page_chars(nint o, nint doc, int page, out int* codes, out float* quads, out int* lines, out int count);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_search_page(nint o, nint doc, int page, string needle, out float* quads, out int* hits, out int count);

    [LibraryImport(Dll)] internal static partial int opdf_outline(nint o, nint doc, out OutlineItem* items, out int count);
    [LibraryImport(Dll)] internal static partial void opdf_outline_free(nint o, OutlineItem* items, int count);
    [LibraryImport(Dll)] internal static partial int opdf_links(nint o, nint doc, int page, out LinkItem* items, out int count);
    [LibraryImport(Dll)] internal static partial void opdf_links_free(nint o, LinkItem* items, int count);

    [LibraryImport(Dll)] internal static partial int opdf_annot_ids(nint o, nint doc, int page, out int* ids, out int count);
    [LibraryImport(Dll)] internal static partial int opdf_annot_get(nint o, nint doc, int page, int id, out AnnotInfo info);
    [LibraryImport(Dll)] internal static partial int opdf_annot_get_string(nint o, nint doc, int page, int id, int which, out nint value);
    [LibraryImport(Dll)] internal static partial int opdf_annot_get_quads(nint o, nint doc, int page, int id, float* quads, int max);
    [LibraryImport(Dll)] internal static partial int opdf_annot_get_stroke_length(nint o, nint doc, int page, int id, int stroke, out int length);
    [LibraryImport(Dll)] internal static partial int opdf_annot_get_stroke(nint o, nint doc, int page, int id, int stroke, float* xy, int max);
    [LibraryImport(Dll)] internal static partial int opdf_annot_create(nint o, nint doc, int page, int type, out int id);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_rect(nint o, nint doc, int page, int id, float* rect);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_color(nint o, nint doc, int page, int id, int n, float* color);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_interior_color(nint o, nint doc, int page, int id, int n, float* color);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_border_width(nint o, nint doc, int page, int id, float width);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_opacity(nint o, nint doc, int page, int id, float opacity);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_annot_set_string(nint o, nint doc, int page, int id, int which, string? value);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_quads(nint o, nint doc, int page, int id, int n, float* quads);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_line(nint o, nint doc, int page, int id, float* line, int start, int end);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_ink(nint o, nint doc, int page, int id, int strokes, int* lengths, float* xy);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_annot_set_font(nint o, nint doc, int page, int id, string font, float size, int n, float* color);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_quadding(nint o, nint doc, int page, int id, int quadding);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_flags(nint o, nint doc, int page, int id, int flags);
    [LibraryImport(Dll)] internal static partial int opdf_annot_set_modified(nint o, nint doc, int page, int id, long seconds);
    [LibraryImport(Dll)] internal static partial int opdf_annot_delete(nint o, nint doc, int page, int id, out int index);
    [LibraryImport(Dll)] internal static partial int opdf_annot_restore(nint o, nint doc, int page, int id, int index);

    [LibraryImport(Dll)]
    internal static partial int opdf_annot_render(nint o, nint doc, int page, int id, float scale, out int x, out int y,
        out int w, out int h, out byte* bgra);

    [LibraryImport(Dll)] internal static partial int opdf_widget_ids(nint o, nint doc, int page, out int* ids, out int count);
    [LibraryImport(Dll)] internal static partial int opdf_widget_get(nint o, nint doc, int page, int id, out WidgetInfo info);
    [LibraryImport(Dll)]
    internal static partial int opdf_widget_get_string(nint o, nint doc, int page, int id, int which, int index, out nint value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_widget_set_text(nint o, nint doc, int page, int id, string value);
    [LibraryImport(Dll)] internal static partial int opdf_widget_toggle(nint o, nint doc, int page, int id);
    [LibraryImport(Dll)] internal static partial int opdf_widget_set_choice(nint o, nint doc, int page, int id, int n, byte** values);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_widget_set_button_value(nint o, nint doc, int page, int id, string value);

    [LibraryImport(Dll)] internal static partial int opdf_annot_set_redaction_appearance(nint o, nint doc, int page, int id);
    [LibraryImport(Dll)] internal static partial int opdf_redact_page(nint o, nint doc, int page);

    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int opdf_write(nint o, nint doc, int encrypt, string? ownerPassword, string? userPassword,
        int permissions, int garbage, int compress, out byte* data, out nuint len);
}
