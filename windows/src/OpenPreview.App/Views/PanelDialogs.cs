using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using PreviewCore;

namespace OpenPreview.Views;

/// <summary>Sheets of the image window added in M4: Adjust Size, Assign Profile and the Export options.</summary>
internal static class PanelDialogs
{
    private static ContentDialog Make(XamlRoot root, string title) => new()
    {
        XamlRoot = root,
        Title = title,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        PrimaryButtonText = "OK",
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
    };

    private static TextBlock Label(string text) => new() { Text = text, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    private static ComboBoxItem Separator() => new()
    {
        IsEnabled = false, MinHeight = 0, Padding = new Thickness(0, 4, 0, 4),
        Content = new Border { Height = 1, Width = 160, Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] },
    };

    private static void Place(Grid g, FrameworkElement e, int row, int col, int span = 1)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        Grid.SetColumnSpan(e, span);
        g.Children.Add(e);
    }

    // MARK: Adjust Size

    /// <summary>Tools › Adjust Size… (AdjustSizeSheet): "Image Dimensions", applied as one undo step on OK.</summary>
    public static async Task<bool> AdjustSize(XamlRoot root, ImageDocument document, long? fileSize)
    {
        if (document.CurrentFrame is not { } frame) return false;
        var m = new AdjustSizeModel(frame.PixelSize, frame.Dpi, fileSize);

        var fit = new ComboBox { MinWidth = 170 };
        var presetItems = new Dictionary<int, ComboBoxItem>();
        for (int i = 0; i < AdjustSizeModel.Presets.Count; i++)
        {
            if (i == AdjustSizeModel.FirstWidePreset) fit.Items.Add(Separator());
            var p = AdjustSizeModel.Presets[i];
            var item = new ComboBoxItem { Content = $"{p.Width} × {p.Height}", Tag = i };
            presetItems[i] = item;
            fit.Items.Add(item);
        }
        fit.Items.Add(Separator());
        var custom = new ComboBoxItem { Content = "Custom", Tag = -1 };
        fit.Items.Add(custom);

        var width = new TextBox { Width = 90 };
        var height = new TextBox { Width = 90 };
        var resolution = new TextBox { Width = 90 };
        var unitItems = AdjustSizeModel.UnitNames.Select(n => new ComboBoxItem { Content = n }).ToList();
        var unit = new ComboBox { MinWidth = 110 };
        foreach (var item in unitItems) unit.Items.Add(item);
        var resolutionUnit = new ComboBox { MinWidth = 110 };
        foreach (var n in AdjustSizeModel.ResolutionUnitNames) resolutionUnit.Items.Add(n);
        var proportional = new CheckBox { Content = "Scale proportionally", IsChecked = true };
        ToolTipService.SetToolTip(proportional, "Maintain aspect ratio");
        var resample = new CheckBox { Content = "Resample image", IsChecked = true };
        var result = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var alternate = new HyperlinkButton { Padding = new Thickness(0), FontSize = 12 };

        bool refreshing = false;
        // TextChanged arrives after the text is set, so texts the sheet wrote itself are remembered and ignored.
        var written = new Dictionary<TextBox, string>();
        void Write(TextBox box, string text)
        {
            written[box] = text;
            box.Text = text;
        }
        void Refresh(TextBox? editing = null)
        {
            refreshing = true;
            try
            {
                if (editing != width) Write(width, m.WidthText);
                if (editing != height) Write(height, m.HeightText);
                if (editing != resolution) Write(resolution, m.ResolutionText);
                for (int i = 0; i < unitItems.Count; i++) unitItems[i].IsEnabled = m.IsUnitEnabled((SizeUnit)i);
                unit.SelectedIndex = (int)m.Unit;
                resolutionUnit.SelectedIndex = (int)m.ResolutionUnit;
                fit.SelectedItem = m.Preset >= 0 ? presetItems[m.Preset] : custom;
                resample.IsChecked = m.Resample;
                result.Text = m.ResultText;
                alternate.Content = m.AlternateText;
            }
            finally
            {
                refreshing = false;
            }
        }

        fit.SelectionChanged += (_, _) =>
        {
            if (refreshing || fit.SelectedItem is not ComboBoxItem { Tag: int i }) return;
            m.ChoosePreset(i);
            Refresh();
        };
        unit.SelectionChanged += (_, _) => { if (!refreshing && unit.SelectedIndex >= 0) { m.Unit = (SizeUnit)unit.SelectedIndex; Refresh(); } };
        resolutionUnit.SelectionChanged += (_, _) => { if (!refreshing && resolutionUnit.SelectedIndex >= 0) { m.ResolutionUnit = (ResolutionUnit)resolutionUnit.SelectedIndex; Refresh(); } };
        proportional.Checked += (_, _) => m.ScaleProportionally = true;
        proportional.Unchecked += (_, _) => m.ScaleProportionally = false;
        resample.Checked += (_, _) => { if (!refreshing) { m.Resample = true; Refresh(); } };
        resample.Unchecked += (_, _) => { if (!refreshing) { m.Resample = false; Refresh(); } };
        alternate.Click += (_, _) => { m.CycleAlternate(); Refresh(); };
        foreach (var (box, apply) in new (TextBox, Action<double>)[] { (width, m.SetWidth), (height, m.SetHeight), (resolution, m.SetResolution) })
        {
            box.TextChanged += (_, _) =>
            {
                if (refreshing || written.GetValueOrDefault(box) == box.Text || !m.TryParse(box.Text, out var v)) return;
                written.Remove(box);
                apply(v);
                Refresh(editing: box);
            };
            box.LostFocus += (_, _) => Refresh();
        }

        var grid = new Grid { RowSpacing = 8, ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 8; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(grid, Label("Fit into:"), 0, 0);
        Place(grid, fit, 0, 1, 2);
        Place(grid, Label("Width:"), 1, 0);
        Place(grid, width, 1, 1);
        Place(grid, unit, 1, 2);
        Place(grid, Label("Height:"), 2, 0);
        Place(grid, height, 2, 1);
        Place(grid, Label("Resolution:"), 3, 0);
        Place(grid, resolution, 3, 1);
        Place(grid, resolutionUnit, 3, 2);
        Place(grid, proportional, 4, 1, 2);
        Place(grid, resample, 5, 1, 2);
        Place(grid, Label("Resulting Size:"), 6, 0);
        Place(grid, result, 6, 1, 2);
        Place(grid, alternate, 7, 1, 2);
        Refresh();

        var d = Make(root, "Image Dimensions");
        d.Content = grid;
        if (await d.ShowAsync() != ContentDialogResult.Primary) return false;
        return m.Apply(document);
    }

    // MARK: Assign Profile

    /// <summary>
    /// Tools › Assign Profile… (AssignProfileSheet). The first entry leaves the image unchanged. "ColorSync" in Preview's
    /// labels is Apple's colour management, so the labels say "Color Profile" here.
    /// </summary>
    public static async Task<ColorProfile?> AssignProfile(XamlRoot root)
    {
        var combo = new ComboBox { MinWidth = 260 };
        combo.Items.Add("Existing Profile in Image");
        combo.Items.Add(Separator());
        foreach (var p in ColorProfiles.Assignable) combo.Items.Add(p.Name);
        combo.SelectedIndex = 0;
        var d = Make(root, "Assign Color Profile to Image");
        d.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Color Profile:", VerticalAlignment = VerticalAlignment.Center }, combo } };
        if (await d.ShowAsync() != ContentDialogResult.Primary || combo.SelectedIndex < 2) return null;
        return ColorProfiles.Assignable[combo.SelectedIndex - 2];
    }

    // MARK: Export

    /// <summary>
    /// File › Export As…: format and quality (the options ImageKit's save panel accessory shows in Preview), then the
    /// Windows save dialog picks the file. The Windows dialog cannot host these controls, so they come first.
    /// </summary>
    public static async Task<(string Type, double? Quality)?> ExportOptions(XamlRoot root, ImageDocument document)
    {
        var types = document.WritableTypes(SaveOperation.Export);
        var formats = types.Select(t => document.Codec.ExportFormats.FirstOrDefault(f => f.Identifier == t)).Where(f => f is not null).Select(f => f!).ToList();
        if (formats.Count == 0) return null;
        var format = new ComboBox { ItemsSource = formats.Select(f => f.Name).ToList(), MinWidth = 200 };
        string start = document.FileType is { } ft && formats.Any(f => f.Identifier == ft) ? ft : document.BestTypeForWriting;
        format.SelectedIndex = Math.Max(0, formats.FindIndex(f => f.Identifier == start));
        double stored = document.CurrentFrame?.Properties.TryGetValue(ImageDocument.QualityKey, out var q) == true && q is IConvertible c ? c.ToDouble(null) : 0.85;
        var quality = new Slider { Minimum = 0, Maximum = 1, StepFrequency = 0.01, Value = stored, Width = 200, IsThumbToolTipEnabled = false };
        var qualityRow = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                quality,
                new Grid { Width = 200, Children = { new TextBlock { Text = "Least", FontSize = 11 }, new TextBlock { Text = "Best", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right } } },
            },
        };
        var qualityLabel = Label("Quality:");
        void Update()
        {
            bool lossy = format.SelectedIndex >= 0 && formats[format.SelectedIndex].SupportsQuality;
            qualityRow.Visibility = qualityLabel.Visibility = lossy ? Visibility.Visible : Visibility.Collapsed;
        }
        format.SelectionChanged += (_, _) => Update();
        Update();

        var grid = new Grid { RowSpacing = 10, ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(grid, Label("Format:"), 0, 0);
        Place(grid, format, 0, 1);
        Place(grid, qualityLabel, 1, 0);
        Place(grid, qualityRow, 1, 1);
        qualityLabel.VerticalAlignment = VerticalAlignment.Top;
        qualityLabel.Margin = new Thickness(0, 6, 0, 0);

        var d = Make(root, "Export");
        d.PrimaryButtonText = "Export…";
        d.Content = grid;
        if (await d.ShowAsync() != ContentDialogResult.Primary || format.SelectedIndex < 0) return null;
        var chosen = formats[format.SelectedIndex];
        return (chosen.Identifier, chosen.SupportsQuality ? Math.Round(quality.Value, 2) : null);
    }

    /// <summary>Show Location Info when the image has no GPS data.</summary>
    public static async Task NoLocation(XamlRoot root)
    {
        var d = Make(root, "This image has no location information.");
        d.PrimaryButtonText = "";
        d.CloseButtonText = "OK";
        await d.ShowAsync();
    }
}
