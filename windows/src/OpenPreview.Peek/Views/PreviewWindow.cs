using System.Diagnostics;                                          // ProcessStartInfo
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenPreview.Editing.Peek;
using OpenPreview.Pdf;
using PreviewCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace OpenPreview.Peek;

/// <summary>
/// The Quick Look style window (reference/quicklook/quicklook-spec.md): no title bar, centred and sized to its content,
/// with the spec's keys and toolbar.
/// </summary>
internal sealed class PreviewWindow
{
    private readonly Window _window = new();
    private readonly PreviewList _list;
    private readonly ExplorerView? _explorer;
    private readonly nint _returnTo, _hwnd;
    private readonly string? _appPath;
    private readonly OverlappedPresenter _presenter;

    private readonly ContentControl _root = new()
    {
        IsTabStop = true,
        UseSystemFocusVisuals = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    private readonly Grid _body = new();
    private readonly TextBlock _title = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subtitle = new() { FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly SplitButton _openWith = new() { Height = 30 };
    private readonly Button _markup, _rotate, _sheetButton, _fullScreenButton;
    private readonly GridView _sheet = new()
    {
        Visibility = Visibility.Collapsed,
        SelectionMode = ListViewSelectionMode.Single,
        IsItemClickEnabled = true,
        Padding = new Thickness(12),
    };

    private ContentView? _content;
    private PreviewHandlerHost? _handler;
    private FrameworkElement? _handlerArea;
    private Guid _handlerClass;
    private PreviewKind _kind;
    private bool _closed, _closing, _fullScreen;
    private int _loadNumber;

    public event Action? Closed;

    public PreviewWindow(PreviewList list, ExplorerView? explorer, nint returnTo, string? appPath)
    {
        _list = list;
        _explorer = explorer;
        _returnTo = returnTo;
        _appPath = appPath;
        _hwnd = WindowNative.GetWindowHandle(_window);

        _presenter = OverlappedPresenter.Create();
        _presenter.SetBorderAndTitleBar(true, false);
        _presenter.IsAlwaysOnTop = true;                           // a floating panel, as QLPreviewPanel
        _window.AppWindow.SetPresenter(_presenter);
        _window.AppWindow.IsShownInSwitchers = false;

        var close = ToolButton("", "Close", () => Run(PreviewCommand.Close));
        _openWith.Click += (_, _) => Run(PreviewCommand.Open);
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => FillOpenWith(menu);
        _openWith.Flyout = menu;
        var share = ToolButton("", "Share", Share);
        _markup = ToolButton("", "Markup in OpenPreview", Markup);
        _rotate = ToolButton("", "Rotate", () => Run(PreviewCommand.RotateLeft));
        _sheetButton = ToolButton("", "Index Sheet", () => Run(PreviewCommand.ToggleIndexSheet));
        _fullScreenButton = ToolButton("", "Full Screen", () => Run(PreviewCommand.ToggleFullScreen));

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        var drag = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        drag.Children.Add(titles);

        var header = new Grid { Height = PreviewSizing.HeaderHeight, Padding = new Thickness(6, 0, 6, 0), ColumnSpacing = 2 };
        FrameworkElement[] parts = [close, drag, _openWith, share, _markup, _rotate, _sheetButton, _fullScreenButton];
        for (int i = 0; i < parts.Length; i++)
        {
            header.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                MinWidth = i == 1 ? 100 : 0,
            });
            parts[i].VerticalAlignment = i == 1 ? VerticalAlignment.Stretch : VerticalAlignment.Center;
            Grid.SetColumn(parts[i], i);
            header.Children.Add(parts[i]);
        }

        var layout = new Grid { Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(header);
        var area = new Grid();
        area.Children.Add(_body);
        area.Children.Add(_sheet);
        Grid.SetRow(area, 1);
        layout.Children.Add(area);
        _root.Content = layout;
        _window.Content = _root;
        _window.ExtendsContentIntoTitleBar = true;
        _window.SetTitleBar(drag);

        _root.PreviewKeyDown += OnKeyDown;
        _sheet.ItemClick += (_, e) => ShowFromSheet(((FrameworkElement)e.ClickedItem).Tag as int? ?? _list.Index);
        _window.Closed += (_, _) => Cleanup();
    }

    private static Button ToolButton(string glyph, string name, Action action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 36,
            Height = 30,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    // ------------------------------------------------------------ showing

    public async Task ShowAsync()
    {
        var load = LoadCurrentAsync();
        await Task.WhenAny(load, Task.Delay(600));
        if (_closed) return;
        var natural = load.IsCompletedSuccessfully ? load.Result : null;

        // A new window is black until XAML draws it, so it stays hidden from the screen until then. There is no
        // zoom from the icon: resizing the window every frame showed black areas.
        Cloak(true);
        Move(TargetRect(natural));
        _window.Activate();
        await FramesDrawnAsync();
        if (_closed) return;
        Cloak(false);
        if (!Native.SetForegroundWindow(_hwnd)) Log.Write("preview: Windows did not give it the foreground");
        // Set again once shown: on a second window the first setting was seen not to take.
        _presenter.IsAlwaysOnTop = false;
        _presenter.IsAlwaysOnTop = true;
        _root.Focus(FocusState.Programmatic);
        PlaceHandler();

        if (!load.IsCompleted && await load is { } late && !_closed && !_fullScreen) Move(TargetRect(late));
    }

    private void Cloak(bool hidden)
    {
        int value = hidden ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
    }

    private static async Task FramesDrawnAsync()
    {
        var drawn = new TaskCompletionSource();
        int frames = 0;
        void OnRendering(object? sender, object e)
        {
            if (++frames == 3) drawn.TrySetResult();
        }
        CompositionTarget.Rendering += OnRendering;
        await Task.WhenAny(drawn.Task, Task.Delay(300));
        CompositionTarget.Rendering -= OnRendering;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private RectD TargetRect(SizeD? natural)
    {
        // The monitor of the window the user was in.
        var at = _returnTo != 0 && Native.GetWindowRect(_returnTo, out var w)
            ? new PointInt32((w.Left + w.Right) / 2, (w.Top + w.Bottom) / 2)
            : new PointInt32(0, 0);
        var display = DisplayArea.GetFromPoint(at, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        double scale = Monitors.ScaleAt(at.X, at.Y);
        var size = PreviewSizing.WindowSize(_kind, natural, new SizeD(work.Width / scale, work.Height / scale));
        return PreviewSizing.Centre(new SizeD(size.Width * scale, size.Height * scale),
            new RectD(work.X, work.Y, work.Width, work.Height));
    }

    private void Move(RectD r) => _window.AppWindow.MoveAndResize(new RectInt32(
        (int)Math.Round(r.MinX), (int)Math.Round(r.MinY),
        Math.Max(1, (int)Math.Round(r.Width)), Math.Max(1, (int)Math.Round(r.Height))));

    /// <summary>Closes and returns to the window the user was in.</summary>
    public async void Close()
    {
        if (_closing || _closed) return;
        _closing = true;
        bool wasFront = Native.GetForegroundWindow() == _hwnd;
        // Off the screen at once but still the active window while the focus is handed back: hiding it first (or in the
        // same moment) lets Windows pick another window to activate.
        Cloak(true);
        if (wasFront && Native.IsWindow(_returnTo)) Native.SetForegroundWindow(_returnTo);
        DisposeContent();
        await Task.Delay(100);
        if (!_closed) _window.Close();
    }

    private void Cleanup()
    {
        if (_closed) return;
        _closed = true;
        DisposeContent();
        Closed?.Invoke();
    }

    // ------------------------------------------------------------ content

    private async Task<SizeD?> LoadCurrentAsync()
    {
        int number = ++_loadNumber;
        DisposeContent();
        var path = _list.Current;
        _kind = ContentKinds.Classify(path, Directory.Exists(path));
        _title.Text = Path.GetFileName(path) is { Length: > 0 } name ? name : path;
        _window.Title = _title.Text;
        _subtitle.Text = "";

        Guid? handler = null;
        if (_kind == PreviewKind.Other)
        {
            handler = ShellFiles.PreviewHandler(path);
            if (handler is null && ReadsAsText(path)) _kind = PreviewKind.Text;
        }

        ContentView content = _kind switch
        {
            PreviewKind.Image => new ImageContent(path),
            PreviewKind.Pdf => new PdfContent(path),
            PreviewKind.Text => new TextContent(path),
            PreviewKind.Video => new MediaContent(path, video: true),
            PreviewKind.Audio => new MediaContent(path, video: false),
            PreviewKind.Folder => new InfoContent(path),
            _ => handler is { } id ? new HandlerContent(id) : new InfoContent(path),
        };
        Attach(content);
        UpdateToolbar();
        try
        {
            var size = await content.LoadAsync();
            if (number != _loadNumber) return null;
            UpdateToolbar();
            return size;
        }
        catch (Exception e)
        {
            // Whatever is wrong with one file, the window stays and says so.
            if (number != _loadNumber || _closed) return null;
            Log.Write($"load failed: {e.GetType().Name}");
            content.Dispose();
            var message = e is PreviewException or PdfException ? e.Message : "The file could not be opened.";
            _kind = PreviewKind.Other;
            var info = new InfoContent(path, message);
            Attach(info);
            UpdateToolbar();
            await info.LoadAsync();
            return null;
        }
    }

    private static bool ReadsAsText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[4096];
            int length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return length > 0 && ContentKinds.LooksLikeText(head.AsSpan(0, length));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Attach(ContentView content)
    {
        _content = content;
        _body.Children.Clear();
        _body.Children.Add(content.Element);
        content.SubtitleChanged += () =>
        {
            if (_content == content) UpdateSubtitle();
        };
        if (content is ImageContent or PdfContent or InfoContent)
            content.Element.DoubleTapped += (_, _) => Run(PreviewCommand.Open);
        if (content is HandlerContent host)
        {
            _handlerClass = host.HandlerClass;
            _handlerArea = host.Element;
            host.Element.SizeChanged += (_, _) => PlaceHandler();
        }
        UpdateSubtitle();
    }

    /// <summary>Creates or moves the preview handler's window over its area.</summary>
    private void PlaceHandler()
    {
        if (_closed || _closing || _handlerArea is not { ActualWidth: > 0, XamlRoot: { } xaml } area) return;
        double scale = xaml.RasterizationScale;
        var origin = area.TransformToVisual(null).TransformPoint(new Point(0, 0));
        var bounds = new Native.RECT((int)(origin.X * scale), (int)(origin.Y * scale),
            (int)((origin.X + area.ActualWidth) * scale), (int)((origin.Y + area.ActualHeight) * scale));
        if (_handler is not null)
        {
            _handler.Move(bounds);
            return;
        }
        if (!_window.Visible || _sheet.Visibility == Visibility.Visible) return;
        _handler = PreviewHandlerHost.Create(_handlerClass, _list.Current, _hwnd, bounds);
        if (_handler is null)
        {
            var info = new InfoContent(_list.Current);
            _handlerArea = null;
            Attach(info);
            _ = info.LoadAsync();
        }
        _root.Focus(FocusState.Programmatic);
    }

    private void DisposeContent()
    {
        _handler?.Dispose();
        _handler = null;
        _handlerArea = null;
        _content?.Dispose();
        _content = null;
        _body.Children.Clear();
    }

    private void UpdateSubtitle()
    {
        var parts = new List<string>();
        if (!_list.BrowsesFolder && _list.Items.Count > 1) parts.Add($"{_list.Index + 1} of {_list.Items.Count}");
        if (_content?.Subtitle is { Length: > 0 } text) parts.Add(text);
        _subtitle.Text = string.Join(" · ", parts);
        _subtitle.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateToolbar()
    {
        bool own = OpenButton.UsesOpenPreview(_kind, _appPath);
        var label = OpenButton.Label(own,
            own || _kind == PreviewKind.Folder ? null : ShellFiles.DefaultAppName(_list.Current));
        _openWith.Content = new TextBlock { Text = label, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_openWith, label);
        _rotate.Visibility = Shown(_content?.CanRotate == true);
        _markup.Visibility = Shown(own);
        _sheetButton.Visibility = Shown(_list.HasIndexSheet);
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ keys and commands

    private PreviewContext Context => new()
    {
        CanBrowse = _list.CanBrowse,
        HasIndexSheet = _list.HasIndexSheet,
        IndexSheet = _sheet.Visibility == Visibility.Visible,
        MultiPage = _content?.MultiPage == true,
        Media = _content?.Media == true,
        CanZoom = _content?.CanZoom == true,
        CanRotate = _content?.CanRotate == true,
    };

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) =>
            InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        var command = PreviewKeys.Map((int)e.Key, Down(VirtualKey.Control), Down(VirtualKey.Shift), Down(VirtualKey.Menu),
            Context);
        if (command == PreviewCommand.None) return;
        e.Handled = true;
        // A held Space (the one that opened the window) must not close it again by repeating.
        if (e.KeyStatus.WasKeyDown && command is PreviewCommand.Close or PreviewCommand.Open or PreviewCommand.PlayPause) return;
        Run(command);
    }

    /// <summary>A key press as the keyboard handler sees it (test aid).</summary>
    public void Press(int key, bool ctrl) => Run(PreviewKeys.Map(key, ctrl, false, false, Context));

    public void Run(PreviewCommand command)
    {
        if (_closed || _closing) return;
        switch (command)
        {
            case PreviewCommand.Close: Close(); break;
            case PreviewCommand.Open:
                if (_sheet.Visibility == Visibility.Visible) ShowFromSheet(Math.Max(0, _sheet.SelectedIndex));
                else
                {
                    if (OpenButton.UsesOpenPreview(_kind, _appPath)) StartOpenPreview();
                    else ShellFiles.Open(_list.Current);
                    Close();
                }
                break;
            case PreviewCommand.Previous: Browse(-1); break;
            case PreviewCommand.Next: Browse(1); break;
            case PreviewCommand.PreviousPage or PreviewCommand.NextPage or PreviewCommand.FirstPage or PreviewCommand.LastPage:
                _content?.GoToPage(command);
                break;
            case PreviewCommand.ZoomIn or PreviewCommand.ZoomOut or PreviewCommand.ActualSize or PreviewCommand.ZoomToFit:
                _content?.Zoom(command);
                break;
            case PreviewCommand.RotateLeft: _content?.Rotate(clockwise: false); break;
            case PreviewCommand.RotateRight: _content?.Rotate(clockwise: true); break;
            case PreviewCommand.PlayPause: _content?.PlayPause(); break;
            case PreviewCommand.ToggleFullScreen: ToggleFullScreen(); break;
            case PreviewCommand.ToggleIndexSheet: ToggleIndexSheet(); break;
        }
    }

    private void Browse(int delta)
    {
        if (!_list.Move(delta)) return;
        if (_list.BrowsesFolder) _explorer?.Select(_list.Current);
        _ = ShowCurrentAsync();
    }

    private async Task ShowCurrentAsync()
    {
        var natural = await LoadCurrentAsync();
        if (_closed || _closing) return;
        if (!_fullScreen) Move(TargetRect(natural));
        _root.Focus(FocusState.Programmatic);
        _window.DispatcherQueue.TryEnqueue(PlaceHandler);
    }

    private void ToggleFullScreen()
    {
        _fullScreen = !_fullScreen;
        if (_fullScreen) _window.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        else _window.AppWindow.SetPresenter(_presenter);
        ((FontIcon)_fullScreenButton.Content).Glyph = _fullScreen ? "" : "";
        _root.Focus(FocusState.Programmatic);
    }

    private void ToggleIndexSheet()
    {
        if (!_list.HasIndexSheet) return;
        if (_sheet.Visibility == Visibility.Visible)
        {
            ShowFromSheet(_list.Index);
            return;
        }
        if (_sheet.Items.Count == 0)
            for (int i = 0; i < _list.Items.Count; i++) _sheet.Items.Add(SheetItem(i));
        _handler?.Dispose();                                       // a handler window would cover the grid
        _handler = null;
        _body.Visibility = Visibility.Collapsed;
        _sheet.Visibility = Visibility.Visible;
        _sheet.SelectedIndex = _list.Index;
        _sheet.UpdateLayout();
        (_sheet.ContainerFromIndex(_list.Index) as Control)?.Focus(FocusState.Programmatic);
    }

    private void ShowFromSheet(int index)
    {
        _sheet.Visibility = Visibility.Collapsed;
        _body.Visibility = Visibility.Visible;
        _root.Focus(FocusState.Programmatic);
        if (_list.Select(index)) _ = ShowCurrentAsync();
        else _window.DispatcherQueue.TryEnqueue(PlaceHandler);
    }

    private StackPanel SheetItem(int index)
    {
        var path = _list.Items[index];
        var picture = new Image { Width = 128, Height = 128, Stretch = Stretch.Uniform };
        var panel = new StackPanel { Width = 148, Spacing = 4, Padding = new Thickness(4), Tag = index };
        panel.Children.Add(picture);
        panel.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(path),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
        });
        _ = Thumbnail(path, picture);
        return panel;
    }

    private static async Task Thumbnail(string path, Image target)
    {
        try
        {
            IStorageItemProperties item = Directory.Exists(path)
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await item.GetThumbnailAsync(ThumbnailMode.SingleItem, 256);
            if (thumbnail is null) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumbnail);
            target.Source = bitmap;
        }
        catch (Exception e)
        {
            Log.Write($"thumbnail: {e.GetType().Name}");
        }
    }

    // ------------------------------------------------------------ toolbar

    private void FillOpenWith(MenuFlyout menu)
    {
        menu.Items.Clear();
        var path = _list.Current;
        void Add(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) =>
            {
                action();
                Close();
            };
            menu.Items.Add(item);
        }
        foreach (var handler in ShellFiles.Handlers(path)) Add(handler.Name, handler.Invoke);
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        Add("Choose another app…", () => ShellFiles.ChooseApp(_returnTo, path));
    }

