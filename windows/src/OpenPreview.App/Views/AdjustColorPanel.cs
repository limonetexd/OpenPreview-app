using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using PreviewCore;
using Windows.Foundation;
using Windows.System;
using WinColor = Windows.UI.Color;

namespace OpenPreview.Views;

/// <summary>
/// Tools › Adjust Color… (AdjustColorController in AdjustColor.swift): histogram with levels knobs, nine sliders,
/// white point dropper, Auto Levels and Reset All. One shared panel follows the active image window. A slider drag
/// updates the image live and makes one undo step when it ends.
/// </summary>
internal sealed partial class AdjustColorPanel : PanelWindow
{
    private static AdjustColorPanel? s_shared;

    /// <summary>The panel; created on first use.</summary>
    public static AdjustColorPanel Shared => s_shared ??= new AdjustColorPanel();

    public static AdjustColorPanel? IfCreated => s_shared;

    private readonly List<(AdjustColorRow Row, Slider Slider)> _sliders = [];
    private readonly HistogramView _histogram = new();
    private readonly Button _dropper, _autoLevels, _resetAll;
    private readonly AdjustmentSession _session = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _commitTimer;
    private DocumentWindow? _target;
    private ImageDocument? _document;
    private string _undoName = "";
    private RGBABuffer? _histogramFor, _histogramBase;
    private bool _syncing, _pointerDown;

