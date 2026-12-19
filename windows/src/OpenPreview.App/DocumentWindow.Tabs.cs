using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenPreview.Editing;
using Windows.System;

namespace OpenPreview;

/// <summary>
/// Document tabs (asked 2026-12-19; inferred design, Preview's own tabs are AppKit's). A tab is one member of the window's
/// <see cref="DocumentGroup"/>, so the group's views, sidebar, autosave and close flow keep working per document. The
/// strip is a TabView in a row of its own under the menu bar (the title bar and its fitting stay as they were); it appears
/// with the second document. Select, close, reorder and "+" go through the group; dropping a tab outside the strip moves it
/// to a window of its own.
/// </summary>
public sealed partial class DocumentWindow
{
    private static readonly RecentList<DocumentWindow> s_recent = new();
    private bool _syncingTabs;
    private bool _closingTab;
    private TabInfo[] _shownTabs = [];
    private MenuBarItem? _windowMenu;
    private int _windowMenuFixedItems;

    /// <summary>The window that was in front last: where files from Explorer go.</summary>
    internal static DocumentWindow? LastUsed => s_recent.Latest;

    private void SetUpTabs()
    {
        s_recent.Touch(this);
        // The TabView brings its own Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+F4; the commands below have the same keys (and work from
        // the menus), so the control's are removed to keep one handler per key.
        DocTabs.KeyboardAccelerators.Clear();
        DocTabs.Loaded += (s, e) => DocTabs.KeyboardAccelerators.Clear();
        DocTabs.SelectionChanged += (s, e) => OnTabSelected();
        DocTabs.TabCloseRequested += (s, e) => { if (e.Tab.Tag is GroupMember member) _ = CloseTabAsync(member); };   // also the middle click
        DocTabs.AddTabButtonClick += (s, e) => _ = OpenWithPicker(asTabs: true);
        DocTabs.TabItemsChanged += (s, e) => OnTabsReordered();
        DocTabs.TabDroppedOutside += (s, e) =>
        {
            if (e.Tab.Tag is GroupMember member) DispatcherQueue.TryEnqueue(() => MoveTabToNewWindow(member));   // after the drag ends
        };
    }

    // MARK: Strip and group

    private void OnTabSelected()
    {
        // While a drag has taken an item out of the strip (fewer items than documents) the selection is not meant.
        if (_syncingTabs || DocTabs.TabItems.Count != _group.Members.Count || DocTabs.SelectedItem is not TabViewItem { Tag: GroupMember member }) return;
        int index = _group.IndexOf(member);
        if (index >= 0 && index != _group.CurrentIndex) SwitchTo(index);
    }

    /// <summary>A drag inside the strip moves the item out and in again; the order is taken over once all of them are back.</summary>
    private void OnTabsReordered()
    {
        if (_syncingTabs) return;
        var order = DocTabs.TabItems.OfType<TabViewItem>().Select(t => t.Tag).OfType<GroupMember>().ToList();
        if (!_group.Reorder(order)) return;
        _shownTabs = [.. TabStrip.Describe(_group)];
        _syncingTabs = true;
        DocTabs.SelectedIndex = _group.CurrentIndex;   // the drag may have left nothing selected
        _syncingTabs = false;
        RefreshCommands();
        QueueSidebarReload();
        RefreshWindowMenu();
    }

    /// <summary>Brings the strip, its selection and the Window menu's list in line with the group (after any change of it).</summary>
    private void RefreshTabs()
    {
        var members = _group.Members;
        DocTabs.Visibility = TabStrip.IsVisible(members.Count) ? Visibility.Visible : Visibility.Collapsed;
        var infos = TabStrip.Describe(_group);
        var items = DocTabs.TabItems;
        _syncingTabs = true;
        try
        {
            bool same = items.Count == members.Count;
            for (int i = 0; same && i < members.Count; i++) same = items[i] is TabViewItem tab && ReferenceEquals(tab.Tag, members[i]);
            if (!same)
            {
                items.Clear();
                for (int i = 0; i < members.Count; i++) items.Add(MakeTab(members[i], infos[i]));
            }
            else
            {
                for (int i = 0; i < infos.Count; i++)
                    if (i >= _shownTabs.Length || _shownTabs[i] != infos[i]) UpdateTab((TabViewItem)items[i], infos[i]);
            }
            _shownTabs = [.. infos];
            if (_group.CurrentIndex >= 0 && DocTabs.SelectedIndex != _group.CurrentIndex) DocTabs.SelectedIndex = _group.CurrentIndex;
        }
        finally
        {
            _syncingTabs = false;
        }
        RefreshWindowMenu();
    }

