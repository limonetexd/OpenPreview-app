using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace OpenPreview.Peek;

internal sealed record OpenHandler(string Name, Action Invoke);

/// <summary>Opening files with their apps, and the registered preview handlers.</summary>
internal static class ShellFiles
{
    public static void Open(string path) => Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public static void Start(ProcessStartInfo info)
    {
        try
        {
            using var _ = Process.Start(info);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Write($"open: {e.Message}");
        }
    }

    /// <summary>The name of the app that opens the file, for "Open with …"; null when there is none.</summary>
    public static string? DefaultAppName(string path)
    {
        var ext = Path.GetExtension(path);
        if (ext.Length == 0) return null;
        const int ignoreUnknown = 0x400;                          // no "pick an app" stand-in for unknown types
        // Store apps (Photos…) are reported as the system launcher; their name is on the ProgID.
        if (Query(20 /* ASSOCSTR_PROGID */, ext, null, ignoreUnknown) is { } progId && PackagedAppName(progId) is { } name)
            return name;
        var friendly = Query(4 /* ASSOCSTR_FRIENDLYAPPNAME */, ext, null, ignoreUnknown);
        return friendly is "Windows.System.Launcher" ? null : friendly;
    }

    private static string? PackagedAppName(string progId)
    {
        using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(progId + @"\Application");
        // The ApplicationName string there can name an older version of the package; the app model id does not.
        if (key?.GetValue("AppUserModelID") is not string id) return null;
        try
        {
            return Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(id).DisplayInfo.DisplayName;
        }
        catch (Exception e) when (e is COMException or ArgumentException or FileNotFoundException)
        {
            return null;
        }
    }

    public static Guid? PreviewHandler(string path)
    {
        var ext = Path.GetExtension(path);
        if (ext.Length == 0) return null;
        // ASSOCSTR_SHELLEXTENSION with the IPreviewHandler IID.
        return Guid.TryParse(Query(16, ext, "{8895b1c6-b41f-4c1c-a562-0d564250836f}", 0), out var id) ? id : null;
    }

    private static string? Query(int what, string association, string? extra, int flags)
    {
        var buffer = new char[1024];
        uint size = (uint)buffer.Length;
        return AssocQueryString(flags, what, association, extra, buffer, ref size) == 0 && size > 1
            ? new string(buffer, 0, (int)size - 1) : null;
    }

    /// <summary>The apps Windows recommends for the file's type ("Open with" menu).</summary>
    public static IReadOnlyList<OpenHandler> Handlers(string path)
    {
        var list = new List<OpenHandler>();
        var ext = Path.GetExtension(path);
        if (ext.Length == 0 || SHAssocEnumHandlers(ext, 1 /* ASSOC_FILTER_RECOMMENDED */, out var enumerator) != 0)
            return list;
        var next = new IAssocHandler[1];
        while (enumerator.Next(1, next, out uint got) == 0 && got == 1)
        {
            var handler = next[0];
            if (handler.GetUIName(out var name) == 0) list.Add(new OpenHandler(name!, () => Invoke(handler, path)));
        }
        return list;
    }

    private static void Invoke(IAssocHandler handler, string path)
    {
        var itemId = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");     // IShellItem
        if (SHCreateItemFromParsingName(path, 0, ref itemId, out var item) != 0) return;
        var dataHandler = new Guid("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4"); // BHID_DataObject
        var dataId = typeof(IDataObject).GUID;
        try
        {
            handler.Invoke((IDataObject)item.BindToHandler(0, ref dataHandler, ref dataId));
        }
        catch (COMException e)
        {
            Log.Write($"open with: {e.HResult:X8}");
        }
    }

    /// <summary>The system's "Choose another app" dialog.</summary>
    public static void ChooseApp(nint owner, string path)
    {
        var info = new OPENASINFO { File = path, Flags = 0x4 /* OAIF_EXEC */ };
        SHOpenWithDialog(owner, ref info);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENASINFO
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public int Flags;
    }

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int what, string association, string? extra,
        [Out] char[] buffer, ref uint size);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(string extra, int filter, out IEnumAssocHandlers handlers);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid riid,
        out IShellItem item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(nint parent, ref OPENASINFO info);
}

[ComImport, Guid("973810AE-9599-4B88-9E4D-6EE98C9552DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumAssocHandlers
{
    [PreserveSig]
    int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IAssocHandler[] handlers,
        out uint fetched);
}

[ComImport, Guid("F04061AC-1659-4A3F-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAssocHandler
{
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    [PreserveSig] int GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    void _VtblGap1_3();                                           // icon location, IsRecommended, MakeDefault
    void Invoke(IDataObject data);
}