    private AdjustColorPanel() : base("Adjust Color", 330, 520)
    {
        _commitTimer = DispatcherQueue.CreateTimer();
        _commitTimer.Interval = TimeSpan.FromMilliseconds(350);
        _commitTimer.IsRepeating = false;
        _commitTimer.Tick += (_, _) => { if (!_pointerDown) Commit(); };

        var grid = new Grid { RowSpacing = 2, ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        foreach (var row in AdjustColorModel.Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = row.Label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var range = row.Maximum - row.Minimum;
            var slider = new Slider
            {
                Minimum = row.Minimum, Maximum = row.Maximum, StepFrequency = range / 1000, SmallChange = range / 100, LargeChange = range / 10,
                TickFrequency = range / 2, TickPlacement = TickPlacement.Outside, IsThumbToolTipEnabled = false, VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(slider, row.Label.TrimEnd(':'));
            var r = row;
            slider.ValueChanged += (_, e) => SliderMoved(r, e.NewValue);
            slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { _pointerDown = true; _commitTimer.Stop(); }), true);
            slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => PointerEnded()), true);
            slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => PointerEnded()), true);
            Grid.SetRow(label, grid.RowDefinitions.Count - 1);
            Grid.SetRow(slider, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(slider, 1);
            grid.Children.Add(label);
            grid.Children.Add(slider);
            _sliders.Add((row, slider));
        }

        _histogram.LevelsChanged += LevelsChanged;
        _dropper = new Button { Content = Icons.Eyedropper(), Padding = new Thickness(8, 5, 8, 5) };
        ToolTipService.SetToolTip(_dropper, "Click a neutral part of the image to set the white point");
        AutomationProperties.SetName(_dropper, "White Point");
        _dropper.Click += (_, _) => ArmDropper();
        _autoLevels = new Button { Content = "Auto Levels" };
        _autoLevels.Click += (_, _) =>
        {
            if (_document is not { } d) return;
            Commit();
            var reduced = d.CurrentFrame is { } f && ReferenceEquals(_histogramFor, f.Base) ? _histogramBase : null;
            if (!AdjustColorModel.AutoLevels(d, reduced)) Beep();
            Sync();
        };
        _resetAll = new Button { Content = "Reset All" };
        _resetAll.Click += (_, _) =>
        {
            Commit();
            if (_document is { } d) AdjustColorModel.ResetAll(d);
            Sync();
        };
        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_autoLevels, 1);
        Grid.SetColumn(_resetAll, 3);
        buttons.Children.Add(_dropper);
        buttons.Children.Add(_autoLevels);
        buttons.Children.Add(_resetAll);

        var root = new StackPanel { Spacing = 12, Padding = new Thickness(14), Children = { _histogram, grid, buttons } };
        // Undo and redo reach the image window, as in a non-activating panel.
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Z, VirtualKeyModifiers.Control, "undo"));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Y, VirtualKeyModifiers.Control, "redo"));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, "redo"));
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Content = root;
        root.Loaded += (_, _) =>
        {
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(Scaled(root.DesiredSize.Width), Scaled(root.DesiredSize.Height)));
        };
        Sync();
    }

    private KeyboardAccelerator Accelerator(VirtualKey key, VirtualKeyModifiers mods, string command)
    {
        var a = new KeyboardAccelerator { Key = key, Modifiers = mods };
        a.Invoked += (_, e) =>
        {
            Commit();
            _target?.Perform(command);
            e.Handled = true;
        };
        return a;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);

    private static void Beep() => MessageBeep(0);

    /// <summary>show(): re-target at <paramref name="window"/> and bring the panel up.</summary>
    public void Show(DocumentWindow window)
    {
        Retarget(window);
        ShowNear(window);
    }

    /// <summary>windowControllerChanged: follows the frontmost image window (null: disabled controls).</summary>
    public void Retarget(DocumentWindow? window)
    {
        var doc = window?.Document;
        if (ReferenceEquals(window, _target) && ReferenceEquals(doc, _document)) return;
        Commit();
        if (_document is not null) _document.ContentChanged -= OnDocumentChanged;
        _target = window;
        _document = doc;
        if (_document is not null) _document.ContentChanged += OnDocumentChanged;
        Sync();
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        if (!_session.IsDragging) Sync();
    }

    private void Sync()
    {
        _syncing = true;
        try
        {
            var frame = _document?.CurrentFrame;
            var a = frame?.Adjustments ?? ColorAdjustments.Neutral;
            foreach (var (row, slider) in _sliders)
            {
                slider.Value = Math.Clamp(row.Get(a), row.Minimum, row.Maximum);
                slider.IsEnabled = frame is not null;
            }
            _dropper.IsEnabled = _autoLevels.IsEnabled = _resetAll.IsEnabled = _histogram.IsEnabled = frame is not null;
            if (frame is not null && !ReferenceEquals(_histogramFor, frame.Base))
            {
                _histogramFor = frame.Base;
                _histogramBase = AdjustColorModel.HistogramBase(frame.Base);
            }
            _histogram.SetBins(frame is null ? null : AdjustColorModel.Histogram(AdjustColorModel.HistogramSource(frame, _histogramBase)));
            var (lo, mid, hi) = AdjustColorModel.Levels(a);
            _histogram.SetLevels(lo, mid, hi);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SliderMoved(AdjustColorRow row, double value)
    {
        if (_syncing || _document is not { } doc) return;
        if (_session.IsDragging && _undoName != row.UndoName) Commit();
        _undoName = row.UndoName;
        _session.Change(doc, a => row.Set(a, value), row.UndoName, done: false);
        // Keyboard and track clicks have no pointer release: commit once the value rests.
        if (!_pointerDown) { _commitTimer.Stop(); _commitTimer.Start(); }
    }

    private void PointerEnded()
    {
        if (!_pointerDown) return;
        _pointerDown = false;
        Commit();
    }

    private void Commit()
    {
        _commitTimer.Stop();
        if (!_session.IsDragging || _document is not { } doc) return;
        _session.Change(doc, a => a, _undoName, done: true);
        Sync();
    }

    private void LevelsChanged(double lo, double mid, double hi, bool done)
    {
        if (_document is not { } doc) return;
        if (_session.IsDragging && _undoName != AdjustColorModel.LevelsUndoName) Commit();
        _undoName = AdjustColorModel.LevelsUndoName;
        _session.Change(doc, a => AdjustColorModel.WithLevels(a, lo, mid, hi), _undoName, done);
        if (done) Sync();
    }

    /// <summary>whitePointDropper: the next click on the image sets the white point.</summary>
    internal void ArmDropper()
    {
        if (_target?.View is not { } view || _document is not { } doc) return;
        Commit();
        var editor = view.Editor;
        editor.EyedropperHandler = p =>
        {
            if (!AdjustColorModel.SetWhitePoint(doc, p)) view.Beep();
            Sync();
        };
        _target.Activate();
        view.Focus(FocusState.Programmatic);
    }

    /// <summary>For the snapshot harness: one slider change, released at once.</summary>
    internal bool SetSlider(string label, double value)
    {
        var entry = _sliders.FirstOrDefault(s => string.Equals(s.Row.Label.TrimEnd(':'), label, StringComparison.OrdinalIgnoreCase));
        if (entry.Row is null) return false;
        entry.Slider.Value = value;
        Commit();
        return true;
    }

    internal string Describe() => string.Join(", ", _sliders.Select(s => $"{s.Row.Label.TrimEnd(':')} {s.Slider.Value:0.###}{(s.Slider.IsEnabled ? "" : " (off)")}"));
}

/// <summary>
/// Histogram with black point, midtone and white point knobs (HistogramLevelsView in AdjustColor.swift, Preview's
/// PVHistogramSlider). Arrow keys move the focused knob by 0.01; Tab and Shift+Tab move between the knobs and then on
/// to the other controls (Preview cycles the three knobs; leaving at the ends keeps Windows keyboard navigation).
/// </summary>
internal sealed partial class HistogramView : UserControl
{
    private const double PlotInset = 6, KnobArea = 14;
    private readonly CanvasControl _canvas = new();
    private double[][]? _bins;
    private double _lo, _mid = 0.5, _hi = 1;
    private int? _dragging;
    private int _focused;
    private bool _hasFocus;

    public event Action<double, double, double, bool>? LevelsChanged;

    public HistogramView()
    {
        Width = 290;
        Height = 110;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        AutomationProperties.SetName(this, "Levels");
        Content = _canvas;
        _canvas.Draw += (s, e) => Draw(e.DrawingSession);
        _canvas.PointerPressed += (_, e) =>
        {
            if (!IsEnabled) return;
            var p = e.GetCurrentPoint(_canvas).Position;
            double[] xs = [X(_lo), X(_lo + (_hi - _lo) * _mid), X(_hi)];
            _dragging = Enumerable.Range(0, 3).MinBy(i => Math.Abs(xs[i] - p.X));
            _focused = _dragging.Value;
            Focus(FocusState.Pointer);
            _canvas.CapturePointer(e.Pointer);
            Drag(p.X, done: false);
            e.Handled = true;
        };
        _canvas.PointerMoved += (_, e) => { if (_dragging is not null) Drag(e.GetCurrentPoint(_canvas).Position.X, done: false); };
        _canvas.PointerReleased += (_, e) =>
        {
            if (_dragging is null) return;
            Drag(e.GetCurrentPoint(_canvas).Position.X, done: true);
            _dragging = null;
            _canvas.ReleasePointerCapture(e.Pointer);
        };
        _canvas.PointerCaptureLost += (_, _) => { if (_dragging is not null) { _dragging = null; LevelsChanged?.Invoke(_lo, _mid, _hi, true); } };
        GotFocus += (_, _) => { _hasFocus = true; _canvas.Invalidate(); };
        LostFocus += (_, _) => { _hasFocus = false; _canvas.Invalidate(); };
        IsEnabledChanged += (_, _) => _canvas.Invalidate();
    }

    public void SetBins(double[][]? bins)
    {
        _bins = bins;
        _canvas.Invalidate();
    }

    public void SetLevels(double lo, double mid, double hi)
    {
        if (_dragging is not null) return;
        (_lo, _mid, _hi) = (lo, mid, hi);
        _canvas.Invalidate();
    }

    private Rect Plot => new(PlotInset, 0, Math.Max(1, ActualWidth - 2 * PlotInset), Math.Max(1, ActualHeight - KnobArea));
    private double X(double v) => Plot.X + v * Plot.Width;

    private void Drag(double x, bool done)
    {
        double v = Math.Clamp((x - Plot.X) / Plot.Width, 0, 1);
        switch (_dragging)
        {
            case 0: _lo = Math.Min(v, _hi - 0.01); break;
            case 2: _hi = Math.Max(v, _lo + 0.01); break;
            default: _mid = Math.Clamp((v - _lo) / Math.Max(_hi - _lo, 0.01), 0.01, 0.99); break;
        }
        _canvas.Invalidate();
        LevelsChanged?.Invoke(_lo, _mid, _hi, done);
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (!IsEnabled) { base.OnKeyDown(e); return; }
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        double step = 0;
        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Down: step = -0.01; break;
            case VirtualKey.Right or VirtualKey.Up: step = 0.01; break;
            case VirtualKey.Tab when !shift && _focused < 2: _focused++; _canvas.Invalidate(); e.Handled = true; return;
            case VirtualKey.Tab when shift && _focused > 0: _focused--; _canvas.Invalidate(); e.Handled = true; return;
            default: base.OnKeyDown(e); return;
        }
        switch (_focused)
        {
            case 0: _lo = Math.Clamp(_lo + step, 0, _hi - 0.01); break;
            case 2: _hi = Math.Clamp(_hi + step, _lo + 0.01, 1); break;
            default: _mid = Math.Clamp(_mid + step, 0.01, 0.99); break;
        }
        _canvas.Invalidate();
        LevelsChanged?.Invoke(_lo, _mid, _hi, true);
        e.Handled = true;
    }

    private void Draw(Microsoft.Graphics.Canvas.CanvasDrawingSession ds)
    {
        var plot = Plot;
        ds.FillRoundedRectangle(plot, 3, 3, WinColor.FromArgb(217, 0, 0, 0));
        if (_bins is { } bins)
        {
            WinColor[] colours = [WinColor.FromArgb(115, 255, 59, 48), WinColor.FromArgb(115, 52, 199, 89), WinColor.FromArgb(115, 0, 122, 255)];
            for (int c = 0; c < 3; c++)
            {
                using var path = new CanvasPathBuilder(ds);
                path.BeginFigure((float)plot.Left, (float)plot.Bottom);
                for (int i = 0; i < 256; i++)
                    path.AddLine((float)(plot.Left + i / 255.0 * plot.Width), (float)(plot.Bottom - bins[c][i] * (plot.Height - 4)));
                path.AddLine((float)plot.Right, (float)plot.Bottom);
                path.EndFigure(CanvasFigureLoop.Closed);
                using var geometry = CanvasGeometry.CreatePath(path);
                ds.FillGeometry(geometry, colours[c]);
            }
        }
        var accent = (Application.Current.Resources["SystemAccentColor"] as WinColor?) ?? Colors.DodgerBlue;
        var outline = IsEnabled ? WinColor.FromArgb(255, 128, 128, 128) : WinColor.FromArgb(120, 128, 128, 128);
        double[] positions = [_lo, _lo + (_hi - _lo) * _mid, _hi];
        WinColor[] fills = [Colors.Black, Colors.Gray, Colors.White];
        for (int i = 0; i < 3; i++)
        {
            float px = (float)X(positions[i]);
            var tri = CanvasGeometry.CreatePolygon(ds, [new Vector2(px, (float)plot.Bottom), new Vector2(px - 6, (float)ActualHeight - 2), new Vector2(px + 6, (float)ActualHeight - 2)]);
            ds.FillGeometry(tri, fills[i]);
            bool focused = _hasFocus && _focused == i;
            ds.DrawGeometry(tri, focused ? accent : outline, focused ? 2 : 1);
        }
    }
}
