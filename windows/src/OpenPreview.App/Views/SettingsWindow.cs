using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using PreviewCore;
using Windows.Graphics;
using WinColor = Windows.UI.Color;

namespace OpenPreview.Views;

/// <summary>
/// Settings (PreferencesController in Panels.swift; Preview's PVPreferences panes): General = window background with
/// Reset; Images = what 100 % means and how files open; PDF = 100 % scale, opening mode, last page, logical page
/// numbers and the annotation name.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hwnd);

    private static SettingsWindow? s_shared;
    private readonly Prefs _prefs;
    private readonly ContentControl _pane = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly SelectorBar _tabs = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private Border _swatch = null!;

    public static void ShowShared(Prefs prefs)
    {
        if (s_shared is null)
        {
            s_shared = new SettingsWindow(prefs);
            s_shared.Closed += (_, _) => s_shared = null;
        }
        s_shared.Activate();
    }

    internal static SettingsWindow? Open => s_shared;

    private SettingsWindow(Prefs prefs)
    {
        _prefs = prefs;
        Title = "Settings";
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        SystemBackdrop = new MicaBackdrop();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(560 * scale), (int)(430 * scale)));

        foreach (var (title, glyph) in new[] { ("General", ""), ("Images", ""), ("PDF", "") })
            _tabs.Items.Add(new SelectorBarItem { Text = title, Icon = new FontIcon { Glyph = glyph } });
        _tabs.Items.Add(new SelectorBarItem { Text = "About", Icon = new FontIcon { Glyph = "\uE946" } });
        _tabs.SelectionChanged += (_, _) => ShowPane();
        _tabs.SelectedItem = _tabs.Items[0];
        var root = new Grid { Padding = new Thickness(16), RowSpacing = 16 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_pane, 1);
        root.Children.Add(_tabs);
        root.Children.Add(_pane);
        Content = root;
        ShowPane();
    }

    private void ShowPane() => _pane.Content = _tabs.SelectedItem switch
    {
        SelectorBarItem { Text: "Images" } => ImagesPane(),
        SelectorBarItem { Text: "PDF" } => PdfPane(),
        SelectorBarItem { Text: "About" } => AboutPane(),
        _ => GeneralPane(),
    };

    internal void SelectPane(string name)
    {
        foreach (var item in _tabs.Items)
            if (item.Text.Equals(name, StringComparison.OrdinalIgnoreCase)) _tabs.SelectedItem = item;
    }

    private static Grid Pane(params (string Label, UIElement Control)[] rows)
    {
        var g = new Grid { RowSpacing = 12, ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < rows.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Label, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0) };
            Grid.SetRow(label, i);
            Grid.SetRow((FrameworkElement)rows[i].Control, i);
            Grid.SetColumn((FrameworkElement)rows[i].Control, 1);
            g.Children.Add(label);
            g.Children.Add(rows[i].Control);
        }
        return g;
    }

    private WinColor CurrentBackground() => _prefs.BackgroundColor is { } c
        ? WinColor.FromArgb((byte)Math.Round(c.A * 255), (byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255))
        // The system window background (#202020 dark / #F3F3F3 light, as the image view; inferred).
        : ((FrameworkElement)Content).ActualTheme == ElementTheme.Dark ? WinColor.FromArgb(255, 0x20, 0x20, 0x20) : WinColor.FromArgb(255, 0xF3, 0xF3, 0xF3);

    private UIElement GeneralPane()
    {
        _swatch = new Border { Width = 44, Height = 24, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"] };
        var picker = new ColorPicker { IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorChannelTextInputVisible = true, IsHexInputVisible = true };
        var well = new DropDownButton { Content = _swatch, Padding = new Thickness(4) };
        well.Flyout = new Flyout { Content = picker };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(well, "Window background");
        well.Click += (_, _) => picker.Color = CurrentBackground();
        picker.ColorChanged += (_, e) =>
        {
            var c = e.NewColor;
            _prefs.BackgroundColor = new RGBAColor(c.R / 255.0, c.G / 255.0, c.B / 255.0, 1);
            UpdateSwatch();
        };
        var reset = new Button { Content = "Reset" };
        reset.Click += (_, _) => { _prefs.BackgroundColor = null; UpdateSwatch(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { well, reset } };
        var keep = new CheckBox { Content = "Ask to keep changes when closing documents", IsChecked = _prefs.AskToKeepChanges };
        keep.Click += (_, _) => _prefs.AskToKeepChanges = keep.IsChecked == true;
        var pane = Pane(("Window background:", row), ("Closing:", keep),
            ("Tabs:", Check("Open documents in tabs", _prefs.OpenDocumentsInTabs, v => _prefs.OpenDocumentsInTabs = v)));
        pane.Loaded += (_, _) => UpdateSwatch();
        return pane;
    }

    private void UpdateSwatch() => _swatch.Background = new SolidColorBrush(CurrentBackground());

    private RadioButtons Choice(string a, string b, bool second, Action<bool> set)
    {
        var r = new RadioButtons { Items = { a, b }, SelectedIndex = second ? 1 : 0 };
        r.SelectionChanged += (_, _) => { if (r.SelectedIndex >= 0) set(r.SelectedIndex == 1); };
        return r;
    }

    private static CheckBox Check(string text, bool value, Action<bool> set)
    {
        var b = new CheckBox { Content = text, IsChecked = value };
        b.Checked += (_, _) => set(true);
        b.Unchecked += (_, _) => set(false);
        return b;
    }

    private UIElement ImagesPane() => Pane(
        ("Define 100% scale as:", Choice("1 image pixel equals 1 screen point", "Size on screen equals size on printout",
            _prefs.RespectDpiForScale, v => _prefs.RespectDpiForScale = v)),
        ("When opening files:", Choice("Open groups of files in the same window", "Open each file in its own window",
            _prefs.OpenEachFileInOwnWindow, v => _prefs.OpenEachFileInOwnWindow = v)));

    /// <summary>Preview's PDF pane: scale, first-time view mode, last page, logical page numbers, annotation name.</summary>
    private UIElement PdfPane()
    {
        var mode = new ComboBox
        {
            ItemsSource = new[] { "Automatically", "Continuous Scroll", "Single Page", "Two Pages" },
            SelectedIndex = Math.Clamp(_prefs.PdfDefaultPageViewMode, 0, 3),
            MinWidth = 220,
        };
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex >= 0) _prefs.PdfDefaultPageViewMode = mode.SelectedIndex; };
        var name = new TextBox { Text = _prefs.UserName, Width = 220 };
        name.TextChanged += (_, _) => _prefs.UserName = name.Text;
        return Pane(
            ("Define 100% scale as:", Choice("1 point equals 1 screen pixel", "Size on screen equals size on printout",
                _prefs.PdfRespectScreenDpi, v => _prefs.PdfRespectScreenDpi = v)),
            ("Opening for the first time:", mode),
            ("On opening documents:", Check("Start on the last viewed page", _prefs.PdfRememberPage, v => _prefs.PdfRememberPage = v)),
            ("Viewing documents:", Check("Use logical page numbers (e.g. “iv”)", _prefs.PdfLogicalPages, v => _prefs.PdfLogicalPages = v)),
            ("Annotations:", Check("Add name to annotations", _prefs.UseUserName, v => _prefs.UseUserName = v)),
            ("Name:", name));
    }

    /// <summary>
    /// Which build this is (version, build number, commit), where it runs from (the installed copy and a development build
    /// look alike) and a button that copies the one-line report. Not a Preview pane: Windows apps keep this in their settings.
    /// </summary>
    private static UIElement AboutPane()
    {
        var version = AppVersion.Current;
        static TextBlock Text(string s) => new() { Text = s, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        var copy = new Button { Content = "Copy" };
        copy.Click += (_, _) =>
        {
            try
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(version.Report);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            }
            catch (COMException) { }   // another program has the clipboard open
        };
        var rows = new List<(string, UIElement)> { ("Version:", Text(version.Display)) };
        if (version.CommitText is { } commit) rows.Add(("Commit:", Text(commit)));
        rows.Add(("Program folder:", Text(AppContext.BaseDirectory.TrimEnd('\\'))));
        rows.Add(("", copy));
        return Pane([.. rows]);
    }
}
