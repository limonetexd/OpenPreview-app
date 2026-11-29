using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenPreview.Editing;
using OpenPreview.Imaging;
using OpenPreview.Pdf;
using OpenPreview.Rendering;
using OpenPreview.Services;
using OpenPreview.Views;
using PreviewCore;
using Windows.Storage.Pickers;
using Windows.System;
using WinColor = Windows.UI.Color;

namespace OpenPreview;

public sealed partial class DocumentWindow
{
    private const VirtualKey OemOpenBrackets = (VirtualKey)219, OemCloseBrackets = (VirtualKey)221;

    private static readonly (string Name, RGBAColor Color)[] HighlightColors =
    [
        ("Yellow", ToolState.SystemYellow),
        ("Green", new RGBAColor(52 / 255.0, 199 / 255.0, 89 / 255.0)),
        ("Blue", new RGBAColor(0, 122 / 255.0, 1)),
        ("Pink", new RGBAColor(1, 45 / 255.0, 85 / 255.0)),
        ("Purple", new RGBAColor(175 / 255.0, 82 / 255.0, 222 / 255.0)),
    ];

    public PdfDocumentModel? Pdf { get; private set; }
    internal PdfView? PdfPane { get; private set; }
    private PdfEditor? PdfEdit => PdfPane?.Editor;
    private bool HasPdf => Pdf is not null && PdfPane is not null;

    private CancellationTokenSource? _searching;
    private ToggleSplitButton? _highlightButton;
    private AutoSuggestBox? _searchBox;
    private bool _refreshingPdfBar;

    public void ShowPdf(PdfDocumentModel pdf)
    {
        Pdf = pdf;
        Tools.Tool = Tool.TextSelection;
        var view = new PdfView(pdf, Tools, _prefs, _signatures, () => Hwnd);
        PdfPane = view;
        ContentHost.Children.Clear();
        ContentHost.Children.Add(view);
        BuildUi();

        pdf.Changed += (_, _) => { UpdateTitle(); RefreshCommands(); };
        pdf.StateChanged += (_, _) => { UpdateTitle(); RefreshCommands(); };
        pdf.UndoManager.Changed += (_, _) => { UpdateTitle(); RefreshCommands(); };
        view.ViewportChanged += (_, _) => RefreshCommands();
        view.PageChanged += (_, _) => { UpdateTitle(); RefreshCommands(); };
        view.Editor.SelectionChanged += (_, _) => RefreshCommands();
        view.PasswordRequested += async (_, _) => await EnterPasswordAsync();
        view.Loaded += async (_, _) =>
        {
            if (pdf.IsLocked) await EnterPasswordAsync();
            else view.Focus(FocusState.Programmatic);
        };
        if (!pdf.IsLocked) view.Editor.RestoreViewState();

        UpdateTitle();
        RefreshCommands();
        RetargetPanels(this);
    }

    // MARK: Commands

    private bool PdfReady => Pdf is { IsLocked: false } && PdfPane is not null;

