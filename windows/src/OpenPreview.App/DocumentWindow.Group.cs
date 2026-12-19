using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using OpenPreview.Imaging;
using OpenPreview.Pdf;
using OpenPreview.Rendering;
using OpenPreview.Services;
using OpenPreview.Views;
using PreviewCore;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace OpenPreview;

/// <summary>
/// The documents of a window, the sidebar and contact sheet, moving between documents, and the file handling that
/// applies to any of them: autosave and Revert, rename, move, Trash (port of the group parts of
/// DocumentWindowController.swift and DocumentController.swift).
/// </summary>
public sealed partial class DocumentWindow
{
    private readonly DocumentGroup _group = new();
    private readonly Dictionary<GroupMember, FrameworkElement> _views = [];
    /// <summary>Unsubscribes the window from a document (when it is closed, reverted or handed to another window).</summary>
    private readonly Dictionary<GroupMember, Action> _detach = [];
    private Sidebar? _sidebar;
    private ContactSheet? _contactSheet;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _autosave = null!;
    private double _sidebarWidth = 190;
    private (bool Visible, SidebarMode Mode) _beforeSearch = (false, SidebarMode.Thumbnails);
    private AppWindowPresenter? _windowedPresenter;
    private bool? _pdfShown;
    private bool _sidebarReloadQueued;

    /// <summary>Where Revert's copies go (snapshot runs use their own folder).</summary>
    internal static string VersionRoot { get; set; } = VersionStore.DefaultRoot;
    private static VersionStore Versions => new(VersionRoot);

    internal DocumentGroup Group => _group;
    internal Prefs Prefs => _prefs;

    private void SetUpGroup()
    {
        _autosave = DispatcherQueue.CreateTimer();
        _autosave.Interval = TimeSpan.FromSeconds(15);   // inferred: macOS picks its own moments
        _autosave.IsRepeating = false;
        _autosave.Tick += (_, _) => AutosaveAll();

        var handle = new ResizeHandle();
        SidebarSplitter.Child = handle;
        double startX = 0, startWidth = 0;
        bool dragging = false;
        handle.PointerPressed += (_, e) =>
        {
            dragging = handle.CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(Root).Position.X;
            startWidth = _sidebarWidth;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            _sidebarWidth = Math.Clamp(startWidth + e.GetCurrentPoint(Root).Position.X - startX, 120, 400);
            SidebarColumn.Width = new GridLength(_sidebarWidth);
        };
        handle.PointerReleased += (_, e) => { dragging = false; handle.ReleasePointerCapture(e.Pointer); };
    }

