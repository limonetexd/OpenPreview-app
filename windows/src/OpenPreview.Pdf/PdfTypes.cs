using PreviewCore;

namespace OpenPreview.Pdf;

// Coordinates are PDF user space in points: origin at the bottom-left, y up (as in PDFKit). Pages are 0-based.

/// <summary>Annotation subtypes, numbered as MuPDF's pdf_annot_type.</summary>
public enum PdfAnnotationType
{
    Unknown = -1,
    Text = 0,
    Link,
    FreeText,
    Line,
    Square,
    Circle,
    Polygon,
    PolyLine,
    Highlight,
    Underline,
    Squiggly,
    StrikeOut,
    Redact,
    Stamp,
    Caret,
    Ink,
    Popup,
    FileAttachment,
    Sound,
    Movie,
    RichMedia,
    Widget,
    Screen,
    PrinterMark,
    TrapNet,
    Watermark,
    ThreeD,
    Projection,
}

public enum PdfLineEnding
{
    None = 0,
    Square,
    Circle,
    Diamond,
    OpenArrow,
    ClosedArrow,
    Butt,
    ReverseOpenArrow,
    ReverseClosedArrow,
    Slash,
}

public enum PdfTextAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
}

/// <summary>Four corners of a (possibly rotated) area: top-left, top-right, bottom-left, bottom-right.</summary>
public readonly record struct PdfQuad(PointD TopLeft, PointD TopRight, PointD BottomLeft, PointD BottomRight)
{
    public static PdfQuad FromRect(RectD r) => new(
        new PointD(r.MinX, r.MaxY), new PointD(r.MaxX, r.MaxY),
        new PointD(r.MinX, r.MinY), new PointD(r.MaxX, r.MinY));

    public RectD Bounds
    {
        get
        {
            double x0 = Math.Min(Math.Min(TopLeft.X, TopRight.X), Math.Min(BottomLeft.X, BottomRight.X));
            double y0 = Math.Min(Math.Min(TopLeft.Y, TopRight.Y), Math.Min(BottomLeft.Y, BottomRight.Y));
            double x1 = Math.Max(Math.Max(TopLeft.X, TopRight.X), Math.Max(BottomLeft.X, BottomRight.X));
            double y1 = Math.Max(Math.Max(TopLeft.Y, TopRight.Y), Math.Max(BottomLeft.Y, BottomRight.Y));
            return new RectD(x0, y0, x1 - x0, y1 - y0);
        }
    }
}

/// <summary>
/// A snapshot of one annotation. Change it with a `with` expression and write it back with
/// <see cref="PdfDocument.SetAnnotation"/>. <see cref="Id"/> is 0 until the annotation is in a document.
/// </summary>
public sealed record PdfAnnotation
{
    public int Id { get; init; }
    public PdfAnnotationType Type { get; init; }

    /// <summary>/Rect. Line, ink and text markup annotations derive it from their geometry.</summary>
    public RectD Bounds { get; init; }

    /// <summary>/C: stroke colour (fill behind free text, colour of a note icon). Null = none.</summary>
    public RGBAColor? Color { get; init; }

    /// <summary>/IC: fill colour of shapes and line endings. Null = none.</summary>
    public RGBAColor? InteriorColor { get; init; }

    /// <summary>Stroke width of shapes, lines, ink and free text; null keeps the default.</summary>
    public double? BorderWidth { get; init; }
    public double Opacity { get; init; } = 1;
    public string Contents { get; init; } = "";

    /// <summary>/T. Only set it when "Add name to annotations" is on (privacy rule).</summary>
    public string? Author { get; init; }

    public IReadOnlyList<PdfQuad> Quads { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<PointD>> Strokes { get; init; } = [];
    public PointD LineStart { get; init; }
    public PointD LineEnd { get; init; }
    public PdfLineEnding StartStyle { get; init; }
    public PdfLineEnding EndStyle { get; init; }

    /// <summary>Free text font: Helv, TiRo or Cour (see <see cref="PdfTools.AnnotationFont"/>).</summary>
    public string? FontName { get; init; }
    public double FontSize { get; init; } = 12;
    public RGBAColor? FontColor { get; init; }
    public PdfTextAlignment Alignment { get; init; }

    /// <summary>Icon of a note ("Note", "Comment", ...).</summary>
    public string? Icon { get; init; }

    /// <summary>/F flags; 4 = print. Null keeps the default for the type.</summary>
    public int? Flags { get; init; }
    public DateTimeOffset? Modified { get; init; }

    public bool IsRedaction => Type == PdfAnnotationType.Redact;

    /// <summary>Text markup (highlight, underline, strike through, squiggly).</summary>
    public bool IsTextMarkup => Type is PdfAnnotationType.Highlight or PdfAnnotationType.Underline
        or PdfAnnotationType.StrikeOut or PdfAnnotationType.Squiggly;
}

public readonly record struct PdfPageInfo(RectD MediaBox, RectD CropBox, int Rotation)
{
    /// <summary>Size of the displayed page (crop box, rotated) in points.</summary>
    public SizeD DisplaySize => Rotation % 180 == 0 ? CropBox.Size : new SizeD(CropBox.Height, CropBox.Width);
}

/// <summary>One character of a page, for text selection.</summary>
public readonly record struct PdfCharacter(int CodePoint, PdfQuad Quad, int Line);

/// <summary>A search match: one quad per line it spans.</summary>
public sealed record PdfSearchHit(int Page, IReadOnlyList<PdfQuad> Quads)
{
    public RectD Bounds => Quads.Aggregate(RectD.Null, (r, q) => r.Union(q.Bounds));
}

/// <summary>A table-of-contents entry; Page is -1 when it does not point into the document.</summary>
public sealed record PdfOutlineItem(string Title, int Level, int Page, PointD Destination, string Uri, bool IsOpen);

/// <summary>A link annotation: either into the document (Page >= 0) or to a URI.</summary>
public sealed record PdfLink(RectD Bounds, int Page, PointD Destination, string Uri);

/// <summary>User access permissions (PDF /P bits).</summary>
[Flags]
public enum PdfPermissions
{
    None = 0,
    Print = 1 << 2,
    Modify = 1 << 3,
    Copy = 1 << 4,
    Annotate = 1 << 5,
    FillForms = 1 << 8,
    Accessibility = 1 << 9,
    Assemble = 1 << 10,
    PrintHighQuality = 1 << 11,
    All = Print | Modify | Copy | Annotate | FillForms | Accessibility | Assemble | PrintHighQuality,
}

/// <summary>New protection for a saved file. An empty user password lets anyone open it, with the permissions.</summary>
public sealed record PdfEncryption(string OwnerPassword, string UserPassword, PdfPermissions Permissions = PdfPermissions.All);

public sealed record PdfSaveOptions
{
    /// <summary>New passwords (AES-256). Null keeps the document's current protection.</summary>
    public PdfEncryption? Encryption { get; init; }

