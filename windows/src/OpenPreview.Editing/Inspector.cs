using System.Collections;
using System.Globalization;
using PreviewCore;

namespace OpenPreview.Editing;

public enum KeywordResult { Changed, Unchanged, Duplicate }

/// <summary>
/// Tools › Show Inspector for images (InspectorController in Inspector.swift; Preview's PVInspector* panels): rows of
/// the General Info, More Info, Keywords and Annotations tabs and the edits they make, without UI.
/// </summary>
public static partial class InspectorModel
{
    /// <summary>File attributes read by the app (size and dates of the file on disk).</summary>
    public sealed record FileFacts(long Size, DateTime? Created, DateTime? Modified);

    /// <summary>Tab titles; the window title is "&lt;tab&gt; Inspector" (showPanelSetForContentKind:).</summary>
    public static IReadOnlyList<string> ImageTabs { get; } = ["General Info", "More Info", "Keywords", "Annotations"];

    private static readonly Dictionary<string, string> s_types = new()
    {
        ["public.jpeg"] = "JPEG image", ["public.png"] = "PNG image", ["public.tiff"] = "TIFF image",
        ["com.compuserve.gif"] = "GIF image", ["com.microsoft.bmp"] = "Windows BMP image", ["public.heic"] = "HEIC image",
        ["public.heif"] = "HEIF image", ["public.avif"] = "AVIF image", ["org.webmproject.webp"] = "WebP image",
        ["public.jpeg-2000"] = "JPEG 2000 image", ["com.microsoft.ico"] = "Windows icon image", ["public.jxl"] = "JPEG XL image",
        ["com.microsoft.wdp"] = "JPEG XR image", ["com.adobe.raw-image"] = "Raw image", ["com.adobe.pdf"] = "PDF document",
        ["com.microsoft.dds"] = "DirectDraw Surface image",
    };

    /// <summary>"Document type:" (UTType.localizedDescription on macOS).</summary>
    public static string TypeDescription(string? uti) => uti is null ? "-" : s_types.GetValueOrDefault(uti, uti);

    public static IReadOnlyList<(string Key, string Value)> General(ImageDocument document, FileFacts? file, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var rows = new List<(string, string)>
        {
            ("File name:", document.FilePath is { } p ? Path.GetFileName(p) : document.DisplayName),
            ("Document type:", TypeDescription(document.FileType)),
        };
        if (file is not null)
        {
            rows.Add(("File size:", ByteSize.Format(file.Size, culture)));
            if (file.Created is { } c) rows.Add(("Creation date:", c.ToString("g", culture)));
            if (file.Modified is { } m) rows.Add(("Modification date:", m.ToString("g", culture)));
        }
        if (document.CurrentFrame is { } f)
        {
            rows.Add(("Image size:", $"{f.PixelSize.Width} × {f.PixelSize.Height} pixels"));
            rows.Add(("Image DPI:", $"{Math.Round(f.Dpi).ToString(CultureInfo.InvariantCulture)} pixels/inch"));
            rows.Add(("Color model:", f.Properties.TryGetValue(ImageProperties.ColorModel, out var cm) && cm is string s ? s : ColorModel(f.Base)));
            rows.Add(("Color profile:", f.Properties.TryGetValue(ImageProperties.ProfileName, out var pn) && pn is string n ? n : "-"));
        }
        return rows;
    }

    private static string ColorModel(RGBABuffer image)
    {
        var px = image.Pixels;
        for (int i = 0; i < px.Length; i += 4)
            if (px[i] != px[i + 1] || px[i + 1] != px[i + 2]) return "RGB";
        return "Gray";
    }

    // MARK: More Info

