using System.Runtime.InteropServices;

namespace OpenPreview.Peek;

/// <summary>The UI Automation focused element: whether it takes text, and where it is on screen.</summary>
internal static class Automation
{
    public static (bool TextInput, Native.RECT? Bounds) FocusedElement()
    {
        try
        {
            var automation = (IUIAutomation)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"))!)!;
            var element = automation.GetFocusedElement();
            // UIA_ControlTypePropertyId; Edit, ComboBox and Document controls take text.
            bool text = element.GetCurrentPropertyValue(30003) is int type && type is 50004 or 50003 or 50030;
            Native.RECT? bounds = null;
            // UIA_BoundingRectanglePropertyId: left, top, width, height in physical screen pixels.
            if (element.GetCurrentPropertyValue(30001) is double[] { Length: 4 } r && r[2] > 0 && r[3] > 0)
                bounds = new Native.RECT((int)r[0], (int)r[1], (int)(r[0] + r[2]), (int)(r[1] + r[3]));
            return (text, bounds);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            Log.Write($"automation: {e.HResult:X8}");
            return (false, null);
        }
    }
}

[ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void _VtblGap1_5();                                           // compare (2), root, from handle, from point
    IUIAutomationElement GetFocusedElement();
}

[ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void _VtblGap1_7();                                           // SetFocus … BuildUpdatedCache
    [return: MarshalAs(UnmanagedType.Struct)] object GetCurrentPropertyValue(int property);
}