    private TabViewItem MakeTab(GroupMember member, TabInfo info)
    {
        var tab = new TabViewItem { Tag = member, IconSource = new FontIconSource { Glyph = member.IsPdf ? "\uE8A5" : "\uEB9F" } };
        var close = new MenuFlyoutItem { Text = "Close Tab" };
        close.Click += (s, e) => _ = CloseTabAsync(member);
        var move = new MenuFlyoutItem { Text = "Move Tab to New Window" };
        move.Click += (s, e) => MoveTabToNewWindow(member);
        tab.ContextFlyout = new MenuFlyout { Items = { close, move } };
        UpdateTab(tab, info);
        return tab;
    }

    /// <summary>The name, trimmed when it is long, and a dot while the document has unsaved changes (the title says "Edited").</summary>
    private static void UpdateTab(TabViewItem tab, TabInfo info)
    {
        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = info.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var dot = new Ellipse
        {
            Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Visibility = info.Edited ? Visibility.Visible : Visibility.Collapsed,
            Fill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
        };
        Grid.SetColumn(dot, 1);
        header.Children.Add(dot);
        tab.Header = header;
        ToolTipService.SetToolTip(tab, info.ToolTip);
        AutomationProperties.SetName(tab, info.FullTitle);
    }

    // MARK: Commands and the Window menu

    private void AddTabCommands()
    {
        Add(new() { Id = "newTab", Text = "New Tab…", Execute = () => _ = OpenWithPicker(asTabs: true), Keys = [(VirtualKey.T, Ctrl)] });
        Add(new() { Id = "showNextTab", Text = "Show Next Tab", Execute = () => ShowTab(1), CanExecute = () => _group.IsGroup, Keys = [(VirtualKey.Tab, Ctrl)] });
        Add(new() { Id = "showPreviousTab", Text = "Show Previous Tab", Execute = () => ShowTab(-1), CanExecute = () => _group.IsGroup, Keys = [(VirtualKey.Tab, Ctrl | Shift)] });
        Add(new() { Id = "moveTabToNewWindow", Text = "Move Tab to New Window", Execute = () => MoveTabToNewWindow(_group.Current!), CanExecute = () => _group.IsGroup });
        Add(new() { Id = "mergeAllWindows", Text = "Merge All Windows", Execute = MergeAllWindows, CanExecute = () => All.Count > 1 });
    }

    private void ShowTab(int delta)
    {
        if (_group.Cycle(delta) is { } index) SwitchTo(index);
    }

    /// <summary>Window menu: the tab commands, then the documents of this window with the shown one checked.</summary>
    private MenuBarItem WindowMenu()
    {
        _windowMenu = Menu("Window", Item("showNextTab"), Item("showPreviousTab"), Sep(), Item("moveTabToNewWindow"), Item("mergeAllWindows"), Sep());
        _windowMenuFixedItems = _windowMenu.Items.Count;
        RefreshWindowMenu();
        return _windowMenu;
    }

    private void RefreshWindowMenu()
    {
        if (_windowMenu is null) return;
        while (_windowMenu.Items.Count > _windowMenuFixedItems) _windowMenu.Items.RemoveAt(_windowMenu.Items.Count - 1);
        var infos = TabStrip.Describe(_group);
        for (int i = 0; i < infos.Count; i++)
        {
            int index = i;
            var item = new RadioMenuFlyoutItem { Text = infos[i].FullTitle, GroupName = "tabs", IsChecked = i == _group.CurrentIndex };
            item.Click += (s, e) => SwitchTo(index);
            _windowMenu.Items.Add(item);
        }
    }

    // MARK: Closing, moving and merging

    /// <summary>Close Tab: the document is autosaved or asked about first (PrepareCloseAsync); the last one closes the window.</summary>
    internal async Task CloseTabAsync(GroupMember member)
    {
        if (_closingTab || _group.IndexOf(member) < 0) return;
        if (!_group.IsGroup)
        {
            await RequestCloseAsync();
            return;
        }
        _closingTab = true;
        try
        {
            EndEditing();
            if (!await PrepareCloseAsync(member) || _group.IndexOf(member) < 0) return;
            SaveViewState(member);
            RemoveMember(member);
        }
        finally
        {
            _closingTab = false;
        }
    }

    /// <summary>Takes the document out of this window (no prompt: it is not closed) and shows it in a new one.</summary>
    internal void MoveTabToNewWindow(GroupMember member)
    {
        if (!_group.IsGroup || _group.IndexOf(member) < 0) return;
        var target = new DocumentWindow(null, _prefs, _signatures);
        target.Activate();
        ReleaseMember(member);
        target.AdoptMember(member);
    }

