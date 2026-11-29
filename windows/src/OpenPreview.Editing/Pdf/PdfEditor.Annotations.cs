using OpenPreview.Pdf;
using PreviewCore;
using PreviewCore.Drawing;

namespace OpenPreview.Editing;

// Annotations (selection, creation, style, editing, clipboard, keys) and form fields.
public sealed partial class PdfEditor
{
    /// <summary>AnnotationKit's underline colour, also used for strike through (inferred).</summary>
    private static readonly RGBAColor UnderlineRed = new(236 / 255.0, 40 / 255.0, 20 / 255.0);

    /// <summary>The tool style last seen, so a change applies only the property that changed.</summary>
    private record struct StyleSnapshot(RGBAColor Stroke, RGBAColor Fill, double Width, string Font, double Size,
        RGBAColor Text, RGBAColor Highlight);

    private (int Page, int Id)? _selected;
    private (int Page, int Id)? _editing;
    private (int Page, int Id)? _field;
    private StyleSnapshot _style;

    private sealed record ClipboardAnnotation(PdfAnnotation Annotation, int Page, WeakReference<PdfDocumentModel> Document, long Sequence);

    // Shared by the windows, like the annotation pasteboard it stands in for.
    private static ClipboardAnnotation? s_clipboard;
    private static int s_cascade;

    // MARK: Selection

    public (int Page, PdfAnnotation Annotation)? Selected =>
        _selected is { } s && _document.Annotation(s.Page, s.Id) is { } a ? (s.Page, a) : null;

    private void Select(int page, int id) => Select((page, id));

    private void Select((int Page, int Id)? target)
    {
        if (_selected == target) return;
        _selected = target;
        if (Selected is { } s) SyncStyle(s.Annotation);
        SelectionDidChange();
    }

    /// <summary>Selects an annotation chosen in the Inspector and shows it.</summary>
    public void SelectAnnotation(int page, int id)
    {
        EndEditing();
        SetMarquee(null);
        ClearTextSelection();
        Select(page, id);
        if (Selected is { } s) _viewport.ScrollRectToVisible(page, s.Annotation.Bounds);
    }

    /// <summary>Annotations the view leaves out while their editor or drag preview shows them.</summary>
    public IReadOnlyList<int> HiddenAnnotations(int page)
    {
        var ids = new List<int>();
        if (_editing is { } e && e.Page == page && _document.Annotation(e.Page, e.Id)?.Type == PdfAnnotationType.FreeText) ids.Add(e.Id);
        if (Ghost is { } g && g.Page == page) ids.Add(g.Annotation.Id);
        return ids;
    }

    public bool DeleteSelection()
    {
        if (Selected is not { } s)
        {
            _host.Beep();
            return false;
        }
        Select(null);
        _document.Remove(s.Page, s.Annotation.Id);
        return true;
    }

    // MARK: Creating (makeAnnotation, addNote, placeSignature, markUpSelection)

    private void Create(int page, PdfAnnotation annotation, string name, bool edit)
    {
        var added = _document.Add(page, annotation, name);
        Select(page, added.Id);
        if (edit) BeginEditing(page, added);
    }

    /// <summary>
    /// New text looks 12 pt on screen at the fitted size: 12 / fit scale (-[PVPDFView defaultAnnotationFontSize]).
    /// </summary>
    private double DefaultFontSize => Math.Max(4, Math.Round(12 / Math.Max(_viewport.FitMagnification * _viewport.DisplayScale, 0.01),
        MidpointRounding.AwayFromZero));