    /// <summary>
    /// One sub-tab per metadata dictionary, "General" holding the top-level keys (-[PVInspectorImageMetaDataController
    /// updateTabs]); General, Exif, TIFF, GPS, IPTC first, the rest by name.
    /// </summary>
    public static IReadOnlyList<string> MetadataGroups(ImageFrame frame)
    {
        string[] preferred = ["General", "Exif", "TIFF", "GPS", "IPTC"];
        var groups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (k, v) in frame.Properties)
            groups.Add(v is ImageProperties ? k.Trim('{', '}') : "General");
        return groups.OrderBy(g => Array.IndexOf(preferred, g) is int i and >= 0 ? i : preferred.Length)
            .ThenBy(g => g, StringComparer.Ordinal).ToList();
    }

    public static IReadOnlyList<(string Key, string Value)> MetadataRows(ImageFrame frame, string group)
    {
        IEnumerable<KeyValuePair<string, object?>> items = group == "General"
            ? frame.Properties.Where(kv => kv.Value is not ImageProperties)
            : frame.Properties.Nested("{" + group + "}") ?? frame.Properties.Nested(group) ?? [];
        return items.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, Describe(kv.Value))).ToList();
    }

    /// <summary>Values as text; lists are joined with ", " (describe in Inspector.swift).</summary>
    public static string Describe(object? v) => v switch
    {
        null => "",
        string s => s,
        byte[] bytes => $"{bytes.Length} bytes",
        IEnumerable list => string.Join(", ", list.Cast<object?>().Select(Describe)),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    // MARK: Keywords (PVInspectorKeywordsController: IPTC Keywords)

    public static IReadOnlyList<string> Keywords(ImageFrame frame) =>
        frame.Properties.Nested(ImageProperties.IptcDictionary)?.GetValueOrDefault("Keywords") switch
        {
            string s => [s],
            IEnumerable<string> list => list.ToList(),
            IEnumerable list => list.Cast<object?>().Select(o => o?.ToString() ?? "").ToList(),
            _ => [],
        };

    public static KeywordResult AddKeyword(ImageDocument document, string keyword)
    {
        if (document.CurrentFrame is not { } f) return KeywordResult.Unchanged;
        var name = keyword.Trim();
        if (name.Length == 0) return KeywordResult.Unchanged;
        var list = Keywords(f).ToList();
        if (list.Contains(name)) return KeywordResult.Duplicate;
        list.Add(name);
        SetKeywords(document, list, "Add Keyword");
        return KeywordResult.Changed;
    }

    /// <summary>Editing a keyword's text; an empty name removes it (controlTextDidEndEditing in Inspector.swift).</summary>
    public static KeywordResult RenameKeyword(ImageDocument document, int index, string newName)
    {
        if (document.CurrentFrame is not { } f) return KeywordResult.Unchanged;
        var list = Keywords(f).ToList();
        if (index < 0 || index >= list.Count) return KeywordResult.Unchanged;
        var name = newName.Trim();
        if (name == list[index]) return KeywordResult.Unchanged;
        if (name.Length == 0) list.RemoveAt(index);
        else if (list.Where((k, i) => i != index).Contains(name)) return KeywordResult.Duplicate;
        else list[index] = name;
        SetKeywords(document, list, "Rename Keyword");
        return KeywordResult.Changed;
    }

    public static bool RemoveKeywords(ImageDocument document, IEnumerable<int> indexes)
    {
        if (document.CurrentFrame is not { } f) return false;
        var list = Keywords(f).ToList();
        var remove = indexes.Where(i => i >= 0 && i < list.Count).Distinct().OrderDescending().ToList();
        if (remove.Count == 0) return false;
        foreach (var i in remove) list.RemoveAt(i);
        SetKeywords(document, list, remove.Count > 1 ? "Remove Keywords" : "Remove Keyword");
        return true;
    }

    private static void SetKeywords(ImageDocument document, List<string> list, string undoName) =>
        document.Edit(undoName, f =>
        {
            var iptc = f.Properties.Nested(ImageProperties.IptcDictionary) ?? new ImageProperties();
            if (list.Count == 0) iptc.Remove("Keywords");
            else iptc["Keywords"] = list.ToArray();
            if (iptc.Count == 0) f.Properties.Remove(ImageProperties.IptcDictionary);
            else f.Properties[ImageProperties.IptcDictionary] = iptc;
            return true;
        });

    // MARK: Location (Show Location Info, Remove Location Info)

    /// <summary>Signed latitude and longitude from the GPS dictionary, or null.</summary>
    public static (double Latitude, double Longitude)? Location(ImageFrame frame)
    {
        if (frame.Properties.Nested(ImageProperties.GpsDictionary) is not { } gps) return null;
        if (Number(gps.GetValueOrDefault("Latitude")) is not { } lat || Number(gps.GetValueOrDefault("Longitude")) is not { } lon) return null;
        if (gps.GetValueOrDefault("LatitudeRef") is "S") lat = -lat;
        if (gps.GetValueOrDefault("LongitudeRef") is "W") lon = -lon;
        return (lat, lon);
    }

    private static double? Number(object? v) => v switch
    {
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        decimal m => (double)m,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    public static bool RemoveLocationInfo(ImageDocument document) =>
        document.Edit("Remove Location Info", f => f.Properties.Remove(ImageProperties.GpsDictionary));

    // MARK: Annotations

    /// <summary>Image annotations: the markup shapes with their text (Type and the text column of the table).</summary>
    public static IReadOnlyList<(string Type, string Text)> Annotations(ImageFrame frame) =>
        frame.Markup.Select(s => (s.ImageData is null ? s.Kind.Title() : "Image", s.Text ?? "")).ToList();
}
