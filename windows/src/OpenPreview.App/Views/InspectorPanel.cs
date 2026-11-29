using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using OpenPreview.Editing;
using OpenPreview.Pdf;
using PreviewCore;
using Windows.System;

namespace OpenPreview.Views;

/// <summary>
/// Tools › Show Inspector (InspectorController in Inspector.swift): icon tabs General Info, More Info, Keywords and
/// Annotations for images; General Info, Keywords, Encryption, Crop and Annotations for PDF documents. Window title
/// "&lt;tab&gt; Inspector"; "No document" without a window. Follows the active window and remembers the selected tab
/// (OPInspectorSelectedTab, PVInspectorTabForMetaData).
/// </summary>
internal sealed partial class InspectorPanel : PanelWindow
{
    private const string TabKey = "OPInspectorSelectedTab", MetaTabKey = "PVInspectorTabForMetaData";
    private static InspectorPanel? s_shared;

    public static InspectorPanel Shared => s_shared ??= new InspectorPanel();
    public static InspectorPanel? IfCreated => s_shared;

    private readonly Prefs _prefs;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _subTabs = new() { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _empty = new() { Text = "No document", HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7 };
    private readonly List<ToggleButton> _tabButtons = [];
    private DocumentWindow? _target;
    private ImageDocument? _document;
    private PdfDocumentModel? _pdf;
    private string _selected;
    private ListView? _keywordList;
    private bool _refreshQueued;

    private Func<string, KeywordResult> _addKeyword = _ => KeywordResult.Unchanged;
    private Func<int, string, KeywordResult> _renameKeyword = (_, _) => KeywordResult.Unchanged;
    private Func<IEnumerable<int>, bool> _removeKeywords = _ => false;
    private List<PdfAnnotationRow> _annotationRows = [];
    private TextBox? _noteEditor;

    private static readonly (string Title, string Glyph)[] Tabs =
        [("General Info", ""), ("More Info", ""), ("Keywords", ""), ("Annotations", "")];

    /// <summary>PDF tabs: General Info, Keywords, Encryption (lock), Crop (crop), Annotations.</summary>
    private static readonly (string Title, string Glyph)[] PdfTabs =
        [Tabs[0], Tabs[2], ("Encryption", "\uE72E"), ("Crop", "\uE7A8"), Tabs[3]];

    private InspectorPanel() : base("Inspector", 340, 470, resizable: true)
    {
        _prefs = App.Prefs;
        _selected = _prefs.Store.Get(TabKey) is JsonValue v && v.TryGetValue(out string? s) && Tabs.Any(t => t.Title == s) ? s! : Tabs[0].Title;
        var root = new Grid { Padding = new Thickness(10), RowSpacing = 8 };
        for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetRow(_subTabs, 1);
        Grid.SetRow(_scroll, 2);
        Grid.SetRow(_actions, 3);
        Grid.SetRow(_empty, 4);
        root.Children.Add(_tabs);
        root.Children.Add(_subTabs);
        root.Children.Add(_scroll);
        root.Children.Add(_actions);
        root.Children.Add(_empty);
        Content = root;
        BuildTabs();
    }

    public void Toggle(DocumentWindow window)
    {
        if (IsShown) { HidePanel(); return; }
        Retarget(window);
        ShowNear(window);
        Refresh();
    }

    public void Retarget(DocumentWindow? window)
    {
        var doc = window?.Document;
        var pdf = window?.Pdf;
        if (ReferenceEquals(window, _target) && ReferenceEquals(doc, _document) && ReferenceEquals(pdf, _pdf)) return;
        if (_document is not null) _document.ContentChanged -= OnDocumentChanged;
        if (_pdf is not null)
        {
            _pdf.Changed -= OnPdfChanged;
            _pdf.StateChanged -= OnDocumentChanged;
        }
        _target = window;
        _document = doc;
        _pdf = pdf;
        if (_document is not null) _document.ContentChanged += OnDocumentChanged;
        if (_pdf is not null)
        {
            _pdf.Changed += OnPdfChanged;
            _pdf.StateChanged += OnDocumentChanged;
        }
        BuildTabs();
        Refresh();
    }

    private void OnPdfChanged(object? sender, PdfDocumentChange change) => OnDocumentChanged(sender, EventArgs.Empty);

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        // Coalesce live updates (slider drags) and never rebuild under a keyword or note being typed.
        if (_refreshQueued) return;
        _refreshQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _refreshQueued = false;
            if (Content?.XamlRoot is { } root &&
                FocusManager.GetFocusedElement(root) is TextBox { Tag: "keyword" or "note" }) return;
            Refresh();
        });
    }

    /// <summary>The tab row for the current kind of document.</summary>
    private void BuildTabs()
    {
        var tabs = _pdf is not null ? PdfTabs : Tabs;
        _tabs.Children.Clear();
        _tabButtons.Clear();
        foreach (var (title, glyph) in tabs)
        {
            var b = new ToggleButton { Content = Icons.Glyph(glyph), Padding = new Thickness(12, 5, 12, 5) };
            ToolTipService.SetToolTip(b, title);
            AutomationProperties.SetName(b, title);
            b.Click += (_, _) =>
            {
                _selected = title;
                _prefs.Store.Set(TabKey, JsonValue.Create(title));
                Refresh();
            };
            _tabButtons.Add(b);
            _tabs.Children.Add(b);
        }
        if (!tabs.Any(t => t.Title == _selected)) _selected = tabs[0].Title;
    }

    public void Refresh()
    {
        _actions.Children.Clear();
        _subTabs.Children.Clear();
        _subTabs.Visibility = Visibility.Collapsed;
        _keywordList = null;
        _noteEditor = null;
        _annotationRows = [];
        bool hasDoc = _document?.CurrentFrame is not null || _pdf is not null;
        _empty.Visibility = hasDoc ? Visibility.Collapsed : Visibility.Visible;
        _tabs.Visibility = hasDoc ? Visibility.Visible : Visibility.Collapsed;
        if (!hasDoc)
        {
            Title = "Inspector";
            _scroll.Content = null;
            return;
        }
        var active = _pdf is not null ? PdfTabs : Tabs;
        for (int i = 0; i < _tabButtons.Count && i < active.Length; i++) _tabButtons[i].IsChecked = active[i].Title == _selected;
        Title = $"{_selected} Inspector";
        if (_pdf is { } pdf)
        {
            PdfTab(pdf);
            return;
        }
        var doc = _document!;
        var frame = doc.CurrentFrame!;
        switch (_selected)
        {
            case "General Info":
                _scroll.Content = Rows(InspectorModel.General(doc, Facts(doc)));
                break;
            case "More Info":
                MoreInfo(frame);
                break;
            case "Keywords":
                _addKeyword = k => InspectorModel.AddKeyword(doc, k);
                _renameKeyword = (i, k) => InspectorModel.RenameKeyword(doc, i, k);
                _removeKeywords = indexes => InspectorModel.RemoveKeywords(doc, indexes);
                Keywords(InspectorModel.Keywords(frame));
                break;
            default:
                var rows = InspectorModel.Annotations(frame);
                _scroll.Content = rows.Count == 0 ? Hint("No annotations") : Rows(rows.Select(r => (r.Type, r.Text)).ToList(), header: ("Type", "Text"));
                break;
        }
    }

    private static InspectorModel.FileFacts? Facts(ImageDocument doc) => Facts(doc.FilePath);

    private static InspectorModel.FileFacts? Facts(PdfDocumentModel doc) => Facts(doc.FilePath);

    private static InspectorModel.FileFacts? Facts(string? path)
    {
        if (path is null) return null;
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new InspectorModel.FileFacts(info.Length, info.CreationTime, info.LastWriteTime) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static TextBlock Hint(string text) => new() { Text = text, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };

    private static Grid Rows(IReadOnlyList<(string Key, string Value)> rows, (string, string)? header = null)
    {
        var g = new Grid { ColumnSpacing = 8, RowSpacing = 3 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(header is null ? 120 : 100) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var all = header is { } h ? new[] { h }.Concat(rows).ToList() : rows.ToList();
        for (int i = 0; i < all.Count; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool isHeader = header is not null && i == 0;
            var k = new TextBlock
            {
                Text = all[i].Item1, FontSize = 12, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = header is null || isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = header is null ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            var v = new TextBlock { Text = all[i].Item2, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal };
            ToolTipService.SetToolTip(k, all[i].Item1);
            Grid.SetRow(k, i);
            Grid.SetRow(v, i);
            Grid.SetColumn(v, 1);
            g.Children.Add(k);
            g.Children.Add(v);
        }
        return g;
    }

    // MARK: More Info

    private void MoreInfo(ImageFrame frame)
    {
        var groups = InspectorModel.MetadataGroups(frame);
        string saved = _prefs.Store.Get(MetaTabKey) is JsonValue v && v.TryGetValue(out string? s) ? s! : "General";
        string current = groups.Contains(saved) ? saved : groups.FirstOrDefault() ?? "General";
        foreach (var g in groups)
        {
            var b = new ToggleButton { Content = g, FontSize = 12, Padding = new Thickness(8, 3, 8, 3), IsChecked = g == current };
            b.Click += (_, _) =>
            {
                _prefs.Store.Set(MetaTabKey, JsonValue.Create(g));
                Refresh();
            };
            _subTabs.Children.Add(b);
        }
        _subTabs.Visibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var rows = InspectorModel.MetadataRows(frame, current);
        _scroll.Content = rows.Count == 0 ? Hint("No information") : Rows(rows);
        if (current == "GPS" && InspectorModel.Location(frame) is not null)
        {
            var show = new Button { Content = "Show in Maps" };
            show.Click += (_, _) => _target?.Perform("showLocationInfo");
            var remove = new Button { Content = "Remove Location Info" };
            remove.Click += (_, _) => { if (_document is { } d) InspectorModel.RemoveLocationInfo(d); Refresh(); };
            _actions.Children.Add(show);
            _actions.Children.Add(remove);
        }
    }

    // MARK: PDF tabs

    private void PdfTab(PdfDocumentModel pdf)
    {
        switch (_selected)
        {
            case "General Info":
                _scroll.Content = Rows(InspectorModel.PdfGeneral(pdf, Facts(pdf), _target?.PdfPane?.Viewport.CurrentPage ?? 0));
                break;
            case "Keywords":
                _addKeyword = k => InspectorModel.AddKeyword(pdf, k);
                _renameKeyword = (i, k) => InspectorModel.RenameKeyword(pdf, i, k);
                _removeKeywords = indexes => InspectorModel.RemoveKeywords(pdf, indexes);
                Keywords(pdf.Keywords);
                break;
            case "Encryption":
                _scroll.Content = Rows(InspectorModel.PdfEncryptionRows(pdf));
                if (!pdf.IsLocked)
                {
                    var permissions = new Button { Content = "Permissions…" };
                    permissions.Click += (_, _) => _target?.Perform("editPermissions");
                    _actions.Children.Add(permissions);
                }
                break;
            case "Crop":
                _scroll.Content = Rows(InspectorModel.PdfCrop(pdf, _target?.PdfPane?.Viewport.CurrentPage ?? 0,
                    _target?.PdfPane?.Editor.Marquee is { } m ? m.Rect : null));
                break;
            default:
                Annotations(pdf);
                break;
        }
    }

    /// <summary>Page / Type / Author / Date, with a note editor for the selected row (PVInspectorPDFAnnotations).</summary>
    private void Annotations(PdfDocumentModel pdf)
    {
        _annotationRows = InspectorModel.PdfAnnotations(pdf).ToList();
        var panel = new StackPanel { Spacing = 6 };
        if (_annotationRows.Count == 0)
        {
            panel.Children.Add(Hint("No annotations"));
        }
        else
        {
            var header = AnnotationRow(["Page", "Type", "Author", "Date"], isHeader: true);
            var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
            var format = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
            foreach (var row in _annotationRows)
                list.Items.Add(AnnotationRow([(row.Page + 1).ToString(CultureInfo.CurrentCulture), row.Type, row.Author,
                    row.Modified?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) ?? ""], isHeader: false));
            panel.Children.Add(header);
            panel.Children.Add(list);
            var note = new TextBox
            {
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, IsReadOnly = true,
                PlaceholderText = "Click to add note", Tag = "note",
            };
            _noteEditor = note;
            list.SelectionChanged += (_, _) =>
            {
                int index = list.SelectedIndex;
                bool has = index >= 0 && index < _annotationRows.Count;
                note.IsReadOnly = !has;
                note.Text = has ? pdf.Annotation(_annotationRows[index].Page, _annotationRows[index].Id)?.Contents ?? "" : "";
            };
            void Commit()
            {
                if (_noteEditor is not { IsReadOnly: false } editor || _annotationRows.Count == 0) return;
                int index = list.SelectedIndex;
                if (index < 0 || index >= _annotationRows.Count) return;
                var row = _annotationRows[index];
                if (pdf.Annotation(row.Page, row.Id) is not { } annotation || annotation.Contents == editor.Text) return;
                pdf.Change(row.Page, annotation with { Contents = editor.Text }, "Edit Note");
            }
            note.LostFocus += (_, _) => Commit();
            note.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter || !ViewInput.CurrentMods().HasFlag(KeyModifiers.Control)) return;
                e.Handled = true;
                Commit();
            };
            panel.Children.Add(note);
        }
        _scroll.Content = panel;
    }

    private static Grid AnnotationRow(IReadOnlyList<string> cells, bool isHeader)
    {
        double[] widths = [40, 90, 80, 80];
        var g = new Grid { ColumnSpacing = 6 };
        for (int i = 0; i < cells.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == cells.Count - 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i]) });
            var t = new TextBlock
            {
                Text = cells[i], FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
            };
            ToolTipService.SetToolTip(t, cells[i]);
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }

    // MARK: Keywords

    private void Keywords(IReadOnlyList<string> keywords)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Extended };
        _keywordList = list;
        foreach (var k in keywords) list.Items.Add(KeywordRow(k, isNew: false));
        var panel = new StackPanel { Spacing = 6, Children = { list } };
        if (list.Items.Count == 0) panel.Children.Add(Hint("No Keywords"));
        _scroll.Content = panel;
        var add = new Button { Content = Icons.Glyph("\uE710", 12), Padding = new Thickness(10, 5, 10, 5) };
        ToolTipService.SetToolTip(add, "Add Keyword");
        AutomationProperties.SetName(add, "Add Keyword");
        add.Click += (_, _) =>
        {
            if (panel.Children.Count > 1) panel.Children.RemoveAt(1);
            var row = KeywordRow("", isNew: true);
            list.Items.Add(row);
            BeginEditing(row);
        };
        var remove = new Button { Content = Icons.Glyph("\uE738", 12), Padding = new Thickness(10, 5, 10, 5) };
        ToolTipService.SetToolTip(remove, "Remove Keyword");
        AutomationProperties.SetName(remove, "Remove Keyword");
        remove.Click += (_, _) =>
        {
            var indexes = list.SelectedItems.Select(i => list.Items.IndexOf(i)).ToList();
            if (!_removeKeywords(indexes)) Beep();
            Refresh();
        };
        _actions.Children.Add(add);
        _actions.Children.Add(remove);
    }

    /// <summary>A keyword: text, edited in place on double-click or F2 (an editable table cell in Preview).</summary>
    private Grid KeywordRow(string keyword, bool isNew)
    {
        var text = new TextBlock { Text = keyword, VerticalAlignment = VerticalAlignment.Center };
        var box = new TextBox { Text = keyword, Tag = "keyword", PlaceholderText = "untitled keyword", Visibility = Visibility.Collapsed, MinWidth = 180 };
        var row = new Grid { Children = { text, box }, Tag = isNew };
        row.DoubleTapped += (_, _) => BeginEditing(row);
        row.KeyDown += (_, e) => { if (e.Key == VirtualKey.F2) { BeginEditing(row); e.Handled = true; } };
        bool done = false;
        void Finish(bool commit)
        {
            if (done) return;
            done = true;
            int index = _keywordList?.Items.IndexOf(row) ?? -1;
            var result = KeywordResult.Unchanged;
            if (commit) result = (bool)row.Tag! ? _addKeyword(box.Text) : _renameKeyword(index, box.Text);
            if (result == KeywordResult.Duplicate) _ = DuplicateAlert(box.Text.Trim());
            else Refresh();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { Finish(true); e.Handled = true; }
            else if (e.Key == VirtualKey.Escape) { Finish(false); e.Handled = true; }
        };
        box.LostFocus += (_, _) => Finish(true);
        return row;
    }

    private static void BeginEditing(Grid row)
    {
        var text = (TextBlock)row.Children[0];
        var box = (TextBox)row.Children[1];
        text.Visibility = Visibility.Collapsed;
        box.Visibility = Visibility.Visible;
        void Focus()
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        }
        // A row just added is not in the tree yet: focus it once it is.
        if (box.IsLoaded) Focus();
        else box.Loaded += (_, _) => Focus();
    }

    private async Task DuplicateAlert(string keyword)
    {
        var d = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Keyword “{keyword}” already exists.",
            CloseButtonText = "OK",
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        await d.ShowAsync();
        Refresh();
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);

    private static void Beep() => MessageBeep(0);

    internal string Describe()
    {
        var text = _scroll.Content is FrameworkElement fe ? string.Join(" | ", Texts(fe)) : "";
        return $"title \"{Title}\" tab {_selected} subtabs [{string.Join(",", _subTabs.Children.OfType<ToggleButton>().Select(b => b.Content))}] content {text}";
    }

    private static IEnumerable<string> Texts(DependencyObject e)
    {
        if (e is TextBlock t) { if (t.Text.Length > 0) yield return t.Text; yield break; }
        if (e is Panel p) foreach (var c in p.Children) foreach (var s in Texts(c)) yield return s;
        if (e is ItemsControl ic) foreach (var c in ic.Items.OfType<DependencyObject>()) foreach (var s in Texts(c)) yield return s;
    }

    internal void SelectTab(string title)
    {
        var tabs = _pdf is not null ? PdfTabs : Tabs;
        if (!tabs.Any(t => t.Title.Equals(title, StringComparison.OrdinalIgnoreCase))) return;
        _selected = tabs.First(t => t.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).Title;
        Refresh();
    }
}
