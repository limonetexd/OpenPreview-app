using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenPreview.Editing;
using OpenPreview.Editing.Peek;

namespace OpenPreview.Peek;

internal sealed record SpaceRequest(nint Window, nint Focus);

/// <summary>
/// Watches the foreground window and owns the Space hotkey and the tray icon, on its own thread so that a slow preview
/// can never delay releasing the key. WinEvent notifications (out of context) say when focus may have moved; a 250 ms
/// timer backs them up.
/// </summary>
internal sealed class Watcher : IHotkeyHost
{
    private const string ClassName = "OpenPreview.Peek.Watcher";
    private const int HotkeyId = 1;
    private const nint PollTimer = 1, ResumeTimer = 2;
    private const uint TrayMessage = Native.WM_APP + 1, PassThroughMessage = Native.WM_APP + 2,
        QuitMessage = Native.WM_APP + 3, RefreshMessage = Native.WM_APP + 4;

    private readonly PeekSettings _settings;
    private readonly StartupRegistration _startup;
    private readonly SpaceHotkey _hotkey;
    private readonly TypeAheadTracker _typing = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly List<nint> _focusHooks = [];
    private Native.WndProc? _windowProc;
    private Native.WinEventProc? _eventProc;
    private Thread? _thread;
    private nint _hwnd, _foregroundHook;
    private uint _taskbarCreated;
    private uint _hookedProcess;
    private bool _rawInput;
    private string _state = "";

    /// <summary>Space was pressed over the file list (raised on the watcher thread).</summary>
    public event Action<SpaceRequest>? SpacePressed;
    public event Action? QuitRequested;

    public Watcher(PeekSettings settings, StartupRegistration startup)
    {
        _settings = settings;
        _startup = startup;
        _hotkey = new SpaceHotkey(this) { Enabled = settings.Enabled };
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "peek-watcher" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
    }

    public void Stop()
    {
        if (_hwnd != 0) Native.PostMessage(_hwnd, QuitMessage, 0, 0);
        _thread?.Join(2000);
    }

    /// <summary>Gives the last press back to Explorer (nothing to preview).</summary>
    public void PassThrough() => Native.PostMessage(_hwnd, PassThroughMessage, 0, 0);

    public static void QuitRunning()
    {
        var hwnd = Native.FindWindow(ClassName, null);
        if (hwnd != 0) Native.PostMessage(hwnd, QuitMessage, 0, 0);
    }