    private void BuildPdfCommands()
    {
        Add(new() { Id = "saveDocument", Text = "Save", Execute = () => _ = SavePdfAsync(), CanExecute = () => PdfReady, Keys = [(VirtualKey.S, Ctrl)] });
        Add(new() { Id = "saveDocumentAs", Text = "Save As…", Execute = () => _ = SavePdfAsAsync(), CanExecute = () => PdfReady, Keys = [(VirtualKey.S, Ctrl | Shift)] });
        Add(new() { Id = "enterPassword", Text = "Enter Password…", Execute = () => _ = EnterPasswordAsync(), CanExecute = () => Pdf?.IsLocked == true });
        Add(new() { Id = "editPermissions", Text = "Edit Permissions…", Execute = () => _ = EditPermissionsAsync(), CanExecute = () => PdfReady });
        Add(new() { Id = "exportDocument", Text = "Export As…", Execute = () => _ = ExportPdfAsAsync(), CanExecute = () => PdfReady });
        Add(new() { Id = "exportAsPDF", Text = "Export as PDF…", Execute = () => _ = ExportPdfOnlyAsync(), CanExecute = () => PdfReady });
        Add(new()
        {
            Id = "printDocument", Text = "Print…", Execute = () => _ = PrintPdfAsync(),
            CanExecute = () => Pdf is { IsLocked: false } p && p.Permissions.HasFlag(PdfPermissions.Print),
            Keys = [(VirtualKey.P, Ctrl)],
        });

        Add(new()
        {
            Id = "undo", Text = "Undo", Execute = () => { PdfEdit?.EndEditing(); Pdf?.UndoManager.Undo(); },
            CanExecute = () => Pdf?.UndoManager.CanUndo ?? false, DynamicText = () => Pdf?.UndoManager.UndoMenuTitle ?? "Undo",
            Keys = [(VirtualKey.Z, Ctrl)],
        });
        Add(new()
        {
            Id = "redo", Text = "Redo", Execute = () => { PdfEdit?.EndEditing(); Pdf?.UndoManager.Redo(); },
            CanExecute = () => Pdf?.UndoManager.CanRedo ?? false, DynamicText = () => Pdf?.UndoManager.RedoMenuTitle ?? "Redo",
            Keys = [(VirtualKey.Y, Ctrl), (VirtualKey.Z, Ctrl | Shift)],
        });
        Add(new() { Id = "cut", Text = "Cut", Execute = () => PdfEdit?.Cut(), CanExecute = () => PdfEdit?.Selected is not null, Keys = [(VirtualKey.X, Ctrl)] });
        Add(new() { Id = "copy", Text = "Copy", Execute = () => PdfEdit?.Copy(), CanExecute = () => PdfEdit?.HasSelection == true, Keys = [(VirtualKey.C, Ctrl)] });
        Add(new() { Id = "paste", Text = "Paste", Execute = () => PdfEdit?.Paste(), CanExecute = () => PdfEdit?.CanPaste == true, Keys = [(VirtualKey.V, Ctrl)] });
        Add(new() { Id = "delete", Text = "Delete", Execute = () => PdfEdit?.DeleteSelection(), CanExecute = () => PdfEdit?.Selected is not null });
        Add(new() { Id = "duplicate", Text = "Duplicate", Execute = () => PdfEdit?.Duplicate(), CanExecute = () => PdfEdit?.Selected is not null });
        Add(new() { Id = "selectAll", Text = "Select All", Execute = () => PdfEdit?.SelectAll(), CanExecute = () => PdfReady, Keys = [(VirtualKey.A, Ctrl)] });
        Add(new() { Id = "deselectAll", Text = "Deselect", Execute = () => PdfEdit?.DeselectAll(), CanExecute = () => PdfEdit?.HasSelection == true, Keys = [(VirtualKey.A, Ctrl | Alt)] });

        Add(new() { Id = "insertPageFromFile", Text = "Page from File…", Execute = () => _ = InsertPageFromFileAsync(), CanExecute = () => PdfReady });
        Add(new() { Id = "insertBlankPage", Text = "Blank Page", Execute = InsertBlankPage, CanExecute = () => PdfReady });
        Add(new() { Id = "deleteSelectedPages", Text = "Delete Page", Execute = DeleteCurrentPage, CanExecute = () => Pdf is { IsLocked: false, PageCount: > 1 } });

        Add(new() { Id = "find", Text = "Find…", Execute = FocusSearchBox, CanExecute = () => PdfReady, Keys = [(VirtualKey.F, Ctrl)] });
        Add(new() { Id = "findNext", Text = "Find Next", Execute = () => PdfEdit?.FindNext(), CanExecute = () => PdfEdit?.SearchResults.Count > 0, Keys = [(VirtualKey.G, Ctrl)] });
        Add(new() { Id = "findPrevious", Text = "Find Previous", Execute = () => PdfEdit?.FindPrevious(), CanExecute = () => PdfEdit?.SearchResults.Count > 0, Keys = [(VirtualKey.G, Ctrl | Shift)] });
        Add(new() { Id = "useSelectionForFind", Text = "Use Selection for Find", Execute = UseSelectionForFind, CanExecute = () => PdfEdit?.SelectionForFind is not null, Keys = [(VirtualKey.E, Ctrl)] });
        Add(new() { Id = "jumpToSelection", Text = "Jump to Selection", Execute = () => PdfEdit?.JumpToSelection(), CanExecute = () => PdfEdit?.HasSelection == true, Keys = [(VirtualKey.J, Ctrl)] });

        AddViewMode("viewModeContinuous", "Continuous Scroll", PdfDisplayMode.Continuous, VirtualKey.Number1, VirtualKey.NumberPad1);
        AddViewMode("viewModeSingle", "Single Page", PdfDisplayMode.SinglePage, VirtualKey.Number2, VirtualKey.NumberPad2);
        AddViewMode("viewModeTwoUp", "Two Pages", PdfDisplayMode.TwoUp, VirtualKey.Number3, VirtualKey.NumberPad3);

        Add(new() { Id = "zoomToActualSize", Text = "Actual Size", Execute = () => PdfPane?.Viewport.ZoomToActualSize(), CanExecute = () => PdfReady, Keys = [(VirtualKey.Number0, Ctrl), (VirtualKey.NumberPad0, Ctrl)] });
        Add(new() { Id = "zoomToFit", Text = "Zoom to Fit", Execute = () => PdfPane?.Viewport.ZoomToFit(), CanExecute = () => PdfReady, Keys = [(VirtualKey.Number9, Ctrl), (VirtualKey.NumberPad9, Ctrl)] });
        Add(new() { Id = "zoomIn", Text = "Zoom In", Execute = () => PdfPane?.Viewport.ZoomIn(), CanExecute = () => PdfReady && PdfPane?.Viewport.CanZoomIn == true, Keys = [(OemPlus, Ctrl), (VirtualKey.Add, Ctrl)], KeyText = "Ctrl++" });
        Add(new() { Id = "zoomOut", Text = "Zoom Out", Execute = () => PdfPane?.Viewport.ZoomOut(), CanExecute = () => PdfReady && PdfPane?.Viewport.CanZoomOut == true, Keys = [(OemMinus, Ctrl), (VirtualKey.Subtract, Ctrl)], KeyText = "Ctrl+-" });
        Add(new() { Id = "zoomToSelection", Text = "Zoom to Selection", Execute = () => PdfEdit?.ZoomToSelection(), CanExecute = () => PdfEdit?.CanZoomToSelection == true, Keys = [(VirtualKey.Multiply, Ctrl)], KeyText = "Ctrl+*" });

        Add(new() { Id = "goToPreviousPage", Text = "Previous Page", Execute = () => PdfPane?.Viewport.GoToPreviousPage(), CanExecute = () => PdfPane?.Viewport.CanGoToPreviousPage == true, Keys = [(VirtualKey.PageUp, Ctrl)] });
        Add(new() { Id = "goToNextPage", Text = "Next Page", Execute = () => PdfPane?.Viewport.GoToNextPage(), CanExecute = () => PdfPane?.Viewport.CanGoToNextPage == true, Keys = [(VirtualKey.PageDown, Ctrl)] });
        Add(new() { Id = "goToFirstPage", Text = "First Page", Execute = () => PdfPane?.Viewport.GoToPage(0), CanExecute = () => PdfPane?.Viewport.CanGoToPreviousPage == true });
        Add(new() { Id = "goToLastPage", Text = "Last Page", Execute = () => { if (PdfPane is { Viewport: { PageCount: > 0 } vp }) vp.GoToPage(vp.PageCount - 1); }, CanExecute = () => PdfPane?.Viewport.CanGoToNextPage == true });
        Add(new() { Id = "goToPageNumber", Text = "Go to Page…", Execute = () => _ = GoToPageDialogAsync(), CanExecute = () => PdfReady, Keys = [(VirtualKey.G, Ctrl | Alt)] });
        Add(new() { Id = "goBackInHistory", Text = "Back", Execute = () => PdfEdit?.GoBack(), CanExecute = () => PdfEdit?.CanGoBack == true, Keys = [(OemOpenBrackets, Ctrl)], KeyText = "Ctrl+[" });
        Add(new() { Id = "goForwardInHistory", Text = "Forward", Execute = () => PdfEdit?.GoForward(), CanExecute = () => PdfEdit?.CanGoForward == true, Keys = [(OemCloseBrackets, Ctrl)], KeyText = "Ctrl+]" });

        Add(new()
        {
            Id = "toggleMagnifier", Text = "Show Magnifier", Execute = () => PdfEdit?.ToggleMagnifier(), CanExecute = () => PdfReady,
            DynamicText = () => PdfEdit?.MagnifierOn == true ? "Hide Magnifier" : "Show Magnifier",
            IsChecked = () => PdfEdit?.MagnifierOn == true, Keys = [(OemTilde, Ctrl)], KeyText = "Ctrl+`",
        });

        AddTool("selectTextSelectionTool", "Text Selection", Tool.TextSelection, ensureBar: false);
        AddTool("selectRectangularSelectionTool", "Rectangular Selection", Tool.RectangularSelection, ensureBar: false);
        Add(new()
        {
            Id = "selectRedactTool", Text = "Redact", CanExecute = () => PdfReady,
            IsChecked = () => Tools.Tool == Tool.Redact, Execute = () => _ = SelectRedactToolAsync(),
        });
        AddTool("selectSketchTool", "Sketch", Tool.Sketch, ensureBar: true);
        AddTool("selectNoteTool", "Note", Tool.Note, ensureBar: true);
        foreach (var k in PdfAnnotateShapes)
            AddTool($"selectShapeTool:{k}", k.Title(), Tool.Shape(k), ensureBar: true);
        AddTextMarkup("highlightText", "Highlight Text", PdfMarkupStyle.Highlight);
        AddTextMarkup("underlineText", "Underline Text", PdfMarkupStyle.Underline);
        AddTextMarkup("strikeThroughText", "Strike Through Text", PdfMarkupStyle.StrikeOut);

        Add(new()
        {
            Id = "addBookmark", Text = "Add Bookmark", Execute = () => PdfEdit?.ToggleBookmark(),
            CanExecute = () => PdfEdit?.CanBookmark == true,
            DynamicText = () => PdfPane is { } v && PdfEdit?.IsBookmarked(v.Viewport.CurrentPage) == true ? "Remove Bookmark" : "Add Bookmark",
            Keys = [(VirtualKey.D, Ctrl)],
        });
        Add(new() { Id = "rotateLeft", Text = "Rotate Left", Execute = () => PdfEdit?.RotateLeft(), CanExecute = () => PdfReady, Keys = [(VirtualKey.L, Ctrl)] });
        Add(new() { Id = "rotateRight", Text = "Rotate Right", Execute = () => PdfEdit?.RotateRight(), CanExecute = () => PdfReady, Keys = [(VirtualKey.R, Ctrl)] });
        Add(new() { Id = "cropToSelection", Text = "Crop", Execute = () => PdfEdit?.CropToSelection(), CanExecute = () => PdfEdit?.CanCrop == true, Keys = [(VirtualKey.K, Ctrl)] });
        Add(new() { Id = "share", Text = "Share…", Execute = Share, CanExecute = () => PdfReady });
    }

