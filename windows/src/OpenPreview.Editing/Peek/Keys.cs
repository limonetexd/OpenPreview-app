namespace OpenPreview.Editing.Peek;

// Keys of the preview window: reference/quicklook/quicklook-spec.md "Keyboard", with Cmd mapped to Ctrl.

public enum PreviewCommand
{
    None, Close, Open, Previous, Next, PreviousPage, NextPage, FirstPage, LastPage, ZoomIn, ZoomOut, ActualSize,
    ZoomToFit, RotateLeft, RotateRight, ToggleFullScreen, ToggleIndexSheet, PlayPause,
}

public readonly record struct PreviewContext
{
    /// <summary>There are other items to move to.</summary>
    public bool CanBrowse { get; init; }
    public bool HasIndexSheet { get; init; }
    public bool IndexSheet { get; init; }
    public bool MultiPage { get; init; }
    public bool Media { get; init; }
    public bool CanZoom { get; init; }
    public bool CanRotate { get; init; }
}

public static class PreviewKeys
{
    public const int Return = 0x0D, Escape = 0x1B, Space = 0x20, PageUp = 0x21, PageDown = 0x22, End = 0x23, Home = 0x24,
        Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, NumPad0 = 0x60, NumPad9 = 0x69, Add = 0x6B, Subtract = 0x6D,
        F11 = 0x7A, OemPlus = 0xBB, OemMinus = 0xBD;

    public static PreviewCommand Map(int key, bool ctrl, bool shift, bool alt, PreviewContext c)
    {
        if (alt) return PreviewCommand.None;                       // system shortcuts
        if (ctrl)
            return key switch
            {
                Return => c.HasIndexSheet ? PreviewCommand.ToggleIndexSheet : PreviewCommand.None,
                OemPlus or Add => c.CanZoom ? PreviewCommand.ZoomIn : PreviewCommand.None,
                OemMinus or Subtract => c.CanZoom ? PreviewCommand.ZoomOut : PreviewCommand.None,
                '0' or NumPad0 => c.CanZoom ? PreviewCommand.ActualSize : PreviewCommand.None,
                '9' or NumPad9 => c.CanZoom ? PreviewCommand.ZoomToFit : PreviewCommand.None,
                'L' => c.CanRotate ? PreviewCommand.RotateLeft : PreviewCommand.None,
                'R' => c.CanRotate ? PreviewCommand.RotateRight : PreviewCommand.None,
                _ => PreviewCommand.None,
            };

        switch (key)
        {
            case Escape: return PreviewCommand.Close;
            case Space: return c.Media && !c.IndexSheet ? PreviewCommand.PlayPause : PreviewCommand.Close;
            case Return: return PreviewCommand.Open;
            case F11: return PreviewCommand.ToggleFullScreen;
        }
        if (c.IndexSheet || shift) return PreviewCommand.None;     // the grid and text selection handle their keys

        var previous = c.CanBrowse ? PreviewCommand.Previous : PreviewCommand.None;
        var next = c.CanBrowse ? PreviewCommand.Next : PreviewCommand.None;
        return key switch
        {
            Left => previous,
            Right => next,
            Up => c.MultiPage ? PreviewCommand.PreviousPage : previous,
            Down => c.MultiPage ? PreviewCommand.NextPage : next,
            PageUp => c.MultiPage ? PreviewCommand.PreviousPage : PreviewCommand.None,
            PageDown => c.MultiPage ? PreviewCommand.NextPage : PreviewCommand.None,
            Home => c.MultiPage ? PreviewCommand.FirstPage : PreviewCommand.None,
            End => c.MultiPage ? PreviewCommand.LastPage : PreviewCommand.None,
            _ => PreviewCommand.None,
        };
    }
}

/// <summary>
/// The items of one preview. Several selected files are previewed together (with the index sheet). A single file
/// browses its folder with the arrows, moving the selection in Explorer (inferred from how Quick Look follows Finder).
/// Moving stops at both ends (inferred).
/// </summary>
public sealed class PreviewList
{
    private Func<IReadOnlyList<string>>? _folder;

    private PreviewList(IReadOnlyList<string> items, int index, Func<IReadOnlyList<string>>? folder)
    {
        Items = items;
        Index = index;
        _folder = folder;
        BrowsesFolder = folder is not null;
    }

    public IReadOnlyList<string> Items { get; private set; }
    public int Index { get; private set; }
    public string Current => Items[Index];
    public bool BrowsesFolder { get; private set; }
    public bool CanBrowse => BrowsesFolder || Items.Count > 1;
    public bool HasIndexSheet => !BrowsesFolder && Items.Count > 1;

    public static PreviewList? Create(IReadOnlyList<string> selected, string? focused, Func<IReadOnlyList<string>>? folder)
    {
        if (selected.Count == 0) return null;
        if (selected.Count == 1) return new PreviewList(selected, 0, folder);
        int index = focused is null ? 0 : Math.Max(0, IndexOf(selected, focused));
        return new PreviewList(selected, index, null);
    }

    public bool Move(int delta)
    {
        Expand();
        return Select(Index + delta);
    }

    public bool Select(int index)
    {
        if (index < 0 || index >= Items.Count || index == Index) return false;
        Index = index;
        return true;
    }

    /// <summary>Lists the folder the first time it is needed.</summary>
    private void Expand()
    {
        if (_folder is not { } list) return;
        _folder = null;
        var all = list();
        int at = IndexOf(all, Current);
        if (at < 0)
        {
            BrowsesFolder = false;
            return;
        }
        Items = all;
        Index = at;
    }

    private static int IndexOf(IReadOnlyList<string> items, string item)
    {
        for (int i = 0; i < items.Count; i++)
            if (string.Equals(items[i], item, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}
