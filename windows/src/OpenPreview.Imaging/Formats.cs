using System.Text;
using OpenPreview.Imaging.Wic;
using PreviewCore;
using Windows.Win32;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;

namespace OpenPreview.Imaging;

/// <summary>A WIC codec found on this system.</summary>
internal sealed record WicCodecInfo(Guid Container, string FriendlyName, string[] Extensions, string[] MimeTypes, bool IsEncoder);

/// <summary>Image formats: UTI identifiers (as in reference/current/document-types.json) ↔ WIC container formats.</summary>
internal static unsafe class Formats
{
    public const string Jpeg = "public.jpeg", Png = "public.png", Tiff = "public.tiff", Gif = "com.compuserve.gif",
        Bmp = "com.microsoft.bmp", Ico = "com.microsoft.ico", Heic = "public.heic", Heif = "public.heif", Avif = "public.avif",
        WebP = "org.webmproject.webp", JpegXl = "public.jpeg-xl", JpegXr = "com.microsoft.wdp", Dds = "com.microsoft.dds",
        Dng = "com.adobe.raw-image", Raw = "public.camera-raw-image";

    /// <summary>
    /// Export candidates in Preview's order (ImageCodec.swift exportFormats), kept when this system can really write
    /// them, as on macOS. JPEG 2000, OpenEXR, TGA, Photoshop and ICNS have no WIC encoder; PDF is added by the PDF
    /// engine (M5).
    /// </summary>
    private static readonly (string Uti, string Name, bool Quality, bool Alpha, bool Multi)[] s_exportCandidates =
    [
        (Heic, "HEIC", true, true, false),
        (Jpeg, "JPEG", true, false, false),
        (Png, "PNG", false, true, false),
        (Tiff, "TIFF", false, true, true),
        (Gif, "GIF", false, true, true),
        (Bmp, "BMP", false, true, false),
    ];

    private static readonly Dictionary<Guid, string> s_containerUti = new()
    {
        [PInvoke.GUID_ContainerFormatJpeg] = Jpeg,
        [PInvoke.GUID_ContainerFormatPng] = Png,
        [PInvoke.GUID_ContainerFormatTiff] = Tiff,
        [PInvoke.GUID_ContainerFormatGif] = Gif,
        [PInvoke.GUID_ContainerFormatBmp] = Bmp,
        [PInvoke.GUID_ContainerFormatIco] = Ico,
        [PInvoke.GUID_ContainerFormatWmp] = JpegXr,
        [PInvoke.GUID_ContainerFormatDds] = Dds,
        [PInvoke.GUID_ContainerFormatWebp] = WebP,
        [PInvoke.GUID_ContainerFormatAdng] = Dng,
        [PInvoke.GUID_ContainerFormatRaw] = Raw,
        [PInvoke.GUID_ContainerFormatHeif] = Heif,
    };

