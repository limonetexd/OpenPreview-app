using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace OpenPreview.Views;

/// <summary>Small toolbar icons: Segoe Fluent glyphs where Windows has one, else simple drawn shapes (original artwork).</summary>
internal static class Icons
{
    public static FontIcon Glyph(string glyph, double size = 16) => new() { Glyph = glyph, FontSize = size };

    private static Brush Foreground => (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

    private static Viewbox Box(params UIElement[] children)
    {
        var c = new Canvas { Width = 16, Height = 16 };
        foreach (var e in children) c.Children.Add(e);
        return new Viewbox { Width = 16, Height = 16, Child = c };
    }

    private static Microsoft.UI.Xaml.Shapes.Path Stroke(string data, double width = 1.3, DoubleCollection? dash = null)
    {
        var p = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
            Stroke = Foreground,
            StrokeThickness = width,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        if (dash is not null) p.StrokeDashArray = dash;
        return p;
    }

    private static Microsoft.UI.Xaml.Shapes.Path Filled(string data) => new()
    {
        Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
        Fill = Foreground,
    };

    private static DoubleCollection Dash() => [2, 1.5];

    public static UIElement RectangularSelection() => Box(Stroke("M2,3 H14 V13 H2 Z", 1.2, Dash()));
    public static UIElement TextSelection() => Box(Stroke("M5,2.5 C6.5,2.5 8,3 8,4.5 C8,3 9.5,2.5 11,2.5 M8,4.5 V11.5 M5,13.5 C6.5,13.5 8,13 8,11.5 C8,13 9.5,13.5 11,13.5 M6.5,8.5 H9.5", 1.2));
    public static UIElement Redact() => Box(Stroke("M2,3 H14 V13 H2 Z", 1.2), Filled("M4.5,6 H11.5 V10 H4.5 Z"));
    public static UIElement Note() => Box(Stroke("M2.5,2.5 H13.5 V13.5 H2.5 Z M5,5.5 H11 M5,8 H11 M5,10.5 H8.5", 1.2));
    public static UIElement EllipticalSelection() => Box(Stroke("M8,3 A6,5 0 1 1 7.99,3 Z", 1.2, Dash()));
    public static UIElement Lasso() => Box(Stroke("M8,2.5 C13,2.5 15,5 13.5,7.5 C12,10 5,10.5 3.2,8 C1.8,5.6 4,2.5 8,2.5 Z M4.5,9.5 C3.6,11.5 5.5,13.8 7,13"));
    public static UIElement SmartLasso() => Box(Stroke("M7,3 C11,3 13,5 11.8,7.2 C10.6,9.4 4.8,9.8 3.3,7.6 C2.2,5.6 3.8,3 7,3 Z M4.6,9.2 C3.8,11 5.4,13 6.8,12.4"),
        Stroke("M13,10 V15 M10.5,12.5 H15.5", 1.1));
    public static UIElement InstantAlpha() => Box(Stroke("M2.5,13.5 L10,6", 1.8), Stroke("M12,1.5 V5.5 M10,3.5 H14 M13.5,7.5 L15,9 M8,1.5 L9,2.5", 1.1));
    public static UIElement Sketch() => Box(Stroke("M2,12 C3.5,5 5.5,4 6.8,8.5 C8,13 10.5,13 14,3.5"));
    public static UIElement Shapes() => Box(Stroke("M2,6 H9 V13 H2 Z"), Stroke("M11,2.5 A3.5,3.5 0 1 1 10.99,2.5 Z"));
    public static UIElement Text() => new TextBlock { Text = "A", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(1, -2, 1, 0) };
    public static UIElement Signature() => Box(Stroke("M2,10.5 C4,4 5.5,13 7,8.5 C7.8,6.5 9,11.5 10.5,8.5 L14,8.5"), Stroke("M2,14 H14", 1));
    public static UIElement AdjustColor() => Box(Stroke("M2,4 H14 M2,8 H14 M2,12 H14", 1.1), Stroke("M5,2.5 V5.5 M10,6.5 V9.5 M7,10.5 V13.5", 1.8));
    public static UIElement Eyedropper() => Box(Stroke("M10.5,2.5 L13.5,5.5 M9,4 L12,7 M10.5,5.5 L4,12 L2.5,13.5 L3.5,11 L10,4.5", 1.2));
    public static UIElement AdjustSize() => Box(Stroke("M3,13 L13,3 M8.5,3 H13 V7.5 M3,8.5 V13 H7.5"));
    public static UIElement Highlight() => Box(Stroke("M4,11 L10.5,4.5 L13,7 L6.5,13.5 L3,14 Z", 1.2), Stroke("M2.5,14.5 H9.5", 1.4));
    public static UIElement FormFilling() => Box(Stroke("M2.5,4 H13.5 V12 H2.5 Z", 1.2), Stroke("M5,6.5 V9.5 M8,8 H11.5", 1.2));
}
