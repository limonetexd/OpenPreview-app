using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenPreview.Editing;
using OpenPreview.Rendering;
using PreviewCore;

namespace OpenPreview.Views;

/// <summary>
/// Markup toolbar under the window toolbar (MarkupBar.swift; AnnotationKit's AKToolbarView in Preview).
/// Images: selection tools, Instant Alpha, Sketch, Shapes, Text, Sign | Adjust Color, Adjust Size | styles.
/// PDF: Text Selection, Rectangular Selection, Redact, Sketch, Shapes, Text, Sign, Note | styles.
/// </summary>
internal sealed partial class MarkupBar : UserControl
{
    public static readonly double[] Widths = [0.5, 1, 2, 3, 4, 6, 8, 12];
    public static readonly string[] Fonts = ["Helvetica", "Helvetica Neue", "Arial", "Avenir Next", "Georgia", "Times New Roman", "Courier New", "Menlo", "Marker Felt", "Noteworthy"];
    public static readonly double[] Sizes = [9, 10, 12, 14, 18, 24, 36, 48, 64, 72, 96];
    public static readonly (string Title, Tool Tool, Func<UIElement> Icon)[] SelectionTools =
    [
        ("Rectangular Selection", Tool.RectangularSelection, Icons.RectangularSelection),
        ("Elliptical Selection", Tool.EllipticalSelection, Icons.EllipticalSelection),
        ("Lasso Selection", Tool.Lasso, Icons.Lasso),
        ("Smart Lasso Selection", Tool.SmartLasso, Icons.SmartLasso),
    ];
    public static readonly MarkupKind[] ImageShapes =
        [MarkupKind.Line, MarkupKind.Arrow, MarkupKind.Rectangle, MarkupKind.RoundedRectangle, MarkupKind.Oval,
         MarkupKind.SpeechBubble, MarkupKind.Star, MarkupKind.Loupe, MarkupKind.Mask];
    public static readonly MarkupKind[] PdfShapes =
        [MarkupKind.Line, MarkupKind.Arrow, MarkupKind.Rectangle, MarkupKind.Oval, MarkupKind.SpeechBubble, MarkupKind.Star];

    /// <summary>Palette of the style popovers (StylePopoverController.palette): greys, vivid, soft and dark hues.</summary>
    public static readonly RGBAColor[][] Palette = BuildPalette();

    private readonly ToolState _tools;
    private readonly SignatureStore _signatures;
    private readonly bool _pdf;
    private readonly ToggleSplitButton _selection = new();
    private readonly ToggleButton _alpha = new(), _sketch = new(), _text = new(), _textSelect = new(), _rectSelect = new(),
        _redact = new(), _note = new();
    private readonly ToggleSplitButton _shapes = new();
    private readonly DropDownButton _sign = new();
    private readonly Button _shapeStyle = new(), _border = new(), _fill = new(), _textStyle = new();
    private Tool _lastSelectionTool = Tool.RectangularSelection;
    private MarkupKind _lastShape = MarkupKind.Rectangle;
    private bool _refreshing;

    public event EventHandler? CreateSignatureRequested;
    /// <summary>A window command by id (Adjust Color, Adjust Size, Redact with its warning).</summary>
    public event Action<string>? CommandRequested;
    public event EventHandler? ManageSignaturesRequested;

    public MarkupBar(ToolState tools, SignatureStore signatures, bool pdf = false)
    {
        _tools = tools;
        _signatures = signatures;
        _pdf = pdf;
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(10, 4, 10, 4) };

        Configure(_textSelect, "Text Selection", Icons.TextSelection());
        _textSelect.Click += (_, _) => Press(Tool.TextSelection);
        Configure(_rectSelect, "Rectangular Selection", Icons.RectangularSelection());
        _rectSelect.Click += (_, _) => Press(Tool.RectangularSelection);
        Configure(_redact, "Redact", Icons.Redact());
        // The window shows the redaction warning the first time.
        _redact.Click += (_, _) => { CommandRequested?.Invoke("selectRedactTool"); Refresh(); };
        Configure(_note, "Note", Icons.Note());
        _note.Click += (_, _) => Press(Tool.Note);