    /// <summary>Window › Merge All Windows: every other window hands its documents over as tabs and closes.</summary>
    internal void MergeAllWindows()
    {
        foreach (var other in All.Where(w => w != this).ToList())
        {
            foreach (var member in other._group.Members.ToList())
            {
                other.ReleaseMember(member);   // the window closes with its last document
                AdoptMember(member);
            }
            if (other._group.Members.Count == 0) other.ForceClose();   // an empty window has nothing to lose
        }
    }

    /// <summary>The document arrives from another window with its edits and undo history; this window shows it.</summary>
    private void AdoptMember(GroupMember member)
    {
        AddMember(member);
        SwitchTo(_group.IndexOf(member));
        if (member.IsEdited) ScheduleAutosave();
    }

    /// <summary>Lets go of a document without closing it: its view here goes, the document itself lives on.</summary>
    private void ReleaseMember(GroupMember member)
    {
        EndEditing();
        SaveViewState(member);
        bool last = _group.Members.Count == 1;
        _group.Remove(member);
        DisposeView(member, disposeDocument: false);
        if (last)
        {
            CloseWindow();
            return;
        }
        Activate(_group.Current!);
    }

    // MARK: Files from another launch

    /// <summary>The window and tab that already show this file, if any.</summary>
    private static (DocumentWindow Window, int Index)? FindOpenFile(string path)
    {
        foreach (var window in All)
        {
            int index = OpenRouting.IndexOfOpenFile(window._group.Members.Select(m => m.FilePath), path);
            if (index >= 0) return (window, index);
        }
        return null;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);

    internal void BringToFront()
    {
        if (IsIconic(Hwnd)) ShowWindow(Hwnd, 9);   // SW_RESTORE
        Activate();
        SetForegroundWindow(Hwnd);
    }

    /// <summary>
    /// Files that another OpenPreview process handed over (Explorer starts one per file): they join the window used last as
    /// tabs, or open a window when none is left.
    /// </summary>
    internal static void OpenForwarded(IReadOnlyList<string> paths)
    {
        var window = LastUsed ?? All.LastOrDefault() ?? new DocumentWindow(null, App.Prefs, App.Signatures);
        window.BringToFront();
        _ = window.OpenPaths(paths, asTabs: true);
    }

    // MARK: Test aid

    /// <summary>Test aid: the menu titles and what Help holds.</summary>
    internal string DescribeMenuBar() =>
        $"menus [{string.Join(" | ", MainMenuBar.Items.Select(m => m.Title))}], Help [{string.Join(" | ",
            MainMenuBar.Items.FirstOrDefault(m => m.Title == "Help")?.Items.OfType<MenuFlyoutItem>().Select(i => i.Text) ?? [])}]";

    internal string DescribeTabs()
    {
        var text = new System.Text.StringBuilder();
        text.Append($"tabs: strip {(DocTabs.Visibility == Visibility.Visible ? "shown" : "hidden")}, {DocTabs.TabItems.Count} items, selected {DocTabs.SelectedIndex + 1}");
        text.Append(" [").Append(string.Join(" | ", DocTabs.TabItems.OfType<TabViewItem>().Select(t =>
            $"{AutomationProperties.GetName(t)}{(t.Header is Grid { Children.Count: > 1 } g && g.Children[1].Visibility == Visibility.Visible ? " (dot)" : "")}"))).Append(']');
        text.Append($" group {_group.CurrentIndex + 1}/{_group.Members.Count}");
        text.Append($", strip {DocTabs.ActualWidth:0}x{DocTabs.ActualHeight:0}");
        text.Append($", accelerators on the strip [{string.Join(", ", DocTabs.KeyboardAccelerators.Select(a => $"{a.Modifiers}+{a.Key}"))}]");
        if (_windowMenu is not null)
            text.Append($", Window menu [{string.Join(" | ", _windowMenu.Items.Skip(_windowMenuFixedItems).OfType<RadioMenuFlyoutItem>().Select(i => $"{(i.IsChecked ? "*" : "")}{i.Text}"))}]");
        text.Append($", open in tabs {_prefs.OpenDocumentsInTabs}, {All.Count} windows, last used \"{LastUsed?.Title}\"");
        return text.ToString();
    }

    /// <summary>Moves a tab item inside the strip as a drag does (test aid): the group must follow.</summary>
    internal bool DragTab(int from, int to)
    {
        var items = DocTabs.TabItems;
        if (from < 0 || from >= items.Count || to < 0 || to >= items.Count) return false;
        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
        return true;
    }

    internal void SelectTab(int index) => DocTabs.SelectedIndex = index;
}
