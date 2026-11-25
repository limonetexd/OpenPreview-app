using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using OpenPreview.Editing;
using OpenPreview.Imaging;
using OpenPreview.Rendering;
using PreviewCore;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace OpenPreview;

/// <summary>
/// <c>--snapshot &lt;out-dir&gt; &lt;file&gt;... [--do action]...</c>: opens files, applies actions through the same code as real
/// input, writes each window (PrintWindow) and its canvas as PNG plus a state log, then quits (SnapshotRun in
/// AppDelegate.swift). Settings live in memory so runs never change the user's preferences.
/// Actions: any command id (rotateLeft, selectAll, selectShapeTool:Arrow, toggleMarkupToolbar, …);
/// drag:x1,y1,x2,y2[,shift] and click:x,y[,count] and hover:x,y in image pixels; key:[shift+]name;
/// type:text; wheel:x,y,delta[,ctrl|shift]; zoom:z; size:w,h; style:key=value; debugLasso; debugSmartLasso;
/// addSignature; pasteImage:path; save:path; endText.
/// </summary>
internal sealed partial class SnapshotRun
{
    private readonly string _outDir;
    private readonly List<string> _files = [];
    private readonly List<string> _actions = [];
    private readonly StringBuilder _log = new();
    private readonly Prefs _prefs;
    private readonly SignatureStore _signatures;
    private SizeD? _size;

    private SnapshotRun(string outDir, Prefs prefs)
    {
        _outDir = Path.GetFullPath(outDir);
        _prefs = prefs;
        _signatures = new SignatureStore(prefs.Store);
    }

    public static SnapshotRun? Parse(string[] args, Prefs prefs)
    {
        int i = Array.IndexOf(args, "--snapshot");
        if (i < 0 || i + 2 > args.Length) return null;
        var run = new SnapshotRun(args[i + 1], prefs);
        for (int k = i + 2; k < args.Length; k++)
        {
            if (args[k] == "--do" && k + 1 < args.Length) run._actions.Add(args[++k]);
            else if (args[k] == "--size" && k + 1 < args.Length && Doubles(args[++k]) is [var w, var h]) run._size = new SizeD(w, h);
            else run._files.Add(Path.GetFullPath(args[k]));
        }
        return run;
    }

