using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using OpenPreview.Editing;
using OpenPreview.Rendering;
using OpenPreview.Services;
using OpenPreview.Views;
using OpenPreview.Pdf;
using PreviewCore;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;

namespace OpenPreview;

/// <summary>A menu/toolbar command with validation (validateMenuItem) and an id the snapshot harness can call.</summary>
internal sealed class AppCommand
{
    public required string Id { get; init; }
    public required string Text { get; init; }
    public required Action Execute { get; init; }
    public Func<bool> CanExecute { get; init; } = () => true;
    public Func<string>? DynamicText { get; init; }
    public Func<bool>? IsChecked { get; init; }
    public (VirtualKey Key, VirtualKeyModifiers Mods)[] Keys { get; init; } = [];
    public string? KeyText { get; init; }
}

/// <summary>
/// One document window (DocumentWindowController of the macOS port): title and subtitle, Preview's toolbar, menu bar,
/// markup bar and the image canvas or PDF view (the PDF half is in DocumentWindow.Pdf.cs).
/// Sidebar, grouping and the full menu set are milestone M7.
/// </summary>
public sealed partial class DocumentWindow : Window
{
    public static readonly List<DocumentWindow> All = [];

    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control, Shift = VirtualKeyModifiers.Shift, Alt = VirtualKeyModifiers.Menu;
    private const VirtualKey OemPlus = (VirtualKey)187, OemMinus = (VirtualKey)189, OemTilde = (VirtualKey)192, OemComma = (VirtualKey)188;

    private readonly Prefs _prefs;
    private readonly SignatureStore _signatures;
    private readonly Dictionary<string, AppCommand> _commands = new(StringComparer.Ordinal);
    private readonly List<(MenuFlyoutItem Item, AppCommand Command)> _menuItems = [];
    private readonly List<(Control Control, AppCommand Command)> _toolbarItems = [];
    private MarkupBar _markupBar = null!;
    private ToggleButton? _markupButton;
    private MenuFlyoutSubItem? _signatureMenu;
    private bool _closeConfirmed;

