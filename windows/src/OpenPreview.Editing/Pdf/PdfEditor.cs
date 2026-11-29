using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

public enum PdfCursor
{
    Arrow, IBeam, Crosshair, OpenHand, ClosedHand, PointingHand,
    ResizeLeftRight, ResizeUpDown,
    /// <summary>Bottom-left to top-right (a rectangle's top-right and bottom-left corners).</summary>
    ResizeDiagonalUp,
    ResizeDiagonalDown,
}

/// <summary>What the editor needs from the on-screen PDF view.</summary>
public interface IPdfHost
{
    void Invalidate();
    void Beep();
    void CursorChanged();
    /// <summary>The sticky note editor in the page gutter (note annotations and notes on text markup).</summary>
    void ShowNoteEditor(int page, PdfAnnotation annotation);
    /// <summary>The inline editor of a text box.</summary>
    void ShowTextEditor(int page, PdfAnnotation annotation);
    /// <summary>Removes the note or text editor and returns its text (null when none is shown).</summary>
    string? CloseAnnotationEditor();
    /// <summary>An editor over a form field (text box, drop-down or list).</summary>
    void ShowFieldEditor(int page, PdfWidget widget);
    /// <summary>Removes the field editor and returns the chosen values (null when none is shown).</summary>
    IReadOnlyList<string>? CloseFieldEditor();
    /// <summary>The actions of detected text (open, copy); nothing opens without a choice.</summary>
    void ShowDetectorMenu(PdfDetection detection, PointD viewPoint);
    /// <summary>Opens a link already checked with <see cref="PdfDetectors.CanOpen"/>.</summary>
    void OpenLink(string uri);
    void SetClipboard(string? text, RGBABuffer? image);
    /// <summary>Changes whenever the clipboard changes.</summary>
    long ClipboardSequence { get; }
}

/// <summary>One mouse drag from press to release, in view coordinates.</summary>
public interface IPdfGesture
{
    void Move(PointD view, KeyModifiers mods);
    void End(PointD view, KeyModifiers mods);
}

/// <summary>An alignment guide in page coordinates: the line x = Position (vertical) or y = Position.</summary>
public readonly record struct PdfGuide(bool Vertical, double Position);

/// <summary>
/// Selection, markup, forms, search, links and tool handling of the PDF view without drawing: port of
/// PDFContentController and MarkupPDFView (macos/Sources/OpenPreview/PDFContent.swift). The WinUI view forwards pointer
/// and key events here and draws what this exposes.
/// </summary>
public sealed partial class PdfEditor
{
    /// <summary>Loupe magnification: default 1.75, range 1.25...4 (Preview's loupe constants).</summary>
    public const double LoupeDefault = 1.75, LoupeMinimum = 1.25, LoupeMaximum = 4;

    private readonly PdfDocumentModel _document;
    private readonly PdfViewport _viewport;
    private readonly ToolState _tools;
    private readonly IPdfHost _host;
    private readonly SignatureStore? _signatures;
    private readonly BookmarkStore _bookmarks;
    private readonly Stack<(int Page, double X, double Y)> _back = new(), _forward = new();
    private (int Page, RectD Rect)? _marquee;
    private Tool _lastTool;
    private bool _magnifierOn;

    public PdfEditor(PdfDocumentModel document, PdfViewport viewport, ToolState tools, IPdfHost host, SignatureStore? signatures = null)
    {
        _document = document;
        _viewport = viewport;
        _tools = tools;
        _host = host;
        _signatures = signatures;
        _bookmarks = new BookmarkStore(document.Prefs.Store);
        _lastTool = tools.Tool;
        _style = CurrentStyle();
        viewport.DisplayScale = document.Prefs.PdfRespectScreenDpi ? 96.0 / 72 : 1;
        viewport.SetPages(document.Pages);
        document.Changed += DocumentChanged;
    }

    /// <summary>Stops following the document (the window closes or shows another document).</summary>
    public void Detach() => _document.Changed -= DocumentChanged;

    public PdfDocumentModel Document => _document;
    public PdfViewport Viewport => _viewport;
    public ToolState Tools => _tools;

    /// <summary>Marquee, selected annotation or selected text changed.</summary>
    public event EventHandler? SelectionChanged;

