using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace OpenPreview.Imaging.Wic;

/// <summary>Kind of a WIC metadata block (from its metadata format GUID).</summary>
internal enum BlockKind { Other, App1, Ifd, Exif, Gps, Interop, Iptc, Xmp, XmpStruct, Irb, Iptc8Bim }

/// <summary>One leaf value of a metadata tree: full query path, the kind of block holding it, its item name, value.</summary>
internal sealed record MetadataItem(string Path, BlockKind Block, string Name, object? Value);

/// <summary>Walks a WIC metadata query reader recursively (all blocks, all items).</summary>
internal static unsafe class MetadataTree
{
    public static BlockKind KindOf(Guid format)
    {
        if (format == PInvoke.GUID_MetadataFormatApp1) return BlockKind.App1;
        if (format == PInvoke.GUID_MetadataFormatIfd) return BlockKind.Ifd;
        if (format == PInvoke.GUID_MetadataFormatExif) return BlockKind.Exif;
        if (format == PInvoke.GUID_MetadataFormatGps) return BlockKind.Gps;
        if (format == PInvoke.GUID_MetadataFormatInterop) return BlockKind.Interop;
        if (format == PInvoke.GUID_MetadataFormatIPTC) return BlockKind.Iptc;
        if (format == PInvoke.GUID_MetadataFormatXMP) return BlockKind.Xmp;
        if (format == PInvoke.GUID_MetadataFormatXMPStruct || format == PInvoke.GUID_MetadataFormatXMPBag
            || format == PInvoke.GUID_MetadataFormatXMPSeq || format == PInvoke.GUID_MetadataFormatXMPAlt) return BlockKind.XmpStruct;
        if (format == PInvoke.GUID_MetadataFormatIRB) return BlockKind.Irb;
        if (format == PInvoke.GUID_MetadataFormat8BIMIPTC) return BlockKind.Iptc8Bim;
        return BlockKind.Other;
    }

    /// <summary>All leaf items under <paramref name="reader"/>; <paramref name="blocks"/> receives every block path and kind.</summary>
    public static List<MetadataItem> Walk(IWICMetadataQueryReader* reader, List<(string Path, BlockKind Kind)>? blocks = null)
    {
        var items = new List<MetadataItem>();
        Guid fmt;
        reader->GetContainerFormat(&fmt);
        WalkInto(reader, "", KindOf(fmt), items, blocks, 0);
        return items;
    }

    private static void WalkInto(IWICMetadataQueryReader* reader, string prefix, BlockKind kind, List<MetadataItem> items,
        List<(string, BlockKind)>? blocks, int depth)
    {
        if (depth > 12) return;
        IEnumString* e = null;
        try
        {
            reader->GetEnumerator(&e);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return;
        }
        using var en = new ComPtr<IEnumString>(e);
        var names = new List<string>();
        while (true)
        {
            PWSTR s;
            uint fetched;
            var hr = en.Ptr->Next(1, &s, &fetched);
            if (hr.Value != 0 || fetched == 0) break;
            names.Add(new string(s.Value));
            PInvoke.CoTaskMemFree(s.Value);
        }
        bool rationals = kind is BlockKind.Ifd or BlockKind.Exif or BlockKind.Gps or BlockKind.Interop;
        foreach (var name in names)
        {
            var pv = default(PROPVARIANT);
            try
            {
                fixed (char* n = name) reader->GetMetadataByName(new PCWSTR(n), &pv);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                continue;
            }
            try
            {
                if (pv.vt == VARENUM.VT_UNKNOWN && pv.punkVal != null)
                {
                    Guid iid = IWICMetadataQueryReader.IID_Guid;
                    void* nested;
                    if (pv.punkVal->QueryInterface(&iid, &nested).Succeeded)
                    {
                        using var child = new ComPtr<IWICMetadataQueryReader>((IWICMetadataQueryReader*)nested);
                        Guid f;
                        child.Ptr->GetContainerFormat(&f);
                        var childKind = KindOf(f);
                        blocks?.Add((prefix + name, childKind));
                        WalkInto(child.Ptr, prefix + name, childKind, items, blocks, depth + 1);
                    }
                    continue;
                }
                items.Add(new MetadataItem(prefix + name, kind, name, PropVariants.Read(&pv, rationals)));
            }
            finally
            {
                PropVariants.Clear(&pv);
            }
        }
    }

    /// <summary>Human-readable dump of a file's metadata (diagnostics; used by tests and for investigating new formats).</summary>
    public static string Dump(byte[] data)
    {
        var sb = new System.Text.StringBuilder();
        using var stream = WicApi.StreamFrom(data);
        using var d = new ComPtr<IWICBitmapDecoder>(
            WicApi.Factory->CreateDecoderFromStream(stream.Ptr, null, WICDecodeOptions.WICDecodeMetadataCacheOnDemand));
        uint count;
        d.Ptr->GetFrameCount(&count);
        sb.AppendLine($"frames: {count}");
        try
        {
            IWICMetadataQueryReader* c;
            d.Ptr->GetMetadataQueryReader(&c);
            using var cr = new ComPtr<IWICMetadataQueryReader>(c);
            sb.AppendLine("container:");
            Append(sb, cr.Ptr);
        }
        catch (System.Runtime.InteropServices.COMException e)
        {
            sb.AppendLine($"container: none (0x{e.HResult:X8})");
        }
        for (uint i = 0; i < count; i++)
        {
            IWICBitmapFrameDecode* f;
            d.Ptr->GetFrame(i, &f);
            using var frame = new ComPtr<IWICBitmapFrameDecode>(f);
            sb.AppendLine($"frame {i}:");
            try
            {
                IWICMetadataQueryReader* q;
                frame.Ptr->GetMetadataQueryReader(&q);
                using var qr = new ComPtr<IWICMetadataQueryReader>(q);
                Append(sb, qr.Ptr);
            }
            catch (System.Runtime.InteropServices.COMException e)
            {
                sb.AppendLine($"  none (0x{e.HResult:X8})");
            }
        }
        return sb.ToString();
    }

    private static void Append(System.Text.StringBuilder sb, IWICMetadataQueryReader* reader)
    {
        var blocks = new List<(string Path, BlockKind Kind)>();
        var items = Walk(reader, blocks);
        foreach (var b in blocks) sb.AppendLine($"  [block] {b.Path} {b.Kind}");
        foreach (var it in items) sb.AppendLine($"  {it.Path} ({it.Block}) = {Format(it.Value)}");
    }

    private static string Format(object? v) => v switch
    {
        null => "null",
        string s => $"\"{s}\"",
        byte[] b => $"byte[{b.Length}]",
        Array a => "[" + string.Join(", ", a.Cast<object?>().Select(Format)) + "]",
        _ => v.ToString() ?? "?",
    };
}