        Configure(_selection, "Selection Tools", Icons.RectangularSelection());
        var selMenu = new MenuFlyout();
        foreach (var (title, tool, icon) in SelectionTools)
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += (_, _) => { _lastSelectionTool = tool; _tools.Tool = tool; };
            selMenu.Items.Add(item);
        }
        _selection.Flyout = selMenu;
        _selection.Click += (_, _) => { _tools.Tool = _lastSelectionTool; Refresh(); };

        Configure(_alpha, "Instant Alpha", Icons.InstantAlpha());
        _alpha.Click += (_, _) => Press(Tool.InstantAlpha);
        Configure(_sketch, "Sketch", Icons.Sketch());
        _sketch.Click += (_, _) => Press(Tool.Sketch);

        Configure(_shapes, "Shapes", Icons.Shapes());
        var shapeMenu = new MenuFlyout();
        foreach (var k in pdf ? PdfShapes : ImageShapes)
        {
            var item = new MenuFlyoutItem { Text = k.Title() };
            item.Click += (_, _) => { _lastShape = k; _tools.Tool = Tool.Shape(k); };
            shapeMenu.Items.Add(item);
        }
        _shapes.Flyout = shapeMenu;
        _shapes.Click += (_, _) => Press(Tool.Shape(_lastShape));

        Configure(_text, "Text", Icons.Text());
        _text.Click += (_, _) => Press(Tool.Shape(MarkupKind.Text));

        Configure(_sign, "Sign", Icons.Signature());
        var signMenu = new MenuFlyout();
        signMenu.Opening += (_, _) => FillSignatureMenu(signMenu);
        _sign.Flyout = signMenu;

        UIElement[] buttons = pdf
            ? [_textSelect, _rectSelect, _redact, _sketch, _shapes, _text, _sign, _note]
            : [_selection, _alpha, _sketch, _shapes, _text, _sign];
        foreach (var e in buttons) stack.Children.Add(e);
        stack.Children.Add(Separator());

        if (!pdf)
        {
            var adjustColor = new Button { Content = Icons.AdjustColor() };
            var adjustSize = new Button { Content = Icons.AdjustSize() };
            Configure(adjustColor, "Adjust Color", null);
            Configure(adjustSize, "Adjust Size", null);
            adjustColor.Click += (_, _) => CommandRequested?.Invoke("showAdjustColor");
            adjustSize.Click += (_, _) => CommandRequested?.Invoke("showAdjustSize");
            stack.Children.Add(adjustColor);
            stack.Children.Add(adjustSize);
            stack.Children.Add(Separator());
        }

        foreach (var (b, tip) in new[] { (_shapeStyle, "Shape Style"), (_border, "Border Color"), (_fill, "Fill Color"), (_textStyle, "Text Style") })
        {
            Configure(b, tip, null);
            stack.Children.Add(b);
        }
        _shapeStyle.Flyout = LazyFlyout(ShapeStyleContent);
        _border.Flyout = LazyFlyout(() => ColorGrid(allowsNone: false, () => _tools.StrokeColor, c => _tools.StrokeColor = c));
        _fill.Flyout = LazyFlyout(() => ColorGrid(allowsNone: true, () => _tools.FillColor, c => _tools.FillColor = c));
        _textStyle.Flyout = LazyFlyout(TextStyleContent);

        Content = stack;
        Refresh();
    }

    private static void Configure(ContentControl b, string tip, UIElement? content)
    {
        if (content is not null) b.Content = content;
        b.Padding = new Thickness(8, 5, 8, 5);
        b.MinWidth = 0;
        ToolTipService.SetToolTip(b, tip);
        AutomationProperties.SetName(b, tip);
    }

    private static UIElement Separator() => new Rectangle
    {
        Width = 1, Height = 20, Margin = new Thickness(4, 0, 4, 0),
        Fill = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>toolPressed: pressing an active creation tool again goes back to the selection tool.</summary>
    private void Press(Tool tool)
    {
        _tools.Tool = _tools.Tool == tool && tool.IsCreation ? _pdf ? Tool.TextSelection : Tool.RectangularSelection : tool;
        Refresh();
    }

    public void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var t = _tools.Tool;
            var sel = SelectionTools.FirstOrDefault(s => s.Tool == t);
            if (sel.Icon is not null)
            {
                _lastSelectionTool = sel.Tool;
                _selection.Content = sel.Icon();
            }
            _selection.IsChecked = sel.Icon is not null;
            _textSelect.IsChecked = t == Tool.TextSelection;
            _rectSelect.IsChecked = t == Tool.RectangularSelection;
            _redact.IsChecked = t == Tool.Redact;
            _note.IsChecked = t == Tool.Note;
            _alpha.IsChecked = t == Tool.InstantAlpha;
            _sketch.IsChecked = t == Tool.Sketch;
            _text.IsChecked = t == Tool.Shape(MarkupKind.Text);
            _shapes.IsChecked = t.Kind == ToolKind.Shape && t.ShapeKind != MarkupKind.Text;
            if (t.Kind == ToolKind.Shape && t.ShapeKind != MarkupKind.Text) _lastShape = t.ShapeKind;
            _shapeStyle.Content = LineSample(_tools.LineWidth, 22);
            _border.Content = Swatch(_tools.StrokeColor, ring: true);
            _fill.Content = Swatch(_tools.FillColor, ring: false);
            _textStyle.Content = new TextBlock
            {
                Text = "Aa", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(_tools.TextColor.ToColor()),
            };
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void FillSignatureMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        for (int i = 0; i < _signatures.Signatures.Count; i++)
        {
            int index = i;
            var item = new MenuFlyoutItem { Text = $"Signature {i + 1}" };
            item.Click += (_, _) => Press(Tool.Signature(index));
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        var create = new MenuFlyoutItem { Text = "Create Signature…" };
        create.Click += (_, _) => CreateSignatureRequested?.Invoke(this, EventArgs.Empty);
        menu.Items.Add(create);
        var manage = new MenuFlyoutItem { Text = "Manage Signatures…", IsEnabled = _signatures.Signatures.Count > 0 };
        manage.Click += (_, _) => ManageSignaturesRequested?.Invoke(this, EventArgs.Empty);
        menu.Items.Add(manage);
    }

    // MARK: Button faces (drawn, no Apple assets)

    private static UIElement Swatch(RGBAColor c, bool ring)
    {
        var grid = new Grid { Width = 18, Height = 14 };
        if (ring)
        {
            grid.Children.Add(new Rectangle { RadiusX = 3, RadiusY = 3, StrokeThickness = 3, Stroke = new SolidColorBrush(c.ToColor()) });
        }
        else if (c.A == 0)
        {
            grid.Children.Add(new Rectangle { RadiusX = 3, RadiusY = 3, StrokeThickness = 1, Stroke = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
            grid.Children.Add(new Line { X1 = 1, Y1 = 13, X2 = 17, Y2 = 1, StrokeThickness = 1, Stroke = new SolidColorBrush(ToolState.SystemRed.ToColor()) });
        }
        else
        {
            grid.Children.Add(new Rectangle
            {
                RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(c.ToColor()), StrokeThickness = 1,
                Stroke = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
            });
        }
        return grid;
    }

    private static UIElement LineSample(double width, double length) => new Rectangle
    {
        Width = length, Height = Math.Min(Math.Max(width, 1), 8), VerticalAlignment = VerticalAlignment.Center,
        Fill = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
    };

    // MARK: Popovers (Shape Style, Border Color, Fill Color, Text Style)

    private static Flyout LazyFlyout(Func<UIElement> content)
    {
        var f = new Flyout();
        f.Opening += (_, _) => f.Content = content();
        return f;
    }

    private UIElement ShapeStyleContent()
    {
        var list = new StackPanel { Spacing = 2 };
        int near = Nearest(Widths, _tools.LineWidth);
        for (int i = 0; i < Widths.Length; i++)
        {
            double w = Widths[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(LineSample(w, 30));
            row.Children.Add(new TextBlock { Text = w == 0.5 ? "½ pt" : $"{w:0} pt", VerticalAlignment = VerticalAlignment.Center });
            var b = new ToggleButton { Content = row, IsChecked = i == near, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinWidth = 110 };
            b.Click += (_, _) => { _tools.LineWidth = w; HideFlyouts(); };
            list.Children.Add(b);
        }
        return list;
    }

    private UIElement TextStyleContent()
    {
        var panel = new StackPanel { Spacing = 8 };
        var font = new ComboBox { ItemsSource = Fonts, SelectedItem = Fonts.Contains(_tools.FontName) ? _tools.FontName : null, MinWidth = 160 };
        font.SelectionChanged += (_, _) => { if (font.SelectedItem is string f) _tools.FontName = f; };
        panel.Children.Add(Labeled("Font", font));
        var sizes = Sizes.Select(s => $"{s:0} pt").ToArray();
        var size = new ComboBox { ItemsSource = sizes, SelectedIndex = Nearest(Sizes, _tools.FontSize), MinWidth = 160 };
        size.SelectionChanged += (_, _) => { if (size.SelectedIndex >= 0) _tools.FontSize = Sizes[size.SelectedIndex]; };
        panel.Children.Add(Labeled("Size", size));
        panel.Children.Add(ColorGrid(allowsNone: false, () => _tools.TextColor, c => _tools.TextColor = c));
        return panel;
    }

    private static UIElement Labeled(string title, UIElement control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = title, Width = 34, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        row.Children.Add(control);
        return row;
    }

    private static int Nearest(double[] values, double v)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++) if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v)) best = i;
        return best;
    }

    /// <summary>Colour grid plus "No Fill" and "Show Colors…" (a colour picker bound to the same property).</summary>
    private UIElement ColorGrid(bool allowsNone, Func<RGBAColor> get, Action<RGBAColor> set)
    {
        var col = new StackPanel { Spacing = 6 };
        var grid = new Grid { RowSpacing = 3, ColumnSpacing = 3 };
        for (int r = 0; r < Palette.Length; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < Palette[0].Length; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var current = get();
        for (int r = 0; r < Palette.Length; r++)
            for (int c = 0; c < Palette[r].Length; c++)
            {
                var color = Palette[r][c];
                bool isCurrent = current.A > 0 && Math.Abs(current.R - color.R) < 0.01 && Math.Abs(current.G - color.G) < 0.01 && Math.Abs(current.B - color.B) < 0.01;
                var cell = new Button
                {
                    Width = 18, Height = 18, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
                    Background = new SolidColorBrush(color.ToColor()),
                    BorderThickness = new Thickness(isCurrent ? 2 : 1),
                    BorderBrush = isCurrent ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
                    CornerRadius = new CornerRadius(3),
                };
                AutomationProperties.SetName(cell, "Color");
                cell.Click += (_, _) => { set(color); HideFlyouts(); };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        col.Children.Add(grid);
        if (allowsNone)
        {
            var none = new Button { Content = "No Fill" };
            none.Click += (_, _) => { set(RGBAColor.Clear); HideFlyouts(); };
            col.Children.Add(none);
        }
        var show = new Button { Content = "Show Colors…" };
        show.Click += (_, _) =>
        {
            var start = get();
            var picker = new ColorPicker
            {
                IsAlphaEnabled = true,
                Color = (start.A == 0 ? RGBAColor.White : start).ToColor(),
            };
            picker.ColorChanged += (_, e) => set(e.NewColor.ToRgba());
            HideFlyouts();
            var flyout = new Flyout { Content = picker };
            flyout.ShowAt(this);
        };
        col.Children.Add(show);
        return col;
    }

    private void HideFlyouts()
    {
        foreach (var f in new[] { _shapeStyle.Flyout, _border.Flyout, _fill.Flyout, _textStyle.Flyout }) f?.Hide();
    }

    private static RGBAColor[][] BuildPalette()
    {
        double[] hues = [0, 0.06, 0.12, 0.17, 0.33, 0.5, 0.6, 0.75, 0.88];
        var greys = Enumerable.Range(0, 9).Select(i => RGBAColor.Gray((8 - i) / 8.0)).ToArray();
        RGBAColor[] Row(double s, double b) => hues.Select(h => Hsb(h, s, b)).ToArray();
        return [greys, Row(0.85, 0.95), Row(0.4, 1), Row(0.9, 0.55)];
    }

    /// <summary>NSColor(hue:saturation:brightness:) as sRGB.</summary>
    private static RGBAColor Hsb(double h, double s, double v)
    {
        double hh = h * 6 % 6;
        int i = (int)Math.Floor(hh);
        double f = hh - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return i switch
        {
            0 => new RGBAColor(v, t, p),
            1 => new RGBAColor(q, v, p),
            2 => new RGBAColor(p, v, t),
            3 => new RGBAColor(p, q, v),
            4 => new RGBAColor(t, p, v),
            _ => new RGBAColor(v, p, q),
        };
    }
}