    private static readonly MarkupKind[] PdfAnnotateShapes =
        [MarkupKind.Arrow, MarkupKind.Line, MarkupKind.Oval, MarkupKind.Rectangle, MarkupKind.SpeechBubble, MarkupKind.Star, MarkupKind.Text];

    private void AddViewMode(string id, string text, PdfDisplayMode mode, VirtualKey k1, VirtualKey k2) => Add(new()
    {
        Id = id, Text = text, CanExecute = () => PdfReady,
        IsChecked = () => PdfPane?.Viewport.Mode == mode,
        Execute = () => { if (PdfPane is { } v) v.Viewport.Mode = mode; },
        Keys = [(k1, Ctrl), (k2, Ctrl)],
    });

    private void AddTextMarkup(string id, string text, PdfMarkupStyle style) => Add(new()
    {
        Id = id, Text = text, CanExecute = () => PdfReady,
        IsChecked = () => Tools.Tool == Tool.Highlight(style),
        Execute = () =>
        {
            if (PdfEdit is { HasTextSelection: true } e) e.MarkUpSelection(style);
            else Choose(Tool.Highlight(style), ensureBar: true);
        },
    });

    // MARK: Menu bar and toolbar

    private void BuildPdfMenu()
    {
        MainMenuBar.Items.Add(Menu("File",
            Item("openDocument"), Sep(), Item("performClose"), Item("saveDocument"), Item("saveDocumentAs"), Sep(),
            Item("enterPassword"), Item("editPermissions"), Sep(),
            Item("exportDocument"), Item("exportAsPDF"), Sep(), Item("printDocument"), Sep(), Item("showPreferences")));

        var insert = new MenuFlyoutSubItem { Text = "Insert" };
        insert.Items.Add(Item("insertPageFromFile"));
        insert.Items.Add(Item("insertBlankPage"));

        var find = new MenuFlyoutSubItem { Text = "Find" };
        find.Items.Add(Item("find"));
        find.Items.Add(Item("findNext"));
        find.Items.Add(Item("findPrevious"));
        find.Items.Add(Item("useSelectionForFind"));
        find.Items.Add(Item("jumpToSelection"));

        MainMenuBar.Items.Add(Menu("Edit",
            Item("undo"), Item("redo"), Sep(),
            Item("cut"), Item("copy"), Item("paste"), Item("delete"), Item("duplicate"),
            Item("selectAll"), Item("deselectAll"), Sep(),
            insert, Item("deleteSelectedPages"), Sep(), find));

        MainMenuBar.Items.Add(Menu("View",
            Item("viewModeContinuous"), Item("viewModeSingle"), Item("viewModeTwoUp"), Sep(),
            Item("zoomToActualSize"), Item("zoomToFit"), Item("zoomIn"), Item("zoomOut"), Item("zoomToSelection"), Sep(),
            Item("toggleMarkupToolbar")));

        MainMenuBar.Items.Add(Menu("Go",
            Item("goToPreviousPage"), Item("goToNextPage"), Item("goToFirstPage"), Item("goToLastPage"), Item("goToPageNumber"), Sep(),
            Item("goBackInHistory"), Item("goForwardInHistory")));

        var signature = new MenuFlyoutSubItem { Text = "Signature" };
        var annotate = new MenuFlyoutSubItem { Text = "Annotate" };
        annotate.Items.Add(signature);
        foreach (var k in PdfAnnotateShapes) annotate.Items.Add(Item($"selectShapeTool:{k}"));
        annotate.Items.Add(Item("selectSketchTool"));
        annotate.Items.Add(Sep());
        annotate.Items.Add(Item("highlightText"));
        annotate.Items.Add(Item("underlineText"));
        annotate.Items.Add(Item("strikeThroughText"));
        annotate.Items.Add(Sep());
        annotate.Items.Add(Item("selectNoteTool"));
        _signatureMenu = signature;
        FillSignatureMenu(signature);

        MainMenuBar.Items.Add(Menu("Tools",
            Item("showInspector"), Item("toggleMagnifier"), Sep(),
            Item("selectTextSelectionTool"), Item("selectRectangularSelectionTool"), Item("selectRedactTool"), Sep(),
            annotate, Sep(), Item("addBookmark"), Sep(),
            Item("rotateLeft"), Item("rotateRight"), Item("cropToSelection")));

        RefreshCommands();
    }