    /// <summary>A shape drawn with the shape or redaction tool; <paramref name="kind"/> null makes a redaction mark.</summary>
    private PdfAnnotation NewShape(MarkupKind? kind, RectD r, PointD start, PointD end)
    {
        if (kind is null) return PdfTools.MakeRedaction(r);
        RGBAColor? stroke = _tools.StrokeColor.IsVisible ? _tools.StrokeColor : null;
        RGBAColor? fill = _tools.FillColor.IsVisible ? _tools.FillColor : null;
        double width = _tools.LineWidth;
        switch (kind.Value)
        {
            case MarkupKind.Oval:
            case MarkupKind.Rectangle or MarkupKind.RoundedRectangle or MarkupKind.Mask or MarkupKind.Loupe:
                return new PdfAnnotation
                {
                    Type = kind == MarkupKind.Oval ? PdfAnnotationType.Circle : PdfAnnotationType.Square,
                    Bounds = r, Color = stroke, InteriorColor = fill, BorderWidth = width,
                };
            case MarkupKind.Line or MarkupKind.Arrow:
                double pad = Math.Max(width * 4, 12);
                return new PdfAnnotation
                {
                    Type = PdfAnnotationType.Line, Bounds = RectD.FromCorners(start, end).Inset(-pad, -pad),
                    LineStart = start, LineEnd = end,
                    EndStyle = kind == MarkupKind.Arrow ? PdfLineEnding.ClosedArrow : PdfLineEnding.None,
                    Color = stroke, InteriorColor = kind == MarkupKind.Arrow ? stroke : null, BorderWidth = width,
                };
            case MarkupKind.Text:
                var text = _tools.TextColor == RGBAColor.Black ? _tools.StrokeColor : _tools.TextColor;
                return new PdfAnnotation
                {
                    Type = PdfAnnotationType.FreeText, Bounds = r, Contents = "Text",
                    FontName = PdfTools.AnnotationFont(_tools.FontName), FontSize = DefaultFontSize,
                    FontColor = text.IsVisible ? text : RGBAColor.Black, Color = fill,
                    Alignment = PdfTextAlignment.Center, BorderWidth = 0,
                };
            default: // star, speech bubble: drawn as ink
                var path = kind == MarkupKind.Star ? MarkupRenderer.StarPath(r) : MarkupRenderer.BubblePath(r);
                var strokes = path.Flatten(AffineTransform.Identity, 0.25)
                    .Select(line => (IReadOnlyList<PointD>)(line.Closed ? [.. line.Points, line.Points[0]] : line.Points.ToList()))
                    .ToList();
                return NewInk(strokes, 1);
        }
    }

    private PdfAnnotation NewInk(IReadOnlyList<IReadOnlyList<PointD>> strokes, double padInWidths)
    {
        double pad = _tools.LineWidth * padInWidths;
        return new PdfAnnotation
        {
            Type = PdfAnnotationType.Ink, Strokes = strokes, Bounds = BoundsOf(strokes).Inset(-pad, -pad),
            Color = _tools.StrokeColor.IsVisible ? _tools.StrokeColor : null, BorderWidth = _tools.LineWidth,
        };
    }

    private static RectD BoundsOf(IReadOnlyList<IReadOnlyList<PointD>> strokes) =>
        strokes.SelectMany(s => s).Aggregate(RectD.Null, (r, p) => r.Union(new RectD(p.X, p.Y, 0, 0)));

    private void AddNote(int page, PointD p) => Create(page, new PdfAnnotation
    {
        Type = PdfAnnotationType.Text, Bounds = new RectD(p.X - 10, p.Y - 10, 20, 20), Icon = "Note",
        Color = ToolState.SystemYellow, Contents = "",
    }, "Add Note", edit: true);

    private void PlaceSignature(int index, int page, PointD p)
    {
        if (_signatures is null || index < 0 || index >= _signatures.Signatures.Count)
        {
            _host.Beep();
            return;
        }
        var strokes = _signatures.Signatures[index].StrokesFitting(150, p);
        if (!strokes.Any(s => s.Count > 0)) return;
        Create(page, new PdfAnnotation
        {
            Type = PdfAnnotationType.Ink, Strokes = strokes, Bounds = BoundsOf(strokes).Inset(-4, -4),
            Color = RGBAColor.Black, BorderWidth = 1.5,
        }, "Add Signature", edit: false);
    }

    /// <summary>Highlight, underline or strike through the selected text, one annotation per line, as one step.</summary>
    public void MarkUpSelection(PdfMarkupStyle style)
    {
        var (type, name, color) = style switch
        {
            PdfMarkupStyle.Underline => (PdfAnnotationType.Underline, "Underline", UnderlineRed),
            PdfMarkupStyle.StrikeOut => (PdfAnnotationType.StrikeOut, "Strike Through", UnderlineRed),
            _ => (PdfAnnotationType.Highlight, "Highlight", _tools.HighlightColor),
        };
        var marks = SelectedRanges().SelectMany(r => _document.Text(r.Page).Lines(r.From, r.To).Select(line =>
            (r.Page, new PdfAnnotation
            {
                Type = type, Color = color, Quads = [line.Quad], Bounds = line.Quad.Bounds, Contents = line.Text,
            }))).ToList();
        if (marks.Count == 0) return;
        _document.AddAll(marks, name);
        ClearTextSelection();
    }