    private void Run()
    {
        try
        {
            _windowProc = WindowProc;
            var windowClass = new Native.WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<Native.WNDCLASSEX>(),
                lpfnWndProc = _windowProc,
                lpszClassName = ClassName,
            };
            Native.RegisterClassEx(ref windowClass);
            _hwnd = Native.CreateWindowEx(0x80 /* WS_EX_TOOLWINDOW */, ClassName, "OpenPreview spacebar preview", 0,
                0, 0, 0, 0, 0, 0, 0, 0);
            _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            _eventProc = OnWinEvent;
            _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, 0,
                _eventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            Tray(0 /* NIM_ADD */);
            Log.Write($"watcher started, enabled={_settings.Enabled}, hook={_foregroundHook != 0}");
            Native.SetTimer(_hwnd, PollTimer, 250, 0);
            Poll();
            _ready.Set();
            while (Native.GetMessage(out var message, 0, 0, 0) > 0)
            {
                Native.TranslateMessage(ref message);
                Native.DispatchMessage(ref message);
            }
        }
        finally
        {
            _ready.Set();
            _hotkey.Release();
            SetRawInput(false);
            UnhookFocus();
            if (_foregroundHook != 0) Native.UnhookWinEvent(_foregroundHook);
            Tray(2 /* NIM_DELETE */);
            if (_hwnd != 0) Native.DestroyWindow(_hwnd);
            _hwnd = 0;
            Log.Write("watcher stopped");
        }
    }

    // ------------------------------------------------------------ focus

    private void OnWinEvent(nint hook, uint type, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (type == Native.EVENT_SYSTEM_FOREGROUND) OnForegroundChanged(hwnd);
        else Evaluate();
    }

    /// <summary>
    /// The notification can arrive before GetForegroundWindow reports the new window (observed), so the notified window
    /// decides: a shell window starts the watch, anything else releases the key at once. The timer settles the rest.
    /// </summary>
    private void OnForegroundChanged(nint window)
    {
        if (FocusPolicy.IsShellWindow(Native.ClassOf(window)))
        {
            Watch(window);
            Evaluate();
        }
        else
        {
            SetRawInput(false);
            _hotkey.Release();
            Report("front=other hotkey=free");
        }
    }

    private void Watch(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint process);
        if (process != _hookedProcess)
        {
            UnhookFocus();
            _hookedProcess = process;
            _focusHooks.Add(Native.SetWinEventHook(Native.EVENT_OBJECT_FOCUS, Native.EVENT_OBJECT_FOCUS, 0, _eventProc!,
                process, 0, Native.WINEVENT_OUTOFCONTEXT));
            _focusHooks.Add(Native.SetWinEventHook(Native.EVENT_SYSTEM_MENUSTART, Native.EVENT_SYSTEM_MENUPOPUPEND, 0,
                _eventProc!, process, 0, Native.WINEVENT_OUTOFCONTEXT));
        }
    }

    private void UnhookFocus()
    {
        foreach (var hook in _focusHooks) Native.UnhookWinEvent(hook);
        _focusHooks.Clear();
        _hookedProcess = 0;
    }

    /// <summary>
    /// The 250 ms backstop. A foreground change can come with no notification: after an early one that did not take
    /// effect (observed when the preview moves Explorer's selection), none is sent when it does happen.
    /// </summary>
    private void Poll()
    {
        var foreground = Native.GetForegroundWindow();
        if (FocusPolicy.IsShellWindow(Native.ClassOf(foreground))) Watch(foreground);
        else UnhookFocus();
        Evaluate();
    }

    /// <summary>Looks again now (the preview has closed).</summary>
    public void Refresh() => Native.PostMessage(_hwnd, RefreshMessage, 0, 0);

    private static (FocusSnapshot Snapshot, SpaceRequest Windows) Capture()
    {
        var foreground = Native.GetForegroundWindow();
        var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
        Native.GetGUIThreadInfo(0, ref info);                    // 0: the foreground thread
        var focus = info.hwndFocus;
        var snapshot = new FocusSnapshot
        {
            ForegroundClass = Native.ClassOf(foreground),
            FocusClass = Native.ClassOf(focus),
            FocusParentClass = Native.ClassOf(Native.GetParent(focus)),
            HasCaret = info.hwndCaret != 0,
            InMenuOrMove = (info.flags & (Native.GUI_INMENUMODE | Native.GUI_INMOVESIZE | Native.GUI_POPUPMENUMODE |
                Native.GUI_SYSTEMMENUMODE)) != 0,
        };
        return (snapshot, new SpaceRequest(foreground, focus));
    }

    private void Evaluate()
    {
        var (snapshot, _) = Capture();
        bool itemView = _settings.Enabled && FocusPolicy.IsItemView(snapshot);
        SetRawInput(itemView);
        _hotkey.Update(itemView);

        Report($"front={(FocusPolicy.IsShellWindow(snapshot.ForegroundClass) ? snapshot.ForegroundClass : "other")} " +
            (FocusPolicy.IsShellWindow(snapshot.ForegroundClass)
                ? $"focus={snapshot.FocusParentClass}>{snapshot.FocusClass} caret={snapshot.HasCaret} " +
                    $"menu={snapshot.InMenuOrMove} " : "") +
            $"hotkey={(_hotkey.IsRegistered ? "registered" : "free")}");
    }

    private void Report(string state)
    {
        if (state == _state) return;
        _state = state;
        Log.Write(state);
    }

    // ------------------------------------------------------------ the key

    bool IHotkeyHost.RegisterSpace()
    {
        bool ok = Native.RegisterHotKey(_hwnd, HotkeyId, Native.MOD_NOREPEAT, 0x20);
        if (!ok) Log.Write($"Space is held by another program (error {Marshal.GetLastPInvokeError()})");
        return ok;
    }

    void IHotkeyHost.UnregisterSpace() => Native.UnregisterHotKey(_hwnd, HotkeyId);

    void IHotkeyHost.SendSpace()
    {
        var scan = (ushort)Native.MapVirtualKey(0x20, 0);
        var down = new Native.INPUT { type = 1, u = new Native.INPUTUNION { wVk = 0x20, wScan = scan } };
        var up = down;
        up.u.dwFlags = 2;                                        // KEYEVENTF_KEYUP
        Native.SendInput(2, [down, up], Marshal.SizeOf<Native.INPUT>());
    }

    private void OnHotkey()
    {
        var (snapshot, windows) = Capture();
        long now = Environment.TickCount64;
        if (!FocusPolicy.IsItemView(snapshot))
        {
            Log.Write("space: focus left the file list, passed on");
            GiveBack();
        }
        else if (_typing.IsTyping(now) || ListSearchLength(snapshot, windows.Focus) > 0)
        {
            _typing.Extend(now);
            Log.Write("space: part of a type-to-select, passed on");
            GiveBack();
        }
        else
        {
            Log.Write("space: preview requested");
            SpacePressed?.Invoke(windows);
        }
    }

    private void GiveBack()
    {
        _hotkey.PassThrough();
        Native.SetTimer(_hwnd, ResumeTimer, 120, 0);
    }

    /// <summary>The desktop's list view says itself whether a type-to-select is in progress.</summary>
    private static int ListSearchLength(FocusSnapshot snapshot, nint list)
    {
        if (snapshot.FocusClass != "SysListView32") return 0;
        const uint LVM_GETISEARCHSTRINGW = 0x1000 + 117, SMTO_ABORTIFHUNG = 2;
        return Native.SendMessageTimeout(list, LVM_GETISEARCHSTRINGW, 0, 0, SMTO_ABORTIFHUNG, 100, out var length) != 0
            ? (int)length : 0;
    }

    /// <summary>
    /// Explorer's own view cannot be asked, so while the file list has the focus the time of the last character key is
    /// noted from raw input (no hook, nothing intercepted, the key itself is not kept).
    /// </summary>
    private void SetRawInput(bool on)
    {
        if (on == _rawInput) return;
        var device = new Native.RAWINPUTDEVICE
        {
            usUsagePage = 1,
            usUsage = 6,                                          // keyboard
            dwFlags = on ? 0x100u /* RIDEV_INPUTSINK */ : 0x1u /* RIDEV_REMOVE */,
            hwndTarget = on ? _hwnd : 0,
        };
        if (Native.RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>())) _rawInput = on;
        if (!on) _typing.Reset();
    }

    private unsafe void OnRawInput(nint handle)
    {
        Native.RAWKEYBOARDINPUT input;
        uint size = (uint)sizeof(Native.RAWKEYBOARDINPUT);
        uint header = (uint)(8 + 2 * sizeof(nint));
        if (Native.GetRawInputData(handle, 0x10000003 /* RID_INPUT */, &input, ref size, header) == uint.MaxValue) return;
        if (input.dwType != 1 || (input.Flags & 1) != 0) return;  // keyboard key down only
        static bool Held(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;
        _typing.KeyDown(input.VKey, Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C), Environment.TickCount64);
    }

    // ------------------------------------------------------------ window and tray

    private nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case Native.WM_HOTKEY:
                OnHotkey();
                return 0;
            case Native.WM_INPUT:
                OnRawInput(lParam);
                break;                                           // DefWindowProc cleans up
            case Native.WM_TIMER:
                if (wParam == ResumeTimer)
                {
                    Native.KillTimer(hwnd, ResumeTimer);
                    _hotkey.Resume();
                    Evaluate();
                }
                else Poll();
                return 0;
            case PassThroughMessage:
                GiveBack();
                return 0;
            case RefreshMessage:
                Poll();
                return 0;
            case TrayMessage:
                if (lParam is Native.WM_RBUTTONUP or Native.WM_LBUTTONUP) ShowMenu();
                return 0;
            case QuitMessage or Native.WM_CLOSE:
                QuitRequested?.Invoke();
                Native.PostQuitMessage(0);
                return 0;
            default:
                if (message == _taskbarCreated && _taskbarCreated != 0) Tray(0);
                break;
        }
        return Native.DefWindowProc(hwnd, message, wParam, lParam);
    }

    // The icon compiled into this exe (the .NET SDK gives it the id 32512) at the notification area's size:
    // IMAGE_ICON, SM_CXSMICON, SM_CYSMICON.
    private static readonly nint s_trayIcon = Native.LoadImage(Native.GetModuleHandle(null), 32512, 1,
        Native.GetSystemMetrics(49), Native.GetSystemMetrics(50), 0);

    private void Tray(uint operation)
    {
        var data = new Native.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<Native.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = 0x1 | 0x2 | 0x4,                            // message, icon, tip
            uCallbackMessage = TrayMessage,
            hIcon = s_trayIcon != 0 ? s_trayIcon : Native.LoadIcon(0, 32512),   // else the stock application icon
            szTip = "OpenPreview spacebar preview",
            szInfo = "",
            szInfoTitle = "",
        };
        Native.Shell_NotifyIcon(operation, ref data);
    }

    private void ShowMenu()
    {
        const uint Checked = 0x8, Separator = 0x800;
        var menu = Native.CreatePopupMenu();
        Native.AppendMenu(menu, _settings.Enabled ? Checked : 0, 1, "Space bar preview");
        Native.AppendMenu(menu, _startup.IsEnabled ? Checked : 0, 2, "Start with Windows");
        Native.AppendMenu(menu, Separator, 0, null);
        Native.AppendMenu(menu, 0, 3, "Quit");
        Native.GetCursorPos(out var at);
        Native.SetForegroundWindow(_hwnd);
        int choice = Native.TrackPopupMenu(menu, 0x100 /* TPM_RETURNCMD */ | 0x2 /* right button */, at.X, at.Y, 0, _hwnd, 0);
        Native.PostMessage(_hwnd, Native.WM_NULL, 0, 0);
        Native.DestroyMenu(menu);
        switch (choice)
        {
            case 1:
                _settings.Enabled = !_settings.Enabled;
                _hotkey.Enabled = _settings.Enabled;
                Evaluate();
                break;
            case 2:
                _startup.Set(!_startup.IsEnabled);
                break;
            case 3:
                QuitRequested?.Invoke();
                Native.PostQuitMessage(0);
                break;
        }
    }
}

/// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
internal sealed class RegistryRunKey : IRunKey
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue(name) as string;
    }

    public void Set(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        key.SetValue(name, value);
    }

    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
