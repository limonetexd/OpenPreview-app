/*
 * openpreview_mupdf.dll: the C boundary between OpenPreview.Pdf (C#) and MuPDF.
 *
 * MuPDF reports errors with fz_try/longjmp, which must never cross into .NET, so every export catches them here and
 * returns a status code. All calls must come from one thread (an fz_context is not thread-safe).
 *
 * Conventions: coordinates are PDF user space (origin bottom-left, like PDFKit), pages are 0-based, strings are
 * UTF-8, and memory returned to the caller is released with opdf_free.
 *
 * MuPDF is Copyright (c) Artifex Software and licensed under the GNU AGPL v3, which also covers this file.
 */

#include <mupdf/fitz.h>
#include <mupdf/pdf.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#define API __declspec(dllexport)

enum { OPDF_OK = 0, OPDF_ERROR = 1 };

/* opdf_render flags */
enum { OPDF_ANNOTATIONS = 1, OPDF_BLACK_REDACTIONS = 2 };

/* opdf_annot_get_string / set_string keys */
enum { OPDF_CONTENTS = 0, OPDF_AUTHOR = 1, OPDF_ICON = 2, OPDF_FONT = 3, OPDF_SUBJECT = 4 };

/* Display lists of recently drawn pages, so tiles don't parse the page again. */
#define OPDF_CACHE 16

typedef struct
{
	pdf_document *doc;
	int num; /* page object number */
	fz_display_list *list;
	unsigned int used;
} opdf_cached;

typedef struct
{
	fz_context *ctx;
	char error[1024];
	opdf_cached cache[OPDF_CACHE];
	unsigned int clock;
} opdf;

typedef struct
{
	int32_t id;
	int32_t type;
	float rect[4];
	float color[4];
	int32_t color_n;
	float interior[4];
	int32_t interior_n;
	float border_width;
	float opacity;
	int32_t flags;
	int32_t line_start_style;
	int32_t line_end_style;
	float line[4];
	int32_t quad_count;
	int32_t stroke_count;
	int32_t quadding;
	float font_size;
	float font_color[4];
	int32_t font_color_n;
	int64_t modified;
} opdf_annot_info;

typedef struct
{
	float media[4];
	float crop[4];
	int32_t rotate;
	float width;
	float height;
} opdf_page_info;

typedef struct
{
	int32_t depth;
	int32_t page;
	float x;
	float y;
	int32_t open;
	char *title;
	char *uri;
} opdf_outline_item;

typedef struct
{
	float rect[4];
	int32_t page;
	float x;
	float y;
	char *uri;
} opdf_link_item;

static void silent(void *user, const char *message)
{
	(void)user;
	(void)message;
}

static int caught(opdf *o)
{
	fz_strlcpy(o->error, fz_caught_message(o->ctx), sizeof o->error);
	return OPDF_ERROR;
}

static int failed(opdf *o, const char *message)
{
	fz_strlcpy(o->error, message, sizeof o->error);
	return OPDF_ERROR;
}

/* doc == NULL forgets everything; num < 0 forgets every page of doc. */
static void forget_pages(opdf *o, pdf_document *doc, int num)
{
	int i;
	for (i = 0; i < OPDF_CACHE; i++)
		if (o->cache[i].list && (doc == NULL || (o->cache[i].doc == doc && (num < 0 || o->cache[i].num == num))))
		{
			fz_drop_display_list(o->ctx, o->cache[i].list);
			memset(&o->cache[i], 0, sizeof o->cache[i]);
		}
}

/* Variadic so that bodies may contain commas. */
#define GUARD(o, ...) \
	fz_context *ctx = (o)->ctx; \
	fz_try(ctx) { __VA_ARGS__; } \
	fz_catch(ctx) { return caught(o); } \
	return OPDF_OK;

/* ---------------------------------------------------------------- lifetime */

API opdf *opdf_create(void)
{
	opdf *o = (opdf *)calloc(1, sizeof *o);
	if (!o)
		return NULL;
	o->ctx = fz_new_context(NULL, NULL, FZ_STORE_DEFAULT);
	if (!o->ctx)
	{
		free(o);
		return NULL;
	}
	fz_set_warning_callback(o->ctx, silent, NULL);
	fz_set_error_callback(o->ctx, silent, NULL);
	return o;
}

API void opdf_destroy(opdf *o)
{
	if (!o)
		return;
	forget_pages(o, NULL, -1);
	fz_drop_context(o->ctx);
	free(o);
}

API const char *opdf_error(opdf *o) { return o->error; }

API void opdf_free(opdf *o, void *p) { fz_free(o->ctx, p); }

static int has_pdf_header(const unsigned char *data, size_t len)
{
	size_t i, n = len < 1024 ? len : 1024;
	for (i = 0; i + 5 <= n; i++)
		if (!memcmp(data + i, "%PDF-", 5))
			return 1;
	return 0;
}

API int opdf_open(opdf *o, const unsigned char *data, size_t len, pdf_document **out)
{
	fz_context *ctx = o->ctx;
	fz_buffer *buf = NULL;
	fz_stream *stm = NULL;
	pdf_document *doc = NULL;

	*out = NULL;
	if (!has_pdf_header(data, len))
		return failed(o, "The file isn't a PDF document.");

	fz_var(buf);
	fz_var(stm);
	fz_var(doc);
	fz_try(ctx)
	{
		buf = fz_new_buffer_from_copied_data(ctx, data, len);
		stm = fz_open_buffer(ctx, buf);
		doc = pdf_open_document_with_stream(ctx, stm);
		if (!pdf_needs_password(ctx, doc) && pdf_count_pages(ctx, doc) < 1)
			fz_throw(ctx, FZ_ERROR_FORMAT, "The PDF has no pages.");
	}
	fz_always(ctx)
	{
		fz_drop_stream(ctx, stm);
		fz_drop_buffer(ctx, buf);
	}
	fz_catch(ctx)
	{
		pdf_drop_document(ctx, doc);
		return caught(o);
	}
	*out = doc;
	return OPDF_OK;
}

API int opdf_new_document(opdf *o, pdf_document **out)
{
	*out = NULL;
	GUARD(o, *out = pdf_create_document(ctx))
}

API void opdf_close(opdf *o, pdf_document *doc)
{
	forget_pages(o, doc, -1);
	pdf_drop_document(o->ctx, doc);
}

/* ---------------------------------------------------------------- security and metadata */

API int opdf_needs_password(opdf *o, pdf_document *doc, int *needs)
{
	GUARD(o, *needs = pdf_needs_password(ctx, doc))
}

/* result: 0 = wrong password; otherwise bit 1 = user password, bit 2 = owner password, bit 0 = none needed. */
API int opdf_authenticate(opdf *o, pdf_document *doc, const char *password, int *result)
{
	GUARD(o, *result = pdf_authenticate_password(ctx, doc, password))
}

API int opdf_security(opdf *o, pdf_document *doc, int *encrypted, int *permissions)
{
	GUARD(o,
		static const int fz_perm[] = { FZ_PERMISSION_PRINT, FZ_PERMISSION_EDIT, FZ_PERMISSION_COPY,
			FZ_PERMISSION_ANNOTATE, FZ_PERMISSION_FORM, FZ_PERMISSION_ASSEMBLE, FZ_PERMISSION_PRINT_HQ };
		static const int pdf_perm[] = { PDF_PERM_PRINT, PDF_PERM_MODIFY, PDF_PERM_COPY,
			PDF_PERM_ANNOTATE, PDF_PERM_FORM, PDF_PERM_ASSEMBLE, PDF_PERM_PRINT_HQ };
		int i;
		*encrypted = pdf_dict_get(ctx, pdf_trailer(ctx, doc), PDF_NAME(Encrypt)) != NULL;
		*permissions = PDF_PERM_ACCESSIBILITY;
		for (i = 0; i < (int)nelem(fz_perm); i++)
			if (pdf_has_permission(ctx, doc, (fz_permission)fz_perm[i]))
				*permissions |= pdf_perm[i])
}

API int opdf_get_info(opdf *o, pdf_document *doc, const char *key, char **value)
{
	*value = NULL;
	GUARD(o,
		pdf_obj *info = pdf_dict_get(ctx, pdf_trailer(ctx, doc), PDF_NAME(Info));
		pdf_obj *s = pdf_dict_gets(ctx, info, key);
		if (pdf_is_string(ctx, s))
			*value = fz_strdup(ctx, pdf_to_text_string(ctx, s)))
}

