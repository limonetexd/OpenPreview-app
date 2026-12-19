namespace OpenPreview.Editing;

/// <summary>
/// How the title bar shares its width. The toolbar lives in the title bar, between the window's left tools and the system
/// buttons; when the title (a long file name) and the tools do not fit, the search box shrinks first, then the title is
/// trimmed, the subtitle goes, and the tools disappear one by one (every one of them is in the menus too).
/// The order is inferred: Preview's own toolbar collapses into an overflow menu.
/// </summary>
public static class TitleBarFit
{
    public const double MinSearch = 96;
    public const double MinTitle = 80;
    public const double TinyTitle = 40;
    public const double SubtitleGap = 9;

    /// <param name="Search">Width of the search box (0 when there is none).</param>
    /// <param name="TitleMax">Widest the title may be; infinity when it is not trimmed.</param>
    /// <param name="ShowSubtitle">False when the subtitle is dropped (or empty).</param>
    /// <param name="HiddenTools">How many of the tools, counted in the order they were given, are hidden.</param>
    public readonly record struct Plan(double Search, double TitleMax, bool ShowSubtitle, int HiddenTools);

    /// <param name="room">Width for title, subtitle and tools together.</param>
    /// <param name="title">Natural width of the title text.</param>
    /// <param name="subtitle">Natural width of the subtitle (0 when it is empty).</param>
    /// <param name="tools">Natural widths of the tools without the search box, in the order they are hidden.</param>
    /// <param name="search">Natural width of the search box (0 when there is none).</param>
    public static Plan Compute(double room, double title, double subtitle, IReadOnlyList<double> tools, double search)
    {
        bool showSubtitle = subtitle > 0;
        double searchWidth = search, titleWidth = title;
        int hidden = 0;
        double deficit = title + (showSubtitle ? SubtitleGap + subtitle : 0) + tools.Sum() + search - room;

        if (deficit > 0 && search > MinSearch)
        {
            double cut = Math.Min(deficit, search - MinSearch);
            searchWidth -= cut;
            deficit -= cut;
        }
        if (deficit > 0 && titleWidth > MinTitle)
        {
            double cut = Math.Min(deficit, titleWidth - MinTitle);
            titleWidth -= cut;
            deficit -= cut;
        }
        if (deficit > 0 && showSubtitle)
        {
            deficit -= SubtitleGap + subtitle;
            showSubtitle = false;
        }
        if (deficit > 0 && titleWidth > TinyTitle)
        {
            double cut = Math.Min(deficit, titleWidth - TinyTitle);
            titleWidth -= cut;
            deficit -= cut;
        }
        while (deficit > 0 && hidden < tools.Count) deficit -= tools[hidden++];
        if (deficit < 0) titleWidth = Math.Min(title, titleWidth - deficit);   // what a dropped item freed goes back to the title
        return new Plan(searchWidth, titleWidth < title ? titleWidth : double.PositiveInfinity, showSubtitle, hidden);
    }
}
