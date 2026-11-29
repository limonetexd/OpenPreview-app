using System.Collections.ObjectModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using Windows.System;
using Windows.UI.Core;

namespace OpenPreview.Views;

/// <summary>
/// Contact sheet: every page as a grid of thumbnails. Starts at 120, zooms by ×1.3 (zoomContactSheetIn/Out); Return or a
/// double click opens the page.
/// </summary>
internal sealed class ContactSheet : UserControl
{
    private const string SizeKey = "PVContactSheetThumbnailSize";

    private readonly DocumentWindow _window;
    private readonly GridView _grid = new() { SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(12) };
    private readonly ObservableCollection<ThumbItem> _items = [];
    private double _size = 120;

    public ContactSheet(DocumentWindow window)
    {
        _window = window;
        if (window.Prefs.Store.Get(SizeKey) is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out double stored)) _size = stored;
        _grid.ItemTemplate = Thumbnails.Template;
        _grid.ItemsSource = _items;
        Thumbnails.RenderOnDemand(_grid, () => XamlRoot?.RasterizationScale ?? 1);
        _grid.DoubleTapped += (_, _) => Open();
        _grid.PreviewKeyDown += OnKey;
        // A UserControl paints no background of its own; the document must not show through.
        Content = new Grid { Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"], Children = { _grid } };
    }

    public void Reload()
    {
        var style = new Style(typeof(GridViewItem));
        style.Setters.Add(new Setter(WidthProperty, _size + 16));
        style.Setters.Add(new Setter(HeightProperty, _size * 1.45 + 36));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(4)));
        _grid.ItemContainerStyle = style;
        _items.Clear();
        var items = Thumbnails.Build(_window.Group, _window.Prefs, _size);
        foreach (var item in items.Where(i => i.Page >= 0))
        {
            // Every cell has the same size: tall pages get narrower instead of taller.
            if (item.Height > _size * 1.45)
            {
                item.Width = Math.Round(item.Width * _size * 1.45 / item.Height);
                item.Height = Math.Round(_size * 1.45);
            }
            _items.Add(item);
        }
        _grid.SelectedItem = _items.FirstOrDefault(i => i.MemberIndex == _window.Group.CurrentIndex && i.Page == _window.CurrentPage);
        _grid.Focus(FocusState.Programmatic);
    }

    public void Zoom(double factor)
    {
        _size = Math.Clamp(Math.Round(_size * factor), 60, 480);
        _window.Prefs.Store.Set(SizeKey, System.Text.Json.Nodes.JsonValue.Create(_size));
        Reload();
    }

    internal string Describe() => $"contact sheet size {_size}: {_items.Count} pages, {_items.Count(i => i.Image is not null)} drawn";

    private void Open()
    {
        if (_grid.SelectedItem is ThumbItem item) _window.OpenFromContactSheet(item.MemberIndex, item.Page);
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Enter) Open();
        else if (!ctrl && e.Key is VirtualKey.Add or (VirtualKey)187) Zoom(1.3);
        else if (!ctrl && e.Key is VirtualKey.Subtract or (VirtualKey)189) Zoom(1 / 1.3);
        else if (e.Key == VirtualKey.Escape) _window.CloseContactSheet();
        else return;
        e.Handled = true;
    }
}