    private sealed class ResizeHandle : Grid
    {
        public ResizeHandle()
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        }
    }

    // MARK: Members

    internal void AddMember(GroupMember member)
    {
        if (_group.Members.Count == 0) ContentHost.Children.Clear();   // the "Open…" panel
        _group.Add(member);
        AddView(member);
        if (_group.Members.Count == 1)
        {
            Activate(member);
            return;
        }
        UpdateTitle();
        RefreshCommands();
        QueueSidebarReload();
    }

    private void AddView(GroupMember member)
    {
        var view = CreateView(member);
        view.Visibility = Visibility.Collapsed;
        _views[member] = view;
        ContentHost.Children.Add(view);
    }

    /// <summary>One view per document, kept while the window shows the group (the views free their pictures when removed).</summary>
    private FrameworkElement CreateView(GroupMember member)
    {
        if (member.Image is { } doc)
        {
            doc.TextRasterizer = Win2DTextRasterizer.Shared;
            var view = new ImageView(doc, Tools, _prefs, _signatures);
            EventHandler onContent = (_, _) => DocumentChanged();
            // The change count moves after the undo action ran, so the "Edited" title is refreshed here too.
            EventHandler<UndoChange> onUndo = (_, _) => { DocumentChanged(); ScheduleAutosave(); };
            doc.ContentChanged += onContent;
            doc.UndoManager.Changed += onUndo;
            // A document can move to another window (tabs): this window must stop following it then.
            _detach[member] = () =>
            {
                doc.ContentChanged -= onContent;
                doc.UndoManager.Changed -= onUndo;
                view.Close();
            };
            view.SelectionFinished += (_, _) => { UpdateTitle(); RefreshCommands(); };
            view.Editor.SelectionChanged += (_, _) => RefreshCommands();
            view.ViewportChanged += (_, _) => RefreshCommands();
            view.KeyDown += OnViewKeyDown;
            bool restored = false;
            view.Loaded += (_, _) =>
            {
                if (_group.Current == member) view.Focus(FocusState.Programmatic);
                if (restored) return;
                restored = true;
                // After the first layout, so the zoom applies to a sized view.
                DispatcherQueue.TryEnqueue(() => RestoreImageViewState(doc, view));
            };
            return view;
        }
        var pdf = member.Pdf!;
        var pane = new PdfView(pdf, Tools, _prefs, _signatures, () => Hwnd);
        EventHandler<PdfDocumentChange> onChanged = (_, _) => DocumentChanged();
        EventHandler onState = (_, _) => { UpdateTitle(); RefreshCommands(); };
        EventHandler<UndoChange> onUndoChanged = (_, _) => { UpdateTitle(); RefreshCommands(); ScheduleAutosave(); };
        pdf.Changed += onChanged;
        pdf.StateChanged += onState;
        pdf.UndoManager.Changed += onUndoChanged;
        _detach[member] = () =>
        {
            pdf.Changed -= onChanged;
            pdf.StateChanged -= onState;
            pdf.UndoManager.Changed -= onUndoChanged;
        };
        pane.ViewportChanged += (_, _) => RefreshCommands();
        pane.PageChanged += (_, _) =>
        {
            if (_group.Current != member) return;
            UpdateTitle();
            RefreshCommands();
            _sidebar?.SelectPage(CurrentPage);
        };
        pane.Editor.SelectionChanged += (_, _) => RefreshCommands();
        pane.PasswordRequested += async (_, _) => await EnterPasswordAsync();
        pane.Loaded += async (_, _) =>
        {
            if (_group.Current != member) return;
            if (pdf.IsLocked) await EnterPasswordAsync();
            else pane.Focus(FocusState.Programmatic);
        };
        if (!pdf.IsLocked) pane.Editor.RestoreViewState();
        return pane;
    }

    private void DocumentChanged()
    {
        UpdateTitle();
        RefreshCommands();
        QueueSidebarReload();
    }

    /// <summary>Reloads after the current event: a change may come from the sidebar's own selection handler.</summary>
    private void QueueSidebarReload()
    {
        if (_sidebarReloadQueued || _sidebar is null || !SidebarVisible) return;
        _sidebarReloadQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _sidebarReloadQueued = false;
            _sidebar?.Reload();
        });
    }

    /// <summary>Shows a member: its view, menus, toolbar, tools and sidebar.</summary>
    private void Activate(GroupMember member)
    {
        CloseContactSheet();
        _searching?.Cancel();
        foreach (var (m, v) in _views) v.Visibility = m == member ? Visibility.Visible : Visibility.Collapsed;
        var view = _views[member];
        Document = member.Image;
        View = view as ImageView;
        Pdf = member.Pdf;
        PdfPane = view as PdfView;
        if (_pdfShown != member.IsPdf) Tools.Tool = member.IsPdf ? Tool.TextSelection : Tool.RectangularSelection;
        _pdfShown = member.IsPdf;
        BuildUi();
        Editor?.ToolChanged();
        PdfEdit?.ToolChanged();
        UpdateTitle();
        RefreshCommands();
        RetargetPanels(this);
        if (_sidebar is not null)
        {
            if (!member.IsPdf) _sidebar.Mode = SidebarMode.Thumbnails;
            QueueSidebarReload();
        }
        if (view.IsLoaded)
        {
            view.Focus(FocusState.Programmatic);
            if (member.Pdf is { IsLocked: true }) _ = EnterPasswordAsync();
        }
    }

    internal int CurrentPage => PdfPane?.Viewport.CurrentPage ?? Document?.CurrentIndex ?? 0;

    internal void SwitchTo(int index, int? page = null)
    {
        EndEditing();
        bool switched = _group.Select(index);
        if (switched) Activate(_group.Current!);
        if (page is not { } p) return;
        // A view shown for the first time has no size yet.
        if (switched) DispatcherQueue.TryEnqueue(() => GoToAnyPage(p));
        else GoToAnyPage(p);
    }

    private void GoToAnyPage(int page)
    {
        if (PdfPane is { } pane)
        {
            if (page >= 0 && page < pane.Viewport.PageCount && page != pane.Viewport.CurrentPage) pane.Viewport.GoToPage(page);
        }
        else GoToPage(page);
        _sidebar?.SelectPage(CurrentPage);
    }

    /// <param name="disposeDocument">False when the document moves to another window (tabs) and lives on there.</param>
    private void DisposeView(GroupMember member, bool disposeDocument = true)
    {
        if (_detach.Remove(member, out var detach)) detach();
        if (_views.Remove(member, out var view))
        {
            ContentHost.Children.Remove(view);
            (view as PdfView)?.Close();
        }
        if (disposeDocument) member.Pdf?.Dispose();
    }

    private void RemoveMember(GroupMember member)
    {
        if (!_group.IsGroup)
        {
            CloseWindow();
            return;
        }
        _group.Remove(member);
        DisposeView(member);
        Activate(_group.Current!);
    }

    private void EndEditing()
    {
        Editor?.EndTextEditing();
        PdfEdit?.EndEditing();
    }

    private void SaveViewStates()
    {
        foreach (var member in _group.Members) SaveViewState(member);
    }

    /// <summary>Last page and zoom of a file (viewState in the macOS port).</summary>
    private void SaveViewState(GroupMember member)
    {
        if (!_views.TryGetValue(member, out var view) || member.FilePath is not { } path) return;
        if (view is PdfView pdfView)
        {
            if (!pdfView.Document.IsLocked) pdfView.Editor.SaveViewState();
        }
        else if (view is ImageView imageView)
        {
            new PdfViewState(member.Image!.CurrentIndex, imageView.Viewport.Magnification, imageView.Viewport.FitsWindow,
                PdfDisplayMode.Continuous).Save(_prefs.Store, path);
        }
    }

    private void RestoreImageViewState(ImageDocument doc, ImageView view)
    {
        if (doc.FilePath is not { } path || PdfViewState.Load(_prefs.Store, path) is not { } state) return;
        if (state.Page > 0 && state.Page < doc.Frames.Count) doc.CurrentIndex = state.Page;
        if (!state.AutoScales) view.Viewport.SetZoom(state.Scale);
    }

    // MARK: Sidebar and contact sheet

    private bool SidebarVisible => SidebarColumn.Width.Value > 0;

    internal void ShowSidebar(SidebarMode mode)
    {
        if (_sidebar is null)
        {
            _sidebar = new Sidebar(this);
            SidebarHost.Child = _sidebar;
        }
        SidebarColumn.Width = new GridLength(_sidebarWidth);
        SidebarSplitter.Visibility = Visibility.Visible;
        _sidebar.Mode = mode;
        _sidebar.Reload();
        RefreshCommands();
    }

    private void HideSidebar()
    {
        SidebarColumn.Width = new GridLength(0);
        SidebarSplitter.Visibility = Visibility.Collapsed;
        RefreshCommands();
    }

    private void ShowSearchSidebar()
    {
        if (_sidebar is not { Mode: SidebarMode.Search } || !SidebarVisible)
            _beforeSearch = (SidebarVisible, _sidebar?.Mode is { } m && m != SidebarMode.Search ? m : SidebarMode.Thumbnails);
        ShowSidebar(SidebarMode.Search);
    }

    private void EndSearchSidebar()
    {
        if (_sidebar is not { Mode: SidebarMode.Search }) return;
        _sidebar.Mode = _beforeSearch.Mode;
        if (!_beforeSearch.Visible) HideSidebar();
    }

    private bool ContactSheetShown => _contactSheet is { Visibility: Visibility.Visible };

    private void ToggleContactSheet()
    {
        if (ContactSheetShown)
        {
            CloseContactSheet();
            return;
        }
        _contactSheet ??= new ContactSheet(this);
        ContentHost.Children.Remove(_contactSheet);
        ContentHost.Children.Add(_contactSheet);
        _contactSheet.Visibility = Visibility.Visible;
        _contactSheet.Reload();
    }

    internal void CloseContactSheet()
    {
        if (!ContactSheetShown) return;
        _contactSheet!.Visibility = Visibility.Collapsed;
        if (_group.Current is { } member) _views[member].Focus(FocusState.Programmatic);
    }

    internal void OpenFromContactSheet(int member, int page)
    {
        CloseContactSheet();
        SwitchTo(member, page);
    }

    internal void ShowPage(int member, int page) => SwitchTo(member, page);

    internal (string Query, IReadOnlyList<PdfSearchHit> Hits) SearchState =>
        PdfEdit is { } edit ? (edit.SearchQuery, edit.SearchResults) : ("", []);

    internal IReadOnlyList<int> Bookmarks =>
        Pdf?.FilePath is { } path ? new BookmarkStore(_prefs.Store).Pages(path) : [];

    internal void ShowSidebarRow(SidebarRow row, SidebarMode mode)
    {
        if (PdfEdit is not { } edit) return;
        if (mode == SidebarMode.Annotations) edit.SelectAnnotation(row.Page, row.AnnotationId);
        else if (mode == SidebarMode.Search) edit.ShowResult(row.HitIndex);
        else GoToAnyPage(row.Page);
    }

    internal void ShowOutlineItem(PdfOutlineItem item)
    {
        if (PdfPane is not { } pane || item.Page < 0 || item.Page >= pane.Viewport.PageCount) return;
        if (double.IsFinite(item.Destination.X) && double.IsFinite(item.Destination.Y) && item.Destination.Y > 0)
            pane.Viewport.GoTo(item.Page, item.Destination);
        else pane.Viewport.GoToPage(item.Page);
    }

    internal void DeleteAnnotation(int page, int id)
    {
        if (Pdf is not { IsLocked: false } pdf) return;
        PdfEdit?.DeselectAll();
        pdf.Remove(page, id);
    }

    internal void RemoveBookmark(int page)
    {
        if (Pdf?.FilePath is not { } path) return;
        new BookmarkStore(_prefs.Store).Toggle(page, path);
        PdfPane?.Invalidate();
        QueueSidebarReload();
        RefreshCommands();
    }

    // MARK: Pages from the sidebar

    internal bool CanDeletePages(IReadOnlyList<int> pages) =>
        pages.Count > 0 && _group.Current is { } m && pages.Count < m.PageCount && m.Pdf is not { IsLocked: true };

    internal void DeletePages(IReadOnlyList<int> pages)
    {
        if (!CanDeletePages(pages))
        {
            ViewInput.Beep();
            return;
        }
        EndEditing();
        if (Pdf is { } pdf) pdf.RemovePages(pages);
        else Document?.DeleteFrames(pages);
    }

    internal void MovePages(IReadOnlyList<int> pages, int before)
    {
        EndEditing();
        if (Pdf is { IsLocked: false } pdf) pdf.MovePages(pages, before);
        // As the macOS port: images move one frame at a time.
        else if (Document is { } doc && pages.Count == 1) doc.MoveFrame(pages[0], pages[0] < before ? before - 1 : before);
    }

    internal async void InsertFiles(int at, IReadOnlyList<string> paths)
    {
        if (Pdf is not { IsLocked: false } pdf || paths.Count == 0) return;
        EndEditing();
        try
        {
            pdf.InsertFiles(at, paths);
        }
        catch (Exception e) when (e is PreviewException or PdfException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, "The pages couldn’t be inserted.", e.Message);
        }
    }

    /// <summary>Copies pages as a PDF file, which can be pasted into a sidebar or into a folder.</summary>
    internal async Task CopyPagesAsync(IReadOnlyList<int> pages)
    {
        if (Pdf is not { IsLocked: false } pdf || pages.Count == 0 || !pdf.Permissions.HasFlag(PdfPermissions.Copy))
        {
            ViewInput.Beep();
            return;
        }
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "OpenPreview", Guid.NewGuid().ToString("N")));
        var path = Path.Combine(folder.FullName, Path.GetFileNameWithoutExtension(pdf.DisplayName) + " (pages).pdf");
        using (var copy = PdfDocument.CreateEmpty())
        {
            foreach (var page in pages) copy.InsertPages(copy.PageCount, pdf.Pdf, page, 1);
            copy.Save(path, new PdfSaveOptions());
        }
        var package = new DataPackage();
        package.SetStorageItems([await StorageFile.GetFileFromPathAsync(path)]);
        Clipboard.SetContent(package);
    }

    /// <summary>Inserts copied files (pages) before <paramref name="at"/>, or at the end.</summary>
    internal async Task PastePagesAsync(int? at)
    {
        var content = Clipboard.GetContent();
        if (Pdf is not { IsLocked: false } pdf || !content.Contains(StandardDataFormats.StorageItems))
        {
            ViewInput.Beep();
            return;
        }
        var items = await content.GetStorageItemsAsync();
        InsertFiles(at ?? pdf.PageCount, items.Select(i => i.Path).Where(p => p.Length > 0).ToList());
    }

    // MARK: Commands

    private static readonly string[] SidebarCommandIds =
        ["toggleSidebar", "sidebarThumbnails", "sidebarOutline", "sidebarAnnotations", "sidebarBookmarks", "toggleContactSheet"];

    private void AddSidebarMode(string id, string text, SidebarMode mode, VirtualKey key, bool pdfOnly) => Add(new()
    {
        Id = id, Text = text, Keys = [(key, Ctrl | Alt)],
        CanExecute = () => _group.Current is { } m && (!pdfOnly || m.Pdf is { IsLocked: false }),
        IsChecked = () => SidebarVisible && _sidebar?.Mode == mode,
        Execute = () => ShowSidebar(mode),
    });

    /// <summary>Commands every kind of window has. PDF windows replace the page commands with their own.</summary>
    private void AddGroupCommands()
    {
        Add(new()
        {
            Id = "toggleSidebar", Text = "Show Sidebar", Keys = [(VirtualKey.Number1, Ctrl | Alt)], CanExecute = () => _group.Current is not null,
            DynamicText = () => SidebarVisible ? "Hide Sidebar" : "Show Sidebar",
            Execute = () => { if (SidebarVisible) HideSidebar(); else ShowSidebar(_sidebar?.Mode ?? SidebarMode.Thumbnails); },
        });
        AddSidebarMode("sidebarThumbnails", "Thumbnails", SidebarMode.Thumbnails, VirtualKey.Number2, pdfOnly: false);
        AddSidebarMode("sidebarOutline", "Table of Contents", SidebarMode.Outline, VirtualKey.Number3, pdfOnly: true);
        AddSidebarMode("sidebarAnnotations", "Highlights and Notes", SidebarMode.Annotations, VirtualKey.Number4, pdfOnly: true);
        AddSidebarMode("sidebarBookmarks", "Bookmarks", SidebarMode.Bookmarks, VirtualKey.Number5, pdfOnly: true);
        Add(new()
        {
            Id = "toggleContactSheet", Text = "Contact Sheet", Keys = [(VirtualKey.Number6, Ctrl | Alt)], CanExecute = () => _group.Current is not null,
            IsChecked = () => ContactSheetShown, Execute = ToggleContactSheet,
        });

        // Go (images; PDF windows define the page commands again).
        Add(new() { Id = "goToPreviousPage", Text = "Previous Page", Execute = () => GoToAnyPage(CurrentPage - 1), CanExecute = () => Document is not null && CurrentPage > 0, Keys = [(VirtualKey.PageUp, Ctrl)] });
        Add(new() { Id = "goToNextPage", Text = "Next Page", Execute = () => GoToAnyPage(CurrentPage + 1), CanExecute = () => Document is { } d && d.CurrentIndex < d.Frames.Count - 1, Keys = [(VirtualKey.PageDown, Ctrl)] });
        Add(new() { Id = "goToFirstPage", Text = "First Page", Execute = () => GoToAnyPage(0), CanExecute = () => Document is not null && CurrentPage > 0 });
        Add(new() { Id = "goToLastPage", Text = "Last Page", Execute = () => GoToAnyPage((Document?.Frames.Count ?? 1) - 1), CanExecute = () => Document is { } d && d.CurrentIndex < d.Frames.Count - 1 });
        Add(new() { Id = "goToPageNumber", Text = "Go to Page…", Execute = () => _ = GoToFrameDialogAsync(), CanExecute = () => Document?.Frames.Count > 1, Keys = [(VirtualKey.G, Ctrl | Alt)] });
        Add(new() { Id = "goToPreviousDocument", Text = "Previous Document", Execute = () => SwitchTo(_group.CurrentIndex - 1), CanExecute = () => _group.CurrentIndex > 0, Keys = [(VirtualKey.PageUp, Alt)] });
        Add(new() { Id = "goToNextDocument", Text = "Next Document", Execute = () => SwitchTo(_group.CurrentIndex + 1), CanExecute = () => _group.CurrentIndex >= 0 && _group.CurrentIndex < _group.Members.Count - 1, Keys = [(VirtualKey.PageDown, Alt)] });
        Add(new()
        {
            Id = "goToPreviousItem", Text = "Previous Item", Keys = [(VirtualKey.Up, Alt)],
            CanExecute = () => _group.PreviousItem(CurrentPage) is not null,
            Execute = () => { if (_group.PreviousItem(CurrentPage) is var (m, p)) SwitchTo(m, p); },
        });
        Add(new()
        {
            Id = "goToNextItem", Text = "Next Item", Keys = [(VirtualKey.Down, Alt)],
            CanExecute = () => _group.NextItem(CurrentPage) is not null,
            Execute = () => { if (_group.NextItem(CurrentPage) is var (m, p)) SwitchTo(m, p); },
        });

        // File
        Add(new() { Id = "newFromClipboard", Text = "New from Clipboard", Execute = NewFromClipboard, CanExecute = ImageClipboard.HasImage, Keys = [(VirtualKey.N, Ctrl)] });
        // Preview's Close Selected (the document of a group); with tabs it is the usual Close Tab on Ctrl+W, and Close Window
        // moves to Ctrl+Shift+W (as in Edge and Notepad). With one document both close the window.
        Add(new() { Id = "closeSelected", Text = "Close Tab", Execute = () => _ = CloseSelectedAsync(), Keys = [(VirtualKey.W, Ctrl), (VirtualKey.F4, Ctrl)] });
        bool OnDisk() => _group.Current?.FilePath is { } p && File.Exists(p);
        Add(new() { Id = "revertDocumentToSaved", Text = "Revert to Saved…", Execute = () => _ = RevertAsync(), CanExecute = () => OnDisk() && (_group.Current!.IsEdited || Versions.Has(_group.Current.FilePath!)) });
        Add(new() { Id = "renameDocument", Text = "Rename…", Execute = () => _ = RenameAsync(), CanExecute = OnDisk });
        Add(new() { Id = "moveDocument", Text = "Move To…", Execute = () => _ = MoveToAsync(), CanExecute = OnDisk });
        Add(new() { Id = "moveDocumentToTrash", Text = "Move to Trash", Execute = MoveToTrash, CanExecute = OnDisk, Keys = [(VirtualKey.Delete, Ctrl)] });
        Add(new() { Id = "printDocument", Text = "Print…", Execute = () => _ = PrintImageAsync(), CanExecute = () => HasDoc, Keys = [(VirtualKey.P, Ctrl)] });
        Add(new()
        {
            Id = "toggleFullScreen", Text = "Enter Full Screen", Execute = ToggleFullScreen, Keys = [(VirtualKey.F11, VirtualKeyModifiers.None)],
            DynamicText = () => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? "Exit Full Screen" : "Enter Full Screen",
        });
    }

    /// <summary>A menu entry without shortcuts, for a second place that shows a command (the toolbar's menus).</summary>
    private MenuFlyoutItem CommandItem(string id)
    {
        var c = _commands[id];
        MenuFlyoutItem item = c.IsChecked is not null ? new ToggleMenuFlyoutItem() : new MenuFlyoutItem();
        item.Text = c.Text;
        item.Click += (_, _) => Run(c);
        _menuItems.Add((item, c));
        return item;
    }

    private MenuFlyoutItemBase[] FileOpenItems()
    {
        var recent = new MenuFlyoutSubItem { Text = "Open Recent" };
        foreach (var path in _prefs.RecentFiles)
        {
            var item = new MenuFlyoutItem { Text = Path.GetFileName(path) };
            ToolTipService.SetToolTip(item, path);
            item.Click += async (_, _) => await OpenPath(path);
            recent.Items.Add(item);
        }
        if (recent.Items.Count > 0) recent.Items.Add(Sep());
        var clear = new MenuFlyoutItem { Text = "Clear Menu", IsEnabled = recent.Items.Count > 0 };
        clear.Click += (_, _) => { _prefs.ClearRecentFiles(); BuildUi(); };
        recent.Items.Add(clear);
        return [Item("newFromClipboard"), Item("newTab"), Item("openDocument"), recent, Sep(), Item("closeSelected"), Item("performClose")];
    }

    private MenuFlyoutItemBase[] FileSaveItems() =>
        [Item("saveDocument"), Item("saveDocumentAs"), Item("renameDocument"), Item("moveDocument"), Item("revertDocumentToSaved")];

    private MenuFlyoutItemBase[] SidebarMenuItems() => [.. SidebarCommandIds.Select(Item)];

    private MenuFlyoutItemBase[] GoMenuItems() =>
    [
        Item("goToPreviousPage"), Item("goToNextPage"), Item("goToPreviousDocument"), Item("goToNextDocument"),
        Item("goToPreviousItem"), Item("goToNextItem"), Item("goToFirstPage"), Item("goToLastPage"), Item("goToPageNumber"),
    ];

    private async Task<string?> AskText(string title, string value, string button)
    {
        var box = new TextBox { Text = value };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = title, Content = box, PrimaryButtonText = button, CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private async Task GoToFrameDialogAsync()
    {
        if (Document is not { } doc) return;
        if (await AskText("Go to Page", $"{doc.CurrentIndex + 1}", "OK") is not { } text) return;
        if (int.TryParse(text, out int n) && n >= 1 && n <= doc.Frames.Count) GoToAnyPage(n - 1);
        else ViewInput.Beep();
    }

    // MARK: Autosave, Revert and closing

    private void ScheduleAutosave()
    {
        _autosave.Stop();
        if (!_prefs.AskToKeepChanges) _autosave.Start();
    }

    private void AutosaveAll()
    {
        foreach (var member in _group.Members.Where(m => m.IsEdited).ToList()) Autosave(member);
        UpdateTitle();
        RefreshCommands();
    }

    /// <summary>Saves in place, keeping a copy of the file for Revert first. False when it can't or must not.</summary>
    private bool Autosave(GroupMember member)
    {
        if (_prefs.AskToKeepChanges || member.FilePath is not { } path || !File.Exists(path)) return false;
        if (!member.IsEdited) return true;
        if (member.Image is { CanSaveInPlace: false } || member.Pdf is { IsLocked: true }) return false;
        try
        {
            if (new FileInfo(path).IsReadOnly) return false;
            // Redacted content must not stay recoverable from the copy.
            if (member.Pdf is { HasPendingRedactions: true }) Versions.Forget(path);
            else Versions.Keep(path);
            if (member.Image is { } image) image.Save();
            else member.Pdf!.Save();
            return true;
        }
        catch (Exception e) when (e is PreviewException or PdfException or IOException or UnauthorizedAccessException)
        {
            return false;   // stays "Edited"; closing asks
        }
    }

    /// <summary>Autosaves or asks about unsaved changes. False when the user cancels.</summary>
    private async Task<bool> PrepareCloseAsync(GroupMember member)
    {
        // A new untitled document is asked about even before its first edit.
        if (!member.IsEdited && member.FilePath is not null) return true;
        if (Autosave(member)) return true;
        SwitchTo(_group.Members.ToList().IndexOf(member));
        var choice = await Dialogs.AskToSave(Content.XamlRoot, member.DisplayName);
        if (choice == SaveChoice.Cancel) return false;
        return choice != SaveChoice.Save || await SaveAsync();
    }

    private Task CloseSelectedAsync() => _group.Current is { } member ? CloseTabAsync(member) : RequestCloseAsync();

    private async Task RevertAsync()
    {
        if (_group.Current is not { FilePath: { } path } member) return;
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = $"Do you want to revert “{member.DisplayName}” to the last saved version?",
            Content = "Your current changes will be lost.", PrimaryButtonText = "Revert", CloseButtonText = "Cancel",
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await RevertToSavedAsync(member, path);
    }

    internal async Task RevertToSavedAsync(GroupMember member, string path)
    {
        EndEditing();
        _autosave.Stop();
        try
        {
            Versions.Restore(path);
            var fresh = await LoadMember(path);
            _group.Replace(member, fresh);
            DisposeView(member);
            AddView(fresh);
            Activate(_group.Current!);
        }
        catch (Exception e) when (e is PreviewException or PdfException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{member.DisplayName}” couldn’t be reverted.", e.Message);
        }
    }

    // MARK: Rename, move, Trash, new, print, full screen

    private Task RelocateAsync(GroupMember member, string newPath)
    {
        try
        {
            if (member.Image is { } image) image.Relocate(newPath);
            else member.Pdf!.Relocate(newPath);
            _prefs.AddRecentFile(newPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Dialogs.ShowError(Content.XamlRoot, $"The document “{member.DisplayName}” couldn’t be moved.", e.Message);
        }
        DocumentChanged();
        return Task.CompletedTask;
    }

    private async Task RenameAsync()
    {
        if (_group.Current is not { FilePath: { } path } member) return;
        EndEditing();
        if (await AskText("Rename", Path.GetFileNameWithoutExtension(path), "Rename") is not { Length: > 0 } name) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ViewInput.Beep();
            return;
        }
        var target = Path.Combine(Path.GetDirectoryName(path)!, name + Path.GetExtension(path));
        if (!target.Equals(path, StringComparison.Ordinal)) await RelocateAsync(member, target);
    }

    private async Task MoveToAsync()
    {
        if (_group.Current is not { FilePath: { } path } member) return;
        EndEditing();
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) await RelocateAsync(member, Path.Combine(folder.Path, Path.GetFileName(path)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShFileOperation
    {
        public nint Window;
        public uint Function;
        public nint From;
        public nint To;
        public ushort Flags;
        public int Aborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    private static extern int ShFileOperationW(ref ShFileOperation operation);

    private void MoveToTrash()
    {
        if (_group.Current is not { FilePath: { } path } member) return;
        EndEditing();
        Autosave(member);   // the trashed file has the latest edits
        // FO_DELETE with undo (Recycle Bin), no confirmation, but a warning if the file can only be destroyed.
        var from = Marshal.StringToHGlobalUni(path + "\0");
        try
        {
            var operation = new ShFileOperation { Window = Hwnd, Function = 3, From = from, Flags = 0x40 | 0x10 | 0x4000 };
            if (ShFileOperationW(ref operation) != 0 || operation.Aborted != 0 || File.Exists(path))
            {
                ViewInput.Beep();
                return;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
        RemoveMember(member);
    }

    private void NewFromClipboard()
    {
        if (ImageClipboard.Paste(Hwnd, App.Codec) is not { } content)
        {
            ViewInput.Beep();
            return;
        }
        var target = this;
        if (_group.Members.Count > 0)
        {
            target = new DocumentWindow(null, _prefs, _signatures);
            target.Activate();
        }
        target.AddMember(new GroupMember(ImageDocument.FromImage(content.Image, App.Codec)));
    }

    /// <summary>Images are printed through a temporary PDF with the same printing code as PDFs.</summary>
    private async Task PrintImageAsync()
    {
        if (Document is not { } doc) return;
        EndEditing();
        var temp = Path.Combine(Path.GetTempPath(), $"OpenPreview-print-{Guid.NewGuid():N}.pdf");
        try
        {
            doc.Export(temp, PdfExportCodec.PdfType, null);
            using var pdf = PdfDocumentModel.Open(temp, _prefs, App.Codec);
            await PrintService.PrintPdfAsync(Hwnd, pdf, doc.CurrentIndex);
        }
        catch (Exception e) when (e is PreviewException or PdfException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"“{doc.DisplayName}” couldn’t be printed.", e.Message);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private void ToggleFullScreen()
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            if (_windowedPresenter is not null) AppWindow.SetPresenter(_windowedPresenter);
            else AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        }
        else
        {
            _windowedPresenter = AppWindow.Presenter;
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        RefreshCommands();
    }

    // MARK: Test aid

    internal string DescribeGroup()
    {
        var text = $"group {_group.CurrentIndex + 1}/{_group.Members.Count} " +
            string.Join(", ", _group.Members.Select(m => $"{m.DisplayName} ({m.PageCount}{(m.IsEdited ? ", edited" : "")})"));
        if (SidebarVisible && _sidebar is not null) text += $"\n  sidebar {_sidebar.Describe()}";
        if (ContactSheetShown) text += $"\n  {_contactSheet!.Describe()}";
        return text;
    }

    internal void ClickSidebarRow(int index) => _sidebar?.ClickRow(index);

    internal void AutosaveNow() => AutosaveAll();
}