/* An empty or NULL value removes the entry. */
API int opdf_set_info(opdf *o, pdf_document *doc, const char *key, const char *value)
{
	GUARD(o,
		pdf_obj *info = pdf_dict_get(ctx, pdf_trailer(ctx, doc), PDF_NAME(Info));
		if (!value || !value[0])
		{
			if (info)
				pdf_dict_dels(ctx, info, key);
		}
		else
		{
			if (!info)
			{
				/* Adding an object can start a new xref section with a copy of the trailer: fetch it after. */
				pdf_obj *added = pdf_add_new_dict(ctx, doc, 4);
				pdf_dict_put_drop(ctx, pdf_trailer(ctx, doc), PDF_NAME(Info), added);
				info = pdf_dict_get(ctx, pdf_trailer(ctx, doc), PDF_NAME(Info));
			}
			pdf_dict_puts_drop(ctx, info, key, pdf_new_text_string(ctx, value));
		})
}

/* ---------------------------------------------------------------- pages */

/* 10 * major + minor (17 = PDF 1.7), from the header or the catalog's /Version. */
API int opdf_version(opdf *o, pdf_document *doc, int *version)
{
	GUARD(o, *version = pdf_version(ctx, doc))
}

API int opdf_page_count(opdf *o, pdf_document *doc, int *count)
{
	GUARD(o, *count = pdf_count_pages(ctx, doc))
}

static void put_rect(float out[4], fz_rect r)
{
	out[0] = r.x0;
	out[1] = r.y0;
	out[2] = r.x1;
	out[3] = r.y1;
}

API int opdf_page_get_info(opdf *o, pdf_document *doc, int number, opdf_page_info *out)
{
	GUARD(o,
		pdf_obj *page = pdf_lookup_page_obj(ctx, doc, number);
		fz_rect media = pdf_to_rect(ctx, pdf_dict_get_inheritable(ctx, page, PDF_NAME(MediaBox)));
		pdf_obj *crop_obj = pdf_dict_get_inheritable(ctx, page, PDF_NAME(CropBox));
		fz_rect crop = media;
		int rotate = pdf_to_int(ctx, pdf_dict_get_inheritable(ctx, page, PDF_NAME(Rotate)));
		if (fz_is_empty_rect(media))
			media = fz_make_rect(0, 0, 612, 792);
		if (crop_obj)
			crop = fz_intersect_rect(pdf_to_rect(ctx, crop_obj), media);
		if (fz_is_empty_rect(crop))
			crop = media;
		rotate = ((rotate % 360) + 360) % 360;
		put_rect(out->media, media);
		put_rect(out->crop, crop);
		out->rotate = rotate;
		out->width = (rotate % 180) ? crop.y1 - crop.y0 : crop.x1 - crop.x0;
		out->height = (rotate % 180) ? crop.x1 - crop.x0 : crop.y1 - crop.y0)
}

/* Empty when the document has no /PageLabels (pdf_page_label would then give the page number). */
API int opdf_page_label(opdf *o, pdf_document *doc, int number, char **label)
{
	char buf[256];
	*label = NULL;
	GUARD(o,
		buf[0] = 0;
		if (pdf_dict_getp(ctx, pdf_trailer(ctx, doc), "Root/PageLabels"))
			pdf_page_label(ctx, doc, number, buf, sizeof buf);
		*label = fz_strdup(ctx, buf))
}

API int opdf_page_rotate(opdf *o, pdf_document *doc, int number, int degrees)
{
	GUARD(o,
		pdf_obj *page = pdf_lookup_page_obj(ctx, doc, number);
		int rotate = pdf_to_int(ctx, pdf_dict_get_inheritable(ctx, page, PDF_NAME(Rotate))) + degrees;
		pdf_dict_put_int(ctx, page, PDF_NAME(Rotate), ((rotate % 360) + 360) % 360);
		forget_pages(o, doc, pdf_to_num(ctx, page)))
}

/* Sets /CropBox (user space); r == NULL removes the page's own entry. */
API int opdf_page_set_crop(opdf *o, pdf_document *doc, int number, const float *r)
{
	GUARD(o,
		pdf_obj *page = pdf_lookup_page_obj(ctx, doc, number);
		if (r)
			pdf_dict_put_rect(ctx, page, PDF_NAME(CropBox),
				fz_make_rect(fz_min(r[0], r[2]), fz_min(r[1], r[3]), fz_max(r[0], r[2]), fz_max(r[1], r[3])));
		else
			pdf_dict_del(ctx, page, PDF_NAME(CropBox));
		forget_pages(o, doc, pdf_to_num(ctx, page)))
}

/* Takes the page out of the page tree and returns its object number so it can be put back (undo, move). */
API int opdf_page_remove(opdf *o, pdf_document *doc, int number, int *id)
{
	GUARD(o,
		pdf_obj *ref = pdf_lookup_page_obj(ctx, doc, number);
		*id = pdf_to_num(ctx, ref);
		if (*id == 0)
			fz_throw(ctx, FZ_ERROR_FORMAT, "The page can't be removed.");
		pdf_flatten_inheritable_page_items(ctx, ref);
		pdf_delete_page(ctx, doc, number))
}

