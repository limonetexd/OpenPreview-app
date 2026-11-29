using System.ComponentModel;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenPreview.Editing;
using OpenPreview.Rendering;
using PreviewCore;

namespace OpenPreview.Views;

/// <summary>One entry of the thumbnail list or contact sheet: a page, or the name of a document in a group.</summary>
public sealed class ThumbItem : INotifyPropertyChanged
{
    public required GroupMember Member { get; init; }
    public required int MemberIndex { get; init; }
    /// <summary>-1 for the header row naming a document.</summary>
    public int Page { get; init; } = -1;
    public string Header { get; init; } = "";
    public string Label { get; init; } = "";
    public double Width { get; set; }
    public double Height { get; set; }
    public Visibility HeaderVisibility => Page < 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PageVisibility => Page < 0 ? Visibility.Collapsed : Visibility.Visible;

    private ImageSource? _image;
    public ImageSource? Image
    {
        get => _image;
        set
        {
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }

    /// <summary>What the current image was drawn from; a different key means it is out of date.</summary>
    internal object? RenderedKey;

    public event PropertyChangedEventHandler? PropertyChanged;

    public override string ToString() => Page < 0 ? Header : $"Page {Label}";
}

/// <summary>Builds and draws page thumbnails (ThumbnailCell and thumbnail(member:page:) in Sidebar.swift).</summary>
internal static class Thumbnails
{
    private const string TemplateXaml = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <StackPanel HorizontalAlignment="Center" Spacing="3" Padding="2,4">
                <TextBlock Text="{Binding Header}" Visibility="{Binding HeaderVisibility}" FontWeight="SemiBold" FontSize="12"
                           TextTrimming="CharacterEllipsis" HorizontalAlignment="Left" />
                <Border Width="{Binding Width}" Height="{Binding Height}" Visibility="{Binding PageVisibility}" Background="White"
                        BorderBrush="#50808080" BorderThickness="1" HorizontalAlignment="Center">
                    <Image Source="{Binding Image}" Stretch="Uniform" />
                </Border>
                <TextBlock Text="{Binding Label}" Visibility="{Binding PageVisibility}" FontSize="11" HorizontalAlignment="Center" />
            </StackPanel>
        </DataTemplate>
        """;

    private static DataTemplate? s_template;
    public static DataTemplate Template => s_template ??= (DataTemplate)XamlReader.Load(TemplateXaml);

    /// <summary>Height over width of a page as shown.</summary>
    public static double Aspect(GroupMember member, int page)
    {
        if (member.Pdf is { } pdf)
        {
            var info = pdf.Pdf.GetPageInfo(page);
            double w = Math.Max(info.CropBox.Width, 1), h = Math.Max(info.CropBox.Height, 1);
            return info.Rotation % 180 != 0 ? w / h : h / w;
        }
        var size = member.Image!.Frames[page].PixelSize;
        return size.Height / Math.Max(size.Width, 1);
    }

    public static string Label(GroupMember member, int page, Prefs prefs) =>
        member.Pdf is { } pdf && prefs.PdfLogicalPages && pdf.PageLabel(page) is { Length: > 0 } label ? label : $"{page + 1}";

    /// <summary>A header per document when there are several, then one entry per page or frame.</summary>
    public static List<ThumbItem> Build(DocumentGroup group, Prefs prefs, double width)
    {
        var items = new List<ThumbItem>();
        for (int m = 0; m < group.Members.Count; m++)
        {
            var member = group.Members[m];
            if (group.IsGroup) items.Add(new ThumbItem { Member = member, MemberIndex = m, Header = member.DisplayName });
            if (member.Pdf is { IsLocked: true }) continue;
            for (int p = 0; p < member.PageCount; p++)
            {
                items.Add(new ThumbItem
                {
                    Member = member, MemberIndex = m, Page = p, Label = Label(member, p, prefs),
                    Width = width, Height = Math.Round(width * Aspect(member, p)),
                });
            }
        }
        return items;
    }

    /// <summary>Changes when the picture of a page would change.</summary>
    private static object Key(ThumbItem item) => item.Member.Pdf is { } pdf
        ? (pdf.Revision(item.Page), (int)item.Width)
        : (item.Member.Image!.Frames[item.Page], (int)item.Width);

    /// <summary>Draws the picture of an item off the UI thread when it is missing or out of date.</summary>
    public static async void Update(ThumbItem item, double rasterScale)
    {
        if (item.Page < 0 || item.Page >= item.Member.PageCount) return;
        var key = Key(item);
        if (Equals(item.RenderedKey, key)) return;
        item.RenderedKey = key;
        var member = item.Member;
        int page = item.Page;
        int w = Math.Max(1, (int)Math.Round(item.Width * rasterScale));
        double aspect = Aspect(member, page);
        int h = Math.Max(1, (int)Math.Round(w * aspect));
        var frame = member.Image?.Frames[page];
        try
        {
            var (bytes, bw, bh) = await Task.Run(() =>
            {
                RGBABuffer picture;
                if (member.Pdf is { } pdf)
                {
                    var info = pdf.Pdf.GetPageInfo(page);
                    double shown = info.Rotation % 180 != 0 ? info.CropBox.Height : info.CropBox.Width;
                    picture = pdf.Pdf.Render(page, w / Math.Max(shown, 1));
                }
                else
                {
                    picture = ImageOps.Resize(frame!.Rendered(App.Codec, Win2DTextRasterizer.Shared), new SizeD(w, h)).Image;
                }
                var pixels = Win2DExtensions.PremultipliedRgba(picture, 0, 0, picture.Width, picture.Height);
                for (int i = 0; i + 3 < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                return (pixels, picture.Width, picture.Height);
            });
            if (!Equals(item.RenderedKey, key)) return;
            var bitmap = new WriteableBitmap(bw, bh);
            bytes.AsBuffer().CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();
            item.Image = bitmap;
        }
        catch (Exception e) when (e is Pdf.PdfException or PreviewException or ObjectDisposedException or ArgumentOutOfRangeException)
        {
            // The page went away while it was being drawn; the next reload draws the new one.
            item.RenderedKey = null;
        }
    }

    /// <summary>Draws entries as the list shows them.</summary>
    public static void RenderOnDemand(ListViewBase list, Func<double> rasterScale) =>
        list.ContainerContentChanging += (_, args) =>
        {
            if (!args.InRecycleQueue && args.Item is ThumbItem item) Update(item, rasterScale());
        };
}
