using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenPreview.Editing.Peek;
using OpenPreview.Imaging;
using OpenPreview.Pdf;
using PreviewCore;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace OpenPreview.Peek;

/// <summary>What the preview window shows for one item.</summary>
internal abstract class ContentView : IDisposable
{
    public abstract FrameworkElement Element { get; }
    public virtual bool CanZoom => false;
    public virtual bool CanRotate => false;
    public virtual bool MultiPage => false;
    public virtual bool Media => false;
    public string Subtitle { get; private set; } = "";
    public event Action? SubtitleChanged;

    protected void SetSubtitle(string text)
    {
        if (text == Subtitle) return;
        Subtitle = text;
        SubtitleChanged?.Invoke();
    }

    /// <summary>Loads the file.</summary>
    /// <returns>The natural size of the content in DIPs, when it has one.</returns>
    public abstract Task<SizeD?> LoadAsync();

    public virtual void Zoom(PreviewCommand command) { }
    public virtual void Rotate(bool clockwise) { }
    public virtual void GoToPage(PreviewCommand command) { }
    public virtual void PlayPause() { }
    public virtual void Dispose() { }

    protected static WriteableBitmap Bitmap(int width, int height, byte[] bgra)
    {
        var bitmap = new WriteableBitmap(width, height);
        bgra.CopyTo(bitmap.PixelBuffer);
        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>Zoom factor of a zoom command; null means "fit".</summary>
    protected static double? NextZoom(PreviewCommand command, double current) => command switch
    {
        PreviewCommand.ZoomIn => ZoomSteps.ZoomIn(current),
        PreviewCommand.ZoomOut => ZoomSteps.ZoomOut(current),
        PreviewCommand.ActualSize => 1,
        _ => null,
    };

    protected static ScrollViewer Scroller(UIElement content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Auto,
        ZoomMode = ZoomMode.Disabled,
        IsTabStop = false,
    };
}

/// <summary>Images through the app's WIC codec; animated GIFs play, other multi-frame files page.</summary>
internal sealed class ImageContent : ContentView
{
    private const int MaxSide = 4096;                             // larger pictures are reduced for the screen
    private readonly string _path;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly ScrollViewer _scroller;
    private readonly DispatcherTimer _timer = new();
    private List<(RGBABuffer Screen, SizeD Size, double Delay)> _frames = [];
    private bool _animated, _disposed;
    private double? _zoom;
    private int _frame;

    public ImageContent(string path)
    {
        _path = path;
        _image.HorizontalAlignment = HorizontalAlignment.Center;
        _image.VerticalAlignment = VerticalAlignment.Center;
        _scroller = Scroller(_image);
        _scroller.SizeChanged += (_, _) => Layout();
        _timer.Tick += (_, _) => Show((_frame + 1) % _frames.Count);
    }

    public override FrameworkElement Element => _scroller;
    public override bool CanZoom => true;
    public override bool CanRotate => true;
    public override bool MultiPage => !_animated && _frames.Count > 1;

    public override async Task<SizeD?> LoadAsync()
    {
        var (frames, animated) = await Task.Run(() =>
        {
            var decoded = WicImageCodec.Shared.Decode(File.ReadAllBytes(_path));
            var list = new List<(RGBABuffer, SizeD, double)>();
            bool moving = false;
            foreach (var frame in decoded.Frames)
            {
                var gif = frame.Properties.Nested("{GIF}");
                double delay = gif is not null && gif.TryGetValue("DelayTime", out var d) ? Convert.ToDouble(d) : 0;
                moving |= delay > 0;
                list.Add((ForScreen(frame.Image), frame.Image.Size, delay));
            }
            return (list, moving && decoded.Frames.Count > 1);
        });
        if (_disposed) return null;                               // closed while decoding: start no animation timer
        _frames = frames;
        _animated = animated;
        Show(0);
        return _frames[0].Size;
    }

    /// <summary>Halves large pictures (box filter), then converts to premultiplied BGRA in place.</summary>
    private static RGBABuffer ForScreen(RGBABuffer image)
    {
        while (Math.Max(image.Width, image.Height) > MaxSide && image.Width > 1 && image.Height > 1)
        {
            var half = new RGBABuffer(image.Width / 2, image.Height / 2);
            for (int y = 0; y < half.Height; y++)
                for (int x = 0; x < half.Width; x++)
                {
                    int a = image.Offset(2 * x, 2 * y), b = image.Offset(2 * x, 2 * y + 1), o = half.Offset(x, y);
                    for (int c = 0; c < 4; c++)
                        half.Pixels[o + c] = (byte)((image.Pixels[a + c] + image.Pixels[a + 4 + c] + image.Pixels[b + c] +
                            image.Pixels[b + 4 + c] + 2) / 4);
                }
            image = half;
        }
        return image;
    }