API int opdf_page_restore(opdf *o, pdf_document *doc, int at, int id)
{
	pdf_obj *ref = NULL;
	fz_context *ctx = o->ctx;
	fz_var(ref);
	fz_try(ctx)
	{
		ref = pdf_new_indirect(ctx, doc, id, 0);
		pdf_insert_page(ctx, doc, at, ref);
	}
	fz_always(ctx)
		pdf_drop_obj(ctx, ref);
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

API int opdf_page_insert_blank(opdf *o, pdf_document *doc, int at, float width, float height)
{
	fz_context *ctx = o->ctx;
	pdf_obj *page = NULL;
	pdf_obj *resources = NULL;
	fz_buffer *contents = NULL;
	fz_var(page);
	fz_var(resources);
	fz_var(contents);
	fz_try(ctx)
	{
		resources = pdf_new_dict(ctx, doc, 1);
		contents = fz_new_buffer(ctx, 1);
		page = pdf_add_page(ctx, doc, fz_make_rect(0, 0, width, height), 0, resources, contents);
		pdf_insert_page(ctx, doc, at, page);
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, page);
		pdf_drop_obj(ctx, resources);
		fz_drop_buffer(ctx, contents);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* One page showing straight-alpha RGBA pixels (row 0 on top), width x height points. */
API int opdf_page_insert_image(opdf *o, pdf_document *doc, int at, const unsigned char *rgba, int w, int h,
	float width, float height)
{
	fz_context *ctx = o->ctx;
	fz_pixmap *pix = NULL;
	fz_image *image = NULL;
	pdf_obj *ref = NULL;
	pdf_obj *resources = NULL;
	pdf_obj *xobjects;
	pdf_obj *page = NULL;
	fz_buffer *contents = NULL;
	int x, y, opaque = 1;

	fz_var(pix);
	fz_var(image);
	fz_var(ref);
	fz_var(resources);
	fz_var(page);
	fz_var(contents);
	fz_var(opaque);
	fz_try(ctx)
	{
		size_t i, n = (size_t)w * (size_t)h;
		for (i = 0; i < n && opaque; i++)
			opaque = rgba[i * 4 + 3] == 255;
		pix = fz_new_pixmap(ctx, fz_device_rgb(ctx), w, h, NULL, !opaque);
		for (y = 0; y < h; y++)
		{
			const unsigned char *s = rgba + (size_t)y * w * 4;
			unsigned char *d = pix->samples + (size_t)y * pix->stride;
			for (x = 0; x < w; x++, s += 4)
			{
				if (opaque)
				{
					*d++ = s[0];
					*d++ = s[1];
					*d++ = s[2];
				}
				else
				{
					/* MuPDF pixmaps are premultiplied. */
					*d++ = (unsigned char)((s[0] * s[3] + 127) / 255);
					*d++ = (unsigned char)((s[1] * s[3] + 127) / 255);
					*d++ = (unsigned char)((s[2] * s[3] + 127) / 255);
					*d++ = s[3];
				}
			}
		}
		image = fz_new_image_from_pixmap(ctx, pix, NULL);
		ref = pdf_add_image(ctx, doc, image);
		resources = pdf_new_dict(ctx, doc, 1);
		xobjects = pdf_dict_put_dict(ctx, resources, PDF_NAME(XObject), 1);
		pdf_dict_puts(ctx, xobjects, "Im0", ref);
		contents = fz_new_buffer(ctx, 128);
		fz_append_printf(ctx, contents, "q %g 0 0 %g 0 0 cm /Im0 Do Q\n", width, height);
		page = pdf_add_page(ctx, doc, fz_make_rect(0, 0, width, height), 0, resources, contents);
		pdf_insert_page(ctx, doc, at, page);
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, page);
		pdf_drop_obj(ctx, resources);
		pdf_drop_obj(ctx, ref);
		fz_drop_buffer(ctx, contents);
		fz_drop_image(ctx, image);
		fz_drop_pixmap(ctx, pix);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* Copies the annotations of a grafted page. Back references to the source document are cut first, so grafting never
 * drags other pages along; links that jump inside the source document are dropped. */
static void copy_annotations(fz_context *ctx, pdf_graft_map *map, pdf_document *dst, pdf_obj *src_page, pdf_obj *dst_page)
{
	pdf_obj *annots = pdf_dict_get(ctx, src_page, PDF_NAME(Annots));
	int i, n = pdf_array_len(ctx, annots);
	pdf_obj *out = NULL;
	pdf_obj *copy = NULL;
	pdf_obj *grafted = NULL;
	pdf_obj *ref = NULL;

	if (n == 0)
		return;

	fz_var(copy);
	fz_var(grafted);
	fz_var(ref);
	fz_try(ctx)
	{
		out = pdf_dict_put_array(ctx, dst_page, PDF_NAME(Annots), n);
		for (i = 0; i < n; i++)
		{
			pdf_obj *a = pdf_array_get(ctx, annots, i);
			pdf_obj *subtype = pdf_dict_get(ctx, a, PDF_NAME(Subtype));
			pdf_obj *action = pdf_dict_get(ctx, a, PDF_NAME(A));
			if (subtype == PDF_NAME(Popup))
				continue;
			if (subtype == PDF_NAME(Link) && (pdf_dict_get(ctx, a, PDF_NAME(Dest))
				|| pdf_dict_get(ctx, action, PDF_NAME(S)) == PDF_NAME(GoTo)))
				continue;
			copy = pdf_copy_dict(ctx, a);
			pdf_dict_del(ctx, copy, PDF_NAME(P));
			pdf_dict_del(ctx, copy, PDF_NAME(Popup));
			pdf_dict_del(ctx, copy, PDF_NAME(Parent));
			pdf_dict_del(ctx, copy, PDF_NAME(IRT));
			grafted = pdf_graft_mapped_object(ctx, map, copy);
			ref = pdf_add_object(ctx, dst, grafted);
			pdf_dict_put(ctx, ref, PDF_NAME(P), dst_page);
			pdf_array_push(ctx, out, ref);
			pdf_drop_obj(ctx, ref);
			ref = NULL;
			pdf_drop_obj(ctx, grafted);
			grafted = NULL;
			pdf_drop_obj(ctx, copy);
			copy = NULL;
		}
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, ref);
		pdf_drop_obj(ctx, grafted);
		pdf_drop_obj(ctx, copy);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
}

/* Inserts page `from` of src before index `at` of dst, with its annotations. */
API int opdf_page_graft(opdf *o, pdf_document *dst, int at, pdf_document *src, int from)
{
	fz_context *ctx = o->ctx;
	pdf_graft_map *map = NULL;
	fz_var(map);
	fz_try(ctx)
	{
		int count = pdf_count_pages(ctx, dst);
		if (at < 0 || at > count)
			at = count;
		map = pdf_new_graft_map(ctx, dst);
		pdf_graft_mapped_page(ctx, map, at, src, from);
		copy_annotations(ctx, map, dst, pdf_lookup_page_obj(ctx, src, from), pdf_lookup_page_obj(ctx, dst, at));
	}
	fz_always(ctx)
		pdf_drop_graft_map(ctx, map);
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* ---------------------------------------------------------------- rendering and text */

/* PDF user space of the page -> MuPDF page space (top-left origin, rotated). */
static fz_matrix page_matrix(fz_context *ctx, pdf_page *page)
{
	fz_rect mediabox;
	fz_matrix ctm;
	pdf_page_transform(ctx, page, &mediabox, &ctm);
	return ctm;
}

static int skipped(int id, const int *skip, int nskip)
{
	int i;
	for (i = 0; i < nskip; i++)
		if (skip[i] == id)
			return 1;
	return 0;
}

/* The page content as a display list (annotations and form fields are drawn separately each time). The cache keeps
 * its own reference; the caller drops the returned one. */
static fz_display_list *page_list(fz_context *ctx, opdf *o, pdf_document *doc, pdf_page *page)
{
	int num = pdf_to_num(ctx, page->obj);
	int i, slot = 0;
	fz_display_list *list = NULL;
	fz_device *dev = NULL;

	for (i = 0; i < OPDF_CACHE; i++)
		if (o->cache[i].list && o->cache[i].doc == doc && o->cache[i].num == num)
		{
			o->cache[i].used = ++o->clock;
			return fz_keep_display_list(ctx, o->cache[i].list);
		}

	fz_var(list);
	fz_var(dev);
	fz_try(ctx)
	{
		list = fz_new_display_list(ctx, fz_bound_page(ctx, (fz_page *)page));
		dev = fz_new_list_device(ctx, list);
		pdf_run_page_contents(ctx, page, dev, fz_identity, NULL);
		fz_close_device(ctx, dev);
	}
	fz_always(ctx)
		fz_drop_device(ctx, dev);
	fz_catch(ctx)
	{
		fz_drop_display_list(ctx, list);
		fz_rethrow(ctx);
	}

	if (num > 0)
	{
		/* An empty slot, else the least recently used. */
		for (i = 1; i < OPDF_CACHE && o->cache[slot].list; i++)
			if (!o->cache[i].list || o->cache[i].used < o->cache[slot].used)
				slot = i;
		fz_drop_display_list(ctx, o->cache[slot].list);
		o->cache[slot].doc = doc;
		o->cache[slot].num = num;
		o->cache[slot].list = fz_keep_display_list(ctx, list);
		o->cache[slot].used = ++o->clock;
	}
	return list;
}

static void fill_black(fz_context *ctx, fz_device *dev, pdf_annot *annot, fz_matrix ctm)
{
	float black[1] = { 0 };
	fz_path *path = fz_new_path(ctx);
	fz_try(ctx)
	{
		int i, n = pdf_annot_has_quad_points(ctx, annot) ? pdf_annot_quad_point_count(ctx, annot) : 0;
		if (n == 0)
		{
			fz_rect r = pdf_annot_rect(ctx, annot);
			fz_rectto(ctx, path, r.x0, r.y0, r.x1, r.y1);
		}
		for (i = 0; i < n; i++)
		{
			fz_quad q = pdf_annot_quad_point(ctx, annot, i);
			fz_moveto(ctx, path, q.ul.x, q.ul.y);
			fz_lineto(ctx, path, q.ur.x, q.ur.y);
			fz_lineto(ctx, path, q.lr.x, q.lr.y);
			fz_lineto(ctx, path, q.ll.x, q.ll.y);
			fz_closepath(ctx, path);
		}
		fz_fill_path(ctx, dev, path, 0, ctm, fz_device_gray(ctx), black, 1, fz_default_color_params);
	}
	fz_always(ctx)
		fz_drop_path(ctx, path);
	fz_catch(ctx)
		fz_rethrow(ctx);
}

/* Renders the tile [x, x+w) x [y, y+h) of the page image at `scale` pixels per point (top-left origin) into
 * opaque BGRA, 4 * w bytes per row. */
API int opdf_render(opdf *o, pdf_document *doc, int number, float scale, int x, int y, int w, int h, int flags,
	const int *skip, int nskip, unsigned char *bgra)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_pixmap *pix = NULL;
	fz_device *dev = NULL;
	fz_display_list *list = NULL;

	fz_var(page);
	fz_var(pix);
	fz_var(dev);
	fz_var(list);
	fz_try(ctx)
	{
		fz_matrix m = fz_scale(scale, scale);
		page = pdf_load_page(ctx, doc, number);
		list = page_list(ctx, o, doc, page);
		pix = fz_new_pixmap_with_data(ctx, fz_device_bgr(ctx), w, h, NULL, 1, w * 4, bgra);
		pix->x = x;
		pix->y = y;
		fz_clear_pixmap_with_value(ctx, pix, 0xff);
		dev = fz_new_draw_device(ctx, fz_identity, pix);
		fz_run_display_list(ctx, list, dev, m, fz_make_rect((float)x, (float)y, (float)(x + w), (float)(y + h)), NULL);
		if (flags & OPDF_ANNOTATIONS)
		{
			pdf_annot *a;
			for (a = pdf_first_annot(ctx, page); a; a = pdf_next_annot(ctx, a))
			{
				if (skipped(pdf_to_num(ctx, pdf_annot_obj(ctx, a)), skip, nskip))
					continue;
				if ((flags & OPDF_BLACK_REDACTIONS) && pdf_annot_type(ctx, a) == PDF_ANNOT_REDACT)
					fill_black(ctx, dev, a, m); /* annotation geometry is already in page space */
				else
					pdf_run_annot(ctx, a, dev, m, NULL);
			}
			for (a = pdf_first_widget(ctx, page); a; a = pdf_next_widget(ctx, a))
				if (!skipped(pdf_to_num(ctx, pdf_annot_obj(ctx, a)), skip, nskip))
					pdf_run_annot(ctx, a, dev, m, NULL);
		}
		fz_close_device(ctx, dev);
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, dev);
		fz_drop_pixmap(ctx, pix);
		fz_drop_display_list(ctx, list);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* Everything in the page content, including text a clipping path hides (inferred: Preview's search is unchecked).
 * Annotation and form field text is left out, as in PDFKit's page text (inferred). */
static fz_stext_page *page_text(fz_context *ctx, pdf_page *page)
{
	fz_stext_options opts;
	fz_stext_page *text = NULL;
	fz_device *dev = NULL;
	memset(&opts, 0, sizeof opts);
	fz_var(text);
	fz_var(dev);
	fz_try(ctx)
	{
		text = fz_new_stext_page(ctx, fz_bound_page(ctx, (fz_page *)page));
		dev = fz_new_stext_device(ctx, text, &opts);
		pdf_run_page_contents(ctx, page, dev, fz_identity, NULL);
		fz_close_device(ctx, dev);
	}
	fz_always(ctx)
		fz_drop_device(ctx, dev);
	fz_catch(ctx)
	{
		fz_drop_stext_page(ctx, text);
		fz_rethrow(ctx);
	}
	return text;
}

static void put_point(fz_matrix to_pdf, fz_point p, float *out)
{
	p = fz_transform_point(p, to_pdf);
	out[0] = p.x;
	out[1] = p.y;
}

static void put_quad(fz_matrix to_pdf, fz_quad q, float *out)
{
	put_point(to_pdf, q.ul, out);
	put_point(to_pdf, q.ur, out + 2);
	put_point(to_pdf, q.ll, out + 4);
	put_point(to_pdf, q.lr, out + 6);
}

/* Plain text, one '\n' after every line. */
API int opdf_page_text(opdf *o, pdf_document *doc, int number, char **text)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_stext_page *st = NULL;
	fz_buffer *buf = NULL;

	*text = NULL;
	fz_var(page);
	fz_var(st);
	fz_var(buf);
	fz_try(ctx)
	{
		fz_stext_block *block;
		fz_stext_line *line;
		fz_stext_char *ch;
		page = pdf_load_page(ctx, doc, number);
		st = page_text(ctx, page);
		buf = fz_new_buffer(ctx, 1024);
		for (block = st->first_block; block; block = block->next)
		{
			if (block->type != FZ_STEXT_BLOCK_TEXT)
				continue;
			for (line = block->u.t.first_line; line; line = line->next)
			{
				for (ch = line->first_char; ch; ch = ch->next)
					fz_append_rune(ctx, buf, ch->c);
				fz_append_byte(ctx, buf, '\n');
			}
		}
		*text = fz_strdup(ctx, fz_string_from_buffer(ctx, buf));
	}
	fz_always(ctx)
	{
		fz_drop_buffer(ctx, buf);
		fz_drop_stext_page(ctx, st);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* One entry per character: code point, 8 floats (ul, ur, ll, lr) and the line number. */
API int opdf_page_chars(opdf *o, pdf_document *doc, int number, int **codes, float **quads, int **lines, int *count)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_stext_page *st = NULL;

	*codes = NULL;
	*quads = NULL;
	*lines = NULL;
	*count = 0;
	fz_var(page);
	fz_var(st);
	fz_try(ctx)
	{
		fz_stext_block *block;
		fz_stext_line *line;
		fz_stext_char *ch;
		fz_matrix to_pdf;
		int n = 0, i = 0, l = 0;
		page = pdf_load_page(ctx, doc, number);
		to_pdf = fz_invert_matrix(page_matrix(ctx, page));
		st = page_text(ctx, page);
		for (block = st->first_block; block; block = block->next)
			if (block->type == FZ_STEXT_BLOCK_TEXT)
				for (line = block->u.t.first_line; line; line = line->next)
					for (ch = line->first_char; ch; ch = ch->next)
						n++;
		*codes = fz_malloc(ctx, (n + 1) * sizeof(int));
		*quads = fz_malloc(ctx, (n + 1) * 8 * sizeof(float));
		*lines = fz_malloc(ctx, (n + 1) * sizeof(int));
		for (block = st->first_block; block; block = block->next)
		{
			if (block->type != FZ_STEXT_BLOCK_TEXT)
				continue;
			for (line = block->u.t.first_line; line; line = line->next, l++)
				for (ch = line->first_char; ch; ch = ch->next, i++)
				{
					(*codes)[i] = ch->c;
					put_quad(to_pdf, ch->quad, *quads + i * 8);
					(*lines)[i] = l;
				}
		}
		*count = n;
	}
	fz_always(ctx)
	{
		fz_drop_stext_page(ctx, st);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* Case- and diacritic-insensitive search (as the macOS app). One entry per line quad of a hit: 8 floats and the hit
 * index the quad belongs to. */
API int opdf_search_page(opdf *o, pdf_document *doc, int number, const char *needle, float **quads, int **hits,
	int *count)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_stext_page *st = NULL;
	fz_quad *found = NULL;
	int *mark = NULL;

	*quads = NULL;
	*hits = NULL;
	*count = 0;
	fz_var(page);
	fz_var(st);
	fz_var(found);
	fz_var(mark);
	fz_try(ctx)
	{
		int i, n, max = 256;
		fz_matrix to_pdf;
		page = pdf_load_page(ctx, doc, number);
		to_pdf = fz_invert_matrix(page_matrix(ctx, page));
		st = page_text(ctx, page);
		for (;;)
		{
			found = fz_realloc(ctx, found, max * sizeof(fz_quad));
			mark = fz_realloc(ctx, mark, max * sizeof(int));
			n = fz_match_stext_page(ctx, st, needle, mark, found, max,
				(fz_search_options)(FZ_SEARCH_IGNORE_CASE | FZ_SEARCH_IGNORE_DIACRITICS));
			if (n < max)
				break;
			max *= 2;
		}
		*quads = fz_malloc(ctx, (n + 1) * 8 * sizeof(float));
		*hits = fz_malloc(ctx, (n + 1) * sizeof(int));
		for (i = 0; i < n; i++)
		{
			put_quad(to_pdf, found[i], *quads + i * 8);
			(*hits)[i] = mark[i];
		}
		*count = n;
	}
	fz_always(ctx)
	{
		fz_free(ctx, found);
		fz_free(ctx, mark);
		fz_drop_stext_page(ctx, st);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* ---------------------------------------------------------------- outline and links */

static void count_outline(fz_outline *node, int *n)
{
	for (; node; node = node->next)
	{
		(*n)++;
		count_outline(node->down, n);
	}
}

static void fill_outline(fz_context *ctx, pdf_document *doc, fz_outline *node, int depth, opdf_outline_item *items,
	int *i)
{
	for (; node; node = node->next)
	{
		opdf_outline_item *item = &items[(*i)++];
		item->depth = depth;
		item->open = node->is_open;
		item->page = node->page.page;
		item->x = node->x;
		item->y = node->y;
		if (item->page >= 0)
		{
			fz_rect mediabox;
			fz_matrix ctm;
			fz_point p;
			pdf_page_obj_transform(ctx, pdf_lookup_page_obj(ctx, doc, item->page), &mediabox, &ctm);
			p = fz_transform_point(fz_make_point(node->x, node->y), fz_invert_matrix(ctm));
			item->x = p.x;
			item->y = p.y;
		}
		item->title = fz_strdup(ctx, node->title ? node->title : "");
		item->uri = fz_strdup(ctx, node->uri ? node->uri : "");
		fill_outline(ctx, doc, node->down, depth + 1, items, i);
	}
}

API void opdf_outline_free(opdf *o, opdf_outline_item *items, int count)
{
	int i;
	for (i = 0; items && i < count; i++)
	{
		fz_free(o->ctx, items[i].title);
		fz_free(o->ctx, items[i].uri);
	}
	fz_free(o->ctx, items);
}

API int opdf_outline(opdf *o, pdf_document *doc, opdf_outline_item **items, int *count)
{
	fz_context *ctx = o->ctx;
	fz_outline *outline = NULL;

	*items = NULL;
	*count = 0;
	fz_var(outline);
	fz_try(ctx)
	{
		int n = 0, i = 0;
		outline = pdf_load_outline(ctx, doc);
		count_outline(outline, &n);
		*items = fz_calloc(ctx, n + 1, sizeof(opdf_outline_item));
		*count = n;
		fill_outline(ctx, doc, outline, 0, *items, &i);
	}
	fz_always(ctx)
		fz_drop_outline(ctx, outline);
	fz_catch(ctx)
	{
		opdf_outline_free(o, *items, *count);
		*items = NULL;
		*count = 0;
		return caught(o);
	}
	return OPDF_OK;
}

API void opdf_links_free(opdf *o, opdf_link_item *items, int count)
{
	int i;
	for (i = 0; items && i < count; i++)
		fz_free(o->ctx, items[i].uri);
	fz_free(o->ctx, items);
}

API int opdf_links(opdf *o, pdf_document *doc, int number, opdf_link_item **items, int *count)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_link *links = NULL;

	*items = NULL;
	*count = 0;
	fz_var(page);
	fz_var(links);
	fz_try(ctx)
	{
		fz_link *link;
		fz_matrix to_pdf;
		int n = 0, i = 0;
		page = pdf_load_page(ctx, doc, number);
		to_pdf = fz_invert_matrix(page_matrix(ctx, page));
		links = fz_load_links(ctx, (fz_page *)page);
		for (link = links; link; link = link->next)
			n++;
		*items = fz_calloc(ctx, n + 1, sizeof(opdf_link_item));
		*count = n;
		for (link = links; link; link = link->next, i++)
		{
			opdf_link_item *item = &(*items)[i];
			put_rect(item->rect, fz_transform_rect(link->rect, to_pdf));
			item->page = -1;
			item->uri = fz_strdup(ctx, link->uri ? link->uri : "");
			if (link->uri && !fz_is_external_link(ctx, link->uri))
			{
				float x = 0, y = 0;
				item->page = pdf_resolve_link(ctx, doc, link->uri, &x, &y);
				if (item->page >= 0)
				{
					fz_rect mediabox;
					fz_matrix ctm;
					fz_point p;
					pdf_page_obj_transform(ctx, pdf_lookup_page_obj(ctx, doc, item->page), &mediabox, &ctm);
					p = fz_transform_point(fz_make_point(x, y), fz_invert_matrix(ctm));
					item->x = p.x;
					item->y = p.y;
				}
			}
		}
	}
	fz_always(ctx)
	{
		fz_drop_link(ctx, links);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
	{
		opdf_links_free(o, *items, *count);
		*items = NULL;
		*count = 0;
		return caught(o);
	}
	return OPDF_OK;
}

/* ---------------------------------------------------------------- annotations */

/* Every annotation needs an object number to be addressed, so direct dictionaries are made indirect. */
static pdf_page *load_page_for_annotations(fz_context *ctx, pdf_document *doc, int number)
{
	pdf_obj *page = pdf_lookup_page_obj(ctx, doc, number);
	pdf_obj *annots = pdf_dict_get(ctx, page, PDF_NAME(Annots));
	int i, n = pdf_array_len(ctx, annots);
	for (i = 0; i < n; i++)
	{
		pdf_obj *a = pdf_array_get(ctx, annots, i);
		if (!pdf_is_indirect(ctx, a) && pdf_is_dict(ctx, a))
			pdf_array_put_drop(ctx, annots, i, pdf_add_object(ctx, doc, a));
	}
	return pdf_load_page(ctx, doc, number);
}

static pdf_annot *find_annot(fz_context *ctx, pdf_page *page, int id)
{
	pdf_annot *a;
	for (a = pdf_first_annot(ctx, page); a; a = pdf_next_annot(ctx, a))
		if (pdf_to_num(ctx, pdf_annot_obj(ctx, a)) == id)
			return a;
	fz_throw(ctx, FZ_ERROR_ARGUMENT, "No such annotation.");
}

/* Runs `body` with `page` and `annot` loaded, then drops the page. */
#define WITH_ANNOT(o, doc, number, id, ...) \
	fz_context *ctx = (o)->ctx; \
	pdf_page *page = NULL; \
	fz_var(page); \
	fz_try(ctx) \
	{ \
		pdf_annot *annot; \
		page = load_page_for_annotations(ctx, doc, number); \
		annot = find_annot(ctx, page, id); \
		__VA_ARGS__; \
	} \
	fz_always(ctx) \
		fz_drop_page(ctx, (fz_page *)page); \
	fz_catch(ctx) \
		return caught(o); \
	return OPDF_OK;

/* Same, for changes: the appearance stream is regenerated so other viewers show the change too. */
#define EDIT_ANNOT(o, doc, number, id, ...) \
	WITH_ANNOT(o, doc, number, id, __VA_ARGS__; pdf_update_annot(ctx, annot))

API int opdf_annot_ids(opdf *o, pdf_document *doc, int number, int **ids, int *count)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;

	*ids = NULL;
	*count = 0;
	fz_var(page);
	fz_try(ctx)
	{
		pdf_annot *a;
		int n = 0, i = 0;
		page = load_page_for_annotations(ctx, doc, number);
		for (a = pdf_first_annot(ctx, page); a; a = pdf_next_annot(ctx, a))
			n++;
		*ids = fz_malloc(ctx, (n + 1) * sizeof(int));
		for (a = pdf_first_annot(ctx, page); a; a = pdf_next_annot(ctx, a))
			(*ids)[i++] = pdf_to_num(ctx, pdf_annot_obj(ctx, a));
		*count = n;
	}
	fz_always(ctx)
		fz_drop_page(ctx, (fz_page *)page);
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

API int opdf_annot_get(opdf *o, pdf_document *doc, int number, int id, opdf_annot_info *info)
{
	memset(info, 0, sizeof *info);
	WITH_ANNOT(o, doc, number, id,
		fz_matrix to_pdf = fz_invert_matrix(page_matrix(ctx, page));
		pdf_obj *obj = pdf_annot_obj(ctx, annot);
		int n;
		info->id = id;
		info->type = pdf_annot_type(ctx, annot);
		put_rect(info->rect, pdf_to_rect(ctx, pdf_dict_get(ctx, obj, PDF_NAME(Rect))));
		pdf_annot_color(ctx, annot, &n, info->color);
		info->color_n = n;
		if (pdf_annot_has_interior_color(ctx, annot))
		{
			pdf_annot_interior_color(ctx, annot, &n, info->interior);
			info->interior_n = n;
		}
		info->border_width = pdf_annot_has_border(ctx, annot) ? pdf_annot_border_width(ctx, annot) : 0;
		info->opacity = pdf_annot_opacity(ctx, annot);
		info->flags = pdf_annot_flags(ctx, annot);
		if (pdf_annot_has_line_ending_styles(ctx, annot))
		{
			info->line_start_style = pdf_annot_line_start_style(ctx, annot);
			info->line_end_style = pdf_annot_line_end_style(ctx, annot);
		}
		if (pdf_annot_has_line(ctx, annot))
		{
			fz_point a, b;
			pdf_annot_line(ctx, annot, &a, &b);
			put_point(to_pdf, a, info->line);
			put_point(to_pdf, b, info->line + 2);
		}
		info->quad_count = pdf_annot_has_quad_points(ctx, annot) ? pdf_annot_quad_point_count(ctx, annot) : 0;
		info->stroke_count = pdf_annot_has_ink_list(ctx, annot) ? pdf_annot_ink_list_count(ctx, annot) : 0;
		info->quadding = pdf_annot_has_quadding(ctx, annot) ? pdf_annot_quadding(ctx, annot) : 0;
		if (pdf_annot_has_default_appearance(ctx, annot))
		{
			char font[64];
			float size = 0;
			float color[4];
			pdf_annot_default_appearance_unmapped(ctx, annot, font, sizeof font, &size, &n, color);
			info->font_size = size;
			info->font_color_n = n;
			memcpy(info->font_color, color, sizeof color);
		}
		info->modified = pdf_dict_get(ctx, obj, PDF_NAME(M)) ? pdf_annot_modification_date(ctx, annot) : 0)
}

API int opdf_annot_get_string(opdf *o, pdf_document *doc, int number, int id, int which, char **value)
{
	*value = NULL;
	WITH_ANNOT(o, doc, number, id,
		pdf_obj *obj = pdf_annot_obj(ctx, annot);
		const char *s = NULL;
		char font[64];
		float size = 0;
		float color[4];
		int n = 0;
		switch (which)
		{
		case OPDF_CONTENTS: s = pdf_dict_get_text_string(ctx, obj, PDF_NAME(Contents)); break;
		case OPDF_AUTHOR: s = pdf_dict_get_text_string(ctx, obj, PDF_NAME(T)); break;
		case OPDF_ICON: s = pdf_to_name(ctx, pdf_dict_get(ctx, obj, PDF_NAME(Name))); break;
		case OPDF_SUBJECT: s = pdf_dict_get_text_string(ctx, obj, PDF_NAME(Subj)); break;
		case OPDF_FONT:
			if (pdf_annot_has_default_appearance(ctx, annot))
			{
				pdf_annot_default_appearance_unmapped(ctx, annot, font, sizeof font, &size, &n, color);
				s = font;
			}
			break;
		}
		*value = fz_strdup(ctx, s ? s : ""))
}

API int opdf_annot_get_quads(opdf *o, pdf_document *doc, int number, int id, float *quads, int max)
{
	WITH_ANNOT(o, doc, number, id,
		fz_matrix to_pdf = fz_invert_matrix(page_matrix(ctx, page));
		int i, n = pdf_annot_quad_point_count(ctx, annot);
		for (i = 0; i < n && i < max; i++)
			put_quad(to_pdf, pdf_annot_quad_point(ctx, annot, i), quads + i * 8))
}

API int opdf_annot_get_stroke_length(opdf *o, pdf_document *doc, int number, int id, int stroke, int *length)
{
	WITH_ANNOT(o, doc, number, id, *length = pdf_annot_ink_list_stroke_count(ctx, annot, stroke))
}

API int opdf_annot_get_stroke(opdf *o, pdf_document *doc, int number, int id, int stroke, float *xy, int max)
{
	WITH_ANNOT(o, doc, number, id,
		fz_matrix to_pdf = fz_invert_matrix(page_matrix(ctx, page));
		int k, n = pdf_annot_ink_list_stroke_count(ctx, annot, stroke);
		for (k = 0; k < n && k < max; k++)
			put_point(to_pdf, pdf_annot_ink_list_stroke_vertex(ctx, annot, stroke, k), xy + k * 2))
}

/* New annotation with no author: only the app may add one (privacy rule). */
API int opdf_annot_create(opdf *o, pdf_document *doc, int number, int type, int *id)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	pdf_annot *annot = NULL;

	*id = 0;
	fz_var(page);
	fz_var(annot);
	fz_try(ctx)
	{
		page = load_page_for_annotations(ctx, doc, number);
		annot = pdf_create_annot(ctx, page, (enum pdf_annot_type)type);
		pdf_dict_del(ctx, pdf_annot_obj(ctx, annot), PDF_NAME(T));
		pdf_update_annot(ctx, annot);
		*id = pdf_to_num(ctx, pdf_annot_obj(ctx, annot));
	}
	fz_always(ctx)
	{
		pdf_drop_annot(ctx, annot);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* Sets /Rect itself (PDFKit's bounds). pdf_set_annot_rect would grow it by the /RD inset, so /RD is dropped and
 * the appearance code derives it again from the border width, keeping the stroke inside the rectangle. */
API int opdf_annot_set_rect(opdf *o, pdf_document *doc, int number, int id, const float *r)
{
	EDIT_ANNOT(o, doc, number, id,
		pdf_obj *obj = pdf_annot_obj(ctx, annot);
		fz_rect rect = fz_make_rect(fz_min(r[0], r[2]), fz_min(r[1], r[3]), fz_max(r[0], r[2]), fz_max(r[1], r[3]));
		pdf_dict_put_rect(ctx, obj, PDF_NAME(Rect), rect);
		pdf_dict_del(ctx, obj, PDF_NAME(RD));
		pdf_dirty_annot(ctx, annot))
}

/* n == 0 removes the colour; MuPDF still wants a pointer. */
static const float no_color[1] = { 0 };

API int opdf_annot_set_color(opdf *o, pdf_document *doc, int number, int id, int n, const float *color)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_color(ctx, annot, n, color ? color : no_color))
}

API int opdf_annot_set_interior_color(opdf *o, pdf_document *doc, int number, int id, int n, const float *color)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_interior_color(ctx, annot, n, color ? color : no_color))
}

API int opdf_annot_set_border_width(opdf *o, pdf_document *doc, int number, int id, float width)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_border_width(ctx, annot, width))
}

API int opdf_annot_set_opacity(opdf *o, pdf_document *doc, int number, int id, float opacity)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_opacity(ctx, annot, opacity))
}

/* A NULL author removes the entry. */
API int opdf_annot_set_string(opdf *o, pdf_document *doc, int number, int id, int which, const char *value)
{
	EDIT_ANNOT(o, doc, number, id,
		switch (which)
		{
		case OPDF_CONTENTS: pdf_set_annot_contents(ctx, annot, value ? value : ""); break;
		case OPDF_AUTHOR:
			if (value && value[0])
				pdf_set_annot_author(ctx, annot, value);
			else
				pdf_dict_del(ctx, pdf_annot_obj(ctx, annot), PDF_NAME(T));
			break;
		case OPDF_ICON: pdf_set_annot_icon_name(ctx, annot, value ? value : "Note"); break;
		case OPDF_SUBJECT: pdf_set_annot_subject(ctx, annot, value ? value : ""); break;
		default: fz_throw(ctx, FZ_ERROR_ARGUMENT, "Unknown annotation string.");
		})
}

API int opdf_annot_set_quads(opdf *o, pdf_document *doc, int number, int id, int n, const float *quads)
{
	EDIT_ANNOT(o, doc, number, id,
		fz_matrix m = page_matrix(ctx, page);
		int i;
		pdf_clear_annot_quad_points(ctx, annot);
		for (i = 0; i < n; i++)
		{
			const float *q = quads + i * 8;
			fz_quad quad;
			quad.ul = fz_transform_point(fz_make_point(q[0], q[1]), m);
			quad.ur = fz_transform_point(fz_make_point(q[2], q[3]), m);
			quad.ll = fz_transform_point(fz_make_point(q[4], q[5]), m);
			quad.lr = fz_transform_point(fz_make_point(q[6], q[7]), m);
			pdf_add_annot_quad_point(ctx, annot, quad);
		})
}

API int opdf_annot_set_line(opdf *o, pdf_document *doc, int number, int id, const float *line, int start_style,
	int end_style)
{
	EDIT_ANNOT(o, doc, number, id,
		fz_matrix m = page_matrix(ctx, page);
		pdf_set_annot_line(ctx, annot, fz_transform_point(fz_make_point(line[0], line[1]), m),
			fz_transform_point(fz_make_point(line[2], line[3]), m));
		pdf_set_annot_line_ending_styles(ctx, annot, (enum pdf_line_ending)start_style,
			(enum pdf_line_ending)end_style))
}

API int opdf_annot_set_ink(opdf *o, pdf_document *doc, int number, int id, int strokes, const int *lengths,
	const float *xy)
{
	EDIT_ANNOT(o, doc, number, id,
		fz_matrix m = page_matrix(ctx, page);
		int i, k, at = 0;
		pdf_clear_annot_ink_list(ctx, annot);
		for (i = 0; i < strokes; i++)
		{
			pdf_add_annot_ink_list_stroke(ctx, annot);
			for (k = 0; k < lengths[i]; k++, at++)
				pdf_add_annot_ink_list_stroke_vertex(ctx, annot,
					fz_transform_point(fz_make_point(xy[at * 2], xy[at * 2 + 1]), m));
		})
}

API int opdf_annot_set_font(opdf *o, pdf_document *doc, int number, int id, const char *font, float size, int n,
	const float *color)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_default_appearance(ctx, annot, font, size, n, color))
}

