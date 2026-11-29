using System.Collections.ObjectModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using OpenPreview.Pdf;
using PreviewCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace OpenPreview.Views;

/// <summary>
/// Sidebar (Sidebar.swift, Preview's PVSidebarView): thumbnails (with delete, drag to reorder, dropping files, copy and
/// paste), table of contents, highlights and notes, bookmarks and search results.
/// </summary>
internal sealed class Sidebar : UserControl
{
    private const string PagesProperty = "openpreview.pages";

    private readonly DocumentWindow _window;
    private readonly TextBlock _header = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(12, 6, 8, 2), Opacity = 0.7 };
    private readonly Grid _body = new();
    private readonly ListView _thumbs = new() { SelectionMode = ListViewSelectionMode.Extended, CanDragItems = true, AllowDrop = true };
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
    private readonly TreeView _outline = new() { SelectionMode = TreeViewSelectionMode.Single, CanDragItems = false, AllowDrop = false };
    private readonly ObservableCollection<ThumbItem> _items = [];
    private readonly Dictionary<TreeViewNode, PdfOutlineItem> _nodes = [];
    private List<SidebarRow> _rows = [];
    private SidebarMode _mode = SidebarMode.Thumbnails;
    private double _thumbWidth = 130;
    private bool _syncing;

    public Sidebar(DocumentWindow window)
    {
        _window = window;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_body, 1);
        grid.Children.Add(_header);
        grid.Children.Add(_body);
        _body.Children.Add(_thumbs);
        _body.Children.Add(_outline);
        _body.Children.Add(_list);
        Content = grid;

        _thumbs.ItemTemplate = Thumbnails.Template;
        _thumbs.ItemsSource = _items;
        _thumbs.ItemContainerStyle = new Style(typeof(ListViewItem))
        {
            Setters =
            {
                new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(PaddingProperty, new Thickness(4, 0, 4, 0)),
            },
        };
        Thumbnails.RenderOnDemand(_thumbs, () => XamlRoot?.RasterizationScale ?? 1);
        _thumbs.SelectionChanged += OnThumbSelected;
        _thumbs.PreviewKeyDown += OnThumbKey;
        _thumbs.RightTapped += OnThumbContext;
        _thumbs.DragItemsStarting += OnDragStarting;
        _thumbs.DragOver += OnDragOver;
        _thumbs.Drop += OnDrop;

        _list.ItemClick += (_, e) => { if ((e.ClickedItem as FrameworkElement)?.Tag is SidebarRow row) _window.ShowSidebarRow(row, _mode); };
        _list.PreviewKeyDown += OnListKey;
        _list.RightTapped += OnListContext;

        _outline.FontSize = 12;
        _outline.ItemInvoked += (_, e) =>
        {
            if (e.InvokedItem is TreeViewNode node && _nodes.TryGetValue(node, out var item) && item.Page >= 0)
                _window.ShowOutlineItem(item);
        };

        SizeChanged += (_, e) =>
        {
            // Preview sizes thumbnails to the sidebar: (width - 28) * 0.86.
            double width = Math.Round(Math.Max(40, (e.NewSize.Width - 28) * 0.86));
            if (Math.Abs(width - _thumbWidth) < 4) return;
            _thumbWidth = width;
            if (_mode == SidebarMode.Thumbnails) Reload();
        };
        Reload();
    }

    public SidebarMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            Reload();
        }
    }

    private GroupMember? Current => _window.Group.Current;

    /// <summary>Rebuilds what the current mode shows.</summary>
    public void Reload()
    {
        _thumbs.Visibility = _mode == SidebarMode.Thumbnails ? Visibility.Visible : Visibility.Collapsed;
        _outline.Visibility = _mode == SidebarMode.Outline ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = _mode is SidebarMode.Annotations or SidebarMode.Bookmarks or SidebarMode.Search ? Visibility.Visible : Visibility.Collapsed;
        _header.Text = _mode switch
        {
            SidebarMode.Annotations => "Highlights and Notes",
            SidebarMode.Bookmarks => "Bookmarks",
            _ => "",
        };
        var pdf = Current?.Pdf is { IsLocked: false } p ? p : null;
        switch (_mode)
        {
            case SidebarMode.Thumbnails:
                BuildThumbnails();
                break;
            case SidebarMode.Outline:
                BuildOutline(pdf);
                break;
            case SidebarMode.Annotations:
                ShowRows(pdf is null ? [] : SidebarRows.Annotations(pdf));
                break;
            case SidebarMode.Bookmarks:
                ShowRows(pdf is null ? [] : SidebarRows.Bookmarks(pdf, _window.Bookmarks));
                break;
            case SidebarMode.Search:
                var (query, hits) = _window.SearchState;
                ShowRows(pdf is null ? [] : SidebarRows.Search(pdf, hits, query));
                _header.Text = query.Length > 0 && hits.Count == 0 ? "No Results Found" : "";
                break;
        }
        _header.Visibility = _header.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SelectPage(_window.CurrentPage);
    }

    private void BuildThumbnails()
    {
        var items = Thumbnails.Build(_window.Group, _window.Prefs, _thumbWidth);
        // Keep the pictures of pages that are still there, so a reload doesn't flash.
        var old = new Dictionary<(GroupMember, int), ThumbItem>();
        foreach (var o in _items)
            old[(o.Member, o.Page)] = o;
        _syncing = true;
        _items.Clear();
        foreach (var item in items)
        {
            if (old.TryGetValue((item.Member, item.Page), out var previous) && previous.Width == item.Width && previous.Image is not null)
                item.Image = previous.Image;
            _items.Add(item);
        }
        _syncing = false;
        // Entries already on screen don't raise ContainerContentChanging again.
        double scale = XamlRoot?.RasterizationScale ?? 1;
        foreach (var item in _items)
            if (_thumbs.ContainerFromItem(item) is not null) Thumbnails.Update(item, scale);
    }

    /// <summary>Redraws pictures that are out of date after an edit.</summary>
    public void RefreshPictures()
    {
        double scale = XamlRoot?.RasterizationScale ?? 1;
        foreach (var item in _items)
            if (_thumbs.ContainerFromItem(item) is not null) Thumbnails.Update(item, scale);
    }

    /// <summary>Follows the page shown by the window.</summary>
    public void SelectPage(int page)
    {
        if (_mode == SidebarMode.Outline)
        {
            // Preview keeps the row of the section containing the current page selected.
            var best = _nodes.Where(n => n.Value.Page >= 0 && n.Value.Page <= page).Select(n => (n.Key, n.Value.Page))
                .OrderBy(n => n.Page).LastOrDefault().Key;
            if (best is not null && _outline.SelectedNode != best) _outline.SelectedNode = best;
            return;
        }
        if (_mode != SidebarMode.Thumbnails || _thumbs.SelectedItems.Count > 1) return;
        var item = _items.FirstOrDefault(i => i.MemberIndex == _window.Group.CurrentIndex && i.Page == page);
        if (item is null || _thumbs.SelectedItem == item) return;
        _syncing = true;
        _thumbs.SelectedItem = item;
        _thumbs.ScrollIntoView(item);
        _syncing = false;
    }

    /// <summary>Selected pages of the current document.</summary>
    public IReadOnlyList<int> SelectedPages => _mode != SidebarMode.Thumbnails
        ? []
        : _thumbs.SelectedItems.OfType<ThumbItem>().Where(i => i.MemberIndex == _window.Group.CurrentIndex && i.Page >= 0)
            .Select(i => i.Page).Order().ToList();

    /// <summary>Test aid: selects a thumbnail row as a click would.</summary>
    internal void ClickRow(int index)
    {
        if (_mode == SidebarMode.Thumbnails)
        {
            if (index >= 0 && index < _items.Count) _thumbs.SelectedItem = _items[index];
        }
        else if (index >= 0 && index < _rows.Count) _window.ShowSidebarRow(_rows[index], _mode);
    }

    internal string Describe() => _mode switch
    {
        SidebarMode.Thumbnails => $"thumbnails {string.Join(" ", _items.Select(i => i.Page < 0 ? $"[{i.Header}]" : i.Label + (i.Image is null ? "?" : "")))}",
        SidebarMode.Outline => $"outline {string.Join(" | ", _nodes.Values.Select(i => $"{i.Title}→{i.Page + 1}"))}",
        _ => $"{_mode} {string.Join(" | ", _rows.Select(r => $"{r.Title} {r.Right} {r.Body} {r.Note}".Trim()))}",
    };

    // MARK: Thumbnails

    private void OnThumbSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _thumbs.SelectedItems.Count != 1 || _thumbs.SelectedItem is not ThumbItem item) return;
        if (item.Page < 0) _window.ShowPage(item.MemberIndex, 0);
        else _window.ShowPage(item.MemberIndex, item.Page);
    }

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnThumbKey(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = Down(VirtualKey.Control);
        if (e.Key is VirtualKey.Delete or VirtualKey.Back) _window.DeletePages(SelectedPages);
        else if (ctrl && e.Key == VirtualKey.C) _ = _window.CopyPagesAsync(SelectedPages);
        else if (ctrl && e.Key == VirtualKey.V) _ = _window.PastePagesAsync(SelectedPages.Count > 0 ? SelectedPages[^1] + 1 : null);
        else return;
        e.Handled = true;
    }

    private void OnThumbContext(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not ThumbItem item || item.Page < 0) return;
        if (!_thumbs.SelectedItems.Contains(item))
        {
            _thumbs.SelectedItem = item;
        }
        var menu = new MenuFlyout();
        var delete = new MenuFlyoutItem { Text = "Delete", IsEnabled = _window.CanDeletePages(SelectedPages) };
        delete.Click += (_, _) => _window.DeletePages(SelectedPages);
        menu.Items.Add(delete);
        if (item.Member.IsPdf)
        {
            var copy = new MenuFlyoutItem { Text = "Copy" };
            copy.Click += (_, _) => _ = _window.CopyPagesAsync(SelectedPages);
            menu.Items.Add(copy);
        }
        menu.ShowAt(_thumbs, e.GetPosition(_thumbs));
        e.Handled = true;
    }

    private void OnDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        var pages = e.Items.OfType<ThumbItem>().Where(i => i.MemberIndex == _window.Group.CurrentIndex && i.Page >= 0)
            .Select(i => i.Page).Order().ToArray();
        if (pages.Length == 0)
        {
            e.Cancel = true;
            return;
        }
        e.Data.Properties[PagesProperty] = pages;
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnDragOver(object sender, DragEventArgs e) => e.AcceptedOperation =
        e.DataView.Properties.ContainsKey(PagesProperty) ? DataPackageOperation.Move
        : Current?.Pdf is { IsLocked: false } && e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy
        : DataPackageOperation.None;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        int before = PageAt(e.GetPosition(_thumbs));
        if (e.DataView.Properties.TryGetValue(PagesProperty, out var value) && value is int[] pages)
        {
            _window.MovePages(pages, before);
            return;
        }
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var files = await e.DataView.GetStorageItemsAsync();
            _window.InsertFiles(before, files.Select(f => f.Path).Where(p => p.Length > 0).ToList());
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>The page the drop goes before (the page count at the end).</summary>
    private int PageAt(Point at)
    {
        foreach (var item in _items)
        {
            if (item.MemberIndex != _window.Group.CurrentIndex || item.Page < 0) continue;
            if (_thumbs.ContainerFromItem(item) is not FrameworkElement container) continue;
            double top = container.TransformToVisual(_thumbs).TransformPoint(new Point()).Y;
            if (at.Y < top + container.ActualHeight / 2) return item.Page;
        }
        return Current?.PageCount ?? 0;
    }

    // MARK: Outline

    private void BuildOutline(PdfDocumentModel? pdf)
    {
        _nodes.Clear();
        _outline.RootNodes.Clear();
        if (pdf is null) return;
        var parents = new Stack<(int Level, TreeViewNode Node)>();
        foreach (var item in pdf.Pdf.Outline)
        {
            var title = string.Join(' ', item.Title.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            var node = new TreeViewNode { Content = title, IsExpanded = item.IsOpen };
            while (parents.Count > 0 && parents.Peek().Level >= item.Level) parents.Pop();
            if (parents.Count == 0) _outline.RootNodes.Add(node);
            else parents.Peek().Node.Children.Add(node);
            parents.Push((item.Level, node));
            _nodes[node] = item;
        }
    }

    // MARK: Lists

    private void ShowRows(IReadOnlyList<SidebarRow> rows)
    {
        _rows = [.. rows];
        _list.Items.Clear();
        foreach (var row in _rows) _list.Items.Add(RowView(row));
    }

    private static FrameworkElement RowView(SidebarRow row)
    {
        var panel = new StackPanel { Spacing = 2, Padding = new Thickness(0, 5, 0, 5), Tag = row };
        if (row.Title.Length > 0 || row.Right.Length > 0)
        {
            var top = new Grid { ColumnSpacing = 6 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock { Text = row.Title, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var right = new TextBlock { Text = row.Right, FontSize = 10, Opacity = 0.65 };
            Grid.SetColumn(right, 1);
            top.Children.Add(right);
            panel.Children.Add(top);
        }
        var content = new StackPanel { Spacing = 1 };
        if (row.Body.Length > 0) content.Children.Add(Text(row.Body, row.Bold, 1));
        if (row.Note.Length > 0) content.Children.Add(Text(row.Note, [], 0.65));
        if (row.Color is { } c)
        {
            var bar = new Border
            {
                Width = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 0, 5, 0),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))),
            };
            var withBar = new Grid();
            withBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            withBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(content, 1);
            withBar.Children.Add(bar);
            withBar.Children.Add(content);
            panel.Children.Add(withBar);
        }
        else panel.Children.Add(content);
        return panel;
    }

    /// <summary>Up to three lines, with the given ranges in bold.</summary>
    private static TextBlock Text(string text, IReadOnlyList<(int Start, int Length)> bold, double opacity)
    {
        var block = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = opacity };
        int at = 0;
        foreach (var (start, length) in bold)
        {
            if (start < at || start + length > text.Length) continue;
            if (start > at) block.Inlines.Add(new Run { Text = text[at..start] });
            block.Inlines.Add(new Run { Text = text.Substring(start, length), FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            at = start + length;
        }
        if (at < text.Length) block.Inlines.Add(new Run { Text = text[at..] });
        return block;
    }

    private void OnListKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Delete or VirtualKey.Back)) return;
        DeleteRow((_list.SelectedItem as FrameworkElement)?.Tag as SidebarRow);
        e.Handled = true;
    }

    private void OnListContext(object sender, RightTappedRoutedEventArgs e)
    {
        if (_mode == SidebarMode.Search) return;
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element is not ListViewItem) element = VisualTreeHelper.GetParent(element);
        if ((element as ListViewItem)?.Content is not FrameworkElement { Tag: SidebarRow row } view) return;
        _list.SelectedItem = view;
        var menu = new MenuFlyout();
        var delete = new MenuFlyoutItem { Text = "Delete" };
        delete.Click += (_, _) => DeleteRow(row);
        menu.Items.Add(delete);
        menu.ShowAt(_list, e.GetPosition(_list));
        e.Handled = true;
    }

    private void DeleteRow(SidebarRow? row)
    {
        if (row is null) return;
        if (_mode == SidebarMode.Annotations) _window.DeleteAnnotation(row.Page, row.AnnotationId);
        else if (_mode == SidebarMode.Bookmarks) _window.RemoveBookmark(row.Page);
    }
}
