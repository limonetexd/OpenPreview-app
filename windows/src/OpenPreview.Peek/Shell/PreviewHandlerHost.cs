using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace OpenPreview.Peek;

/// <summary>
/// Shows a file with the preview handler Explorer's preview pane would use (Office documents and the like), in a child
/// window of the preview. The handler runs in its surrogate process when it allows that.
/// </summary>
internal sealed class PreviewHandlerHost : IDisposable
{
    private readonly IPreviewHandler _handler;
    private nint _child;

    private PreviewHandlerHost(IPreviewHandler handler, nint child)
    {
        _handler = handler;
        _child = child;
    }

    public static PreviewHandlerHost? Create(Guid handlerClass, string path, nint parent, Native.RECT bounds)
    {
        nint child = 0;
        try
        {
            var unknown = typeof(IPreviewHandler).GUID;
            // Local server first (isolates a crashing handler), in process only if that is all it offers.
            if (CoCreateInstance(ref handlerClass, 0, 0x4, ref unknown, out var instance) != 0 &&
                CoCreateInstance(ref handlerClass, 0, 0x1, ref unknown, out instance) != 0) return null;
            if (!Initialize(instance, path)) return null;

            // WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, above the XAML island.
            child = Native.CreateWindowEx(0, "STATIC", "", 0x40000000 | 0x10000000 | 0x02000000, bounds.Left, bounds.Top,
                bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, parent, 0, 0, 0);
            Native.SetWindowPos(child, 0, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /* no size, move, activate */);
            var handler = (IPreviewHandler)instance;
            var inner = Inner(bounds);
            handler.SetWindow(child, ref inner);
            handler.DoPreview();
            return new PreviewHandlerHost(handler, child);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException or
            IOException or ArgumentException or NotImplementedException)
        {
            Log.Write($"preview handler: {e.GetType().Name} {e.HResult:X8}");
            if (child != 0) Native.DestroyWindow(child);
            return null;
        }
    }

    private static Native.RECT Inner(Native.RECT bounds) =>
        new(0, 0, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);

    private static bool Initialize(object instance, string path)
    {
        if (instance is IInitializeWithStream stream)
        {
            if (SHCreateStreamOnFileEx(path, 0x40 /* STGM_READ | STGM_SHARE_DENY_NONE */, 0, false, null, out var file) != 0)
                return false;
            stream.Initialize(file, 0);
            return true;
        }
        if (instance is IInitializeWithFile withFile)
        {
            withFile.Initialize(path, 0);
            return true;
        }
        return false;
    }

    public void Move(Native.RECT bounds)
    {
        if (_child == 0) return;
        Native.SetWindowPos(_child, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x10);
        var inner = Inner(bounds);
        try
        {
            _handler.SetRect(ref inner);
        }
        catch (COMException)
        {
            // The handler process went away; the window just stays empty.
        }
    }

    public void Dispose()
    {
        if (_child == 0) return;
        try
        {
            _handler.Unload();
            Marshal.FinalReleaseComObject(_handler);
        }
        catch (Exception e) when (e is COMException or InvalidComObjectException)
        {
            // Nothing to release any more.
        }
        Native.DestroyWindow(_child);
        _child = 0;
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IStream? template,
        out IStream stream);
}

[ComImport, Guid("8895B1C6-B41F-4C1C-A562-0D564250836F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPreviewHandler
{
    void SetWindow(nint window, ref Native.RECT bounds);
    void SetRect(ref Native.RECT bounds);
    void DoPreview();
    void Unload();
}

[ComImport, Guid("B824B49D-22AC-4161-AC8A-9916E8FA3F7F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInitializeWithStream
{
    void Initialize(IStream stream, uint mode);
}

[ComImport, Guid("B7D14566-0509-4CCE-A71F-0A554233BD9B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInitializeWithFile
{
    void Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode);
}