    private static byte[] Premultiplied(RGBABuffer image)
    {
        var source = image.Pixels;
        var bgra = new byte[source.Length];
        for (int i = 0; i < source.Length; i += 4)
        {
            int a = source[i + 3];
            bgra[i] = (byte)(source[i + 2] * a / 255);
            bgra[i + 1] = (byte)(source[i + 1] * a / 255);
            bgra[i + 2] = (byte)(source[i] * a / 255);
            bgra[i + 3] = (byte)a;
        }
        return bgra;
    }

    private void Show(int index)
    {
        _frame = index;
        var (screen, size, delay) = _frames[index];
        _image.Source = Bitmap(screen.Width, screen.Height, Premultiplied(screen));
        var text = $"{size.Width:0} × {size.Height:0}";
        SetSubtitle(MultiPage ? $"{index + 1} of {_frames.Count} · {text}" : text);
        Layout();
        if (_animated)
        {
            _timer.Interval = TimeSpan.FromSeconds(Math.Max(0.02, delay));
            _timer.Start();
        }
    }

    private double FitScale
    {
        get
        {
            var size = _frames[_frame].Size;
            double w = _scroller.ActualWidth, h = _scroller.ActualHeight;
            return w <= 0 || h <= 0 ? 1 : Math.Min(1, Math.Min(w / size.Width, h / size.Height));
        }
    }

    private void Layout()
    {
        if (_frames.Count == 0) return;
        var size = _frames[_frame].Size;
        double scale = _zoom ?? FitScale;
        _image.Width = Math.Max(1, Math.Floor(size.Width * scale));
        _image.Height = Math.Max(1, Math.Floor(size.Height * scale));
    }

    public override void Zoom(PreviewCommand command)
    {
        _zoom = NextZoom(command, _zoom ?? FitScale);
        Layout();
    }

    /// <summary>Turns the view only; the file is not changed (inferred).</summary>
    public override void Rotate(bool clockwise)
    {
        _frames = _frames.Select(f => (ImageOps.Rotate(f.Screen, clockwise).Image,
            new SizeD(f.Size.Height, f.Size.Width), f.Delay)).ToList();
        if (_frames.Count > 0) Show(_frame);
    }

    public override void GoToPage(PreviewCommand command)
    {
        int next = command switch
        {
            PreviewCommand.PreviousPage => _frame - 1,
            PreviewCommand.NextPage => _frame + 1,
            PreviewCommand.FirstPage => 0,
            PreviewCommand.LastPage => _frames.Count - 1,
            _ => _frame,
        };
        if (next >= 0 && next < _frames.Count && next != _frame) Show(next);
    }

    public override void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}

/// <summary>PDF pages in a continuous column, rendered by MuPDF as they scroll into view.</summary>
internal sealed class PdfContent : ContentView
{
    private const double DipsPerPoint = 96.0 / 72, Gap = 8;
    private readonly string _path;
    private readonly StackPanel _pages = new() { Spacing = Gap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ScrollViewer _scroller;
    private readonly List<(SizeD Size, Image Image)> _items = [];
    private readonly Dictionary<int, int> _rendered = [];         // page → pixel width
    private PdfDocument? _document;
    private double? _zoom;
    private bool _rendering, _disposed;

    public PdfContent(string path)
    {
        _path = path;
        _scroller = Scroller(_pages);
        _scroller.SizeChanged += (_, _) => Layout();
        _scroller.ViewChanged += (_, _) => Update();
    }

    public override FrameworkElement Element => _scroller;
    public override bool CanZoom => true;
    public override bool MultiPage => _items.Count > 1;

    public override async Task<SizeD?> LoadAsync()
    {
        var (document, sizes) = await Task.Run(() =>
        {
            var doc = PdfDocument.Open(_path);
            var list = new List<SizeD>();
            if (!doc.IsLocked)
                for (int i = 0, count = doc.PageCount; i < count; i++) list.Add(doc.GetPageInfo(i).DisplaySize);
            return (doc, list);
        });
        if (_disposed)
        {
            document.Dispose();
            return null;
        }
        _document = document;
        if (document.IsLocked)
            throw new PdfException("This document is password protected. Press Return to open it.");
        foreach (var size in sizes)
        {
            var image = new Image { Stretch = Stretch.Fill };
            _items.Add((size, image));
            _pages.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Child = image });
        }
        if (_items.Count == 0) return null;
        Layout();
        return new SizeD(sizes[0].Width * DipsPerPoint, sizes[0].Height * DipsPerPoint);
    }

    /// <summary>Fit means the widest page fills the width (inferred).</summary>
    private double Scale
    {
        get
        {
            if (_zoom is { } z) return z * DipsPerPoint;
            double widest = _items.Max(p => p.Size.Width), view = _scroller.ActualWidth;
            return view > 0 && widest > 0 ? view / widest : DipsPerPoint;
        }
    }