    // MARK: Style (applyStyleToSelection, syncStyleFromSelection)

    private StyleSnapshot CurrentStyle() => new(_tools.StrokeColor, _tools.FillColor, _tools.LineWidth, _tools.FontName,
        _tools.FontSize, _tools.TextColor, _tools.HighlightColor);

    private void SyncStyle(PdfAnnotation a)
    {
        bool freeText = a.Type == PdfAnnotationType.FreeText;
        bool shape = a.Type is PdfAnnotationType.Square or PdfAnnotationType.Circle;
        _tools.Sync(stroke: !freeText && a.Color is { IsVisible: true } c ? c : null,
            fill: shape ? a.InteriorColor ?? RGBAColor.Clear : null,
            width: freeText ? null : a.BorderWidth,
            font: freeText ? a.FontName : null,
            size: freeText ? a.FontSize : null,
            text: freeText ? a.FontColor : null);
        _style = CurrentStyle();
    }

    public void StyleChanged()
    {
        var before = _style;
        var now = _style = CurrentStyle();
        if (Selected is not { } s || !PdfGeometry.IsEditable(s.Annotation) || s.Annotation.IsRedaction) return;
        var (page, selected) = s;

        void Apply(Func<PdfAnnotation, PdfAnnotation?> change, string name)
        {
            if (_document.Annotation(page, selected.Id) is { } a && change(a) is { } updated) _document.Change(page, updated, name);
        }

        if (selected.Type == PdfAnnotationType.FreeText)
        {
            var font = PdfTools.AnnotationFont(now.Font);
            if (now.Font != before.Font) Apply(a => a.FontName != font ? a with { FontName = font } : null, "Font");
            if (now.Size != before.Size) Apply(a => Math.Abs(a.FontSize - now.Size) > 0.001 ? a with { FontSize = now.Size } : null, "Font");
            if (now.Text != before.Text) Apply(a => !Same(a.FontColor, now.Text) ? a with { FontColor = now.Text } : null, "Color");
            return;
        }
        if (now.Stroke != before.Stroke)
        {
            Apply(a => Same(a.Color, now.Stroke) ? null : a with
            {
                Color = now.Stroke,
                InteriorColor = a.Type == PdfAnnotationType.Line && a.EndStyle == PdfLineEnding.ClosedArrow ? now.Stroke : a.InteriorColor,
            }, "Color");
        }
        if (now.Highlight != before.Highlight && selected.IsTextMarkup)
            Apply(a => Same(a.Color, now.Highlight) ? null : a with { Color = now.Highlight }, "Color");
        if (now.Fill != before.Fill && selected.Type is PdfAnnotationType.Square or PdfAnnotationType.Circle)
        {
            RGBAColor? fill = now.Fill.IsVisible ? now.Fill : null;
            Apply(a => Same(a.InteriorColor, fill) ? null : a with { InteriorColor = fill }, "Fill Color");
        }
        if (now.Width != before.Width)
            Apply(a => a.BorderWidth is { } w && Math.Abs(w - now.Width) > 0.001 ? a with { BorderWidth = now.Width } : null, "Border Line Width");
    }

    private static bool Same(RGBAColor? a, RGBAColor? b)
    {
        if (a is not { IsVisible: true } x) return b is not { IsVisible: true };
        return b is { IsVisible: true } y && Math.Abs(x.R - y.R) < 0.002 && Math.Abs(x.G - y.G) < 0.002 && Math.Abs(x.B - y.B) < 0.002;
    }

    // MARK: Editing text (text boxes inline, notes in the gutter)

    public bool IsEditingText => _editing is not null || _field is not null;

    /// <summary>The annotation whose editor is open.</summary>
    public (int Page, PdfAnnotation Annotation)? Editing =>
        _editing is { } e && _document.Annotation(e.Page, e.Id) is { } a ? (e.Page, a) : null;

