namespace OpenPreview.Editing;

// Tabs (asked 2026-12-19). Preview enables AppKit's automatic window tabbing and nothing more is known, so this design is
// inferred: a tab is one member of the window's DocumentGroup (one document), not a window. The strip is a view over
// DocumentGroup.Members; selecting, closing and reordering tabs go through the same group and close flow as before.

/// <summary>What one tab shows.</summary>
/// <param name="Title">The file name.</param>
/// <param name="Edited">Unsaved changes (the title bar says "— Edited" for the same state).</param>
/// <param name="ToolTip">The full path, or the name while the document has no file.</param>
public sealed record TabInfo(string Title, bool Edited, string ToolTip)
{
    /// <summary>"photo.jpg" or "photo.jpg — Edited": the title bar's text, used for screen readers and the Window menu.</summary>
    public string FullTitle => Edited ? $"{Title} — Edited" : Title;
}

public static class TabStrip
{
    /// <summary>A window with one document looks as it always did; the strip appears with the second one (as AppKit's does).</summary>
    public static bool IsVisible(int documents) => documents >= 2;

    public static TabInfo Describe(GroupMember member) => new(member.DisplayName, member.IsEdited, member.FilePath ?? member.DisplayName);

    public static IReadOnlyList<TabInfo> Describe(DocumentGroup group) => [.. group.Members.Select(Describe)];
}

/// <summary>Where files that are opened go.</summary>
public static class OpenRouting
{
    /// <summary>
    /// Whether files opened in a window that already shows documents are added to it as tabs (otherwise they get a window
    /// of their own, as before tabs existed). <paramref name="requested"/> is an explicit New Tab or "+". Settings ›
    /// Images "Open each file in its own window" is the older and more explicit choice, so it beats "Open documents in tabs".
    /// </summary>
    public static bool AddAsTabs(bool inTabs, bool eachInOwnWindow, bool requested) => requested || (inTabs && !eachInOwnWindow);

    /// <summary>
    /// Position of <paramref name="path"/> among the files that are open (null entries are documents without a file), or -1.
    /// Paths are compared in full form and without regard to case, as Windows does.
    /// </summary>
    public static int IndexOfOpenFile(IEnumerable<string?> openPaths, string path)
    {
        var wanted = Path.GetFullPath(path);
        int index = 0;
        foreach (var open in openPaths)
        {
            if (open is not null && string.Equals(Path.GetFullPath(open), wanted, StringComparison.OrdinalIgnoreCase)) return index;
            index++;
        }
        return -1;
    }
}

/// <summary>Items in the order they were last used (the window that Explorer's files go to is the last one used).</summary>
public sealed class RecentList<T> where T : class
{
    private readonly List<T> _oldestFirst = [];

    public T? Latest => _oldestFirst.Count > 0 ? _oldestFirst[^1] : null;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<T> Items => [.. Enumerable.Reverse(_oldestFirst)];

    public void Touch(T item)
    {
        _oldestFirst.Remove(item);
        _oldestFirst.Add(item);
    }

    public void Remove(T item) => _oldestFirst.Remove(item);
}
