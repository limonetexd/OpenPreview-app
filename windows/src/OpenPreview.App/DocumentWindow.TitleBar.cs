using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using Windows.Foundation;

namespace OpenPreview;

/// <summary>Fitting the toolbar (which lives in the title bar) between the icon and the system buttons.</summary>
public sealed partial class DocumentWindow
{
    /// <summary>Width of the search box when there is room; it shrinks in a narrow window.</summary>
    internal const double SearchBoxWidth = 170;

    // Parts of the TitleBar control's template. The control lays the title out in a column of its own size, so a long file
    // name or a narrow window pushed the right tools (the search box) under the system buttons.
    private TextBlock? _titleText;
    private TextBlock? _subtitleText;
    private FrameworkElement? _titleIcon;
    private Thickness _subtitleMargin;
    private readonly HashSet<UIElement> _hiddenTools = [];
    private bool _fitQueued;

    private void SetUpTitleBarFit()
    {
        Root.SizeChanged += (_, _) => QueueTitleBarFit();
        Root.Loaded += (_, _) => QueueTitleBarFit();
    }

    /// <summary>Fits the title bar after the next layout (title, toolbar or window size changed).</summary>
    private void QueueTitleBarFit()
    {
        if (_fitQueued) return;
        _fitQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _fitQueued = false;
            FitTitleBar();
        });
    }

    /// <summary>
    /// The search box shrinks first, then a long title is trimmed, the subtitle goes and the tools disappear one by one,
    /// left to right (the ones next to the search box stay longest). They are all in the menus too. Order inferred.
    /// </summary>
    private void FitTitleBar()
    {
        if (Root.XamlRoot is not { } xaml || Root.ActualWidth <= 0) return;
        _titleText ??= FindPart<TextBlock>("PART_TitleText");
        _subtitleText ??= FindPart<TextBlock>("PART_SubtitleText");
        _titleIcon ??= FindPart<FrameworkElement>("PART_Icon");
        if (_titleText is null || _subtitleText is null || _titleIcon is null) return;
        if (_subtitleMargin == default && _subtitleText.Margin != default) _subtitleMargin = _subtitleText.Margin;

        double buttons = Root.ActualWidth - AppWindow.TitleBar.RightInset / xaml.RasterizationScale;
        double titleLeft = _titleIcon.TransformToVisual(Root).TransformPoint(new Point(_titleIcon.ActualWidth, 0)).X + 16;
        double room = buttons - titleLeft - 16 - 8;   // the template's gap before the right tools, and their right margin

        // Natural sizes: undo the last fit, then measure.
        foreach (var tool in _hiddenTools) tool.Visibility = Visibility.Visible;
        _hiddenTools.Clear();
        _titleText.MaxWidth = double.PositiveInfinity;
        _subtitleText.MaxWidth = double.PositiveInfinity;
        _subtitleText.Margin = _subtitleMargin;
        double title = NaturalWidth(_titleText);
        double subtitle = string.IsNullOrEmpty(_subtitleText.Text) ? 0 : NaturalWidth(_subtitleText) - _subtitleMargin.Left - _subtitleMargin.Right;

        var tools = new List<FrameworkElement>();
        AutoSuggestBox? search = null;
        foreach (var child in RightTools.Children.OfType<FrameworkElement>())
        {
            if (child is AutoSuggestBox box) search = box;
            else tools.Add(child);
        }
        double searchNatural = 0;
        if (search is not null)
        {
            search.Width = SearchBoxWidth;
            searchNatural = NaturalWidth(search) + RightTools.Spacing;
        }

        var plan = TitleBarFit.Compute(room, title, subtitle, [.. tools.Select(t => NaturalWidth(t) + RightTools.Spacing)], searchNatural);

        if (search is not null) search.Width = plan.Search - (searchNatural - SearchBoxWidth);
        for (int i = 0; i < plan.HiddenTools; i++)
        {
            tools[i].Visibility = Visibility.Collapsed;
            _hiddenTools.Add(tools[i]);
        }
        _titleText.MaxWidth = plan.TitleMax;
        if (subtitle > 0 && !plan.ShowSubtitle)
        {
            _subtitleText.MaxWidth = 0;
            _subtitleText.Margin = new Thickness(0);
        }
    }

    private static double NaturalWidth(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    private T? FindPart<T>(string name) where T : FrameworkElement
    {
        T? Walk(DependencyObject node)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is T element && element.Name == name) return element;
                if (Walk(child) is { } found) return found;
            }
            return null;
        }
        return Walk(AppTitleBar);
    }

    /// <summary>Where the title bar's pieces sit, in DIPs from the window's left edge (test aid for the scripted runs).</summary>
    internal string DescribeTitleBar()
    {
        double scale = Root.XamlRoot.RasterizationScale;
        double width = Root.ActualWidth;
        double buttons = width - AppWindow.TitleBar.RightInset / scale;
        Rect Where(FrameworkElement e) => e.TransformToVisual(Root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
        var left = Where(LeftTools);
        var right = Where(RightTools);
        string overlap = right.Right > buttons + 0.5 ? $", OVERLAPS the system buttons by {right.Right - buttons:0}" : ", fits";
        string title = _titleText is null ? "" : $", title {Where(_titleText).Left:0}-{Where(_titleText).Right:0}";
        string search = RightTools.Children.OfType<AutoSuggestBox>().FirstOrDefault() is { } box ? $", search {box.ActualWidth:0}" : "";
        return $"title bar: window {width:0}, system buttons from {buttons:0}{title}, left tools {left.Left:0}-{left.Right:0}, " +
               $"right tools {right.Left:0}-{right.Right:0}{search}, {_hiddenTools.Count} tools hidden{overlap}";
    }

    /// <summary>The title bar's visual tree with positions (test aid, to see what the TitleBar control is made of).</summary>
    internal string DescribeTitleBarTree()
    {
        var text = new System.Text.StringBuilder();
        void Walk(DependencyObject node, int depth)
        {
            if (depth > 9) return;
            if (node is FrameworkElement e && e.ActualWidth > 0)
            {
                var b = e.TransformToVisual(Root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
                string more = e is TextBlock t ? $" \"{t.Text}\" trim={t.TextTrimming}" : "";
                text.AppendLine($"  {new string(' ', depth * 2)}{e.GetType().Name} '{e.Name}' x {b.Left:0}-{b.Right:0}{more}");
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i), depth + 1);
        }
        Walk(AppTitleBar, 0);
        return text.ToString();
    }
}