    private void BeginEditing(int page, PdfAnnotation a)
    {
        EndEditing();
        if (a.Type == PdfAnnotationType.FreeText)
        {
            _editing = (page, a.Id);
            _host.ShowTextEditor(page, a);
        }
        else if (a.Type == PdfAnnotationType.Text || a.IsTextMarkup)
        {
            _editing = (page, a.Id);
            _host.ShowNoteEditor(page, a);
        }
        _host.Invalidate();
    }

    /// <summary>Commits the open note, text box or form field editor.</summary>
    public void EndEditing()
    {
        if (_editing is { } e)
        {
            _editing = null;
            var text = _host.CloseAnnotationEditor();
            if (text is not null && _document.Annotation(e.Page, e.Id) is { } a && text != a.Contents)
                _document.Change(e.Page, a with { Contents = text }, "Text");
            _host.Invalidate();
        }
        if (_field is { } f)
        {
            _field = null;
            var values = _host.CloseFieldEditor();
            if (values is not null && _document.Widgets(f.Page).FirstOrDefault(w => w.Id == f.Id) is { } widget)
            {
                if (widget.Type == PdfWidgetType.Text) _document.SetFieldText(f.Page, f.Id, values.Count > 0 ? values[0] : "");
                else _document.SetFieldChoice(f.Page, f.Id, values);
            }
            _host.Invalidate();
        }
    }

    /// <summary>Escape in a field editor: closes it without changing the value.</summary>
    public void CancelFieldEditing()
    {
        if (_field is null) return;
        _field = null;
        _host.CloseFieldEditor();
        _host.Invalidate();
    }

    // MARK: Form fields

    private PdfWidget? WidgetAt(int page, PointD p) => _document.Widgets(page).LastOrDefault(w => Inside(w.Bounds, p));

    private static bool IsTypedField(PdfWidget w) =>
        w.Type is PdfWidgetType.Text or PdfWidgetType.ComboBox or PdfWidgetType.ListBox && !w.ReadOnly;

    private bool ActivateField(int page, PdfWidget widget)
    {
        bool button = widget.Type is PdfWidgetType.CheckBox or PdfWidgetType.RadioButton;
        if (!button && !IsTypedField(widget)) return false;
        if (!_document.Permissions.HasFlag(PdfPermissions.FillForms) && !_document.Permissions.HasFlag(PdfPermissions.Annotate))
        {
            _host.Beep();
            return true;
        }
        Select(null);
        SetMarquee(null);
        ClearTextSelection();
        if (button)
        {
            _document.ToggleField(page, widget.Id);
        }
        else
        {
            _field = (page, widget.Id);
            _host.ShowFieldEditor(page, widget);
        }
        return true;
    }

    /// <summary>Tab and Shift+Tab in a field editor move to the next or previous field.</summary>
    public void FocusNextField(bool backwards)
    {
        if (_field is not { } current) return;
        var fields = Enumerable.Range(0, _viewport.PageCount)
            .SelectMany(p => _document.Widgets(p).Where(IsTypedField).Select(w => (Page: p, w.Id))).ToList();
        int at = fields.FindIndex(f => f.Page == current.Page && f.Id == current.Id);
        EndEditing();
        if (at < 0) return;
        var (page, id) = fields[(at + (backwards ? -1 : 1) + fields.Count) % fields.Count];
        if (_document.Widgets(page).FirstOrDefault(w => w.Id == id) is not { } widget) return;
        _viewport.ScrollRectToVisible(page, widget.Bounds);
        ActivateField(page, widget);
    }

    // MARK: Clipboard (copy:, cut:, paste:, duplicate:)

    public void Copy()
    {
        if (Selected is { } s && PdfGeometry.IsEditable(s.Annotation))
        {
            CopyAnnotation(s.Page, s.Annotation);
        }
        else if (!_document.Permissions.HasFlag(PdfPermissions.Copy))
        {
            _host.Beep();
        }
        else if (_marquee is { } m)
        {
            _host.SetClipboard(null, MarqueeImage(m.Page, m.Rect));
        }
        else if (SelectedText is { Length: > 0 } text)
        {
            _host.SetClipboard(text, null);
        }
        else
        {
            _host.Beep();
        }
    }