    public bool RemoveEncryption { get; init; }

    /// <summary>Delete what redaction marks cover, as PDFKit's writer does on every save.</summary>
    public bool ApplyRedactions { get; init; } = true;
}

/// <summary>What to draw and which part of the page image (pixels, top-left origin; empty = whole page).</summary>
public sealed record PdfRenderOptions
{
    public bool Annotations { get; init; } = true;

    /// <summary>Draw redaction marks as solid black boxes (the on-screen look of Preview's marks).</summary>
    public bool BlackRedactions { get; init; } = true;

    /// <summary>Annotation ids to leave out (e.g. the one being edited).</summary>
    public IReadOnlyList<int> Skip { get; init; } = [];

    public int TileX { get; init; }
    public int TileY { get; init; }
    public int TileWidth { get; init; }
    public int TileHeight { get; init; }
}

/// <summary>Premultiplied BGRA pixels of one annotation; (X, Y) is the top-left in the page image at that scale.</summary>
public sealed record PdfSprite(byte[] Bgra, int X, int Y, int Width, int Height);

/// <summary>Form field kinds, numbered as MuPDF's pdf_widget_type.</summary>
public enum PdfWidgetType
{
    Unknown = 0,
    Button,
    CheckBox,
    ComboBox,
    ListBox,
    RadioButton,
    Signature,
    Text,
}

/// <summary>An entry of a combo or list box: what is shown and the value stored.</summary>
public readonly record struct PdfChoice(string Label, string Value);

/// <summary>One form field widget on a page.</summary>
public sealed record PdfWidget
{
    public int Id { get; init; }
    public PdfWidgetType Type { get; init; }
    public RectD Bounds { get; init; }

    /// <summary>The field name; radio buttons of one group share it.</summary>
    public string Name { get; init; } = "";

    /// <summary>/TU, the field's description (tooltip).</summary>
    public string Label { get; init; } = "";

    /// <summary>The field value (a button's state name, a text field's text, a choice's first selection).</summary>
    public string Value { get; init; } = "";

    /// <summary>This check box or radio button is checked.</summary>
    public bool IsOn { get; init; }

    public int FieldFlags { get; init; }
    public int MaxLength { get; init; }
    public PdfTextAlignment Alignment { get; init; }

    /// <summary>Font size of the field's text; 0 = chosen to fit.</summary>
    public double FontSize { get; init; }

    public IReadOnlyList<PdfChoice> Options { get; init; } = [];

    /// <summary>Selected export values of a combo or list box.</summary>
    public IReadOnlyList<string> Selected { get; init; } = [];

    public bool ReadOnly => (FieldFlags & 1) != 0;
    public bool Multiline => Type == PdfWidgetType.Text && (FieldFlags & (1 << 12)) != 0;
    public bool Password => Type == PdfWidgetType.Text && (FieldFlags & (1 << 13)) != 0;
    public bool Comb => Type == PdfWidgetType.Text && (FieldFlags & (1 << 24)) != 0;

    /// <summary>A combo box that also accepts typed text.</summary>
    public bool Editable => Type == PdfWidgetType.ComboBox && (FieldFlags & (1 << 18)) != 0;

    public bool MultiSelect => Type == PdfWidgetType.ListBox && (FieldFlags & (1 << 21)) != 0;
}

/// <summary>A field's value, to put back (undo).</summary>
public sealed record PdfFieldState(PdfWidgetType Type, IReadOnlyList<string> Values);

/// <summary>A page taken out of a document, to put back (undo, move).</summary>
public readonly record struct PdfRemovedPage(int ObjectNumber, int Index);

/// <summary>An annotation taken off a page, to put back (undo).</summary>
public readonly record struct PdfRemovedAnnotation(int Page, int Id, int Index);
