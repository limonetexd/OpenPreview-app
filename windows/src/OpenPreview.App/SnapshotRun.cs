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
    /// <summary>--group: open all files together in one window.</summary>
    private bool _group;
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
            else if (args[k] == "--group") run._group = true;
            else if (args[k] == "--instance" && k + 1 < args.Length) k++;   // read by App (a private single-instance name)
            else run._files.Add(Path.GetFullPath(args[k]));
        }
        DocumentWindow.VersionRoot = Path.Combine(run._outDir, "versions");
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
            foreach (var batch in _group ? [_files] : _files.Select(f => new List<string> { f }))
            {
                var w = new DocumentWindow(null, _prefs, _signatures);
                w.Activate();
                if (_size is { } s) w.AppWindow.ResizeClient(new SizeInt32((int)(s.Width * Scale(w)), (int)(s.Height * Scale(w))));
                await w.OpenPaths(batch);
                Log($"opened {string.Join(", ", batch.Select(Path.GetFileName))}: {(w.Document is null && w.Pdf is null ? "FAILED" : "ok")}");
            }
            await Task.Delay(1500);
            Log($"actions: {_actions.Count}");
            foreach (var a in _actions)
            {
                var w = DocumentWindow.All.LastOrDefault();
                if (w is null) break;
                Log($"start {a}");
                string result;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // wait:<seconds> lets another process (a second launch handing files over) act meanwhile.
                if (a.StartsWith("wait:", StringComparison.Ordinal) && double.TryParse(a[5..], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                    Log($"action {a}: ok");
                    continue;
                }
                try { result = Perform(w, a) ? "ok" : "not handled"; }
                catch (Exception e) { result = "error: " + e.Message + " at " + e.StackTrace?.Split('\n').FirstOrDefault()?.Trim(); }
                long ms = clock.ElapsedMilliseconds;
                await Task.Delay(350);
                foreach (var (root, name) in _pendingCaptures) await SaveXaml(root, name);
                _pendingCaptures.Clear();
                Log($"action {a}: {result} (tool {w.Tools.Tool}, {ms} ms; display {w.View?.LastDisplayMilliseconds ?? 0} ms)");
            }
            await Task.Delay(1000);
            int n = 0;
            foreach (var w in DocumentWindow.All.ToList()) Capture(w, n++);
            await CapturePanels();
        }
        catch (Exception e)
        {
            Log($"run failed: {e}");
        }
        File.WriteAllText(Path.Combine(_outDir, "snapshot.txt"), _log.ToString());
        Views.SettingsWindow.Open?.Close();
        foreach (var w in DocumentWindow.All.ToList()) w.ForceClose();
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    private void Log(FormattableString line)
    {
        _log.AppendLine(FormattableString.Invariant(line));
        // Written after every line so a run that hangs still shows the action it stopped at.
        try { File.WriteAllText(Path.Combine(_outDir, "snapshot.txt"), _log.ToString()); }
        catch (IOException) { }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    private static double Scale(DocumentWindow w) => GetDpiForWindow(w.Hwnd) / 96.0;

    private static Point ToView(DocumentWindow w, double x, double y)
    {
        var p = w.View!.Viewport.ImageToView(new PointD(x, y));
        return new Point(p.X, p.Y);
    }

    /// <summary>A point of the current PDF page in user space (origin bottom-left) as a view point.</summary>
    private static Point ToPdfView(DocumentWindow w, double x, double y)
    {
        var pane = w.PdfPane!;
        var p = pane.Viewport.ToView(pane.Viewport.CurrentPage, new PointD(x, y));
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
                    "note" => Tool.Note, "redact" => Tool.Redact,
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
            case "type" when w.PdfPane is not null:
                return w.PdfPane.TypeInEditor(arg);
            case "endText" when w.PdfPane is not null:
                w.PdfPane.Editor.EndEditing();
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
            // PDF view: points are PDF user space on the current page (origin bottom-left), as the tests use them.
            case "pdfdrag" when w.PdfPane is not null && nums.Length >= 4:
            {
                var pane = w.PdfPane;
                var mods = nums.Length > 4 ? KeyModifiers.Shift : KeyModifiers.None;
                pane.PointerDown(ToPdfView(w, nums[0], nums[1]), mods, 1);
                for (int i = 1; i <= 10; i++)
                {
                    double t = i / 10.0;
                    pane.PointerDrag(ToPdfView(w, nums[0] + (nums[2] - nums[0]) * t, nums[1] + (nums[3] - nums[1]) * t), mods);
                }
                pane.PointerUp(ToPdfView(w, nums[2], nums[3]), mods);
                return true;
            }
            case "pdfclick" when w.PdfPane is not null && nums.Length >= 2:
            {
                var pane = w.PdfPane;
                var p = ToPdfView(w, nums[0], nums[1]);
                pane.PointerDown(p, KeyModifiers.None, nums.Length > 2 ? (int)nums[2] : 1);
                pane.PointerUp(p, KeyModifiers.None);
                return true;
            }
            case "pdfhover" when w.PdfPane is not null && nums.Length >= 2:
                w.PdfPane.Hover(ToPdfView(w, nums[0], nums[1]));
                return true;
            case "pdfwheel" when w.PdfPane is not null && nums.Length >= 3:
            {
                var mods = arg.EndsWith(",ctrl") ? VirtualKeyModifiers.Control
                    : arg.EndsWith(",shift") ? VirtualKeyModifiers.Shift : VirtualKeyModifiers.None;
                w.PdfPane.Wheel(ToPdfView(w, nums[0], nums[1]), (int)nums[2], horizontal: false, mods);
                return true;
            }
            case "pdfpage" when w.PdfPane is not null && nums.Length >= 1:
                w.PdfPane.Viewport.GoToPage((int)nums[0] - 1);
                return true;
            case "pdfmode" when w.PdfPane is not null:
            {
                PdfDisplayMode? mode = arg switch
                {
                    "continuous" => PdfDisplayMode.Continuous, "single" => PdfDisplayMode.SinglePage, "two" => PdfDisplayMode.TwoUp, _ => null,
                };
                if (mode is not { } m) return false;
                w.PdfPane.Viewport.Mode = m;
                return true;
            }
            case "pdfzoom" when w.PdfPane is not null && nums.Length >= 1:
                w.PdfPane.Viewport.SetZoom(nums[0]);
                return true;
            case "pdfkey" when w.PdfPane is not null:
            {
                bool shift = arg.StartsWith("shift+");
                var name = shift ? arg[6..] : arg;
                EditorKey? key = name switch
                {
                    "delete" => EditorKey.ForwardDelete, "backspace" => EditorKey.Backspace, "esc" => EditorKey.Escape,
                    "left" => EditorKey.Left, "right" => EditorKey.Right, "up" => EditorKey.Up, "down" => EditorKey.Down, _ => null,
                };
                return key is { } k && w.PdfPane.Editor.KeyDown(k, shift ? KeyModifiers.Shift : KeyModifiers.None);
            }
            case "pdfsearch" when w.PdfPane is not null:
                w.PdfPane.Editor.Search(arg);
                Log($"  search \"{arg}\": {w.PdfPane.Editor.SearchResults.Count} hits, index {w.PdfPane.Editor.SearchIndex}");
                return true;
            case "pdfmarkup" when w.PdfPane is not null:
            {
                PdfMarkupStyle? style = arg switch
                {
                    "highlight" => PdfMarkupStyle.Highlight, "underline" => PdfMarkupStyle.Underline,
                    "strike" or "strikethrough" => PdfMarkupStyle.StrikeOut, _ => null,
                };
                if (style is not { } st) return false;
                w.PdfPane.Editor.MarkUpSelection(st);
                return true;
            }
            case "pdfendtext" when w.PdfPane is not null:
                w.PdfPane.Editor.EndEditing();
                return true;
            case "sidebar":
                if (Enum.TryParse<OpenPreview.Editing.SidebarMode>(arg, ignoreCase: true, out var sidebarMode))
                {
                    w.ShowSidebar(sidebarMode);
                    return true;
                }
                return false;
            case "row" when nums.Length >= 1:
                w.ClickSidebarRow((int)nums[0]);
                return true;
            case "describe":
                Log($"  {w.DescribeGroup()}");
                return true;
            // version: what Settings > About shows, plus the exe's file version (what Settings > Apps shows).
            case "version":
            {
                var fileVersion = System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion;
                Log($"  {OpenPreview.Editing.AppVersion.Current.Report}; file version {fileVersion}; folder {AppContext.BaseDirectory}");
                Log($"  {w.DescribeMenuBar()}");
                return true;
            }
            case "titlebar":
                Log($"  {w.DescribeTitleBar()}");
                return true;
            case "titletree":
                Log($"{w.DescribeTitleBarTree()}");
                return true;
            // Tabs. tabs: the strip, the Window menu and the group; tab:<n> selects the n-th tab through the strip (1-based);
            // closetab:<n> closes it (autosave or prompt first); newtab:<path>[|<path>] opens files as tabs of this window;
            // dragtab:<from>,<to> moves a tab item as a drag does; forward:<path>[|<path>] is what a second launch from
            // Explorer does (the window used last takes the files); wait:<seconds> pauses the run.
            case "tabs":
                Log($"  {w.DescribeTabs()}");
                return true;
            case "tab" when nums.Length >= 1:
                w.SelectTab((int)nums[0] - 1);
                return true;
            case "closetab" when nums.Length >= 1 && (int)nums[0] >= 1 && (int)nums[0] <= w.Group.Members.Count:
                _ = w.CloseTabAsync(w.Group.Members[(int)nums[0] - 1]);
                return true;
            case "open":   // what the Open dialog does with its result (not an explicit New Tab): goes by the settings
                _ = w.OpenPaths(arg.Split('|').Select(Path.GetFullPath).ToList());
                return true;
            case "newtab":
                _ = w.OpenPaths(arg.Split('|').Select(Path.GetFullPath).ToList(), asTabs: true);
                return true;
            case "dragtab" when nums.Length >= 2:
                return w.DragTab((int)nums[0] - 1, (int)nums[1] - 1);
            case "forward":
                DocumentWindow.OpenForwarded(arg.Split('|').Select(Path.GetFullPath).ToList());
                return true;
            case "revert" when w.Group.Current is { FilePath: { } path } member:
                _ = w.RevertToSavedAsync(member, path);
                return true;
            case "find":
                w.StartSearch(arg);
                return true;
            case "autosave":
                w.AutosaveNow();
                return true;
            case "pdfsave" when w.Pdf is not null:
                w.Pdf.SaveAs(arg);
                return true;
            // M4 panels: the same models and panel code as the controls.
            case "adjust" when w.Document is not null:
            {
                var kv = arg.Split('=', 2);
                var panel = Views.AdjustColorPanel.Shared;
                panel.Show(w);
                if (kv.Length != 2 || !double.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return kv[0].Length == 0;
                return panel.SetSlider(kv[0], v);
            }
            case "whitePointDropper" when w.Document is not null:
                Views.AdjustColorPanel.Shared.Show(w);
                Views.AdjustColorPanel.Shared.ArmDropper();
                return w.View?.Editor.EyedropperHandler is not null;
            case "autoLevels" when w.Document is { } doc:
                return AdjustColorModel.AutoLevels(doc);
            case "resetAll" when w.Document is { } doc:
                return AdjustColorModel.ResetAll(doc);
            case "whitePoint" when w.Document is { } doc && nums.Length >= 2:
                return AdjustColorModel.SetWhitePoint(doc, new PointD(nums[0], nums[1]));
            case "adjustSize" when w.Document?.CurrentFrame is { } frame:
            {
                // adjustSize:width,height[,dpi][,keep]  (keep = without resampling)
                var m = new AdjustSizeModel(frame.PixelSize, frame.Dpi, null) { Resample = !arg.EndsWith(",keep"), ScaleProportionally = false };
                if (nums.Length >= 3) m.SetResolution(nums[2]);
                if (m.Resample && nums.Length >= 2) { m.SetWidth(nums[0]); m.SetHeight(nums[1]); }
                Log($"  adjust size: {m.ResultPixels.Width}x{m.ResultPixels.Height} at {m.Dpi:0.##} dpi, {m.ResultText}, undo {m.UndoName}");
                return m.Apply(w.Document);
            }
            case "assignProfile" when w.Document is { } doc:
            {
                var p = ColorProfiles.Assignable.FirstOrDefault(x => x.Name.Equals(arg, StringComparison.OrdinalIgnoreCase));
                return p is not null && doc.Edit("Assign Profile", f => f.Assign(p));
            }
            case "keyword" when w.Document is { } doc:
            {
                var parts = arg.Split(':', 3);
                return parts[0] switch
                {
                    "add" when parts.Length >= 2 => InspectorModel.AddKeyword(doc, parts[1]) == KeywordResult.Changed,
                    "rename" when parts.Length == 3 => InspectorModel.RenameKeyword(doc, int.Parse(parts[1], CultureInfo.InvariantCulture), parts[2]) == KeywordResult.Changed,
                    "remove" when parts.Length >= 2 => InspectorModel.RemoveKeywords(doc, parts[1].Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture))),
                    _ => false,
                };
            }
            case "removeLocation" when w.Document is { } doc:
                return InspectorModel.RemoveLocationInfo(doc);
            case "inspector":
            {
                var panel = Views.InspectorPanel.Shared;
                if (!panel.IsShown) panel.Toggle(w);
                if (arg.Length > 0) panel.SelectTab(arg);
                return true;
            }
            case "export" when w.Document is { } doc:
            {
                // export:path|type[|quality]
                var parts = arg.Split('|');
                if (parts.Length < 2) return false;
                double? q = parts.Length > 2 ? double.Parse(parts[2], CultureInfo.InvariantCulture) : null;
                doc.Export(parts[0], parts[1], q);
                return true;
            }
            // Dialogs and panel controls driven through the visual tree and UI Automation (no real input needed):
            // command:<id> runs a window command without waiting (it may open a dialog);
            // ui:set:<kind>:<n>=<value> sets the n-th TextBox/ComboBox/CheckBox of the open dialog or a panel;
            // ui:press:<name> invokes the button with that Name or automation name; ui:capture:<file> saves the dialog.
            case "command":
                return w.Perform(arg);
            case "ui":
                return Ui(w, arg);
            case "settings":
                Views.SettingsWindow.ShowShared(_prefs);
                if (arg.Length > 0) Views.SettingsWindow.Open?.SelectPane(arg);
                return true;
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

    private static IEnumerable<Microsoft.UI.Xaml.DependencyObject> Descendants(Microsoft.UI.Xaml.DependencyObject root)
    {
        int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }

    /// <summary>The open dialog of the window, else the visible panel whose title starts with the given text.</summary>
    private static Microsoft.UI.Xaml.FrameworkElement? UiRoot(DocumentWindow w, string? panel)
    {
        if (panel is null && w.Content.XamlRoot is { } xr &&
            Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(xr).Select(p => p.Child).OfType<Microsoft.UI.Xaml.Controls.ContentDialog>().FirstOrDefault() is { } d)
            return d;
        Microsoft.UI.Xaml.Window? host = panel switch
        {
            "inspector" when Views.InspectorPanel.IfCreated is { IsShown: true } i => i,
            "color" when Views.AdjustColorPanel.IfCreated is { IsShown: true } c => c,
            "settings" => Views.SettingsWindow.Open,
            _ => null,
        };
        if (host?.Content is not Microsoft.UI.Xaml.FrameworkElement content) return null;
        // A dialog shown by the panel (e.g. the duplicate keyword alert) comes first.
        return content.XamlRoot is { } r && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(r).Select(p => p.Child)
            .OfType<Microsoft.UI.Xaml.Controls.ContentDialog>().FirstOrDefault() is { } dialog ? dialog : content;
    }

    private bool Ui(DocumentWindow w, string arg)
    {
        // ui:<verb>:...[@panel]
        string? panel = null;
        int at = arg.LastIndexOf('@');
        if (at > 0) { panel = arg[(at + 1)..]; arg = arg[..at]; }
        var parts = arg.Split(':', 3);
        var root = UiRoot(w, panel);
        if (root is null) return false;
        // Template parts (the hidden text box of every ComboBox) are not the dialog's own fields.
        var all = Descendants(root).Where(d => d is not Microsoft.UI.Xaml.Controls.TextBox { Name: "EditableText" }).ToList();
        switch (parts[0])
        {
            case "set" when parts.Length == 3:
            {
                var kv = parts[2].Split('=', 2);
                int n = int.Parse(kv[0], CultureInfo.InvariantCulture);
                string value = kv.Length > 1 ? kv[1] : "";
                switch (parts[1])
                {
                    case "text" when all.OfType<Microsoft.UI.Xaml.Controls.TextBox>().ElementAtOrDefault(n) is { } t:
                        t.Text = value;
                        return true;
                    case "combo" when all.OfType<Microsoft.UI.Xaml.Controls.ComboBox>().ElementAtOrDefault(n) is { } c:
                        foreach (var item in c.Items)
                        {
                            var text = item is Microsoft.UI.Xaml.Controls.ContentControl cc ? cc.Content?.ToString() : item?.ToString();
                            if (text == value) { c.SelectedItem = item; return true; }
                        }
                        return false;
                    case "check" when all.OfType<Microsoft.UI.Xaml.Controls.CheckBox>().ElementAtOrDefault(n) is { } k:
                        k.IsChecked = value == "true";
                        return true;
                    case "radio" when all.OfType<Microsoft.UI.Xaml.Controls.RadioButtons>().ElementAtOrDefault(n) is { } rb:
                        rb.SelectedIndex = int.Parse(value, CultureInfo.InvariantCulture);
                        return true;
                    case "slider" when all.OfType<Microsoft.UI.Xaml.Controls.Slider>().ElementAtOrDefault(n) is { } sl:
                        sl.Value = double.Parse(value, CultureInfo.InvariantCulture);
                        return true;
                    default:
                        return false;
                }
            }
            case "press" when parts.Length >= 2:
            {
                var b = all.OfType<Microsoft.UI.Xaml.Controls.Primitives.ButtonBase>().FirstOrDefault(x =>
                    x.Name == parts[1] || Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(x) == parts[1] || x.Content?.ToString() == parts[1]);
                if (b is null) return false;
                if (b is Microsoft.UI.Xaml.Controls.Button button) new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button).Invoke();
                else if (b is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton toggle) new Microsoft.UI.Xaml.Automation.Peers.ToggleButtonAutomationPeer(toggle).Toggle();
                return true;
            }
            case "focusout":
                // Move focus off a text box being edited (commits it, as clicking elsewhere does).
                return all.OfType<Microsoft.UI.Xaml.Controls.Control>().FirstOrDefault(c => c.IsTabStop && c is not Microsoft.UI.Xaml.Controls.TextBox)?.Focus(Microsoft.UI.Xaml.FocusState.Programmatic) ?? false;
            case "capture" when parts.Length >= 2:
                Log($"  {(root is Microsoft.UI.Xaml.Controls.ContentDialog cd ? $"dialog \"{cd.Title}\"" : "panel")}: {string.Join(" | ", all.Select(UiText).Where(t => t is not null))}");
                _pendingCaptures.Add((root, parts[1]));
                return true;
            default:
                return false;
        }
    }

    private readonly List<(Microsoft.UI.Xaml.UIElement Root, string Name)> _pendingCaptures = [];

    private static string? UiText(Microsoft.UI.Xaml.DependencyObject d) => d switch
    {
        Microsoft.UI.Xaml.Controls.TextBox t => $"[{t.Text}]",
        Microsoft.UI.Xaml.Controls.ComboBox c => $"<{(c.SelectedItem is Microsoft.UI.Xaml.Controls.ContentControl cc ? cc.Content : c.SelectedItem)}>",
        Microsoft.UI.Xaml.Controls.CheckBox k => $"{k.Content}={k.IsChecked}",
        Microsoft.UI.Xaml.Controls.Slider s => $"slider {s.Value:0.##}",
        Microsoft.UI.Xaml.Controls.TextBlock tb when tb.Text.Length > 0 => tb.Text,
        _ => null,
    };

    private static RGBAColor Hex(string s)
    {
        s = s.TrimStart('#');
        int v = int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new RGBAColor(((v >> 16) & 255) / 255.0, ((v >> 8) & 255) / 255.0, (v & 255) / 255.0);
    }

    private void Capture(DocumentWindow w, int n)
    {
        var name = $"{n}-{Sanitize(w.Document?.DisplayName ?? w.Pdf?.DisplayName ?? "empty")}";
        Log($"{w.DescribeGroup()}");
        if (WindowCapture.Capture(w.Hwnd) is { } png) File.WriteAllBytes(Path.Combine(_outDir, name + "-window.png"), png);
        Log($"captured {name}: title \"{w.AppTitleBar.Title}\" subtitle \"{w.AppTitleBar.Subtitle}\" markupBar {(w.MarkupBarVisible ? "shown" : "hidden")}");
        if (w.PdfPane is { } pane && w.Pdf is { } pdf)
        {
            var pdfCanvas = pane.RenderSnapshot();
            File.WriteAllBytes(Path.Combine(_outDir, name + "-canvas.png"), WicImageCodec.Shared.Encode([new DecodedFrame(pdfCanvas, new ImageProperties())], "public.png"));
            var pdfViewport = pane.Viewport;
            var pdfEditor = pane.Editor;
            Log($"  pdf {pdf.PageCount} pages current {pdfViewport.CurrentPage} mode {pdfViewport.Mode} edited {pdf.IsEdited} locked {pdf.IsLocked}");
            Log($"  view {pdfViewport.ViewSize.Width:0}x{pdfViewport.ViewSize.Height:0} mag {pdfViewport.Magnification:0.####} fit {pdfViewport.FitsWindow} scroll {pdfViewport.ScrollX:0.#},{pdfViewport.ScrollY:0.#} content {pdfViewport.ContentSize.Width:0.#}x{pdfViewport.ContentSize.Height:0.#}");
            Log($"  marquee {(pdfEditor.Marquee is { } m ? $"{m.Page} {Rect(m.Rect)}" : "none")} text \"{pdfEditor.SelectedText.Replace("\n", "\\n")}\" selected {(pdfEditor.Selected is { } s ? $"page {s.Page} #{s.Annotation.Id} {s.Annotation.Type}" : "none")} magnifier {pdfEditor.MagnifierOn}");
            Log($"  search \"{pdfEditor.SearchQuery}\" {pdfEditor.SearchResults.Count} hits index {pdfEditor.SearchIndex} annotations on page [{string.Join(", ", pdf.Annotations(pdfViewport.CurrentPage).Select(a => a.Type))}]");
            Log($"  undo \"{pdf.UndoManager.UndoActionName}\" redo \"{pdf.UndoManager.RedoActionName}\" tool {w.Tools.Tool}");
            return;
        }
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
        if (!f.Adjustments.IsNeutral) Log($"  adjustments {f.Adjustments}; last display image {view.LastDisplayMilliseconds} ms");
        Log($"  dpi {f.Dpi:0.##} profile {(f.Properties.TryGetValue(ImageProperties.ProfileName, out var pn) ? pn : "-")} keywords [{string.Join(", ", InspectorModel.Keywords(f))}] location {(InspectorModel.Location(f) is { } loc ? $"{loc.Latitude:0.####},{loc.Longitude:0.####}" : "none")}");
        foreach (var s in f.Markup)
            Log($"  markup {s.Kind}{(s.ImageData is null ? "" : "(image)")} frame {Rect(s.Frame)} stroke {s.StrokeColor} width {s.LineWidth:0.##} text '{s.Text}'");
    }

    /// <summary>
    /// Open panels: their XAML content rendered to PNG (RenderTargetBitmap; window captures of Mica windows come out
    /// black) plus a line of their state.
    /// </summary>
    private async Task CapturePanels()
    {
        if (Views.AdjustColorPanel.IfCreated is { IsShown: true } color)
        {
            await SaveXaml(color.Content, "panel-adjust-color.png");
            Log($"panel Adjust Color: {color.Describe()}");
        }
        if (Views.InspectorPanel.IfCreated is { IsShown: true } inspector)
        {
            await SaveXaml(inspector.Content, "panel-inspector.png");
            Log($"panel Inspector: {inspector.Describe()}");
        }
        if (Views.SettingsWindow.Open is { } settings)
        {
            await SaveXaml(settings.Content, "settings.png");
            Log($"settings window open");
        }
    }

    private async Task SaveXaml(Microsoft.UI.Xaml.UIElement? root, string name)
    {
        if (root is null) return;
        try
        {
            var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await rtb.RenderAsync(root);
            var pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(await rtb.GetPixelsAsync());
            var img = Win2DExtensions.FromPremultipliedBgra(pixels, rtb.PixelWidth, rtb.PixelHeight);
            File.WriteAllBytes(Path.Combine(_outDir, name), WicImageCodec.Shared.Encode([new DecodedFrame(img, new ImageProperties())], "public.png"));
        }
        catch (Exception e)
        {
            Log($"  capture {name} failed: {e.Message}");
        }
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
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] private static unsafe partial int GetDIBits(nint hdc, nint bmp, uint start, uint lines, byte* bits, BITMAPINFOHEADER* info, uint usage);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    /// <param name="fromScreen">Copy the window's area of the screen instead (windows with a Mica backdrop, which
    /// PrintWindow returns black); the window must be visible and in front.</param>
    public static unsafe byte[]? Capture(nint hwnd, bool fromScreen = false)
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
            if (fromScreen) BitBlt(dc, 0, 0, w, h, screen, r.Left, r.Top, 0x00CC0020 | 0x40000000);   // SRCCOPY | CAPTUREBLT
            else PrintWindow(hwnd, dc, 2);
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
