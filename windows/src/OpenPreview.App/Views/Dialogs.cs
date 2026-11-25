using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenPreview.Editing;
using PreviewCore;

namespace OpenPreview.Views;

internal enum SaveChoice { Save, DontSave, Cancel }

/// <summary>Sheets of the image window (signature pad, manage signatures, save prompt, errors).</summary>
internal static class Dialogs
{
    private static ContentDialog Make(XamlRoot root, string title) => new()
    {
        XamlRoot = root,
        Title = title,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
    };

    public static async Task ShowError(XamlRoot root, string title, string message)
    {
        var d = Make(root, title);
        d.Content = message;
        d.CloseButtonText = "OK";
        await d.ShowAsync();
    }

    /// <summary>NSDocument's close prompt (interim until autosave and versions arrive in M7).</summary>
    public static async Task<SaveChoice> AskToSave(XamlRoot root, string name)
    {
        var d = Make(root, $"Do you want to save the changes made to the document “{name}”?");
        d.Content = "Your changes will be lost if you don’t save them.";
        d.PrimaryButtonText = "Save";
        d.SecondaryButtonText = "Don’t Save";
        d.CloseButtonText = "Cancel";
        d.DefaultButton = ContentDialogButton.Primary;
        return await d.ShowAsync() switch
        {
            ContentDialogResult.Primary => SaveChoice.Save,
            ContentDialogResult.Secondary => SaveChoice.DontSave,
            _ => SaveChoice.Cancel,
        };
    }

    /// <summary>SignaturePanel.run: draw a signature with the mouse, pen or touchpad; right-click clears.</summary>
    public static async Task<Signature?> CreateSignature(XamlRoot root)
    {
        var pad = new SignaturePad();
        var text = new TextBlock { Text = "Sign your name in the box using the mouse or pen.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var d = Make(root, "Create Signature");
        d.Content = new StackPanel { Children = { text, pad } };
        d.PrimaryButtonText = "Done";
        d.CloseButtonText = "Cancel";
        d.DefaultButton = ContentDialogButton.Primary;
        return await d.ShowAsync() == ContentDialogResult.Primary ? pad.Signature : null;
    }

    /// <summary>SignaturePanel.manage: choose a signature to remove, with Preview's confirmation (RemoveSignaturePrompt).</summary>
    public static async Task ManageSignatures(XamlRoot root, SignatureStore store)
    {
        if (store.Signatures.Count == 0) return;
        var combo = new ComboBox { ItemsSource = Enumerable.Range(1, store.Signatures.Count).Select(i => $"Signature {i}").ToList(), SelectedIndex = 0, MinWidth = 220 };
        var d = Make(root, "Manage Signatures");
        d.Content = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Choose a signature to remove." }, combo } };
        d.PrimaryButtonText = "Remove Signature";
        d.CloseButtonText = "Done";
        if (await d.ShowAsync() != ContentDialogResult.Primary || combo.SelectedIndex < 0) return;
        int index = combo.SelectedIndex;
        var c = Make(root, "Are you sure you want to remove the selected signature? This action cannot be undone.");
        c.PrimaryButtonText = "Remove Signature";
        c.CloseButtonText = "Cancel";
        if (await c.ShowAsync() == ContentDialogResult.Primary) store.Remove(index);
    }
}

/// <summary>Drawing pad for signatures (SignaturePad in Panels.swift): strokes in pad coordinates, converted to y-up.</summary>
internal sealed partial class SignaturePad : UserControl
{
    private const double PadWidth = 420, PadHeight = 160;
    private readonly Canvas _canvas = new() { Width = PadWidth, Height = PadHeight, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly List<List<PointD>> _strokes = [];
    private Polyline? _current;

    public SignaturePad()
    {
        var border = new Border
        {
            Child = _canvas,
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
            Background = (Brush)Application.Current.Resources["TextControlBackground"],
        };
        _canvas.Children.Add(new Line
        {
            X1 = 20, Y1 = PadHeight - 40, X2 = PadWidth - 20, Y2 = PadHeight - 40, StrokeThickness = 1,
            Stroke = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        });
        _canvas.PointerPressed += (_, e) =>
        {
            var pt = e.GetCurrentPoint(_canvas);
            if (pt.Properties.IsRightButtonPressed) { Clear(); return; }
            _strokes.Add([new PointD(pt.Position.X, pt.Position.Y)]);
            _current = new Polyline
            {
                StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stroke = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
            };
            _current.Points.Add(pt.Position);
            _canvas.Children.Add(_current);
            _canvas.CapturePointer(e.Pointer);
        };
        _canvas.PointerMoved += (_, e) =>
        {
            if (_current is null) return;
            var p = e.GetCurrentPoint(_canvas).Position;
            _strokes[^1].Add(new PointD(p.X, p.Y));
            _current.Points.Add(p);
        };
        _canvas.PointerReleased += (_, e) => { _current = null; _canvas.ReleasePointerCapture(e.Pointer); };
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Cross);
        Content = border;
    }

    private void Clear()
    {
        _strokes.Clear();
        foreach (var p in _canvas.Children.OfType<Polyline>().ToList()) _canvas.Children.Remove(p);
    }

    /// <summary>Strokes flipped to y-up (as the macOS pad view) and normalised.</summary>
    public Signature? Signature =>
        Editing.Signature.FromPad(_strokes.Select(s => (IReadOnlyList<PointD>)s.Select(p => new PointD(p.X, PadHeight - p.Y)).ToArray()).ToArray());
}