    public DocumentWindow(ImageDocument? document, Prefs prefs, SignatureStore signatures)
    {
        InitializeComponent();
        _prefs = prefs;
        _signatures = signatures;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SetUpTitleBarFit();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "OpenPreview.ico"));   // taskbar and Alt+Tab
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        if (AppWindow.Presenter is OverlappedPresenter op)
        {
            op.PreferredMinimumWidth = Scaled(420);
            op.PreferredMinimumHeight = Scaled(300);
        }
        SizeAndCenter(960, 720);
        Tools.Changed += OnToolChange;
        _signatures.Changed += OnSignaturesChanged;
        AppWindow.Closing += OnClosing;
        SetUpGroup();
        SetUpTabs();
        Activated += (_, e) =>
        {
            RefreshCommands();
            FloatingPanels.ActivationChanged();
            // windowControllerChanged: the shared panels follow the active image window.
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                RetargetPanels(this);
                s_recent.Touch(this);
            }
        };
        var clipboard = new ClipboardWatcher(Hwnd, RefreshCommands);
        Closed += (_, _) =>
        {
            _windowClosed = true;
            clipboard.Dispose();
            _signatures.Changed -= OnSignaturesChanged;
            _searching?.Cancel();
            _autosave.Stop();
            All.Remove(this);
            s_recent.Remove(this);
            RetargetPanels(All.LastOrDefault());
            foreach (var member in _group.Members)
            {
                if (_views.TryGetValue(member, out var v) && v is PdfView pdfView) pdfView.Close();
                member.Pdf?.Dispose();
            }
            if (All.Count == 0) FloatingPanels.CloseAll();
        };
        All.Add(this);
        if (document is not null) ShowDocument(document);
        else ShowEmpty();
    }

    private static void RetargetPanels(DocumentWindow? window)
    {
        AdjustColorPanel.IfCreated?.Retarget(window);
        InspectorPanel.IfCreated?.Retarget(window);
    }

    public ToolState Tools { get; } = new();
    public ImageDocument? Document { get; private set; }
    public ImageView? View { get; private set; }
    public bool MarkupBarVisible => MarkupBarHost.Visibility == Visibility.Visible;
    internal nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    private int Scaled(double dips) => (int)Math.Round(dips * GetDpiForWindow(Hwnd) / 96.0);

    private void SizeAndCenter(double width, double height)
    {
        var size = new SizeInt32(Scaled(width), Scaled(height));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int offset = 28 * (All.Count % 8);   // cascade (shouldCascadeWindows)
        AppWindow.MoveAndResize(new RectInt32(
            area.X + Math.Max(0, (area.Width - size.Width) / 2) + Scaled(offset),
            area.Y + Math.Max(0, (area.Height - size.Height) / 2) + Scaled(offset),
            Math.Min(size.Width, area.Width), Math.Min(size.Height, area.Height)));
    }

    // MARK: Document

    private void ShowEmpty()
    {
        BuildUi();
        var open = new Button { Content = "Open…", HorizontalAlignment = HorizontalAlignment.Center };
        open.Click += async (_, _) => await OpenWithPicker();
        ContentHost.Children.Clear();
        ContentHost.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Spacing = 12,
            Children = { new TextBlock { Text = "Open an image or PDF document to view or edit it.", HorizontalAlignment = HorizontalAlignment.Center }, open },
        });
        UpdateTitle();
        RefreshCommands();
    }

    public void ShowDocument(ImageDocument doc) => AddMember(new GroupMember(doc));

    /// <summary>Title: file name (plus "Edited"); subtitle: "W × H" or "i of n · W × H" (ImageContentController.subtitle).</summary>
    private void UpdateTitle()
    {
        RefreshTabs();
        if (_group.Current is not { } member)
        {
            Title = AppTitleBar.Title = "OpenPreview";
            AppTitleBar.Subtitle = "";
            QueueTitleBarFit();
            return;
        }
        Title = member.DisplayName;
        AppTitleBar.Title = member.IsEdited ? $"{member.DisplayName} — Edited" : member.DisplayName;
        AppTitleBar.Subtitle = _group.Subtitle ?? (member.IsPdf ? PdfEdit?.Subtitle ?? "" : Subtitle(member.Image!));
        QueueTitleBarFit();
    }

    internal static string Subtitle(ImageDocument doc)
    {
        if (doc.CurrentFrame is not { } f) return "";
        var size = $"{(int)f.PixelSize.Width} × {(int)f.PixelSize.Height}";
        return doc.Frames.Count > 1 ? $"{doc.CurrentIndex + 1} of {doc.Frames.Count} · {size}" : size;
    }

    private void GoToPage(int index)
    {
        if (Document is not { } doc || index < 0 || index >= doc.Frames.Count || index == doc.CurrentIndex) return;
        View?.Editor.ClearSelection();
        doc.CurrentIndex = index;
    }

    /// <summary>Page keys for multi-page images.</summary>
    private void OnViewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || Document is not { } doc) return;
        int target = e.Key switch
        {
            VirtualKey.PageDown => doc.CurrentIndex + 1,
            VirtualKey.PageUp => doc.CurrentIndex - 1,
            VirtualKey.Home => 0,
            VirtualKey.End => doc.Frames.Count - 1,
            _ => -1,
        };
        if (target < 0) return;
        GoToPage(Math.Clamp(target, 0, doc.Frames.Count - 1));
        e.Handled = true;
    }

    // MARK: Commands

    private ImageEditor? Editor => View?.Editor;
    private bool HasDoc => Document is not null && View is not null;

    private void Add(AppCommand c) => _commands[c.Id] = c;

    /// <summary>Menu bar, toolbar and markup bar for the content (rebuilt when an empty window gets a document).</summary>
    private void BuildUi()
    {
        _commands.Clear();
        _menuItems.Clear();
        _toolbarItems.Clear();
        _markupButton = null;
        _signatureMenu = null;
        MainMenuBar.Items.Clear();
        LeftTools.Children.Clear();
        RightTools.Children.Clear();

        _markupBar = new MarkupBar(Tools, _signatures, pdf: Pdf is not null);
        _markupBar.CreateSignatureRequested += async (_, _) => await CreateSignature();
        _markupBar.ManageSignaturesRequested += async (_, _) => await Dialogs.ManageSignatures(Content.XamlRoot, _signatures);
        _markupBar.CommandRequested += id => Perform(id);
        MarkupBarHost.Child = _markupBar;

        AddCommonCommands();
        AddGroupCommands();
        AddTabCommands();
        if (Pdf is not null)
        {
            BuildPdfCommands();
            BuildPdfToolbar();
            BuildPdfMenu();
        }
        else if (Document is not null)
        {
            BuildCommands();
            BuildToolbar();
            BuildMenu();
        }
        else
        {
            MainMenuBar.Items.Add(Menu("File", [.. FileOpenItems(), Sep(), Item("showPreferences")]));
            MainMenuBar.Items.Add(Menu("Help", Item("showAbout")));
        }
        RefreshCommands();
        QueueTitleBarFit();
    }

    private void AddCommonCommands()
    {
        Add(new() { Id = "openDocument", Text = "Open…", Execute = () => _ = OpenWithPicker(), Keys = [(VirtualKey.O, Ctrl)] });
        Add(new() { Id = "performClose", Text = "Close Window", Execute = () => _ = RequestCloseAsync(), Keys = [(VirtualKey.W, Ctrl | Shift)] });
        Add(new() { Id = "showPreferences", Text = "Settings…", Execute = () => SettingsWindow.ShowShared(_prefs), Keys = [(OemComma, Ctrl)] });
        // Windows convention (macOS has "About Preview" in its application menu); shows the version, see AppVersion.
        Add(new()
        {
            Id = "showAbout", Text = "About OpenPreview",
            Execute = () => { SettingsWindow.ShowShared(_prefs); SettingsWindow.Open?.SelectPane("About"); },
        });
        Add(new()
        {
            Id = "toggleMarkupToolbar", Text = "Show Markup Toolbar", Execute = ToggleMarkupToolbar, CanExecute = () => HasDoc || HasPdf,
            DynamicText = () => MarkupBarVisible ? "Hide Markup Toolbar" : "Show Markup Toolbar", Keys = [(VirtualKey.A, Ctrl | Shift)],
        });
        Add(new()
        {
            Id = "showInspector", Text = "Show Inspector", Execute = () => InspectorPanel.Shared.Toggle(this),
            DynamicText = () => InspectorPanel.IfCreated?.IsShown == true ? "Hide Inspector" : "Show Inspector", Keys = [(VirtualKey.I, Ctrl)],
        });
        Add(new() { Id = "createSignature", Text = "Create Signature…", Execute = () => _ = CreateSignature(), CanExecute = () => HasDoc || HasPdf });
        Add(new() { Id = "manageSignatures", Text = "Manage Signatures…", Execute = () => _ = Dialogs.ManageSignatures(Content.XamlRoot, _signatures), CanExecute = () => _signatures.Signatures.Count > 0 });
    }

    private void BuildCommands()
    {
        Add(new() { Id = "saveDocument", Text = "Save", Execute = () => _ = SaveAsync(), CanExecute = () => HasDoc, Keys = [(VirtualKey.S, Ctrl)] });
        Add(new() { Id = "saveDocumentAs", Text = "Save As…", Execute = () => _ = SaveAsAsync(), CanExecute = () => HasDoc, Keys = [(VirtualKey.S, Ctrl | Shift)] });

        Add(new()
        {
            Id = "undo", Text = "Undo", Execute = () => { Editor?.EndTextEditing(); Document?.Undo(); },
            CanExecute = () => Document?.UndoManager.CanUndo ?? false, DynamicText = () => Document?.UndoManager.UndoMenuTitle ?? "Undo",
            Keys = [(VirtualKey.Z, Ctrl)],
        });
        Add(new()
        {
            Id = "redo", Text = "Redo", Execute = () => Document?.Redo(),
            CanExecute = () => Document?.UndoManager.CanRedo ?? false, DynamicText = () => Document?.UndoManager.RedoMenuTitle ?? "Redo",
            Keys = [(VirtualKey.Y, Ctrl), (VirtualKey.Z, Ctrl | Shift)],
        });
        Add(new() { Id = "cut", Text = "Cut", Execute = Cut, CanExecute = () => Editor?.CanDelete ?? false, Keys = [(VirtualKey.X, Ctrl)] });
        Add(new() { Id = "copy", Text = "Copy", Execute = Copy, CanExecute = () => HasDoc, Keys = [(VirtualKey.C, Ctrl)] });
        Add(new() { Id = "paste", Text = "Paste", Execute = Paste, CanExecute = () => HasDoc && ImageClipboard.HasImage(), Keys = [(VirtualKey.V, Ctrl)] });
        // Delete has no key equivalent in Preview's menu; the canvas handles the Delete and Backspace keys.
        Add(new() { Id = "delete", Text = "Delete", Execute = () => Editor?.DeleteSelection(), CanExecute = () => Editor?.CanDelete ?? false });
        Add(new() { Id = "selectAll", Text = "Select All", Execute = () => Editor?.SelectAll(), CanExecute = () => HasDoc, Keys = [(VirtualKey.A, Ctrl)] });
        Add(new() { Id = "deselectAll", Text = "Deselect", Execute = () => Editor?.DeselectAll(), CanExecute = () => Editor?.CanUseSelection ?? false });
        Add(new() { Id = "invertSelection", Text = "Invert Selection", Execute = () => Editor?.InvertSelection(), CanExecute = () => Editor?.CanUseSelection ?? false, Keys = [(VirtualKey.I, Ctrl | Shift)] });

        Add(new()
        {
            Id = "toggleImageBackground", Text = "Show Image Background", Execute = () => _prefs.ShowImageBackground = !_prefs.ShowImageBackground,
            IsChecked = () => _prefs.ShowImageBackground, Keys = [(VirtualKey.B, Ctrl | Alt)],
        });
        Add(new() { Id = "zoomToActualSize", Text = "Actual Size", Execute = () => View?.Viewport.ZoomToActualSize(), CanExecute = () => HasDoc, Keys = [(VirtualKey.Number0, Ctrl), (VirtualKey.NumberPad0, Ctrl)] });
        Add(new() { Id = "zoomToFit", Text = "Zoom to Fit", Execute = () => View?.Viewport.ZoomToFit(), CanExecute = () => HasDoc, Keys = [(VirtualKey.Number9, Ctrl), (VirtualKey.NumberPad9, Ctrl)] });
        Add(new() { Id = "zoomIn", Text = "Zoom In", Execute = () => View?.Viewport.ZoomIn(), CanExecute = () => View?.Viewport.CanZoomIn ?? false, Keys = [(OemPlus, Ctrl), (VirtualKey.Add, Ctrl)], KeyText = "Ctrl++" });
        Add(new() { Id = "zoomOut", Text = "Zoom Out", Execute = () => View?.Viewport.ZoomOut(), CanExecute = () => View?.Viewport.CanZoomOut ?? false, Keys = [(OemMinus, Ctrl), (VirtualKey.Subtract, Ctrl)], KeyText = "Ctrl+-" });
        Add(new() { Id = "zoomToSelection", Text = "Zoom to Selection", Execute = ZoomToSelection, CanExecute = () => Editor?.CanUseSelection ?? false, Keys = [(VirtualKey.Multiply, Ctrl)], KeyText = "Ctrl+*" });

        Add(new()
        {
            Id = "toggleMagnifier", Text = "Show Magnifier", Execute = () => Editor?.ToggleMagnifier(), CanExecute = () => HasDoc,
            DynamicText = () => Editor?.MagnifierOn == true ? "Hide Magnifier" : "Show Magnifier", Keys = [(OemTilde, Ctrl)], KeyText = "Ctrl+`",
        });
        Add(new() { Id = "showAdjustColor", Text = "Adjust Color…", Execute = () => AdjustColorPanel.Shared.Show(this), CanExecute = () => HasDoc, Keys = [(VirtualKey.C, Ctrl | Alt)] });
        Add(new() { Id = "showAdjustSize", Text = "Adjust Size…", Execute = () => _ = AdjustSizeAsync(), CanExecute = () => HasDoc });
        Add(new() { Id = "assignProfile", Text = "Assign Profile…", Execute = () => _ = AssignProfileAsync(), CanExecute = () => HasDoc });
        Add(new() { Id = "showLocationInfo", Text = "Show Location Info", Execute = () => _ = ShowLocationAsync(), CanExecute = () => HasDoc });
        Add(new() { Id = "exportDocument", Text = "Export As…", Execute = () => _ = ExportAsync(), CanExecute = () => HasDoc });
        Add(new() { Id = "exportAsPDF", Text = "Export as PDF…", Execute = () => _ = ExportAsPdfAsync(), CanExecute = () => HasDoc });

        AddTool("selectRectangularSelectionTool", "Rectangular Selection", Tool.RectangularSelection, ensureBar: false);
        AddTool("selectEllipticalSelectionTool", "Elliptical Selection", Tool.EllipticalSelection, ensureBar: false);
        AddTool("selectLassoTool", "Lasso Selection", Tool.Lasso, ensureBar: true);
        AddTool("selectSmartLassoTool", "Smart Lasso Selection", Tool.SmartLasso, ensureBar: true);
        AddTool("selectInstantAlphaTool", "Instant Alpha", Tool.InstantAlpha, ensureBar: true);
        AddTool("selectSketchTool", "Sketch", Tool.Sketch, ensureBar: true);
        foreach (var k in AnnotateShapes)
            AddTool($"selectShapeTool:{k}", k.Title(), Tool.Shape(k), ensureBar: true);

        Add(new() { Id = "rotateLeft", Text = "Rotate Left", Execute = () => Editor?.RotateLeft(), CanExecute = () => HasDoc, Keys = [(VirtualKey.L, Ctrl)] });
        Add(new() { Id = "rotateRight", Text = "Rotate Right", Execute = () => Editor?.RotateRight(), CanExecute = () => HasDoc, Keys = [(VirtualKey.R, Ctrl)] });
        Add(new() { Id = "flipHorizontal", Text = "Flip Horizontal", Execute = () => Editor?.FlipHorizontal(), CanExecute = () => HasDoc });
        Add(new() { Id = "flipVertical", Text = "Flip Vertical", Execute = () => Editor?.FlipVertical(), CanExecute = () => HasDoc });
        Add(new() { Id = "cropToSelection", Text = "Crop", Execute = () => Editor?.CropToSelection(), CanExecute = () => Editor?.CanUseSelection ?? false, Keys = [(VirtualKey.K, Ctrl)] });
        // Remove Background is hidden: Windows has no foreground-segmentation API (an ONNX model needs the user's OK).

        Add(new() { Id = "share", Text = "Share…", Execute = Share, CanExecute = () => HasDoc });
        Add(new() { Id = "goToNextPage", Text = "Next Page", Execute = () => GoToPage((Document?.CurrentIndex ?? 0) + 1), CanExecute = () => Document is { } d && d.CurrentIndex < d.Frames.Count - 1 });
        Add(new() { Id = "goToPreviousPage", Text = "Previous Page", Execute = () => GoToPage((Document?.CurrentIndex ?? 0) - 1), CanExecute = () => Document is { CurrentIndex: > 0 } });
    }

    /// <summary>Tools › Annotate shapes for images (Preview's Annotate menu minus the PDF-only items).</summary>
    private static readonly MarkupKind[] AnnotateShapes =
        [MarkupKind.Arrow, MarkupKind.Line, MarkupKind.Loupe, MarkupKind.Mask, MarkupKind.Oval, MarkupKind.Rectangle,
         MarkupKind.RoundedRectangle, MarkupKind.SpeechBubble, MarkupKind.Star, MarkupKind.Text];

    /// <summary>The selection tool of the content: text for PDF, a rectangle for images.</summary>
    private Tool DefaultTool => Pdf is null ? Tool.RectangularSelection : Tool.TextSelection;

    private void AddTool(string id, string text, Tool tool, bool ensureBar) => Add(new()
    {
        Id = id, Text = text, CanExecute = () => HasDoc || HasPdf, IsChecked = () => Tools.Tool == tool,
        Execute = () => Choose(tool, ensureBar),
    });

    /// <summary>choose(_:): picking the active creation tool again returns to the selection tool.</summary>
    private void Choose(Tool tool, bool ensureBar)
    {
        if (ensureBar) EnsureMarkupBarVisible();
        Tools.Tool = Tools.Tool == tool && tool.IsCreation ? DefaultTool : tool;
    }

    internal bool Perform(string id)
    {
        if (!_commands.TryGetValue(id, out var c)) return false;
        Run(c);
        return true;
    }

    private void Run(AppCommand c)
    {
        if (!c.CanExecute())
        {
            ViewInput.Beep();
            return;
        }
        if (ContactSheetShown && c.Id is "zoomIn" or "zoomOut") _contactSheet!.Zoom(c.Id == "zoomIn" ? 1.3 : 1 / 1.3);
        else c.Execute();
        RefreshCommands();
    }

    public void RefreshCommands()
    {
        if (_windowClosed) return;   // Run() refreshes after a command, and the command may have closed the window
        foreach (var (item, c) in _menuItems)
        {
            item.IsEnabled = c.CanExecute();
            if (c.DynamicText is { } t) item.Text = t();
            if (c.IsChecked is { } check && item is ToggleMenuFlyoutItem toggle) toggle.IsChecked = check();
        }
        foreach (var (control, c) in _toolbarItems) control.IsEnabled = c.CanExecute();
        if (_markupButton is not null) _markupButton.IsChecked = MarkupBarVisible;
        RefreshPdfToolbar();
    }

    private void OnToolChange(ToolChange change)
    {
        switch (change)
        {
            case ToolChange.Tool: Editor?.ToolChanged(); PdfEdit?.ToolChanged(); break;
            case ToolChange.Style: Editor?.StyleChanged(); PdfEdit?.StyleChanged(); break;
        }
        _markupBar.Refresh();
        RefreshCommands();
    }

    private void ToggleMarkupToolbar()
    {
        bool show = !MarkupBarVisible;
        MarkupBarHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) Tools.Tool = DefaultTool;
        RefreshCommands();
    }

    private void EnsureMarkupBarVisible()
    {
        if (!MarkupBarVisible) ToggleMarkupToolbar();
    }

    private void ZoomToSelection()
    {
        if (Editor?.Selection?.Bounds is not { } sel || sel.IsNull || sel.Width <= 0 || sel.Height <= 0) { View?.Beep(); return; }
        View!.Viewport.ZoomToSelection(sel);
    }

    // MARK: Menu bar and toolbar

    private MenuFlyoutItem Item(string id)
    {
        var c = _commands[id];
        MenuFlyoutItem item = c.IsChecked is not null ? new ToggleMenuFlyoutItem() : new MenuFlyoutItem();
        item.Text = c.Text;
        item.Click += (_, _) => Run(c);
        foreach (var (key, mods) in c.Keys)
        {
            var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
            // Keys typed in the inline text editor stay with the text box (its own copy, paste, undo, select all).
            acc.Invoked += (_, e) =>
            {
                if (FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox or PasswordBox) { e.Handled = false; return; }
                e.Handled = true;
                Run(c);
            };
            item.KeyboardAccelerators.Add(acc);
        }
        if (c.KeyText is { } kt) item.KeyboardAcceleratorTextOverride = kt;
        _menuItems.Add((item, c));
        return item;
    }

    private static MenuFlyoutSeparator Sep() => new();

    private MenuBarItem Menu(string title, params MenuFlyoutItemBase[] items)
    {
        var m = new MenuBarItem { Title = title };
        foreach (var i in items) m.Items.Add(i);
        return m;
    }

    private void BuildMenu()
    {
        MainMenuBar.Items.Add(Menu("File", [.. FileOpenItems(), Sep(), .. FileSaveItems(), Sep(),
            Item("exportDocument"), Item("exportAsPDF"), Sep(), Item("printDocument"), Sep(), Item("showPreferences")]));
        MainMenuBar.Items.Add(Menu("Edit", Item("undo"), Item("redo"), Sep(), Item("cut"), Item("copy"), Item("paste"), Item("delete"),
            Item("selectAll"), Item("invertSelection"), Sep(), Item("moveDocumentToTrash")));
        MainMenuBar.Items.Add(Menu("View", [.. SidebarMenuItems(), Sep(), Item("toggleImageBackground"), Sep(), Item("zoomToActualSize"),
            Item("zoomToFit"), Item("zoomIn"), Item("zoomOut"), Item("zoomToSelection"), Sep(), Item("toggleMarkupToolbar"), Item("toggleFullScreen")]));
        MainMenuBar.Items.Add(Menu("Go", [.. GoMenuItems()]));

        var signature = new MenuFlyoutSubItem { Text = "Signature" };
        var annotate = new MenuFlyoutSubItem { Text = "Annotate" };
        annotate.Items.Add(signature);
        foreach (var k in AnnotateShapes) annotate.Items.Add(Item($"selectShapeTool:{k}"));
        annotate.Items.Add(Item("selectSketchTool"));
        _signatureMenu = signature;
        FillSignatureMenu(signature);

        MainMenuBar.Items.Add(Menu("Tools", Item("showInspector"), Item("toggleMagnifier"), Sep(), Item("showAdjustColor"), Item("showAdjustSize"), Sep(),
            Item("selectRectangularSelectionTool"), Item("selectEllipticalSelectionTool"), Item("selectLassoTool"), Item("selectSmartLassoTool"),
            Item("selectInstantAlphaTool"), Sep(), annotate, Sep(),
            Item("rotateLeft"), Item("rotateRight"), Item("flipHorizontal"), Item("flipVertical"), Item("cropToSelection"), Sep(),
            Item("assignProfile"), Item("showLocationInfo")));
        MainMenuBar.Items.Add(WindowMenu());
        MainMenuBar.Items.Add(Menu("Help", Item("showAbout")));
        RefreshCommands();
    }

    private void OnSignaturesChanged(object? sender, EventArgs e)
    {
        if (_signatureMenu is { } menu) FillSignatureMenu(menu);
    }

    private void FillSignatureMenu(MenuFlyoutSubItem menu)
    {
        foreach (var old in menu.Items.OfType<MenuFlyoutItem>()) _menuItems.RemoveAll(x => x.Item == old);
        menu.Items.Clear();
        for (int i = 0; i < _signatures.Signatures.Count; i++)
        {
            int index = i;
            var item = new MenuFlyoutItem { Text = $"Signature {i + 1}" };
            item.Click += (_, _) => Choose(Tool.Signature(index), ensureBar: true);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("createSignature"));
        menu.Items.Add(Item("manageSignatures"));
        RefreshCommands();
    }

    /// <summary>Borderless title-bar buttons: transparent unless hovered, pressed or (toggles) checked.</summary>
    private static void Flatten(Control b)
    {
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        b.Background = clear;
        b.BorderThickness = new Thickness(0);
        foreach (var key in (string[])["ButtonBackground", "ButtonBackgroundDisabled", "ButtonBorderBrush", "ButtonBorderBrushDisabled",
                                       "ToggleButtonBackground", "ToggleButtonBackgroundDisabled", "ToggleButtonBorderBrush"])
            b.Resources[key] = clear;
    }

    private Button ToolbarButton(string glyph, string tip, string? commandId, Action? click = null)
    {
        var b = new Button { Content = Icons.Glyph(glyph), Padding = new Thickness(9, 6, 9, 6) };
        Flatten(b);
        ToolTipService.SetToolTip(b, tip);
        AutomationProperties.SetName(b, tip);
        if (commandId is not null)
        {
            var c = _commands[commandId];
            b.Click += (_, _) => Run(c);
            _toolbarItems.Add((b, c));
        }
        else if (click is not null)
        {
            b.Click += (_, _) => click();
        }
        return b;
    }

    /// <summary>The View button with the sidebar modes (M7) and the given layout items.</summary>
    private void AddViewButton(params MenuFlyoutItemBase[] layouts)
    {
        var view = new DropDownButton { Content = Icons.Glyph(""), Padding = new Thickness(8, 6, 8, 6) };
        Flatten(view);
        ToolTipService.SetToolTip(view, "Change how the document is displayed");
        AutomationProperties.SetName(view, "View");
        var viewMenu = new MenuFlyout();
        foreach (var id in SidebarCommandIds) viewMenu.Items.Add(CommandItem(id));
        viewMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in layouts) viewMenu.Items.Add(item);
        view.Flyout = viewMenu;
        LeftTools.Children.Add(view);
    }

    private void AddInspectorZoomShare()
    {
        RightTools.Children.Add(ToolbarButton("", "Inspector", "showInspector"));
        var zoom = new StackPanel { Orientation = Orientation.Horizontal };
        zoom.Children.Add(ToolbarButton("", "Zoom Out", "zoomOut"));
        zoom.Children.Add(ToolbarButton("", "Zoom In", "zoomIn"));
        RightTools.Children.Add(zoom);
        RightTools.Children.Add(ToolbarButton("", "Share", "share"));
        RightTools.Children.Add(new Border { Width = 16 });
    }

    private void AddRotateButton()
    {
        // Rotate turns left (rotate.left); the Segoe glyph turns clockwise, so it is mirrored.
        var rotate = ToolbarButton("", "Rotate", "rotateLeft");
        ((FrameworkElement)rotate.Content).RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        ((FrameworkElement)rotate.Content).RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = -1 };
        RightTools.Children.Add(rotate);
    }

    private void AddMarkupButton()
    {
        _markupButton = new ToggleButton { Content = Icons.Glyph(""), Padding = new Thickness(9, 6, 9, 6) };
        Flatten(_markupButton);
        ToolTipService.SetToolTip(_markupButton, "Markup");
        AutomationProperties.SetName(_markupButton, "Markup");
        _markupButton.Click += (_, _) => Run(_commands["toggleMarkupToolbar"]);
        _markupButton.IsChecked = MarkupBarVisible;
        RightTools.Children.Add(_markupButton);
    }

    /// <summary>Image toolbar (default items of DocumentWindowController.toolbarDefaultItemIdentifiers).</summary>
    private void BuildToolbar()
    {
        AddViewButton(new MenuFlyoutItem { Text = "Continuous Scroll", IsEnabled = false },
            new MenuFlyoutItem { Text = "Single Page", IsEnabled = false }, new MenuFlyoutItem { Text = "Two Pages", IsEnabled = false });
        AddInspectorZoomShare();
        AddRotateButton();
        AddMarkupButton();
    }

    // MARK: Clipboard and sharing

    private void Copy()
    {
        if (Editor?.CopyImage() is { } img) ImageClipboard.Copy(Hwnd, img, Document!.Codec);
    }

    private void Cut()
    {
        if (Editor is not { } e) return;
        if (e.Cut() is { } img) ImageClipboard.Copy(Hwnd, img, Document!.Codec);
    }

    private void Paste()
    {
        if (Document is null || Editor is not { } e) return;
        if (ImageClipboard.Paste(Hwnd, Document.Codec) is { } p) e.PasteImage(p.Image, p.Png);
        else View?.Beep();
    }

    private void Share()
    {
        if (Pdf is { } pdf) ShareService.Share(Hwnd, pdf);
        else if (Document is { } doc) ShareService.Share(Hwnd, doc);
    }

    // MARK: Panels and sheets (M4)

    private async Task AdjustSizeAsync()
    {
        if (Document is not { } doc) return;
        Editor?.EndTextEditing();
        long? size = doc.FilePath is { } p && File.Exists(p) ? new FileInfo(p).Length : null;
        await PanelDialogs.AdjustSize(Content.XamlRoot, doc, size);
    }

    private async Task AssignProfileAsync()
    {
        if (Document is not { } doc) return;
        if (await PanelDialogs.AssignProfile(Content.XamlRoot) is { } profile && !doc.Edit("Assign Profile", f => f.Assign(profile)))
            View?.Beep();
    }

    /// <summary>
    /// Show Location Info: Preview opens Maps at the photo's coordinates; Windows has no Maps app any more, so the
    /// location opens on OpenStreetMap in the browser (inferred substitute).
    /// </summary>
    private async Task ShowLocationAsync()
    {
        if (Document?.CurrentFrame is not { } f) return;
        if (InspectorModel.Location(f) is not { } loc)
        {
            await PanelDialogs.NoLocation(Content.XamlRoot);
            return;
        }
        string lat = loc.Latitude.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        string lon = loc.Longitude.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        await Launcher.LaunchUriAsync(new Uri($"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=15/{lat}/{lon}"));
    }

    /// <summary>File › Export As…: format and quality, then the save dialog; the document itself is unchanged.</summary>
    private async Task ExportAsync()
    {
        if (Document is not { } doc) return;
        Editor?.EndTextEditing();
        if (await PanelDialogs.ExportOptions(Content.XamlRoot, doc) is not { } options) return;
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(doc.DisplayName) };
        var name = doc.Codec.ExportFormats.FirstOrDefault(f => f.Identifier == options.Type)?.Name ?? options.Type;
        picker.FileTypeChoices.Add(name, s_extensions.TryGetValue(options.Type, out var ext) ? ext.ToList() : [".png"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await ExportTo(doc, file.Path, options.Type, options.Quality);
    }

    /// <summary>File › Export as PDF…: straight to the save dialog (one page per image).</summary>
    private async Task ExportAsPdfAsync()
    {
        if (Document is not { } doc) return;
        Editor?.EndTextEditing();
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(doc.DisplayName) };
        picker.FileTypeChoices.Add("PDF", [".pdf"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await ExportTo(doc, file.Path, PdfExportCodec.PdfType, null);
    }

    private async Task ExportTo(ImageDocument doc, string path, string type, double? quality)
    {
        try
        {
            doc.Export(path, type, quality);
        }
        catch (Exception e) when (e is PreviewException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{doc.DisplayName}” couldn’t be exported.", e.Message);
        }
    }

    private async Task CreateSignature()
    {
        if (await Dialogs.CreateSignature(Content.XamlRoot) is { } sig)
        {
            int index = _signatures.Add(sig);
            EnsureMarkupBarVisible();
            Tools.Tool = Tool.Signature(index);
        }
    }

    // MARK: Files

    private async Task OpenWithPicker(bool asTabs = false)
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail, SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) await OpenPaths(files.Select(f => f.Path).ToList(), asTabs);
    }

    internal Task OpenPath(string path) => OpenPaths([path]);

    /// <summary>
    /// Files opened together share one window unless "Open each file in its own window" is on (openGroup in
    /// DocumentController.swift). This window takes them when it is empty, or as tabs when "Open documents in tabs" is on
    /// or <paramref name="asTabs"/> asks for it (New Tab, "+", files handed over from Explorer).
    /// </summary>
    internal async Task OpenPaths(IReadOnlyList<string> paths, bool asTabs = false)
    {
        var members = new List<GroupMember>();
        bool joinThisWindow = OpenRouting.AddAsTabs(_prefs.OpenDocumentsInTabs, _prefs.OpenEachFileInOwnWindow, asTabs);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // As tabs, a file that is open already (in any window) is shown instead of being opened twice.
            if (joinThisWindow && FindOpenFile(path) is var (window, index))
            {
                window.SwitchTo(index);
                if (window != this) window.BringToFront();
                continue;
            }
            try
            {
                members.Add(await LoadMember(path));
                _prefs.AddRecentFile(Path.GetFullPath(path));
            }
            catch (Exception e) when (e is PreviewException or PdfException or IOException or UnauthorizedAccessException)
            {
                await WhenLoaded();
                await Dialogs.ShowError(Content.XamlRoot, $"The file “{Path.GetFileName(path)}” couldn’t be opened.", e.Message);
            }
        }
        if (members.Count == 0) return;
        bool together = !_prefs.OpenEachFileInOwnWindow || asTabs;
        bool wasEmpty = _group.Members.Count == 0;
        DocumentWindow? target = wasEmpty || joinThisWindow ? this : null;
        foreach (var member in members)
        {
            if (target is null)
            {
                target = new DocumentWindow(null, _prefs, _signatures);
                target.Activate();
            }
            target.AddMember(member);
            if (!together) target = null;
        }
        // The sidebar lists the documents of a group (not when tabs are added to a window that is already showing documents).
        if (together && members.Count > 1 && target is not null && (target != this || wasEmpty)) target.ShowSidebar(SidebarMode.Thumbnails);
        // A new tab is shown at once (the first of several).
        if (!wasEmpty && target == this) SwitchTo(_group.IndexOf(members[0]));
    }

    private async Task<GroupMember> LoadMember(string path) => await Task.Run(() => IsPdf(path)
        ? new GroupMember(PdfDocumentModel.Open(path, _prefs, App.Codec))
        : new GroupMember(ImageDocument.Open(path, App.Codec)));

    /// <summary>The PDF header may follow a few other bytes.</summary>
    private static bool IsPdf(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[1024];
        int n = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return head.AsSpan(0, n).IndexOf("%PDF-"u8) >= 0;
    }

    /// <summary>Dialogs need the window's XamlRoot, which exists once the content is loaded.</summary>
    private Task WhenLoaded()
    {
        if (Content.XamlRoot is not null) return Task.CompletedTask;
        var tcs = new TaskCompletionSource();
        Root.Loaded += (_, _) => tcs.TrySetResult();
        return tcs.Task;
    }

    /// <summary>Save: in place when the file's own type is writable, otherwise Save As.</summary>
    internal async Task<bool> SaveAsync()
    {
        if (Pdf is not null) return await SavePdfAsync();
        if (Document is not { } doc) return false;
        Editor?.EndTextEditing();
        if (!doc.CanSaveInPlace) return await SaveAsAsync();
        try
        {
            doc.Save();
            if (doc.FilePath is { } saved) Versions.Forget(saved);
            UpdateTitle();
            return true;
        }
        catch (Exception e) when (e is PreviewException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{doc.DisplayName}” couldn’t be saved.", e.Message);
            return false;
        }
    }

    private static readonly Dictionary<string, string[]> s_extensions = new()
    {
        ["public.heic"] = [".heic"], ["public.jpeg"] = [".jpg", ".jpeg"], ["public.png"] = [".png"], ["public.tiff"] = [".tiff", ".tif"],
        ["com.compuserve.gif"] = [".gif"], ["com.microsoft.bmp"] = [".bmp"], [PdfExportCodec.PdfType] = [".pdf"],
    };

    private async Task<bool> SaveAsAsync()
    {
        if (Pdf is not null) return await SavePdfAsAsync();
        if (Document is not { } doc) return false;
        Editor?.EndTextEditing();
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(doc.DisplayName) };
        var types = doc.WritableTypes(SaveOperation.SaveAs);
        var names = new Dictionary<string, string>();
        foreach (var t in types)
        {
            if (!s_extensions.TryGetValue(t, out var ext)) continue;
            var name = doc.Codec.ExportFormats.FirstOrDefault(f => f.Identifier == t)?.Name ?? t;
            picker.FileTypeChoices.Add(name, ext.ToList());
            names[name] = t;
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return false;
        var type = s_extensions.FirstOrDefault(kv => kv.Value.Contains(Path.GetExtension(file.Path).ToLowerInvariant())).Key ?? types[0];
        try
        {
            doc.SaveAs(file.Path, type);
            UpdateTitle();
            return true;
        }
        catch (Exception e) when (e is PreviewException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowError(Content.XamlRoot, $"The document “{doc.DisplayName}” couldn’t be saved.", e.Message);
            return false;
        }
    }

    /// <summary>Close button and Alt+F4: unsaved changes are autosaved or asked about first.</summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_closeConfirmed) return;
        EndEditing();
        if (!_group.Members.Any(m => m.IsEdited || m.FilePath is null))
        {
            SaveViewStates();
            return;
        }
        e.Cancel = true;
        _ = RequestCloseAsync();
    }

    /// <summary>
    /// Close Window (and the close button). Window.Close() does not raise AppWindow.Closing, so every close goes through
    /// here.
    /// </summary>
    internal async Task RequestCloseAsync()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            EndEditing();
            foreach (var member in _group.Members.ToList())
                if (!await PrepareCloseAsync(member)) return;
            SaveViewStates();
            CloseWindow();
        }
        finally
        {
            _closing = false;
        }
    }

    private bool _closing;
    private bool _windowClosed;

    /// <summary>Closes without asking (the documents were dealt with). Commands that closed their window must not refresh it afterwards.</summary>
    private void CloseWindow()
    {
        _windowClosed = true;
        _closeConfirmed = true;
        Close();
    }

    /// <summary>Snapshot mode: close without prompting.</summary>
    internal void ForceClose()
    {
        CloseWindow();
    }
}