    private void Layout()
    {
        if (_items.Count == 0) return;
        double scale = Scale;
        foreach (var (size, image) in _items)
        {
            image.Width = Math.Max(1, Math.Floor(size.Width * scale));
            image.Height = Math.Max(1, Math.Floor(size.Height * scale));
        }
        Update();
    }

    private double Top(int page)
    {
        double scale = Scale, y = 0;
        for (int i = 0; i < page; i++) y += Math.Floor(_items[i].Size.Height * scale) + Gap;
        return y;
    }

    private int CurrentPage
    {
        get
        {
            double middle = _scroller.VerticalOffset + Math.Min(_scroller.ViewportHeight, 200) / 2, scale = Scale, y = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                y += Math.Floor(_items[i].Size.Height * scale) + Gap;
                if (y > middle) return i;
            }
            return Math.Max(0, _items.Count - 1);
        }
    }

    private async void Update()
    {
        if (_items.Count == 0 || _disposed) return;
        SetSubtitle($"Page {CurrentPage + 1} of {_items.Count}");
        if (_rendering) return;
        _rendering = true;
        try
        {
            while (NextToRender() is { } next && !_disposed)
            {
                var (page, width, height, pixelsPerPoint) = next;
                var bgra = await _document!.RenderTileAsync(page, pixelsPerPoint, 0, 0, width, height,
                    new PdfRenderOptions { BlackRedactions = false });
                if (_disposed) break;
                _items[page].Image.Source = Bitmap(width, height, bgra);
                _rendered[page] = width;
            }
        }
        catch (Exception e) when (e is PdfException or ObjectDisposedException or ArgumentException)
        {
            Log.Write($"pdf render: {e.Message}");
        }
        finally
        {
            _rendering = false;
        }
    }

    /// <summary>The first visible page (or neighbour) whose bitmap is missing or has the wrong resolution.</summary>
    private (int Page, int Width, int Height, double PixelsPerPoint)? NextToRender()
    {
        double dpi = _scroller.XamlRoot?.RasterizationScale ?? 1, scale = Scale;
        double from = _scroller.VerticalOffset, to = from + Math.Max(_scroller.ViewportHeight, 600), y = 0;
        int first = -1, last = -1;
        for (int i = 0; i < _items.Count; i++)
        {
            double h = Math.Floor(_items[i].Size.Height * scale);
            if (y + h >= from && y <= to)
            {
                if (first < 0) first = i;
                last = i;
            }
            y += h + Gap;
        }
        if (first < 0) return null;

        foreach (var far in _rendered.Keys.Where(p => p < first - 4 || p > last + 4).ToList())
        {
            _items[far].Image.Source = null;
            _rendered.Remove(far);
        }
        foreach (var page in Enumerable.Range(first, last - first + 1).Append(last + 1).Append(first - 1))
        {
            if (page < 0 || page >= _items.Count) continue;
            var size = _items[page].Size;
            double pixelsPerPoint = Math.Min(scale * dpi, 4096 / Math.Max(size.Width, size.Height));
            int width = Math.Max(1, (int)(size.Width * pixelsPerPoint));
            int height = Math.Max(1, (int)(size.Height * pixelsPerPoint));
            if (!_rendered.TryGetValue(page, out var have) || have != width) return (page, width, height, pixelsPerPoint);
        }
        return null;
    }

    public override void Zoom(PreviewCommand command)
    {
        if (_items.Count == 0) return;
        _zoom = NextZoom(command, Scale / DipsPerPoint);
        Layout();
    }

    public override void GoToPage(PreviewCommand command)
    {
        if (_items.Count == 0) return;
        int current = CurrentPage;
        int next = command switch
        {
            PreviewCommand.PreviousPage => current - 1,
            PreviewCommand.NextPage => current + 1,
            PreviewCommand.FirstPage => 0,
            PreviewCommand.LastPage => _items.Count - 1,
            _ => current,
        };
        _scroller.ChangeView(null, Top(Math.Clamp(next, 0, _items.Count - 1)), null, disableAnimation: true);
    }

    public override void Dispose()
    {
        _disposed = true;
        _document?.Dispose();                                     // a tile in progress holds its own reference
    }
}

/// <summary>Plain text, read only. Only the first part of long files is shown.</summary>
internal sealed class TextContent : ContentView
{
    private const int MaxBytes = 256 * 1024;
    private readonly string _path;
    private readonly TextBox _box = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 13,
        BorderThickness = new Thickness(0),
        IsSpellCheckEnabled = false,
    };

    public TextContent(string path)
    {
        _path = path;
        ScrollViewer.SetVerticalScrollBarVisibility(_box, ScrollBarVisibility.Auto);
    }

    public override FrameworkElement Element => _box;
    public override bool CanZoom => true;

    public override async Task<SizeD?> LoadAsync()
    {
        var (text, truncated) = await Task.Run(() =>
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TextPreview.Read(stream, MaxBytes);
        });
        _box.Text = text;
        if (truncated) SetSubtitle("Showing the first 256 KB");
        return null;
    }

    public override void Zoom(PreviewCommand command) =>
        _box.FontSize = 13 * Math.Clamp(NextZoom(command, _box.FontSize / 13) ?? 1, 0.5, 6);
}