    private void SelectionDidChange()
    {
        _host.Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DocumentChanged(object? sender, PdfDocumentChange change)
    {
        if (change.Kind is PdfChangeKind.Pages or PdfChangeKind.Unlocked)
        {
            ClearTextSelection();
            _marquee = null;
            _detections.Clear();
            ClearSearch();
            _viewport.SetPages(_document.Pages);
        }
        if (_selected is { } s && _document.Annotation(s.Page, s.Id) is null) _selected = null;
        if (_editing is { } e && _document.Annotation(e.Page, e.Id) is null)
        {
            _editing = null;
            _host.CloseAnnotationEditor();
        }
        _host.Invalidate();
    }

    // MARK: Marquee

    public (int Page, RectD Rect)? Marquee => _marquee;

    private void SetMarquee((int Page, RectD Rect)? marquee)
    {
        _marquee = marquee;
        SelectionDidChange();
    }

    // MARK: Tool

    public void ToolChanged()
    {
        EndEditing();
        if (_tools.Tool.Kind != ToolKind.TextSelection) ClearTextSelection();
        if (_lastTool != _tools.Tool) _marquee = null;
        _lastTool = _tools.Tool;
        Hovered = null;
        _host.CursorChanged();
        SelectionDidChange();
    }

    // MARK: Window

    public string Subtitle
    {
        get
        {
            int count = _viewport.PageCount;
            if (count == 0) return _document.IsLocked ? "Locked" : "";
            int page = _viewport.CurrentPage;
            if (_document.Prefs.PdfLogicalPages && _document.PageLabel(page) is { Length: > 0 } label)
                return $"Page {label} ({page + 1} of {count})";
            return $"Page {page + 1} of {count}";
        }
    }

    // MARK: Zoom and pages

    public bool CanZoomToSelection => _marquee is not null || HasTextSelection;

    /// <summary>Zooms to the rectangular selection, else the selected text (zoomToSelection in PDFContent.swift).</summary>
    public void ZoomToSelection()
    {
        var target = _marquee ?? TextSelectionBounds();
        if (target is not { } t || t.Rect.Width <= 0 || t.Rect.Height <= 0)
        {
            _host.Beep();
            return;
        }
        _viewport.ZoomToRect(t.Page, t.Rect);
    }

    /// <summary>A rectangular selection, selected text or a selected annotation.</summary>
    public bool HasSelection => _marquee is not null || HasTextSelection || Selected is not null;

    public void DeselectAll()
    {
        EndEditing();
        Select(null);
        SetMarquee(null);
        ClearTextSelection();
    }

    /// <summary>Jump to Selection: scrolls the marquee, the selected text or the selected annotation into view.</summary>
    public void JumpToSelection()
    {
        var target = _marquee ?? TextSelectionBounds() ?? (Selected is { } s ? (s.Page, s.Annotation.Bounds) : null);
        if (target is not { } t)
        {
            _host.Beep();
            return;
        }
        _viewport.ScrollRectToVisible(t.Page, t.Rect);
    }

    public void RotateLeft() => RotateCurrent(-90);
    public void RotateRight() => RotateCurrent(90);

    private void RotateCurrent(int degrees)
    {
        if (_viewport.PageCount == 0) return;
        EndEditing();
        _document.RotatePages([_viewport.CurrentPage], degrees);
    }

    /// <summary>The rotate gesture turns the page under the pointer (rotateWithEvent:).</summary>
    public void RotatePageAt(PointD view, int degrees)
    {
        int page = _viewport.NearestPage(view);
        if (page >= 0) _document.RotatePages([page], degrees);
    }

    public bool CanCrop => _marquee is not null;

    public void CropToSelection()
    {
        if (_marquee is not { } m)
        {
            _host.Beep();
            return;
        }
        _marquee = null;
        _document.SetCropBox(m.Page, m.Rect);
        SelectionDidChange();
    }

    // MARK: History (Go back / forward after links and Go to Page)

    private (int Page, double X, double Y) Position => (_viewport.CurrentPage, _viewport.ScrollX, _viewport.ScrollY);

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    private void RememberPosition()
    {
        _back.Push(Position);
        _forward.Clear();
    }

    public void GoBack() => Travel(_back, _forward);
    public void GoForward() => Travel(_forward, _back);

    private void Travel(Stack<(int Page, double X, double Y)> from, Stack<(int Page, double X, double Y)> to)
    {
        if (from.Count == 0) return;
        to.Push(Position);
        var (page, x, y) = from.Pop();
        _viewport.RestorePosition(page, x, y);
    }

    /// <summary>Go to Page…: a page number, else a page label. False when neither exists.</summary>
    public bool GoToPageNamed(string text)
    {
        text = text.Trim();
        if (int.TryParse(text, out int n) && n >= 1 && n <= _viewport.PageCount)
        {
            RememberPosition();
            _viewport.GoToPage(n - 1);
            return true;
        }
        for (int i = 0; i < _viewport.PageCount; i++)
        {
            if (_document.PageLabel(i) != text) continue;
            RememberPosition();
            _viewport.GoToPage(i);
            return true;
        }
        return false;
    }

    // MARK: Loupe (Tools > Show Magnifier)

    public bool MagnifierOn => _magnifierOn;
    public double LoupeMagnification { get; private set; } = LoupeDefault;

    public void ToggleMagnifier()
    {
        _magnifierOn = !_magnifierOn;
        _host.Invalidate();
    }

    public void MagnifyLoupe(double delta)
    {
        LoupeMagnification = Math.Clamp(LoupeMagnification + delta, LoupeMinimum, LoupeMaximum);
        _host.Invalidate();
    }

    // MARK: Bookmarks

    public bool CanBookmark => _document.FilePath is not null && _viewport.PageCount > 0;
    public bool IsBookmarked(int page) => _document.FilePath is { } path && _bookmarks.Pages(path).Contains(page);

    public void ToggleBookmark()
    {
        if (!CanBookmark)
        {
            _host.Beep();
            return;
        }
        _bookmarks.Toggle(_viewport.CurrentPage, _document.FilePath!);
        _host.Invalidate();
    }

    // MARK: View state

    public void SaveViewState()
    {
        if (_document.FilePath is not { } path || _viewport.PageCount == 0) return;
        new PdfViewState(_viewport.CurrentPage, _viewport.Magnification, _viewport.FitsWindow, _viewport.Mode)
            .Save(_document.Prefs.Store, path);
    }

    /// <summary>Applies the Settings' opening mode, then where this file was left.</summary>
    public void RestoreViewState()
    {
        _viewport.Mode = _document.Prefs.PdfDefaultPageViewMode switch
        {
            2 => PdfDisplayMode.SinglePage,
            3 => PdfDisplayMode.TwoUp,
            _ => PdfDisplayMode.Continuous, // 0 automatically, 1 continuous scroll
        };
        if (_document.FilePath is not { } path || PdfViewState.Load(_document.Prefs.Store, path) is not { } state) return;
        _viewport.Mode = state.Mode;
        if (!state.AutoScales) _viewport.SetZoom(state.Scale);
        if (_document.Prefs.PdfRememberPage) _viewport.GoToPage(state.Page);
    }
}
