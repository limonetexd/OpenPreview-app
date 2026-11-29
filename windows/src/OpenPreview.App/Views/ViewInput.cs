using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using OpenPreview.Editing;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace OpenPreview.Views;

/// <summary>Mouse and keyboard helpers shared by the image and PDF views.</summary>
internal static partial class ViewInput
{
    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);

    public static void Beep() => MessageBeep(0);

    public static KeyModifiers Mods(VirtualKeyModifiers m) =>
        (m.HasFlag(VirtualKeyModifiers.Shift) ? KeyModifiers.Shift : 0)
        | (m.HasFlag(VirtualKeyModifiers.Control) ? KeyModifiers.Control : 0)
        | (m.HasFlag(VirtualKeyModifiers.Menu) ? KeyModifiers.Alt : 0);

    private static bool IsDown(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);

    public static KeyModifiers CurrentMods() =>
        (IsDown(VirtualKey.Shift) ? KeyModifiers.Shift : 0) | (IsDown(VirtualKey.Control) ? KeyModifiers.Control : 0) | (IsDown(VirtualKey.Menu) ? KeyModifiers.Alt : 0);

    /// <summary>Counts the clicks of a multi-click: the same spot within the system double-click time.</summary>
    public sealed class ClickCounter
    {
        private ulong _time;
        private Point _position;
        private int _count;

        public int Count(PointerPoint pt)
        {
            ulong t = pt.Timestamp;   // microseconds
            double dx = Math.Abs(pt.Position.X - _position.X), dy = Math.Abs(pt.Position.Y - _position.Y);
            bool near = dx <= GetSystemMetrics(36) / 2.0 && dy <= GetSystemMetrics(37) / 2.0;   // SM_CXDOUBLECLK, SM_CYDOUBLECLK
            _count = _count > 0 && near && t - _time <= GetDoubleClickTime() * 1000UL ? _count + 1 : 1;
            _time = t;
            _position = pt.Position;
            return _count;
        }
    }
}