    /// <summary>The rectangular selection as a picture at 2 pixels per point.</summary>
    private RGBABuffer MarqueeImage(int page, RectD rect)
    {
        const double scale = 2;
        var d = PdfViewport.PageToDisplay(_document.Pages[page], rect);
        return _document.Pdf.Render(page, scale, new PdfRenderOptions
        {
            TileX = (int)Math.Round(d.X * scale), TileY = (int)Math.Round(d.Y * scale),
            TileWidth = Math.Max(1, (int)Math.Round(d.Width * scale)), TileHeight = Math.Max(1, (int)Math.Round(d.Height * scale)),
        });
    }

    private void CopyAnnotation(int page, PdfAnnotation a)
    {
        _host.SetClipboard(a.Contents, null);
        s_clipboard = new ClipboardAnnotation(a, page, new WeakReference<PdfDocumentModel>(_document), _host.ClipboardSequence);
        s_cascade = 0;
    }

    public bool Cut()
    {
        if (Selected is not { } s || !PdfGeometry.IsEditable(s.Annotation))
        {
            _host.Beep();
            return false;
        }
        CopyAnnotation(s.Page, s.Annotation);
        Select(null);
        _document.Remove(s.Page, s.Annotation.Id, "Cut");
        return true;
    }

    /// <summary>Our annotation is still what the clipboard holds.</summary>
    public bool CanPaste => s_clipboard is { } c && c.Sequence == _host.ClipboardSequence && _viewport.PageCount > 0;

    public bool Paste()
    {
        if (!CanPaste) return false;
        var c = s_clipboard!;
        // Onto the page it was copied from (in the same document), else the current page.
        int page = c.Document.TryGetTarget(out var d) && d == _document && c.Page < _viewport.PageCount ? c.Page : _viewport.CurrentPage;
        s_cascade++;
        InsertCopy(c.Annotation, page, s_cascade * 10, "Paste");
        return true;
    }

    public bool Duplicate()
    {
        if (Selected is not { } s || !PdfGeometry.IsEditable(s.Annotation))
        {
            _host.Beep();
            return false;
        }
        InsertCopy(s.Annotation, s.Page, 10, "Duplicate");
        return true;
    }

    private void InsertCopy(PdfAnnotation source, int page, double offset, string name)
    {
        var info = _document.Pages[page];
        var copy = PdfGeometry.Moved(source, PdfViewport.ScreenToPageStep(PdfViewport.Rotation(info), offset, -offset));
        var box = info.CropBox;
        var b = copy.Bounds;
        if (b.MinX < box.MinX || b.MinY < box.MinY || b.MaxX > box.MaxX || b.MaxY > box.MaxY) copy = source;
        Create(page, copy with { Id = 0, Modified = null }, name, edit: false);
    }

    // MARK: Keys

    public bool KeyDown(EditorKey key, KeyModifiers mods)
    {
        double d = mods.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var (right, up) = key switch
        {
            EditorKey.Left => (-d, 0.0),
            EditorKey.Right => (d, 0.0),
            EditorKey.Up => (0.0, d),
            EditorKey.Down => (0.0, -d),
            _ => (0.0, 0.0),
        };
        bool arrow = right != 0 || up != 0;
        // Arrows move things the way they point on screen, also on rotated pages.
        PointD Step(int page) => PdfViewport.ScreenToPageStep(PdfViewport.Rotation(_document.Pages[page]), right, up);

        if (Selected is { } s)
        {
            if (key is EditorKey.Delete or EditorKey.Backspace or EditorKey.ForwardDelete)
            {
                DeleteSelection();
                return true;
            }
            if (key == EditorKey.Escape)
            {
                Select(null);
                return true;
            }
            if (arrow)
            {
                if (PdfGeometry.IsMovable(s.Annotation))
                    _document.Change(s.Page, PdfGeometry.Moved(s.Annotation, Step(s.Page)), "Nudge");
                return true;
            }
        }
        if (_marquee is { } m)
        {
            if (key == EditorKey.Escape)
            {
                SetMarquee(null);
                return true;
            }
            if (arrow)
            {
                var step = Step(m.Page);
                SetMarquee((m.Page, KeptOnPage(m.Page, m.Rect.Offset(step.X, step.Y))));
                return true;
            }
        }
        if (key == EditorKey.Escape && HasTextSelection)
        {
            ClearTextSelection();
            return true;
        }
        return false;
    }
}
