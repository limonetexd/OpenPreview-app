using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenPreview.Editing;
using OpenPreview.Pdf;
using PreviewCore;
using Windows.System;

namespace OpenPreview.Views;

/// <summary>Dialogs of the PDF window: password, permissions, redaction warning, Go to Page, and PDF Export options.</summary>
internal static class PdfDialogs
{
    private static ContentDialog Make(XamlRoot root, string title) => new()
    {
        XamlRoot = root,
        Title = title,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        PrimaryButtonText = "OK",
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
    };

    private static TextBlock Label(string text) => new() { Text = text, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    private static void Place(Grid g, FrameworkElement e, int row, int col, int span = 1)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        Grid.SetColumnSpan(e, span);
        g.Children.Add(e);
    }

    /// <summary>Warns once that redaction is permanent when the Redact tool is chosen (PVPDFSupressPDFRedactionAlertKey).</summary>
    public static async Task RedactionWarningIfNeeded(XamlRoot root, Prefs prefs)
    {
        if (prefs.SuppressRedactionAlert) return;
        var suppress = new CheckBox { Content = "Don’t show this warning again" };
        var d = Make(root, "Redacted content is permanently removed.");
        d.CloseButtonText = "";
        d.Content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Any content marked for redaction will be permanently deleted when the document is closed.", TextWrapping = TextWrapping.Wrap },
                suppress,
            },
        };
        await d.ShowAsync();
        if (suppress.IsChecked == true) prefs.SuppressRedactionAlert = true;
    }

    /// <summary>Password prompt for a locked PDF; returns the entered password or null if cancelled.</summary>
    public static async Task<string?> EnterPassword(XamlRoot root, string documentName, bool wrongAttempt = false)
    {
        var box = new PasswordBox { MinWidth = 260, PlaceholderText = "Password" };
        var stack = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = wrongAttempt ? "The password was incorrect. Try again." : "Enter the password to open this document.",
                    TextWrapping = TextWrapping.Wrap,
                },
                box,
            },
        };
        var d = Make(root, $"“{documentName}” is locked.");
        d.PrimaryButtonText = "Open";
        d.Content = stack;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && box.Password.Length > 0)
            {
                // Let the dialog's DefaultButton handle Enter unless PasswordBox swallows it.
                e.Handled = false;
            }
        };
        return await d.ShowAsync() == ContentDialogResult.Primary ? box.Password : null;
    }

    /// <summary>File › Edit Permissions… (PermissionsSheet in Panels.swift): open/owner passwords and allowed actions.</summary>
    public static async Task EditPermissions(XamlRoot root, PdfDocumentModel document)
    {
        var security = document.Security.Changed ? document.Security.Value : null;
        var current = security?.Permissions ?? (document.IsEncrypted ? document.Permissions : PdfPermissions.All);
        bool wasProtected = security is not null || (!document.Security.Changed && document.IsEncrypted);

        var requireOpen = new CheckBox
        {
            Content = "Require password to open document",
            IsChecked = security is { UserPassword.Length: > 0 },
        };
        var openPw = new PasswordBox { PlaceholderText = "Open password", Width = 220, IsEnabled = requireOpen.IsChecked == true };
        requireOpen.Checked += (_, _) => openPw.IsEnabled = true;
        requireOpen.Unchecked += (_, _) => { openPw.IsEnabled = false; openPw.Password = ""; };

        var ownerPw = new PasswordBox
        {
            PlaceholderText = "Owner password (required)",
            Width = 220,
            Password = security?.OwnerPassword ?? "",
        };

        (string Label, PdfPermissions Flag)[] items =
        [
            ("Printing", PdfPermissions.Print | PdfPermissions.PrintHighQuality),
            ("Copying text and graphics", PdfPermissions.Copy | PdfPermissions.Accessibility),
            ("Inserting, deleting, and rotating pages", PdfPermissions.Assemble),
            ("Inserting comments and signatures", PdfPermissions.Annotate),
            ("Filling existing form fields", PdfPermissions.FillForms),
            ("Making other changes", PdfPermissions.Modify),
        ];
        var boxes = items.Select(it => new CheckBox
        {
            Content = it.Label,
            IsChecked = !wasProtected || (current & it.Flag) != 0,
        }).ToList();

        var stack = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Set passwords and restrict what others can do with this document. Changes apply when you save.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) },
                requireOpen,
                openPw,
                new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4), Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] },
            },
        };
        foreach (var b in boxes) stack.Children.Add(b);
        stack.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4), Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });
        stack.Children.Add(new TextBlock { Text = "Permissions password:", Margin = new Thickness(0, 2, 0, 0) });
        stack.Children.Add(ownerPw);

        var d = Make(root, "Permissions");
        d.PrimaryButtonText = "Apply";
        d.SecondaryButtonText = wasProtected ? "Remove Protection" : "";
        d.IsPrimaryButtonEnabled = ownerPw.Password.Length > 0;
        ownerPw.PasswordChanged += (_, _) => d.IsPrimaryButtonEnabled = ownerPw.Password.Length > 0;
        d.Content = stack;

        var result = await d.ShowAsync();
        if (result == ContentDialogResult.Secondary && wasProtected)
        {
            document.SetSecurity(null);
            return;
        }
        if (result != ContentDialogResult.Primary || ownerPw.Password.Length == 0) return;

        var allowed = PdfPermissions.None;
        for (int i = 0; i < items.Length; i++)
            if (boxes[i].IsChecked == true) allowed |= items[i].Flag;
        var user = requireOpen.IsChecked == true ? openPw.Password : "";
        document.SetSecurity(new PdfEncryption(ownerPw.Password, user, allowed));
    }

    /// <summary>Go › Go to Page…: page number (1-based) or logical page label.</summary>
    public static async Task<string?> GoToPage(XamlRoot root, int pageCount)
    {
        var box = new TextBox { MinWidth = 220, PlaceholderText = "Page number or label" };
        var d = Make(root, "Go to Page");
        d.Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = $"Enter a page number (1–{pageCount}) or page label." },
                box,
            },
        };
        return await d.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    }

    /// <summary>File › Export as PDF…: optional encryption password before the save picker.</summary>
    public static async Task<PdfSaveOptions?> ExportPdfOptions(XamlRoot root)
    {
        var encrypt = new CheckBox { Content = "Encrypt" };
        var pw = new PasswordBox { PlaceholderText = "Password", Width = 200, IsEnabled = false };
        encrypt.Checked += (_, _) => pw.IsEnabled = true;
        encrypt.Unchecked += (_, _) => { pw.IsEnabled = false; pw.Password = ""; };

        var d = Make(root, "Export as PDF");
        d.PrimaryButtonText = "Export…";
        d.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { encrypt, pw } };
        d.PrimaryButtonClick += (_, e) =>
        {
            if (encrypt.IsChecked == true && pw.Password.Length == 0) e.Cancel = true;
        };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return null;
        return encrypt.IsChecked == true && pw.Password.Length > 0
            ? new PdfSaveOptions { Encryption = new PdfEncryption(pw.Password, pw.Password) }
            : new PdfSaveOptions();
    }

    /// <summary>File › Export As… for PDF: PDF (with optional encryption) or an image format of the current page.</summary>
    public static async Task<(string Type, double? Quality, double Dpi, PdfSaveOptions? PdfOptions)?> ExportPdfAsOptions(
        XamlRoot root, IImageCodec codec)
    {
        var formats = new List<(string Id, string Name, bool IsPdf, bool SupportsQuality)>
        {
            (PdfExportCodec.PdfType, "PDF", true, false),
        };
        foreach (var f in codec.ExportFormats)
            if (f.Identifier != PdfExportCodec.PdfType) formats.Add((f.Identifier, f.Name, false, f.SupportsQuality));

        var format = new ComboBox { ItemsSource = formats.Select(f => f.Name).ToList(), SelectedIndex = 0, MinWidth = 200 };
        var encrypt = new CheckBox { Content = "Encrypt" };
        var pw = new PasswordBox { PlaceholderText = "Password", Width = 200, IsEnabled = false };
        encrypt.Checked += (_, _) => pw.IsEnabled = true;
        encrypt.Unchecked += (_, _) => { pw.IsEnabled = false; pw.Password = ""; };

        var dpiBox = new TextBox { Text = "144", Width = 90 };
        var dpiLabel = Label("Resolution:");
        var dpiRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { dpiBox, new TextBlock { Text = "pixels/inch", VerticalAlignment = VerticalAlignment.Center } },
        };

        var quality = new Slider { Minimum = 0, Maximum = 1, StepFrequency = 0.01, Value = 0.85, Width = 200, IsThumbToolTipEnabled = false };
        var qualityLabel = Label("Quality:");
        qualityLabel.VerticalAlignment = VerticalAlignment.Top;
        qualityLabel.Margin = new Thickness(0, 6, 0, 0);
        var qualityRow = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                quality,
                new Grid { Width = 200, Children = { new TextBlock { Text = "Least", FontSize = 11 }, new TextBlock { Text = "Best", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right } } },
            },
        };

        var encryptLabel = Label("Security:");
        var encryptRow = new StackPanel { Spacing = 6, Children = { encrypt, pw } };

        void Update()
        {
            if (format.SelectedIndex < 0) return;
            var (_, _, isPdf, supportsQ) = formats[format.SelectedIndex];
            encryptLabel.Visibility = encryptRow.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
            dpiLabel.Visibility = dpiRow.Visibility = isPdf ? Visibility.Collapsed : Visibility.Visible;
            qualityLabel.Visibility = qualityRow.Visibility = !isPdf && supportsQ ? Visibility.Visible : Visibility.Collapsed;
        }
        format.SelectionChanged += (_, _) => Update();
        Update();

        var grid = new Grid { RowSpacing = 10, ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(grid, Label("Format:"), 0, 0);
        Place(grid, format, 0, 1);
        Place(grid, encryptLabel, 1, 0);
        Place(grid, encryptRow, 1, 1);
        Place(grid, dpiLabel, 2, 0);
        Place(grid, dpiRow, 2, 1);
        Place(grid, qualityLabel, 3, 0);
        Place(grid, qualityRow, 3, 1);

        var d = Make(root, "Export");
        d.PrimaryButtonText = "Export…";
        d.Content = grid;
        d.PrimaryButtonClick += (_, e) =>
        {
            if (format.SelectedIndex < 0) { e.Cancel = true; return; }
            var (_, _, isPdf, _) = formats[format.SelectedIndex];
            if (isPdf && encrypt.IsChecked == true && pw.Password.Length == 0) e.Cancel = true;
            if (!isPdf && (!double.TryParse(dpiBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var dpi) || dpi <= 0))
                e.Cancel = true;
        };

        if (await d.ShowAsync() != ContentDialogResult.Primary || format.SelectedIndex < 0) return null;
        var chosen = formats[format.SelectedIndex];
        if (chosen.IsPdf)
        {
            var opts = encrypt.IsChecked == true && pw.Password.Length > 0
                ? new PdfSaveOptions { Encryption = new PdfEncryption(pw.Password, pw.Password) }
                : new PdfSaveOptions();
            return (chosen.Id, null, 144, opts);
        }
        double parsedDpi = double.TryParse(dpiBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var v) && v > 0 ? v : 144;
        return (chosen.Id, chosen.SupportsQuality ? Math.Round(quality.Value, 2) : null, parsedDpi, null);
    }
}