    private static double[] Doubles(string s) =>
        s.Split(',').Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN)
            .Where(v => !double.IsNaN(v)).ToArray();

    public async void Start()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Directory.CreateDirectory(_outDir);
        try
        {
            foreach (var f in _files)
            {
                var w = new DocumentWindow(null, _prefs, _signatures);
                w.Activate();
                if (_size is { } s) w.AppWindow.ResizeClient(new SizeInt32((int)(s.Width * Scale(w)), (int)(s.Height * Scale(w))));
                await w.OpenPath(f);
                Log($"opened {Path.GetFileName(f)}: {(w.Document is null ? "FAILED" : "ok")}");
            }
            await Task.Delay(1500);
            foreach (var a in _actions)
            {
                var w = DocumentWindow.All.LastOrDefault();
                if (w is null) break;
                string result;
                try { result = Perform(w, a) ? "ok" : "not handled"; }
                catch (Exception e) { result = "error: " + e.Message; }
                Log($"action {a}: {result} (tool {w.Tools.Tool})");
                await Task.Delay(350);
            }
            await Task.Delay(1000);
            int n = 0;
            foreach (var w in DocumentWindow.All.ToList()) Capture(w, n++);
        }
        catch (Exception e)
        {
            Log($"run failed: {e}");
        }
        File.WriteAllText(Path.Combine(_outDir, "snapshot.txt"), _log.ToString());
        foreach (var w in DocumentWindow.All.ToList()) w.ForceClose();
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    private void Log(FormattableString line) => _log.AppendLine(FormattableString.Invariant(line));

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    private static double Scale(DocumentWindow w) => GetDpiForWindow(w.Hwnd) / 96.0;

    private static Point ToView(DocumentWindow w, double x, double y)
    {
        var p = w.View!.Viewport.ImageToView(new PointD(x, y));
        return new Point(p.X, p.Y);
    }

    private bool Perform(DocumentWindow w, string action)
    {
        var view = w.View;
        int colon = action.IndexOf(':');
        string verb = colon < 0 ? action : action[..colon], arg = colon < 0 ? "" : action[(colon + 1)..];
        var nums = Doubles(arg);
        switch (verb)
        {
            case "drag" when view is not null && nums.Length >= 4:
            {
                var mods = nums.Length > 4 ? KeyModifiers.Shift : KeyModifiers.None;
                view.PointerDown(ToView(w, nums[0], nums[1]), mods, 1);
                for (int i = 1; i <= 10; i++)
                {
                    double t = i / 10.0;
                    view.PointerDrag(ToView(w, nums[0] + (nums[2] - nums[0]) * t, nums[1] + (nums[3] - nums[1]) * t), mods);
                }
                view.PointerUp(ToView(w, nums[2], nums[3]), mods);
                return true;
            }
            case "click" when view is not null && nums.Length >= 2:
            {
                var p = ToView(w, nums[0], nums[1]);
                view.PointerDown(p, KeyModifiers.None, nums.Length > 2 ? (int)nums[2] : 1);
                view.PointerUp(p, KeyModifiers.None);
                return true;
            }
            case "press" when view is not null && nums.Length >= 2:
                view.PointerDown(ToView(w, nums[0], nums[1]), nums.Length > 2 ? KeyModifiers.Shift : KeyModifiers.None, 1);
                return true;
            case "move" when view is not null && nums.Length >= 2:
                view.PointerDrag(ToView(w, nums[0], nums[1]), nums.Length > 2 ? KeyModifiers.Shift : KeyModifiers.None);
                return true;
            case "release" when view is not null && nums.Length >= 2:
                view.PointerUp(ToView(w, nums[0], nums[1]), KeyModifiers.None);
                return true;
            case "tool":
            {
                var parts = arg.Split(':');
                Tool? tool = parts[0] switch
                {
                    "rect" => Tool.RectangularSelection, "ellipse" => Tool.EllipticalSelection, "lasso" => Tool.Lasso,
                    "smartLasso" => Tool.SmartLasso, "instantAlpha" => Tool.InstantAlpha, "sketch" => Tool.Sketch, "text" => Tool.TextSelection,
                    "shape" when parts.Length > 1 && Enum.TryParse<MarkupKind>(parts[1], out var k) => Tool.Shape(k),
                    "signature" when parts.Length > 1 => Tool.Signature(int.Parse(parts[1], CultureInfo.InvariantCulture)),
                    _ => null,
                };
                if (tool is not { } t) return false;
                w.Tools.Tool = t;
                return true;
            }
            case "hover" when view is not null && nums.Length >= 2:
                view.Hover(ToView(w, nums[0], nums[1]));
                return true;
            case "wheel" when view is not null && nums.Length >= 3:
            {
                var mods = arg.EndsWith(",ctrl") ? VirtualKeyModifiers.Control : arg.EndsWith(",shift") ? VirtualKeyModifiers.Shift : VirtualKeyModifiers.None;
                view.Wheel(ToView(w, nums[0], nums[1]), (int)nums[2], horizontal: false, mods);
                return true;
            }
            case "key" when view is not null:
            {
                bool shift = arg.StartsWith("shift+");
                var name = shift ? arg[6..] : arg;
                EditorKey? key = name switch
                {
                    "delete" => EditorKey.ForwardDelete, "backspace" => EditorKey.Backspace, "esc" => EditorKey.Escape,
                    "left" => EditorKey.Left, "right" => EditorKey.Right, "up" => EditorKey.Up, "down" => EditorKey.Down, _ => null,
                };
                if (key is { } k) return view.Editor.KeyDown(k, shift ? KeyModifiers.Shift : KeyModifiers.None);
                return name switch
                {
                    "pagedown" => w.Perform("goToNextPage"),
                    "pageup" => w.Perform("goToPreviousPage"),
                    _ => false,
                };
            }
            case "type" when view is not null:
                view.TypeInEditor(arg);
                return true;
            case "endText" when view is not null:
                view.Editor.EndTextEditing();
                return true;
            case "zoom" when view is not null && nums.Length >= 1:
                view.Viewport.SetZoom(nums[0]);
                return true;
            case "size" when nums.Length >= 2:
                w.AppWindow.ResizeClient(new SizeInt32((int)(nums[0] * Scale(w)), (int)(nums[1] * Scale(w))));
                return true;
            case "debugLasso" when view is not null:
                view.Editor.DebugLasso(smart: false);
                return true;
            case "debugSmartLasso" when view is not null:
                view.Editor.DebugLasso(smart: true);
                return true;
            case "addSignature":
                _signatures.Add(new Signature([
                    [new(0, 0.1), new(0.15, 0.3), new(0.3, 0.05), new(0.45, 0.25), new(0.6, 0.1), new(1, 0.2)],
                    [new(0.2, 0), new(0.8, 0)],
                ]));
                return true;
            case "pasteImage" when view is not null:
            {
                var data = File.ReadAllBytes(arg);
                var img = WicImageCodec.Shared.Decode(data).Frames[0].Image;
                view.Editor.PasteImage(img, WicImageCodec.Shared.Encode([new DecodedFrame(img, new ImageProperties())], "public.png"));
                return true;
            }
            case "save" when w.Document is { } doc:
            {
                var type = Path.GetExtension(arg).ToLowerInvariant() switch
                {
                    ".jpg" or ".jpeg" => "public.jpeg", ".tif" or ".tiff" => "public.tiff", ".gif" => "com.compuserve.gif",
                    ".bmp" => "com.microsoft.bmp", ".heic" => "public.heic", _ => "public.png",
                };
                doc.SaveAs(arg, type);
                return true;
            }
            case "style":
            {
                var kv = arg.Split('=', 2);
                if (kv.Length != 2) return false;
                var t = w.Tools;
                switch (kv[0])
                {
                    case "width": t.LineWidth = double.Parse(kv[1], CultureInfo.InvariantCulture); return true;
                    case "size": t.FontSize = double.Parse(kv[1], CultureInfo.InvariantCulture); return true;
                    case "font": t.FontName = kv[1]; return true;
                    case "stroke": t.StrokeColor = Hex(kv[1]); return true;
                    case "fill": t.FillColor = kv[1] == "none" ? RGBAColor.Clear : Hex(kv[1]); return true;
                    case "text": t.TextColor = Hex(kv[1]); return true;
                    default: return false;
                }
            }
            default:
                return w.Perform(action);
        }
    }

    private static RGBAColor Hex(string s)
    {
        s = s.TrimStart('#');
        int v = int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new RGBAColor(((v >> 16) & 255) / 255.0, ((v >> 8) & 255) / 255.0, (v & 255) / 255.0);
    }

    private void Capture(DocumentWindow w, int n)
    {
        var name = $"{n}-{Sanitize(w.Document?.DisplayName ?? "empty")}";
        if (WindowCapture.Capture(w.Hwnd) is { } png) File.WriteAllBytes(Path.Combine(_outDir, name + "-window.png"), png);
        Log($"captured {name}: title \"{w.AppTitleBar.Title}\" subtitle \"{w.AppTitleBar.Subtitle}\" markupBar {(w.MarkupBarVisible ? "shown" : "hidden")}");
        if (w.View is not { } view || w.Document is not { } doc) return;
        var canvas = view.RenderSnapshot();
        File.WriteAllBytes(Path.Combine(_outDir, name + "-canvas.png"), WicImageCodec.Shared.Encode([new DecodedFrame(canvas, new ImageProperties())], "public.png"));
        var f = doc.CurrentFrame!;
        var vp = view.Viewport;
        var e = view.Editor;
        Log($"  image {f.PixelSize.Width}x{f.PixelSize.Height} frames {doc.Frames.Count} current {doc.CurrentIndex} edited {doc.IsEdited}");
        Log($"  view {vp.ViewSize.Width:0}x{vp.ViewSize.Height:0} mag {vp.Magnification:0.####} fit {vp.FitsWindow} scroll {vp.ScrollX:0.#},{vp.ScrollY:0.#} imageRect {Rect(vp.ImageRectInView)}");
        Log($"  selection {(e.Selection is null ? "none" : e.Selection.GetType().Name + " " + Rect(e.Selection.Bounds))} selectedShape {(e.SelectedShape is null ? "none" : "yes")} editing {(e.EditingShape is null ? "no" : "yes")} magnifier {e.MagnifierOn}");
        Log($"  undo \"{doc.UndoManager.UndoActionName}\" redo \"{doc.UndoManager.RedoActionName}\" tool {w.Tools.Tool}");
        foreach (var s in f.Markup)
            Log($"  markup {s.Kind}{(s.ImageData is null ? "" : "(image)")} frame {Rect(s.Frame)} stroke {s.StrokeColor} width {s.LineWidth:0.##} text '{s.Text}'");
    }

    private static string Rect(RectD r) => r.IsNull ? "null" : $"({r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#})";

    private static string Sanitize(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}