/// <summary>Video and audio with the system transport controls (play, time slider, volume).</summary>
internal sealed class MediaContent : ContentView
{
    private readonly string _path;
    private readonly bool _video;
    private readonly Grid _root = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly MediaPlayerElement _element = new() { AreTransportControlsEnabled = true, AutoPlay = true };
    private MediaPlayer? _player;
    private MediaSource? _source;
    private bool _disposed;

    public MediaContent(string path, bool video)
    {
        _path = path;
        _video = video;
        _element.TransportControls.IsCompact = !video;
        _root.RequestedTheme = ElementTheme.Dark;
        _root.Children.Add(_element);
    }

    public override FrameworkElement Element => _root;
    public override bool Media => true;

    public override async Task<SizeD?> LoadAsync()
    {
        var file = await StorageFile.GetFileFromPathAsync(_path);
        if (_disposed) return null;
        _source = MediaSource.CreateFromStorageFile(file);
        _player = new MediaPlayer { AutoPlay = true };
        var opened = new TaskCompletionSource<SizeD?>();
        _player.MediaOpened += (p, _) => opened.TrySetResult(p.PlaybackSession.NaturalVideoWidth > 0
            ? new SizeD(p.PlaybackSession.NaturalVideoWidth, p.PlaybackSession.NaturalVideoHeight) : null);
        _player.MediaFailed += (_, e) => opened.TrySetException(
            new PreviewException(PreviewErrorKind.Unreadable, "This media file can't be played: " + e.Error));
        _element.SetMediaPlayer(_player);
        _player.Source = _source;
        var done = await Task.WhenAny(opened.Task, Task.Delay(3000));
        var size = done == opened.Task ? await opened.Task : null;
        if (!_video) SetSubtitle(Path.GetExtension(_path).TrimStart('.').ToUpperInvariant() + " audio");
        else if (size is { } s) SetSubtitle($"{s.Width:0} × {s.Height:0}");
        return size;
    }

    public override void PlayPause()
    {
        if (_player is null) return;
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) _player.Pause();
        else _player.Play();
    }

    public override void Dispose()
    {
        _disposed = true;
        _player?.Pause();
        _element.SetMediaPlayer(null);
        _player?.Dispose();
        _source?.Dispose();
        _player = null;
    }
}

/// <summary>Icon, name and facts: folders, files nothing else can show, and errors.</summary>
internal sealed class InfoContent : ContentView
{
    private readonly string _path;
    private readonly string? _message;
    private readonly Image _icon = new() { Width = 128, Height = 128, Stretch = Stretch.Uniform };
    private readonly StackPanel _panel = new()
    {
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Padding = new Thickness(24),
    };

    public InfoContent(string path, string? message = null)
    {
        _path = path;
        _message = message;
        _panel.Children.Add(_icon);
    }

    public override FrameworkElement Element => _panel;

    private void Line(string text, double size = 13, double opacity = 0.75) => _panel.Children.Add(new TextBlock
    {
        Text = text,
        FontSize = size,
        Opacity = opacity,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        MaxWidth = 420,
    });

    public override async Task<SizeD?> LoadAsync()
    {
        Line(Path.GetFileName(_path) is { Length: > 0 } name ? name : _path, 18, 1);
        if (_message is not null) Line(_message);
        try
        {
            if (Directory.Exists(_path))
            {
                int count = await Task.Run(() => Directory.EnumerateFileSystemEntries(_path).Count());
                Line(count == 1 ? "1 item" : $"{count} items");
                Line($"Modified {Directory.GetLastWriteTime(_path):g}");
                var folder = await StorageFolder.GetFolderFromPathAsync(_path);
                await Thumbnail(await folder.GetThumbnailAsync(ThumbnailMode.SingleItem, 256));
            }
            else
            {
                var file = await StorageFile.GetFileFromPathAsync(_path);
                var info = new FileInfo(_path);
                Line($"{file.DisplayType} · {Editing.ByteSize.Format(info.Length)}");
                Line($"Modified {info.LastWriteTime:g}");
                await Thumbnail(await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 256));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Log.Write($"info: {e.GetType().Name}");
        }
        return null;
    }

    private async Task Thumbnail(StorageItemThumbnail? thumbnail)
    {
        if (thumbnail is null) return;
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(thumbnail);
        _icon.Source = bitmap;
        thumbnail.Dispose();
    }
}