API int opdf_annot_set_quadding(opdf *o, pdf_document *doc, int number, int id, int quadding)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_quadding(ctx, annot, quadding))
}

API int opdf_annot_set_flags(opdf *o, pdf_document *doc, int number, int id, int flags)
{
	EDIT_ANNOT(o, doc, number, id, pdf_set_annot_flags(ctx, annot, flags))
}

API int opdf_annot_set_modified(opdf *o, pdf_document *doc, int number, int id, int64_t seconds)
{
	WITH_ANNOT(o, doc, number, id, pdf_set_annot_modification_date(ctx, annot, seconds))
}

/* Detaches the annotation (and its popup). The object stays in the open document so it can be restored. */
API int opdf_annot_delete(opdf *o, pdf_document *doc, int number, int id, int *index)
{
	*index = -1;
	WITH_ANNOT(o, doc, number, id,
		pdf_obj *annots = pdf_dict_get(ctx, page->obj, PDF_NAME(Annots));
		*index = pdf_array_find(ctx, annots, pdf_annot_obj(ctx, annot));
		pdf_delete_annot(ctx, page, annot))
}

API int opdf_annot_restore(opdf *o, pdf_document *doc, int number, int id, int index)
{
	fz_context *ctx = o->ctx;
	pdf_obj *ref = NULL;
	fz_var(ref);
	fz_try(ctx)
	{
		pdf_obj *page = pdf_lookup_page_obj(ctx, doc, number);
		pdf_obj *annots = pdf_dict_get(ctx, page, PDF_NAME(Annots));
		pdf_obj *popup;
		if (!annots)
			annots = pdf_dict_put_array(ctx, page, PDF_NAME(Annots), 2);
		ref = pdf_new_indirect(ctx, doc, id, 0);
		if (index >= 0 && index < pdf_array_len(ctx, annots))
			pdf_array_insert(ctx, annots, ref, index);
		else
			pdf_array_push(ctx, annots, ref);
		popup = pdf_dict_get(ctx, ref, PDF_NAME(Popup));
		if (popup)
			pdf_array_push(ctx, annots, popup);
	}
	fz_always(ctx)
		pdf_drop_obj(ctx, ref);
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* One annotation alone at `scale` pixels per point, premultiplied BGRA (free with opdf_free); (x, y) is its top-left
 * in the page image at that scale. */
API int opdf_annot_render(opdf *o, pdf_document *doc, int number, int id, float scale, int *x, int *y, int *w, int *h,
	unsigned char **bgra)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_pixmap *pix = NULL;
	fz_device *dev = NULL;

	*x = *y = *w = *h = 0;
	*bgra = NULL;
	fz_var(page);
	fz_var(pix);
	fz_var(dev);
	fz_try(ctx)
	{
		pdf_annot *annot;
		fz_matrix m = fz_scale(scale, scale);
		fz_irect box;
		int row, width, height;
		page = load_page_for_annotations(ctx, doc, number);
		annot = find_annot(ctx, page, id);
		box = fz_round_rect(fz_transform_rect(pdf_bound_annot(ctx, annot), m));
		width = box.x1 - box.x0;
		height = box.y1 - box.y0;
		if (width <= 0 || height <= 0 || (int64_t)width * height > 16 * 1024 * 1024)
			fz_throw(ctx, FZ_ERROR_LIMIT, "The annotation can't be drawn at this size.");
		pix = fz_new_pixmap_with_bbox(ctx, fz_device_bgr(ctx), box, NULL, 1);
		fz_clear_pixmap(ctx, pix);
		dev = fz_new_draw_device(ctx, fz_identity, pix);
		if (pdf_annot_type(ctx, annot) == PDF_ANNOT_REDACT)
			fill_black(ctx, dev, annot, m);
		else
			pdf_run_annot(ctx, annot, dev, m, NULL);
		fz_close_device(ctx, dev);
		*bgra = fz_malloc(ctx, (size_t)width * height * 4);
		for (row = 0; row < height; row++)
			memcpy(*bgra + (size_t)row * width * 4, pix->samples + (size_t)row * pix->stride, (size_t)width * 4);
		*x = box.x0;
		*y = box.y0;
		*w = width;
		*h = height;
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, dev);
		fz_drop_pixmap(ctx, pix);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* ---------------------------------------------------------------- form fields (no JavaScript is ever run) */

enum { OPDF_FIELD_NAME = 0, OPDF_FIELD_VALUE = 1, OPDF_FIELD_OPTION = 2, OPDF_FIELD_EXPORT = 3, OPDF_FIELD_LABEL = 4,
	OPDF_FIELD_SELECTED = 5 };

typedef struct
{
	int32_t id;
	int32_t type; /* pdf_widget_type */
	float rect[4];
	int32_t field_flags;
	int32_t checked;
	int32_t max_len;
	int32_t quadding;
	float font_size;
	int32_t option_count;
	int32_t selected_count;
} opdf_widget_info;

static pdf_annot *find_widget(fz_context *ctx, pdf_page *page, int id)
{
	pdf_annot *w;
	for (w = pdf_first_widget(ctx, page); w; w = pdf_next_widget(ctx, w))
		if (pdf_to_num(ctx, pdf_annot_obj(ctx, w)) == id)
			return w;
	fz_throw(ctx, FZ_ERROR_ARGUMENT, "No such form field.");
}

#define WITH_WIDGET(o, doc, number, id, ...) 	fz_context *ctx = (o)->ctx; 	pdf_page *page = NULL; 	fz_var(page); 	fz_try(ctx) 	{ 		pdf_annot *widget; 		page = load_page_for_annotations(ctx, doc, number); 		widget = find_widget(ctx, page, id); 		__VA_ARGS__; 	} 	fz_always(ctx) 		fz_drop_page(ctx, (fz_page *)page); 	fz_catch(ctx) 		return caught(o); 	return OPDF_OK;

static int is_choice(int type)
{
	return type == PDF_WIDGET_TYPE_COMBOBOX || type == PDF_WIDGET_TYPE_LISTBOX;
}

API int opdf_widget_ids(opdf *o, pdf_document *doc, int number, int **ids, int *count)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;

	*ids = NULL;
	*count = 0;
	fz_var(page);
	fz_try(ctx)
	{
		pdf_annot *w;
		int n = 0, i = 0;
		page = load_page_for_annotations(ctx, doc, number);
		for (w = pdf_first_widget(ctx, page); w; w = pdf_next_widget(ctx, w))
			n++;
		*ids = fz_malloc(ctx, (n + 1) * sizeof(int));
		for (w = pdf_first_widget(ctx, page); w; w = pdf_next_widget(ctx, w))
			(*ids)[i++] = pdf_to_num(ctx, pdf_annot_obj(ctx, w));
		*count = n;
	}
	fz_always(ctx)
		fz_drop_page(ctx, (fz_page *)page);
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

API int opdf_widget_get(opdf *o, pdf_document *doc, int number, int id, opdf_widget_info *info)
{
	memset(info, 0, sizeof *info);
	WITH_WIDGET(o, doc, number, id,
		pdf_obj *obj = pdf_annot_obj(ctx, widget);
		pdf_obj *as = pdf_dict_get(ctx, obj, PDF_NAME(AS));
		const char *da = pdf_to_str_buf(ctx, pdf_dict_get_inheritable(ctx, obj, PDF_NAME(DA)));
		pdf_obj *v = pdf_dict_get_inheritable(ctx, obj, PDF_NAME(V));
		info->id = id;
		info->type = pdf_widget_type(ctx, widget);
		put_rect(info->rect, pdf_to_rect(ctx, pdf_dict_get(ctx, obj, PDF_NAME(Rect))));
		info->field_flags = pdf_field_flags(ctx, obj);
		info->checked = (info->type == PDF_WIDGET_TYPE_CHECKBOX || info->type == PDF_WIDGET_TYPE_RADIOBUTTON)
			&& pdf_is_name(ctx, as) && !pdf_name_eq(ctx, as, PDF_NAME(Off));
		info->max_len = info->type == PDF_WIDGET_TYPE_TEXT ? pdf_text_widget_max_len(ctx, widget) : 0;
		info->quadding = pdf_to_int(ctx, pdf_dict_get_inheritable(ctx, obj, PDF_NAME(Q)));
		if (da && *da)
		{
			char font[64];
			float size = 0;
			float color[4];
			int n = 0;
			pdf_parse_default_appearance_unmapped(ctx, da, font, sizeof font, &size, &n, color);
			info->font_size = size;
		}
		if (is_choice(info->type))
		{
			info->option_count = pdf_choice_field_option_count(ctx, obj);
			info->selected_count = pdf_is_array(ctx, v) ? pdf_array_len(ctx, v) : (pdf_is_string(ctx, v) ? 1 : 0);
		})
}

API int opdf_widget_get_string(opdf *o, pdf_document *doc, int number, int id, int which, int index, char **value)
{
	*value = NULL;
	WITH_WIDGET(o, doc, number, id,
		pdf_obj *obj = pdf_annot_obj(ctx, widget);
		const char *s = NULL;
		switch (which)
		{
		case OPDF_FIELD_NAME:
			*value = pdf_load_field_name(ctx, obj);
			break;
		case OPDF_FIELD_VALUE:
			s = pdf_field_value(ctx, obj);
			break;
		case OPDF_FIELD_OPTION:
			s = pdf_choice_field_option(ctx, obj, 0, index);
			break;
		case OPDF_FIELD_EXPORT:
			s = pdf_choice_field_option(ctx, obj, 1, index);
			break;
		case OPDF_FIELD_LABEL:
			s = pdf_to_text_string(ctx, pdf_dict_get_inheritable(ctx, obj, PDF_NAME(TU)));
			break;
		case OPDF_FIELD_SELECTED:
		{
			pdf_obj *v = pdf_dict_get_inheritable(ctx, obj, PDF_NAME(V));
			if (pdf_is_array(ctx, v))
				v = pdf_array_get(ctx, v, index);
			s = pdf_to_text_string(ctx, v);
			break;
		}
		}
		if (!*value)
			*value = fz_strdup(ctx, s ? s : ""))
}

API int opdf_widget_set_text(opdf *o, pdf_document *doc, int number, int id, const char *value)
{
	WITH_WIDGET(o, doc, number, id,
		pdf_set_text_field_value(ctx, widget, value ? value : "");
		pdf_update_page(ctx, page))
}

API int opdf_widget_toggle(opdf *o, pdf_document *doc, int number, int id)
{
	WITH_WIDGET(o, doc, number, id,
		pdf_toggle_widget(ctx, widget);
		pdf_update_page(ctx, page))
}

API int opdf_widget_set_choice(opdf *o, pdf_document *doc, int number, int id, int n, const char **values)
{
	WITH_WIDGET(o, doc, number, id,
		pdf_choice_widget_set_value(ctx, widget, n, values);
		pdf_update_page(ctx, page))
}

/* Sets /AS of every widget under `field` to the state if it has that appearance, else Off. */
static void set_button_states(fz_context *ctx, pdf_obj *field, const char *state, int depth)
{
	pdf_obj *kids = pdf_dict_get(ctx, field, PDF_NAME(Kids));
	if (kids && depth < 32)
	{
		int i, n = pdf_array_len(ctx, kids);
		for (i = 0; i < n; i++)
			set_button_states(ctx, pdf_array_get(ctx, kids, i), state, depth + 1);
	}
	else if (pdf_dict_gets(ctx, pdf_dict_getp(ctx, field, "AP/N"), state))
		pdf_dict_put_name(ctx, field, PDF_NAME(AS), state);
	else
		pdf_dict_put(ctx, field, PDF_NAME(AS), PDF_NAME(Off));
}

/* Restores a check box or radio group to an earlier field value (undo). MuPDF's pdf_set_field_value would write the
 * value as a string instead of a name. */
API int opdf_widget_set_button_value(opdf *o, pdf_document *doc, int number, int id, const char *value)
{
	WITH_WIDGET(o, doc, number, id,
		pdf_obj *head = pdf_annot_obj(ctx, widget);
		const char *state = value && value[0] ? value : "Off";
		int depth = 0;
		while (head && !pdf_dict_get(ctx, head, PDF_NAME(T)) && depth++ < 32)
			head = pdf_dict_get(ctx, head, PDF_NAME(Parent));
		if (!head)
			head = pdf_annot_obj(ctx, widget);
		pdf_dict_put_name(ctx, head, PDF_NAME(V), state);
		set_button_states(ctx, head, state, 0))
}

/* ---------------------------------------------------------------- redaction */

/* The appearance PDFKit writes for a saved redaction: grey 0.65 fill, 0.333 grey 1 pt stroke and an X. */
API int opdf_annot_set_redaction_appearance(opdf *o, pdf_document *doc, int number, int id)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_buffer *buf = NULL;
	pdf_obj *resources = NULL;
	fz_var(page);
	fz_var(buf);
	fz_var(resources);
	fz_try(ctx)
	{
		pdf_annot *annot;
		fz_rect r;
		float w, h;
		page = load_page_for_annotations(ctx, doc, number);
		annot = find_annot(ctx, page, id);
		r = pdf_to_rect(ctx, pdf_dict_get(ctx, pdf_annot_obj(ctx, annot), PDF_NAME(Rect)));
		w = r.x1 - r.x0;
		h = r.y1 - r.y0;
		buf = fz_new_buffer(ctx, 256);
		fz_append_printf(ctx, buf, "q 0.65 g 0 0 %g %g re f 0.333 G 1 w 0.5 0.5 %g %g re S ", w, h,
			fz_max(w - 1, 0), fz_max(h - 1, 0));
		fz_append_printf(ctx, buf, "0 0 m %g %g l S 0 %g m %g 0 l S Q\n", w, h, h, w);
		resources = pdf_new_dict(ctx, doc, 1);
		pdf_set_annot_appearance(ctx, annot, "N", NULL, fz_identity, fz_make_rect(0, 0, w, h), resources, buf);
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, resources);
		fz_drop_buffer(ctx, buf);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* Does the annotation overlap the rectangle of any redaction mark on the page? (Both in MuPDF page space.) */
static int under_redaction(fz_context *ctx, pdf_page *page, pdf_annot *annot)
{
	fz_rect r = pdf_bound_annot(ctx, annot);
	pdf_annot *a;
	for (a = pdf_first_annot(ctx, page); a; a = pdf_next_annot(ctx, a))
	{
		int i, n;
		if (pdf_annot_type(ctx, a) != PDF_ANNOT_REDACT)
			continue;
		n = pdf_annot_quad_point_count(ctx, a);
		if (n == 0 && !fz_is_empty_rect(fz_intersect_rect(pdf_annot_rect(ctx, a), r)))
			return 1;
		for (i = 0; i < n; i++)
			if (!fz_is_empty_rect(fz_intersect_rect(fz_rect_from_quad(pdf_annot_quad_point(ctx, a, i)), r)))
				return 1;
	}
	return 0;
}

/* PDFKit's writer drops annotations that touch a redaction; form fields too, so their values go with them. */
static void remove_covered_annotations(fz_context *ctx, pdf_page *page)
{
	pdf_annot *a;
restart:
	for (a = pdf_first_annot(ctx, page); a; a = pdf_next_annot(ctx, a))
		if (pdf_annot_type(ctx, a) != PDF_ANNOT_REDACT && under_redaction(ctx, page, a))
		{
			pdf_delete_annot(ctx, page, a);
			goto restart;
		}
	for (a = pdf_first_widget(ctx, page); a; a = pdf_next_widget(ctx, a))
		if (under_redaction(ctx, page, a))
		{
			pdf_delete_annot(ctx, page, a);
			goto restart;
		}
}

/* Removes what the page's /Redact annotations cover (text touching them, covered image pixels, drawings fully inside
 * them, annotations and links touching them) and deletes the marks; nothing is drawn into the page. */
API int opdf_redact_page(opdf *o, pdf_document *doc, int number)
{
	fz_context *ctx = o->ctx;
	pdf_page *page = NULL;
	fz_var(page);
	fz_try(ctx)
	{
		pdf_redact_options opts;
		opts.black_boxes = 0;
		opts.image_method = PDF_REDACT_IMAGE_PIXELS;
		opts.line_art = PDF_REDACT_LINE_ART_REMOVE_IF_COVERED;
		opts.text = PDF_REDACT_TEXT_REMOVE;
		page = load_page_for_annotations(ctx, doc, number);
		forget_pages(o, doc, pdf_to_num(ctx, page->obj));
		remove_covered_annotations(ctx, page);
		pdf_redact_page(ctx, doc, page, &opts);
	}
	fz_always(ctx)
		fz_drop_page(ctx, (fz_page *)page);
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}

/* ---------------------------------------------------------------- saving */

/* Full (non-incremental) write into a new buffer. encrypt is a PDF_ENCRYPT_ value (0 keeps the current state). */
API int opdf_write(opdf *o, pdf_document *doc, int encrypt, const char *owner_password, const char *user_password,
	int permissions, int garbage, int compress, unsigned char **data, size_t *len)
{
	fz_context *ctx = o->ctx;
	fz_buffer *buf = NULL;
	fz_output *out = NULL;

	*data = NULL;
	*len = 0;
	fz_var(buf);
	fz_var(out);
	fz_try(ctx)
	{
		pdf_write_options opts = pdf_default_write_options;
		opts.do_garbage = garbage;
		opts.do_compress = compress;
		opts.do_compress_images = compress;
		opts.do_compress_fonts = compress;
		opts.do_encrypt = encrypt;
		opts.permissions = permissions;
		fz_strlcpy(opts.opwd_utf8, owner_password ? owner_password : "", sizeof opts.opwd_utf8);
		fz_strlcpy(opts.upwd_utf8, user_password ? user_password : "", sizeof opts.upwd_utf8);
		buf = fz_new_buffer(ctx, 1 << 16);
		out = fz_new_output_with_buffer(ctx, buf);
		pdf_write_document(ctx, doc, out, &opts);
		fz_close_output(ctx, out);
		*len = fz_buffer_extract(ctx, buf, data);
	}
	fz_always(ctx)
	{
		fz_drop_output(ctx, out);
		fz_drop_buffer(ctx, buf);
	}
	fz_catch(ctx)
		return caught(o);
	return OPDF_OK;
}
