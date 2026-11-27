using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace OpenPreview.Views;

/// <summary>
/// Floating utility panel (NSPanel with isFloatingPanel and hidesOnDeactivate in the macOS port): a tool window kept
/// above the app's windows, hidden while another application is active and shown again when the app comes back.
/// Closing only hides it, so its position and state survive.
/// </summary>
internal partial class PanelWindow : Window
{
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hwnd);

    private bool _placed, _activated;

    public PanelWindow(string title, double width, double height, bool resizable = false)
    {
        Title = title;
        var presenter = OverlappedPresenter.CreateForToolWindow();
        presenter.IsResizable = resizable;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        SystemBackdrop = new MicaBackdrop();
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.Resize(new SizeInt32(Scaled(width), Scaled(height)));
        AppWindow.Closing += (_, e) =>
        {
            if (FloatingPanels.Quitting) return;
            e.Cancel = true;
            AppWindow.Hide();
            FloatingPanels.Closed(this);
        };
        Activated += (_, _) => FloatingPanels.ActivationChanged();
        FloatingPanels.Register(this);
    }

    public nint Hwnd { get; }

    public bool IsShown => AppWindow.IsVisible;

    protected int Scaled(double dips) => (int)Math.Round(dips * GetDpiForWindow(Hwnd) / 96.0);

    /// <summary>Shows the panel; the first time beside <paramref name="near"/> (to its right, else to its left; inferred).</summary>
    public void ShowNear(Window? near)
    {
        if (!_placed && near is not null)
        {
            var owner = near.AppWindow;
            var area = DisplayArea.GetFromWindowId(owner.Id, DisplayAreaFallback.Nearest).WorkArea;
            var size = AppWindow.Size;
            int x = owner.Position.X + owner.Size.Width + Scaled(8);
            if (x + size.Width > area.X + area.Width) x = Math.Max(area.X, owner.Position.X - size.Width - Scaled(8));
            int y = Math.Clamp(owner.Position.Y + Scaled(60), area.Y, Math.Max(area.Y, area.Y + area.Height - size.Height));
            AppWindow.Move(new PointInt32(x, y));
            _placed = true;
        }
        // A WinUI window starts rendering its content when it is first activated.
        if (!_activated) { _activated = true; Activate(); }
        else AppWindow.Show(true);
        FloatingPanels.Opened(this);
    }

    public void HidePanel()
    {
        AppWindow.Hide();
        FloatingPanels.Closed(this);
    }
}

/// <summary>Hides the open panels while another application is in front (hidesOnDeactivate) and brings them back.</summary>
internal static partial class FloatingPanels
{
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    private static readonly List<PanelWindow> s_panels = [];
    private static readonly HashSet<PanelWindow> s_open = [];
    private static bool s_hidden;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? s_timer;

    public static void Register(PanelWindow panel) => s_panels.Add(panel);
    public static void Opened(PanelWindow panel) => s_open.Add(panel);
    public static void Closed(PanelWindow panel) => s_open.Remove(panel);

    public static bool Quitting { get; private set; }

    /// <summary>The last document window closed: close the panels too so the app can exit.</summary>
    public static void CloseAll()
    {
        Quitting = true;
        foreach (var p in s_panels.ToList()) p.Close();
        s_panels.Clear();
        s_open.Clear();
    }

    /// <summary>Any window of the app was activated or deactivated: check shortly which application is in front.</summary>
    public static void ActivationChanged()
    {
        if (s_timer is null)
        {
            s_timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            s_timer.Interval = TimeSpan.FromMilliseconds(120);
            s_timer.IsRepeating = false;
            s_timer.Tick += (_, _) => Check();
        }
        s_timer.Stop();
        s_timer.Start();
    }

    private static void Check()
    {
        var fg = GetForegroundWindow();
        bool ours = fg != 0 && GetWindowThreadProcessId(fg, out uint pid) != 0 && pid == (uint)Environment.ProcessId;
        if (fg == 0) return;   // nothing in front (e.g. during a switch): keep the current state
        if (!ours && !s_hidden)
        {
            s_hidden = true;
            foreach (var p in s_open) p.AppWindow.Hide();
        }
        else if (ours && s_hidden)
        {
            s_hidden = false;
            foreach (var p in s_open) p.AppWindow.Show(false);
        }
    }
}