/// <summary>Window pixels including DirectComposition content (PrintWindow with PW_RENDERFULLCONTENT).</summary>
internal static partial class WindowCapture
{
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint hwnd, nint hdc, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, out RECT rect);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint hdc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint hdc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint hdc, int w, int h);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint hdc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint hdc);
    [LibraryImport("gdi32.dll")] private static unsafe partial int GetDIBits(nint hdc, nint bmp, uint start, uint lines, byte* bits, BITMAPINFOHEADER* info, uint usage);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    public static unsafe byte[]? Capture(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return null;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return null;
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(dc, bmp);
        try
        {
            PrintWindow(hwnd, dc, 2);
            var info = new BITMAPINFOHEADER { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
            var bgra = new byte[w * h * 4];
            fixed (byte* p = bgra) GetDIBits(dc, bmp, 0, (uint)h, p, &info, 0);
            var img = new RGBABuffer(w, h);
            for (int i = 0; i < bgra.Length; i += 4)
            {
                img.Pixels[i] = bgra[i + 2];
                img.Pixels[i + 1] = bgra[i + 1];
                img.Pixels[i + 2] = bgra[i];
                img.Pixels[i + 3] = 255;
            }
            return WicImageCodec.Shared.Encode([new DecodedFrame(img, new ImageProperties())], "public.png");
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }
}
