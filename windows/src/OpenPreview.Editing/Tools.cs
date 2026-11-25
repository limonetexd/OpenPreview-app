using PreviewCore;

namespace OpenPreview.Editing;

public enum ToolKind
{
    TextSelection,          // PDF default (tag 801)
    RectangularSelection,   // image default (tag 815)
    EllipticalSelection,
    InstantAlpha,
    Lasso,                  // _trackSelectLasso:
    SmartLasso,             // _trackSelectSmartLasso:
    Redact,                 // tag 816
    Sketch,
    Shape,
    Note,                   // tag 350
    Highlight,
    Signature,
}

public enum PdfMarkupStyle { Highlight, Underline, StrikeOut }

/// <summary>Tool selected in the markup bar or Tools menu (Tools.swift, Preview's PVToolController tags).</summary>
public readonly record struct Tool(ToolKind Kind, MarkupKind ShapeKind = MarkupKind.Rectangle, int SignatureIndex = 0,
    PdfMarkupStyle HighlightStyle = PdfMarkupStyle.Highlight)
{
    public static readonly Tool TextSelection = new(ToolKind.TextSelection);
    public static readonly Tool RectangularSelection = new(ToolKind.RectangularSelection);
    public static readonly Tool EllipticalSelection = new(ToolKind.EllipticalSelection);
    public static readonly Tool InstantAlpha = new(ToolKind.InstantAlpha);
    public static readonly Tool Lasso = new(ToolKind.Lasso);
    public static readonly Tool SmartLasso = new(ToolKind.SmartLasso);
    public static readonly Tool Redact = new(ToolKind.Redact);
    public static readonly Tool Sketch = new(ToolKind.Sketch);
    public static readonly Tool Note = new(ToolKind.Note);

    public static Tool Shape(MarkupKind kind) => new(ToolKind.Shape, kind);
    public static Tool Signature(int index) => new(ToolKind.Signature, SignatureIndex: index);
    public static Tool Highlight(PdfMarkupStyle style) => new(ToolKind.Highlight, HighlightStyle: style);

    public bool IsCreation => Kind is ToolKind.Sketch or ToolKind.Shape or ToolKind.Note or ToolKind.Signature or ToolKind.Redact;

    public override string ToString() => Kind switch
    {
        ToolKind.Shape => $"shape({ShapeKind})",
        ToolKind.Signature => $"signature({SignatureIndex})",
        ToolKind.Highlight => $"highlight({HighlightStyle})",
        _ => Kind.ToString(),
    };
}

public enum ToolChange { Tool, Style, Sync }

/// <summary>Per-window tool and style state, mirrored by the markup bar (ToolState in Tools.swift).</summary>
public sealed class ToolState
{
    /// <summary>NSColor.systemRed / systemYellow in sRGB, light appearance (255, 59, 48) and (255, 204, 0).</summary>
    public static readonly RGBAColor SystemRed = new(1, 59 / 255.0, 48 / 255.0);
    public static readonly RGBAColor SystemYellow = new(1, 204 / 255.0, 0);

    private Tool _tool = Tool.RectangularSelection;
    private RGBAColor _stroke = SystemRed, _fill = RGBAColor.Clear, _text = SystemRed, _highlight = SystemYellow;
    private double _lineWidth = 3, _fontSize = 24;
    private string _fontName = "Helvetica";
    private bool _syncing;

    public event Action<ToolChange>? Changed;

    public Tool Tool
    {
        get => _tool;
        set { if (_tool == value) return; _tool = value; Changed?.Invoke(ToolChange.Tool); }
    }

    public RGBAColor StrokeColor { get => _stroke; set { _stroke = value; StyleChanged(); } }
    public RGBAColor FillColor { get => _fill; set { _fill = value; StyleChanged(); } }
    public double LineWidth { get => _lineWidth; set { _lineWidth = value; StyleChanged(); } }
    public string FontName { get => _fontName; set { _fontName = value; StyleChanged(); } }
    public double FontSize { get => _fontSize; set { _fontSize = value; StyleChanged(); } }
    public RGBAColor TextColor { get => _text; set { _text = value; StyleChanged(); } }
    public RGBAColor HighlightColor { get => _highlight; set { _highlight = value; StyleChanged(); } }

    private void StyleChanged() { if (!_syncing) Changed?.Invoke(ToolChange.Style); }

    /// <summary>Shows a selected object's style in the bar without restyling anything.</summary>
    public void Sync(RGBAColor? stroke = null, RGBAColor? fill = null, double? width = null, string? font = null,
        double? size = null, RGBAColor? text = null)
    {
        _syncing = true;
        try
        {
            if (stroke is { } s) StrokeColor = s;
            if (fill is { } f) FillColor = f;
            if (width is { } w) LineWidth = w;
            if (font is { } n) FontName = n;
            if (size is { } z) FontSize = z;
            if (text is { } t) TextColor = t;
        }
        finally
        {
            _syncing = false;
        }
        Changed?.Invoke(ToolChange.Sync);
    }

    /// <summary>The current style applied to a new or selected image shape (sizes still in points).</summary>
    public MarkupShape Style(MarkupShape s) => s with
    {
        StrokeColor = _stroke,
        FillColor = _fill,
        LineWidth = _lineWidth,
        FontName = _fontName,
        FontSize = _fontSize,
        TextColor = _text,
    };
}