    private void Share()
    {
        var path = _list.Current;
        var manager = DataTransferManagerInterop.GetForWindow(_hwnd);
        TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? handler = null;
        handler = async (sender, e) =>
        {
            sender.DataRequested -= handler;
            var deferral = e.Request.GetDeferral();
            try
            {
                e.Request.Data.Properties.Title = Path.GetFileName(path);
                e.Request.Data.SetStorageItems([await StorageFile.GetFileFromPathAsync(path)]);
            }
            catch (Exception ex)
            {
                e.Request.FailWithDisplayText(ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        };
        manager.DataRequested += handler;
        DataTransferManagerInterop.ShowShareUIForWindow(_hwnd);
    }

    private void Markup()
    {
        if (_appPath is null) return;
        StartOpenPreview();
        Close();
    }

    private void StartOpenPreview()
    {
        var start = new ProcessStartInfo(_appPath!);
        start.ArgumentList.Add(_list.Current);
        ShellFiles.Start(start);
    }

    // ------------------------------------------------------------ test aid

    public nint Handle => _hwnd;

    public string Describe()
    {
        var size = _window.AppWindow.Size;
        return $"title={_title.Text} kind={_kind} subtitle=\"{_subtitle.Text}\" view={_content?.GetType().Name} " +
            $"item={_list.Index + 1}/{_list.Items.Count} window={size.Width}x{size.Height} " +
            $"open=\"{(_openWith.Content as TextBlock)?.Text}\" markup={_markup.Visibility} sheet={_sheet.Visibility} " +
            $"full={_fullScreen} " +
            $"handler={_handler is not null}";
    }
}

/// <summary>The preview handler's area; the window itself is created by PreviewWindow once it has a size.</summary>
internal sealed class HandlerContent(Guid handlerClass) : ContentView
{
    private readonly Grid _area = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.White) };

    public Guid HandlerClass => handlerClass;
    public override FrameworkElement Element => _area;
    public override Task<SizeD?> LoadAsync() => Task.FromResult<SizeD?>(null);
}

internal static partial class Monitors
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Native.POINT point, uint flags);

    [System.Runtime.InteropServices.DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    /// <summary>Pixels per DIP of the monitor at a screen point.</summary>
    public static double ScaleAt(int x, int y)
    {
        var monitor = MonitorFromPoint(new Native.POINT { X = x, Y = y }, 2 /* nearest */);
        return GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
    }
}
