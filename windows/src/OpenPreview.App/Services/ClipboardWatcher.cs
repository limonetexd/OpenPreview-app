using System.Runtime.InteropServices;

namespace OpenPreview.Services;

/// <summary>
/// Calls back on the window's thread when the clipboard changes (WM_CLIPBOARDUPDATE). A disabled menu item also
/// disables its keyboard accelerator, so Paste and Ctrl+V must follow the clipboard while the window stays active;
/// macOS validates menu items each time they are used.
/// </summary>
internal sealed unsafe partial class ClipboardWatcher : IDisposable
{
    private const uint WM_CLIPBOARDUPDATE = 0x031D;
    private const nuint SubclassId = 0x4F50;

    private readonly nint _hwnd;
    private readonly Action _changed;
    private GCHandle _self;

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AddClipboardFormatListener(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RemoveClipboardFormatListener(nint hwnd);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint hwnd, uint msg, nint wParam, nint lParam);

    public ClipboardWatcher(nint hwnd, Action changed)
    {
        _hwnd = hwnd;
        _changed = changed;
        _self = GCHandle.Alloc(this);
        if (!SetWindowSubclass(hwnd, &Proc, SubclassId, (nuint)GCHandle.ToIntPtr(_self)) || !AddClipboardFormatListener(hwnd))
            Dispose();
    }

    [UnmanagedCallersOnly]
    private static nint Proc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            try
            {
                if (GCHandle.FromIntPtr((nint)data).Target is ClipboardWatcher w) w._changed();
            }
            catch (Exception e)
            {
                // An exception must not cross into native code; the menu state then refreshes on the next activation.
                System.Diagnostics.Debug.WriteLine(e);
            }
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (!_self.IsAllocated) return;
        RemoveClipboardFormatListener(_hwnd);
        RemoveWindowSubclass(_hwnd, &Proc, SubclassId);
        _self.Free();
    }
}