    private void BuildPdfToolbar()
    {
        AddViewButton(Item("viewModeContinuous"), Item("viewModeSingle"), Item("viewModeTwoUp"));
        AddInspectorZoomShare();

        var highlight = new ToggleSplitButton
        {
            Content = Icons.Highlight(), Padding = new Thickness(7, 5, 7, 5),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(highlight, "Highlight");
        AutomationProperties.SetName(highlight, "Highlight");
        var menu = new MenuFlyout();
        foreach (var (name, color) in HighlightColors)
        {
            var item = new MenuFlyoutItem
            {
                Text = name,
                Icon = new PathIcon
                {
                    Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                        typeof(Microsoft.UI.Xaml.Media.Geometry), "M8,2 A6,6 0 1 1 7.99,2 Z"),
                    Foreground = new SolidColorBrush(color.ToColor()),
                },
            };
            var c = color;
            item.Click += (_, _) =>
            {
                Tools.HighlightColor = c;
                if (PdfEdit is { HasTextSelection: true } e) e.MarkUpSelection(PdfMarkupStyle.Highlight);
                else Tools.Tool = Tool.Highlight(PdfMarkupStyle.Highlight);
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (title, style) in new[] { ("Underline", PdfMarkupStyle.Underline), ("Strikethrough", PdfMarkupStyle.StrikeOut) })
        {
            var item = new MenuFlyoutItem { Text = title };
            var st = style;
            item.Click += (_, _) =>
            {
                if (PdfEdit is { HasTextSelection: true } e) e.MarkUpSelection(st);
                else Tools.Tool = Tool.Highlight(st);
            };
            menu.Items.Add(item);
        }
        highlight.Flyout = menu;
        highlight.Click += (_, _) =>
        {
            if (_refreshingPdfBar) return;
            if (PdfEdit is { HasTextSelection: true } e) e.MarkUpSelection(PdfMarkupStyle.Highlight);
            else Tools.Tool = Tools.Tool.Kind == ToolKind.Highlight ? Tool.TextSelection : Tool.Highlight(PdfMarkupStyle.Highlight);
            RefreshPdfToolbar();
        };
        _highlightButton = highlight;
        RightTools.Children.Add(highlight);

        AddRotateButton();
        AddMarkupButton();

        var form = new Button { Content = Icons.FormFilling(), Padding = new Thickness(9, 6, 9, 6) };
        Flatten(form);
        ToolTipService.SetToolTip(form, "Form Filling");
        AutomationProperties.SetName(form, "Form Filling");
        form.Click += (_, _) => Tools.Tool = Tool.TextSelection;
        RightTools.Children.Add(form);

        var search = new AutoSuggestBox
        {
            PlaceholderText = "Search", Width = 170, VerticalAlignment = VerticalAlignment.Center,
            QueryIcon = new SymbolIcon(Symbol.Find), Margin = new Thickness(4, 0, 0, 0),
        };
        AutomationProperties.SetName(search, "Search");
        search.QuerySubmitted += (_, args) => StartSearch(args.QueryText);
        search.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && string.IsNullOrEmpty(search.Text))
                StartSearch("");
        };
        _searchBox = search;
        RightTools.Children.Add(search);
    }

    private void RefreshPdfToolbar()
    {
        if (Pdf is null) return;
        bool ready = PdfReady;
        if (_highlightButton is not null)
        {
            _highlightButton.IsEnabled = ready;
            _refreshingPdfBar = true;
            _highlightButton.IsChecked = Tools.Tool.Kind == ToolKind.Highlight;
            _refreshingPdfBar = false;
        }
        if (_searchBox is not null) _searchBox.IsEnabled = ready;
    }

    // MARK: Actions

    private async Task SelectRedactToolAsync()
    {
        if (!PdfReady) return;
        await PdfDialogs.RedactionWarningIfNeeded(Content.XamlRoot, _prefs);
        Choose(Tool.Redact, ensureBar: true);
    }

    private void InsertBlankPage()
    {
        if (Pdf is not { } pdf || PdfPane is not { } view) return;
        int at = view.Viewport.CurrentPage + 1;
        pdf.InsertBlankPage(at, view.Viewport.CurrentPage);
        view.Viewport.GoToPage(at);
    }

    private async Task InsertPageFromFileAsync()
    {
        if (Pdf is not { } pdf || PdfPane is not { } view) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        try
        {
            int at = view.Viewport.CurrentPage + 1;
            int added = pdf.InsertFiles(at, files.Select(f => f.Path).ToList());
            if (added > 0) view.Viewport.GoToPage(at);
        }
        catch (Exception e) when (e is PdfException or PreviewException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, "Pages couldn’t be inserted.", e.Message);
        }
    }

    private void DeleteCurrentPage()
    {
        if (Pdf is not { } pdf || PdfPane is not { } view) return;
        if (!pdf.RemovePages([view.Viewport.CurrentPage])) ViewInput.Beep();
    }

    private async Task GoToPageDialogAsync()
    {
        if (Pdf is not { } pdf || PdfEdit is not { } edit) return;
        if (await PdfDialogs.GoToPage(Content.XamlRoot, pdf.PageCount) is not { } text) return;
        if (!edit.GoToPageNamed(text)) ViewInput.Beep();
    }

    private void FocusSearchBox() => _searchBox?.Focus(FocusState.Programmatic);

    private void UseSelectionForFind()
    {
        if (PdfEdit?.SelectionForFind is not { } text) return;
        if (_searchBox is not null) _searchBox.Text = text;
        StartSearch(text);
    }

    internal void StartSearch(string query)
    {
        _searching?.Cancel();
        _searching = null;
        if (PdfEdit is not { } edit || Pdf is not { IsLocked: false } pdf) return;
        if (string.IsNullOrEmpty(query))
        {
            edit.ClearSearch();
            RefreshCommands();
            return;
        }
        var cts = _searching = new CancellationTokenSource();
        int pages = pdf.PageCount;
        _ = RunSearchAsync(edit, query, pages, cts.Token);
    }

    private async Task RunSearchAsync(PdfEditor edit, string query, int pages, CancellationToken cancel)
    {
        try
        {
            var hits = await Task.Run(() => edit.FindAll(query, pages, cancel), cancel);
            if (cancel.IsCancellationRequested || PdfEdit != edit) return;
            edit.ShowSearchResults(query, hits);
            RefreshCommands();
        }
        catch (OperationCanceledException)
        {
        }
    }

    // MARK: Password, permissions, save, export, print

    private async Task EnterPasswordAsync()
    {
        if (Pdf is not { IsLocked: true } pdf) return;
        bool wrong = false;
        while (pdf.IsLocked)
        {
            var pw = await PdfDialogs.EnterPassword(Content.XamlRoot, pdf.DisplayName, wrong);
            if (pw is null) return;
            if (pdf.Unlock(pw))
            {
                PdfEdit?.RestoreViewState();
                UpdateTitle();
                RefreshCommands();
                PdfPane?.Focus(FocusState.Programmatic);
                return;
            }
            ViewInput.Beep();
            wrong = true;
        }
    }

    private async Task EditPermissionsAsync()
    {
        if (Pdf is not { IsLocked: false } pdf) return;
        await PdfDialogs.EditPermissions(Content.XamlRoot, pdf);
    }

    private async Task<bool> SavePdfAsync()
    {
        if (Pdf is not { IsLocked: false } pdf) return false;
        PdfEdit?.EndEditing();
        if (pdf.FilePath is null) return await SavePdfAsAsync();
        try
        {
            pdf.Save();
            UpdateTitle();
            return true;
        }
        catch (Exception e) when (e is PdfException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{pdf.DisplayName}” couldn’t be saved.", e.Message);
            return false;
        }
    }

    private async Task<bool> SavePdfAsAsync()
    {
        if (Pdf is not { IsLocked: false } pdf) return false;
        PdfEdit?.EndEditing();
        var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(pdf.DisplayName) };
        picker.FileTypeChoices.Add("PDF", [".pdf"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return false;
        try
        {
            pdf.SaveAs(file.Path);
            UpdateTitle();
            return true;
        }
        catch (Exception e) when (e is PdfException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{pdf.DisplayName}” couldn’t be saved.", e.Message);
            return false;
        }
    }

    private async Task ExportPdfOnlyAsync()
    {
        if (Pdf is not { IsLocked: false } pdf) return;
        PdfEdit?.EndEditing();
        if (await PdfDialogs.ExportPdfOptions(Content.XamlRoot) is not { } options) return;
        var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(pdf.DisplayName) };
        picker.FileTypeChoices.Add("PDF", [".pdf"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            pdf.Export(file.Path, options);
        }
        catch (Exception e) when (e is PdfException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{pdf.DisplayName}” couldn’t be exported.", e.Message);
        }
    }

    private async Task ExportPdfAsAsync()
    {
        if (Pdf is not { IsLocked: false } pdf || PdfPane is not { } view) return;
        PdfEdit?.EndEditing();
        if (await PdfDialogs.ExportPdfAsOptions(Content.XamlRoot, App.Codec) is not { } chosen) return;
        var picker = new FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(pdf.DisplayName) };
        if (chosen.Type == PdfExportCodec.PdfType)
        {
            picker.FileTypeChoices.Add("PDF", [".pdf"]);
        }
        else
        {
            var name = App.Codec.ExportFormats.FirstOrDefault(f => f.Identifier == chosen.Type)?.Name ?? chosen.Type;
            picker.FileTypeChoices.Add(name, s_extensions.TryGetValue(chosen.Type, out var ext) ? ext.ToList() : [".png"]);
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            if (chosen.Type == PdfExportCodec.PdfType)
            {
                pdf.Export(file.Path, chosen.PdfOptions ?? new PdfSaveOptions());
            }
            else
            {
                int page = view.Viewport.CurrentPage;
                var img = pdf.Pdf.Render(page, chosen.Dpi / 72.0);
                var props = ImageCodec.SettingDpi(chosen.Dpi, new ImageProperties());
                var bytes = App.Codec.Encode([new DecodedFrame(img, props)], chosen.Type, chosen.Quality);
                File.WriteAllBytes(file.Path, bytes);
            }
        }
        catch (Exception e) when (e is PdfException or PreviewException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{pdf.DisplayName}” couldn’t be exported.", e.Message);
        }
    }

    private async Task PrintPdfAsync()
    {
        if (Pdf is not { IsLocked: false } pdf || PdfPane is not { } view) return;
        PdfEdit?.EndEditing();
        await PrintService.PrintPdfAsync(Hwnd, pdf, view.Viewport.CurrentPage);
    }
}
