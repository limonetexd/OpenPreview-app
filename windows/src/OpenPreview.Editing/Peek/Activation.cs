namespace OpenPreview.Editing.Peek;

// When the spacebar helper takes the Space key (plan M8). No keyboard hook: the key is a RegisterHotKey registration
// that exists only while the file list of Explorer (or the desktop) has the keyboard focus.

/// <summary>Where the keyboard focus is, read from the foreground window.</summary>
public sealed record FocusSnapshot
{
    public required string ForegroundClass { get; init; }
    public string FocusClass { get; init; } = "";
    public string FocusParentClass { get; init; } = "";
    /// <summary>A text caret is shown (rename box, address bar).</summary>
    public bool HasCaret { get; init; }
    public bool InMenuOrMove { get; init; }
}

public static class FocusPolicy
{
    public static bool IsShellWindow(string windowClass) =>
        windowClass is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";

    /// <summary>
    /// The folder view: DirectUIHWND (Explorer windows) or SysListView32 (desktop) directly inside SHELLDLL_DefView
    /// (observed on Windows 11 26300). Anything unknown counts as "not the item view".
    /// </summary>
    public static bool IsItemView(FocusSnapshot s) =>
        IsShellWindow(s.ForegroundClass) && !s.HasCaret && !s.InMenuOrMove &&
        s.FocusClass is "DirectUIHWND" or "SysListView32" && s.FocusParentClass == "SHELLDLL_DefView";
}

public interface IHotkeyHost
{
    /// <returns>False when the key could not be taken (another program holds it).</returns>
    bool RegisterSpace();
    void UnregisterSpace();
    /// <summary>Sends a Space press to the focused window (only ever called while the key is released).</summary>
    void SendSpace();
}

/// <summary>Registration state of the Space hotkey.</summary>
public sealed class SpaceHotkey(IHotkeyHost host)
{
    private bool _enabled = true;
    private bool _suspended;

    public bool IsRegistered { get; private set; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) Release();
        }
    }

    public void Update(bool itemViewFocused)
    {
        if (!itemViewFocused || !_enabled || _suspended) Release();
        else if (!IsRegistered) IsRegistered = host.RegisterSpace();
    }

    /// <summary>Gives the press back to the window. The key stays free until <see cref="Resume"/>, so the sent Space
    /// does not come back to the helper.</summary>
    public void PassThrough()
    {
        _suspended = true;
        Release();
        host.SendSpace();
    }

    public void Resume() => _suspended = false;

    public void Release()
    {
        if (!IsRegistered) return;
        IsRegistered = false;
        host.UnregisterSpace();
    }
}

public enum SpacePress { Open, Close, PassThrough }

public static class SpaceDecision
{
    /// <param name="textInput">UI Automation says the focused element takes text.</param>
    public static SpacePress Decide(bool previewOpen, bool textInput, int selectedCount) =>
        textInput ? SpacePress.PassThrough
        : previewOpen ? SpacePress.Close
        : selectedCount > 0 ? SpacePress.Open
        : SpacePress.PassThrough;
}

/// <summary>
/// Type-to-select in Explorer ("my file") must keep its spaces. Only the time of the last character key is kept, never
/// which key. The one-second window is inferred from the list controls' incremental search.
/// </summary>
public sealed class TypeAheadTracker(int windowMs = 1000)
{
    private long? _last;

    public bool IsTyping(long now) => _last is { } t && now - t < windowMs;

    /// <summary>A key went down. <paramref name="command"/>: Ctrl, Alt or the Windows key is held.</summary>
    public void KeyDown(int virtualKey, bool command, long now)
    {
        // Shift, Ctrl, Alt, Caps Lock and the Windows keys neither type nor end a search.
        if (virtualKey is 0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5)) return;
        if (command) _last = null;
        else if (IsCharacter(virtualKey)) _last = now;
        else if (virtualKey == 0x20)
        {
            if (IsTyping(now)) _last = now;
        }
        else _last = null;
    }

    /// <summary>A Space was passed on to the search.</summary>
    public void Extend(long now) => _last = now;

    /// <summary>The file list lost the focus.</summary>
    public void Reset() => _last = null;

    private static bool IsCharacter(int key) => key is
        (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xC0) or
        (>= 0xDB and <= 0xDF) or 0xE2 or 0xE5 or 0xE7;
}