    private static readonly Dictionary<string, string> s_mimeUti = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jxl"] = JpegXl, ["image/avif"] = Avif, ["image/heic"] = Heic, ["image/heif"] = Heif, ["image/webp"] = WebP,
    };

    private static readonly Lazy<IReadOnlyList<WicCodecInfo>> s_codecs = new(EnumerateCodecs);
    public static IReadOnlyList<WicCodecInfo> Codecs => s_codecs.Value;

    /// <summary>UTI of a decoded file: container format, refined by the file's own brand for HEIF-family files.</summary>
    public static string? UtiFor(Guid container, ReadOnlySpan<byte> data)
    {
        if (container == PInvoke.GUID_ContainerFormatHeif) return IsoBrandUti(data) ?? Heif;
        if (s_containerUti.TryGetValue(container, out var uti)) return uti;
        var codec = Codecs.FirstOrDefault(c => c.Container == container);
        foreach (var mime in codec?.MimeTypes ?? []) if (s_mimeUti.TryGetValue(mime, out var u)) return u;
        return codec?.Extensions.FirstOrDefault()?.TrimStart('.') is { } ext ? "dyn." + ext.ToLowerInvariant() : null;
    }

    public static Guid? ContainerFor(string uti)
    {
        foreach (var (g, u) in s_containerUti) if (u == uti) return g;
        if (uti is Heic or Avif) return PInvoke.GUID_ContainerFormatHeif;
        foreach (var c in Codecs)
            foreach (var mime in c.MimeTypes)
                if (s_mimeUti.TryGetValue(mime, out var u) && u == uti) return c.Container;
        return null;
    }

    private static ReadOnlySpan<byte> JxlContainer => [0, 0, 0, 0x0C, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A];

    /// <summary>Type from the file signature, without any codec (null when unknown).</summary>
    public static string? Sniff(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return Jpeg;
        if (PreviewCore.Metadata.PngFile.IsPng(data)) return Png;
        if (data.Length >= 4 && (data[..4].SequenceEqual("II*\0"u8) || data[..4].SequenceEqual("MM\0*"u8))) return Tiff;
        if (data.Length >= 6 && (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8))) return Gif;
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return WebP;
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x0A) return JpegXl;
        if (data.Length >= 12 && data[..12].SequenceEqual(JxlContainer)) return JpegXl;
        return IsoBrandUti(data);
    }

    /// <summary>"ftyp" brand of ISO base media files (HEIC/HEIF/AVIF).</summary>
    public static string? IsoBrandUti(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data[4..8].SequenceEqual("ftyp"u8)) return null;
        var brand = Encoding.ASCII.GetString(data[8..12]);
        return brand switch
        {
            "heic" or "heix" or "hevc" or "heim" or "heis" or "hevm" or "hevs" => Heic,
            "avif" or "avis" => Avif,
            "mif1" or "msf1" => Heif,
            _ => null,
        };
    }

    /// <summary>
    /// Message for files whose decoder is missing (HEIC/AVIF/WebP/JPEG XL need optional Microsoft Store extensions);
    /// null for other data.
    /// </summary>
    public static string? MissingCodecMessage(ReadOnlySpan<byte> data) => Sniff(data) switch
    {
        Heic => "This HEIC image can't be opened because Windows is missing its codec. Install \"HEIF Image Extensions\" and \"HEVC Video Extensions\" from the Microsoft Store.",
        Heif => "This HEIF image can't be opened because Windows is missing its codec. Install \"HEIF Image Extensions\" from the Microsoft Store.",
        Avif => "This AVIF image can't be opened because Windows is missing its codec. Install \"AV1 Video Extension\" from the Microsoft Store.",
        WebP => "This WebP image can't be opened because Windows is missing its codec. Install \"Webp Image Extensions\" from the Microsoft Store.",
        JpegXl => "This JPEG XL image can't be opened because Windows is missing its codec. Install \"JPEG XL Image Extension\" from the Microsoft Store.",
        _ => null,
    };

    private static readonly Lazy<IReadOnlyList<ExportFormat>> s_export = new(BuildExportFormats);
    public static IReadOnlyList<ExportFormat> ExportFormats => s_export.Value;

    public static ExportFormat? Export(string uti) => ExportFormats.FirstOrDefault(f => f.Identifier == uti)
        ?? (uti == Heif ? ExportFormats.FirstOrDefault(f => f.Identifier == Heic) : null);

    /// <summary>True when an encoder for the type exists and works here (ImageCodec.canWrite).</summary>
    public static bool CanWrite(string uti) =>
        Export(uti) != null || (ContainerFor(uti) is { } g && Codecs.Any(c => c.IsEncoder && c.Container == g) && CanEncode(g));

    private static IReadOnlyList<ExportFormat> BuildExportFormats()
    {
        var list = new List<ExportFormat>();
        foreach (var (uti, name, q, a, m) in s_exportCandidates)
        {
            if (ContainerFor(uti) is not { } container || !CanEncode(container)) continue;
            list.Add(new ExportFormat(uti, name, q, a, m));
        }
        return list;
    }

    /// <summary>True when a tiny test image actually encodes (an encoder can be registered but unusable, e.g. HEIF without HEVC).</summary>
    private static bool CanEncode(Guid container)
    {
        try
        {
            var tiny = new DecodedFrame(RGBABuffer.Filled(16, 16, RGBAColor.White), new ImageProperties());
            return WicEncoder.EncodePixels([tiny], container, 0.5, null).Length > 0;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or PreviewException)
        {
            return false;
        }
    }

    private static IReadOnlyList<WicCodecInfo> EnumerateCodecs()
    {
        var result = new List<WicCodecInfo>();
        foreach (var (type, isEncoder) in new[] { (WICComponentType.WICDecoder, false), (WICComponentType.WICEncoder, true) })
        {
            IEnumUnknown* e;
            try { WicApi.Factory->CreateComponentEnumerator((uint)type, 0, &e); }
            catch (System.Runtime.InteropServices.COMException) { continue; }
            using var en = new ComPtr<IEnumUnknown>(e);
            while (true)
            {
                IUnknown* unk;
                uint fetched;
                if (en.Ptr->Next(1, &unk, &fetched).Value != 0 || fetched == 0) break;
                using var item = new ComPtr<IUnknown>(unk);
                using var info = item.As<IWICBitmapCodecInfo>();
                if (info.IsNull) continue;
                Guid container;
                info.Ptr->GetContainerFormat(&container);
                result.Add(new WicCodecInfo(container, ReadString(info.Ptr, 0), ReadString(info.Ptr, 1).Split(',', StringSplitOptions.RemoveEmptyEntries),
                    ReadString(info.Ptr, 2).Split(',', StringSplitOptions.RemoveEmptyEntries), isEncoder));
            }
        }
        return result;
    }

    /// <summary>0 = friendly name, 1 = file extensions, 2 = MIME types.</summary>
    private static string ReadString(IWICBitmapCodecInfo* info, int which)
    {
        try
        {
            uint len = 0;
            switch (which)
            {
                case 0: ((IWICComponentInfo*)info)->GetFriendlyName(0, default, &len); break;
                case 1: info->GetFileExtensions(0, default, &len); break;
                default: info->GetMimeTypes(0, default, &len); break;
            }
            if (len == 0) return "";
            var buf = new char[len];
            fixed (char* p = buf)
            {
                var pw = new Windows.Win32.Foundation.PWSTR(p);
                switch (which)
                {
                    case 0: ((IWICComponentInfo*)info)->GetFriendlyName(len, pw, &len); break;
                    case 1: info->GetFileExtensions(len, pw, &len); break;
                    default: info->GetMimeTypes(len, pw, &len); break;
                }
            }
            return new string(buf).TrimEnd('\0');
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return "";
        }
    }
}
