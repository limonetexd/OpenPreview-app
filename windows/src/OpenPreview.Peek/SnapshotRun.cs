using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using OpenPreview.Editing.Peek;
using OpenPreview.Imaging;
using PreviewCore;

namespace OpenPreview.Peek;

/// <summary>
/// Test aid: --snapshot &lt;dir&gt; &lt;file&gt;... [--do &lt;action&gt;]... opens the preview window for the files without Explorer,
/// writes a PNG of the window and a state line after each action, then quits. Actions: key:Right, key:ctrl+Add,
/// cmd:ZoomIn, wait:1500.
/// </summary>
internal sealed class SnapshotRun(PeekArguments arguments)
{
    private PreviewWindow? _window;
    private bool _closed;

    public async void Start()
    {
        var directory = Directory.CreateDirectory(arguments.SnapshotDirectory!).FullName;
        var report = new List<string>();
        try
        {
            var files = arguments.Files;
            var list = PreviewList.Create(files, files.Count > 0 ? files[0] : null,
                files.Count == 1 ? () => Directory.GetFiles(Path.GetDirectoryName(files[0])!).Order().ToList() : null)!;
            _window = new PreviewWindow(list, null, null, 0, AppLocator.Find(AppContext.BaseDirectory, File.Exists));
            _window.Closed += () => _closed = true;
            await _window.ShowAsync();
            await Task.Delay(1500);
            Record(directory, report, 0, "open");

            int step = 0;
            foreach (var action in arguments.Actions)
            {
                if (_closed) break;
                Perform(action);
                int wait = action.StartsWith("wait:", StringComparison.Ordinal) ? int.Parse(action[5..]) : 900;
                await Task.Delay(wait);
                Record(directory, report, ++step, action);
            }
        }
        catch (Exception e)
        {
            report.Add($"error: {e}");
        }
        File.WriteAllLines(Path.Combine(directory, "snapshot.txt"), report);
        if (!_closed) _window?.Close();
        await Task.Delay(600);
        Application.Current.Exit();
    }

    private void Perform(string action)
    {
        var (kind, value) = action.IndexOf(':') is var at && at > 0 ? (action[..at], action[(at + 1)..]) : (action, "");
        if (kind == "cmd") _window!.Run(Enum.Parse<PreviewCommand>(value));
        else if (kind == "key")
        {
            bool ctrl = value.StartsWith("ctrl+", StringComparison.Ordinal);
            var name = ctrl ? value[5..] : value;
            int key = name.Length == 1 ? char.ToUpperInvariant(name[0]) : name switch
            {
                "OemPlus" => PreviewKeys.OemPlus,
                "OemMinus" => PreviewKeys.OemMinus,
                _ => (int)Enum.Parse<Windows.System.VirtualKey>(name),
            };
            _window!.Press(key, ctrl);
        }
    }

    private void Record(string directory, List<string> report, int step, string action)
    {
        if (_closed)
        {
            report.Add($"{step} {action}: closed");
            return;
        }
        report.Add($"{step} {action}: {_window!.Describe()}");
        if (WindowCapture.Capture(_window.Handle) is { } png)
            File.WriteAllBytes(Path.Combine(directory, $"{step}.png"), png);
    }
}

/// <summary>Window pixels including DirectComposition content (PrintWindow with PW_RENDERFULLCONTENT).</summary>
internal static class WindowCapture
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint hdc, nint bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info,
        uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    public static byte[]? Capture(nint hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var r)) return null;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return null;
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(dc, bitmap);
        try
        {
            PrintWindow(hwnd, dc, 2);
            var info = new BITMAPINFOHEADER { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
            var bgra = new byte[w * h * 4];
            GetDIBits(dc, bitmap, 0, (uint)h, bgra, ref info, 0);
            var image = new RGBABuffer(w, h);
            for (int i = 0; i < bgra.Length; i += 4)
            {
                image.Pixels[i] = bgra[i + 2];
                image.Pixels[i + 1] = bgra[i + 1];
                image.Pixels[i + 2] = bgra[i];
                image.Pixels[i + 3] = 255;
            }
            return WicImageCodec.Shared.Encode([new DecodedFrame(image, new ImageProperties())], "public.png");
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }
}
