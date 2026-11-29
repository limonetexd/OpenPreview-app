using System.Runtime.InteropServices;

namespace OpenPreview.Peek;

/// <summary>
/// The folder view that had the focus: IShellWindows → IShellBrowser → IShellView → IFolderView. Windows 11 lists one
/// entry per tab with the same window, so the view containing the focused window is the one. Call on an STA thread.
/// </summary>
internal sealed class ExplorerView
{
    private const uint Selection = 0x1, AllItems = 0x2, ViewOrder = 0x80000000;

    private readonly object _browser;                              // IWebBrowser2, scripting interface
    private readonly IFolderView _view;

    private ExplorerView(object browser, IFolderView view)
    {
        _browser = browser;
        _view = view;
    }

    public static ExplorerView? Find(nint window, nint focus)
    {
        try
        {
            var windows = (IShellWindows)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            if (Native.ClassOf(window) is "Progman" or "WorkerW")
            {
                object location = 0, root = 0;
                var desktop = windows.FindWindowSW(ref location, ref root, 8 /* SWC_DESKTOP */, out _,
                    1 /* SWFO_NEEDDISPATCH */);
                return desktop is null ? null : Open(desktop, focus);
            }
            for (int i = 0, count = windows.Count; i < count; i++)
            {
                if (windows.Item(i) is not { } browser) continue;
                try
                {
                    dynamic scripting = browser;
                    if ((long)scripting.HWND != window) continue;
                    if (Open(browser, focus) is { } view) return view;
                }
                catch (Exception e) when (IsShellError(e))
                {
                    // A window that is closing; try the next one.
                }
            }
        }
        catch (Exception e) when (IsShellError(e))
        {
            Log.Write($"explorer: {e.GetType().Name} {e.HResult:X8}");
        }
        return null;
    }

    private static bool IsShellError(Exception e) =>
        e is COMException or InvalidCastException or UnauthorizedAccessException or ArgumentException or
            NotImplementedException or FileNotFoundException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    private static ExplorerView? Open(object browser, nint focus)
    {
        var provider = (IShellServiceProvider)browser;
        var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"); // SID_STopLevelBrowser
        var interfaceId = typeof(IShellBrowser).GUID;
        var shellBrowser = (IShellBrowser)provider.QueryService(ref service, ref interfaceId);
        var shellView = shellBrowser.QueryActiveShellView();
        shellView.GetWindow(out var viewWindow);
        if (focus != 0 && viewWindow != focus && !Native.IsChild(viewWindow, focus)) return null;
        return new ExplorerView(browser, (IFolderView)shellView);
    }

    public IReadOnlyList<string> SelectedPaths() => Paths(Selection);

    public IReadOnlyList<string> AllPaths() => Paths(AllItems);

    private IReadOnlyList<string> Paths(uint which)
    {
        var paths = new List<string>();
        try
        {
            if (_view.ItemCount(which) == 0) return paths;
            var id = typeof(IShellItemArray).GUID;
            var items = (IShellItemArray)_view.Items(which | ViewOrder, ref id);
            for (uint i = 0, count = items.GetCount(); i < count; i++)
            {
                // Items without a file-system path (inside archives, This PC entries) are left out.
                if (items.GetItemAt(i).GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out var name) == 0)
                    paths.Add(name!);
            }
        }
        catch (Exception e) when (IsShellError(e))
        {
            Log.Write($"explorer items: {e.GetType().Name} {e.HResult:X8}");
        }
        return paths;
    }

    public string? FocusedPath()
    {
        try
        {
            dynamic scripting = _browser;
            return (string?)scripting.Document.FocusedItem?.Path;
        }
        catch (Exception e) when (IsShellError(e))
        {
            return null;
        }
    }

    /// <summary>Moves Explorer's selection with the preview.</summary>
    public void Select(string path)
    {
        try
        {
            dynamic scripting = _browser;
            dynamic document = scripting.Document;
            dynamic item = document.Folder.ParseName(Path.GetFileName(path));
            if (item is null) return;
            document.SelectItem(item, 1 | 4 | 8 | 16);           // select, deselect others, show, focus
        }
        catch (Exception e) when (IsShellError(e))
        {
            Log.Write($"explorer select: {e.GetType().Name} {e.HResult:X8}");
        }
    }
}

[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    int Count { get; }
    [return: MarshalAs(UnmanagedType.IDispatch)] object? Item([In, MarshalAs(UnmanagedType.Struct)] object index);
    void _VtblGap1_6();                                           // _NewEnum … OnActivated
    [return: MarshalAs(UnmanagedType.IDispatch)]
    object? FindWindowSW([In, MarshalAs(UnmanagedType.Struct)] ref object location,
        [In, MarshalAs(UnmanagedType.Struct)] ref object root, int windowClass, out int window, int options);
}

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellServiceProvider
{
    [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service, ref Guid riid);
}

[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
{
    void _VtblGap1_12();                                          // IOleWindow (2), InsertMenusSB … SendControlMsg (10)
    IShellView QueryActiveShellView();
}

[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellView
{
    void GetWindow(out nint window);                              // IOleWindow
}

[ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFolderView
{
    void _VtblGap1_4();                                           // view mode (2), GetFolder, Item
    int ItemCount(uint flags);
    [return: MarshalAs(UnmanagedType.IUnknown)] object Items(uint flags, ref Guid riid);
}

[ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemArray
{
    void _VtblGap1_4();                                           // BindToHandler, GetPropertyStore, descriptions, attributes
    uint GetCount();
    IShellItem GetItemAt(uint index);
}

[ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    [return: MarshalAs(UnmanagedType.IUnknown)] object BindToHandler(nint bindContext, ref Guid handler, ref Guid riid);
    void _VtblGap1_1();                                           // GetParent
    [PreserveSig] int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string? name);
}
