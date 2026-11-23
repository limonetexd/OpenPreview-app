using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace OpenPreview.Imaging.Wic;

/// <summary>Unsigned TIFF RATIONAL as WIC reports it (VT_UI8: numerator in the low, denominator in the high 32 bits).</summary>
internal readonly record struct Rational(uint Numerator, uint Denominator)
{
    public double Value => Denominator == 0 ? 0 : (double)Numerator / Denominator;
    public ulong Packed => Numerator | ((ulong)Denominator << 32);
    public static Rational FromPacked(ulong v) => new((uint)v, (uint)(v >> 32));

    /// <summary>Closest fraction with a denominator up to 1 000 000 (continued fractions); exact for integers.</summary>
    public static Rational From(double v)
    {
        if (!(v > 0)) return new(0, 1);
        if (v >= uint.MaxValue) return new(uint.MaxValue, 1);
        if (v == Math.Floor(v)) return new((uint)v, 1);
        (long h0, long h1, long k0, long k1) = (0, 1, 1, 0);
        double x = v;
        for (int i = 0; i < 32; i++)
        {
            long a = (long)Math.Floor(x);
            long h2 = a * h1 + h0, k2 = a * k1 + k0;
            if (k2 > 1_000_000 || h2 > uint.MaxValue) break;
            (h0, h1, k0, k1) = (h1, h2, k1, k2);
            double frac = x - a;
            if (frac < 1e-12 || Math.Abs((double)h1 / k1 - v) < 1e-12) break;
            x = 1 / frac;
        }
        return new((uint)h1, (uint)Math.Max(k1, 1));
    }
}

/// <summary>Signed TIFF SRATIONAL as WIC reports it (VT_I8, same packing).</summary>
internal readonly record struct SRational(int Numerator, int Denominator)
{
    public double Value => Denominator == 0 ? 0 : (double)Numerator / Denominator;
    public long Packed => (long)(((ulong)(uint)Denominator << 32) | (uint)Numerator);
    public static SRational FromPacked(long v) => new((int)(uint)(ulong)v, (int)(uint)((ulong)v >> 32));

    public static SRational From(double v)
    {
        var r = Rational.From(Math.Abs(v));
        int n = (int)Math.Min(r.Numerator, int.MaxValue), d = (int)Math.Min(r.Denominator, int.MaxValue);
        return new(v < 0 ? -n : n, d);
    }
}

/// <summary>PROPVARIANT conversion for WIC metadata values.</summary>
internal static unsafe class PropVariants
{
    /// <summary>
    /// Managed value of a PROPVARIANT, or null for empty/unsupported types. VT_UI8/VT_I8 are returned as
    /// <see cref="Rational"/>/<see cref="SRational"/> when <paramref name="rationals"/> (TIFF/EXIF/GPS blocks), else as numbers.
    /// Nested metadata readers (VT_UNKNOWN) are not handled here.
    /// </summary>
    public static object? Read(PROPVARIANT* pv, bool rationals)
    {
        var vt = pv->vt;
        bool vector = ((int)vt & (int)VARENUM.VT_VECTOR) != 0;
        var basic = (VARENUM)((int)vt & 0x0FFF);
        if (!vector)
        {
            switch (basic)
            {
                case VARENUM.VT_EMPTY:
                case VARENUM.VT_NULL: return null;
                case VARENUM.VT_I1: return (sbyte)pv->cVal.Value;
                case VARENUM.VT_UI1: return pv->bVal;
                case VARENUM.VT_I2: return pv->iVal;
                case VARENUM.VT_UI2: return pv->uiVal;
                case VARENUM.VT_I4:
                case VARENUM.VT_INT: return pv->lVal;
                case VARENUM.VT_UI4:
                case VARENUM.VT_UINT: return pv->ulVal;
                case VARENUM.VT_I8: return rationals ? SRational.FromPacked(pv->hVal) : pv->hVal;
                case VARENUM.VT_UI8: return rationals ? Rational.FromPacked(pv->uhVal) : pv->uhVal;
                case VARENUM.VT_R4: return pv->fltVal;
                case VARENUM.VT_R8: return pv->dblVal;
                case VARENUM.VT_BOOL: return pv->boolVal.Value != 0;
                case VARENUM.VT_LPSTR: return Ansi(pv->pszVal.Value);
                case VARENUM.VT_LPWSTR: return pv->pwszVal.Value == null ? null : new string(pv->pwszVal.Value);
                case VARENUM.VT_BSTR: return pv->bstrVal.Value == null ? null : new string(pv->bstrVal.Value);
                case VARENUM.VT_BLOB: return new ReadOnlySpan<byte>(pv->blob.pBlobData, (int)pv->blob.cbSize).ToArray();
                case VARENUM.VT_CLSID: return pv->puuid == null ? null : *pv->puuid;
                case VARENUM.VT_FILETIME:
                {
                    long ft = ((long)(uint)pv->filetime.dwHighDateTime << 32) | (uint)pv->filetime.dwLowDateTime;
                    return DateTime.FromFileTimeUtc(ft);
                }
                default: return null;
            }
        }
        switch (basic)
        {
            case VARENUM.VT_UI1: return new ReadOnlySpan<byte>(pv->caub.pElems, (int)pv->caub.cElems).ToArray();
            case VARENUM.VT_I1: return new ReadOnlySpan<sbyte>((sbyte*)pv->cac.pElems.Value, (int)pv->cac.cElems).ToArray();
            case VARENUM.VT_UI2: return new ReadOnlySpan<ushort>(pv->caui.pElems, (int)pv->caui.cElems).ToArray();
            case VARENUM.VT_I2: return new ReadOnlySpan<short>(pv->cai.pElems, (int)pv->cai.cElems).ToArray();
            case VARENUM.VT_UI4: return new ReadOnlySpan<uint>(pv->caul.pElems, (int)pv->caul.cElems).ToArray();
            case VARENUM.VT_I4: return new ReadOnlySpan<int>(pv->cal.pElems, (int)pv->cal.cElems).ToArray();
            case VARENUM.VT_R4: return new ReadOnlySpan<float>(pv->caflt.pElems, (int)pv->caflt.cElems).ToArray();
            case VARENUM.VT_R8: return new ReadOnlySpan<double>(pv->cadbl.pElems, (int)pv->cadbl.cElems).ToArray();
            case VARENUM.VT_UI8:
            {
                var raw = new ReadOnlySpan<ulong>(pv->cauh.pElems, (int)pv->cauh.cElems);
                if (!rationals) return raw.ToArray();
                var r = new Rational[raw.Length];
                for (int i = 0; i < raw.Length; i++) r[i] = Rational.FromPacked(raw[i]);
                return r;
            }
            case VARENUM.VT_I8:
            {
                var raw = new ReadOnlySpan<long>(pv->cah.pElems, (int)pv->cah.cElems);
                if (!rationals) return raw.ToArray();
                var r = new SRational[raw.Length];
                for (int i = 0; i < raw.Length; i++) r[i] = SRational.FromPacked(raw[i]);
                return r;
            }
            case VARENUM.VT_LPSTR:
            {
                var s = new string?[pv->calpstr.cElems];
                for (int i = 0; i < s.Length; i++) s[i] = Ansi(pv->calpstr.pElems[i].Value);
                return s;
            }
            case VARENUM.VT_LPWSTR:
            {
                var s = new string?[pv->calpwstr.cElems];
                for (int i = 0; i < s.Length; i++) s[i] = pv->calpwstr.pElems[i].Value == null ? null : new string(pv->calpwstr.pElems[i].Value);
                return s;
            }
            default: return null;
        }
    }

    /// <summary>EXIF ASCII: UTF-8 when valid (common in practice), trailing NULs and spaces removed.</summary>
    private static string? Ansi(byte* p)
    {
        if (p == null) return null;
        int n = 0;
        while (p[n] != 0) n++;
        var bytes = new ReadOnlySpan<byte>(p, n);
        string s;
        try { s = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { s = Encoding.Latin1.GetString(bytes); }
        return s.TrimEnd('\0', ' ');
    }

    public static void Clear(PROPVARIANT* pv) => PInvoke.PropVariantClear(pv);

    // MARK: Building values (memory from CoTaskMemAlloc so PropVariantClear frees it)

    public static PROPVARIANT UI1(byte v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_UI1; p.bVal = v; return p; }
    public static PROPVARIANT Bool(bool v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_BOOL; p.boolVal = new VARIANT_BOOL(v); return p; }
    public static PROPVARIANT UI2(ushort v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_UI2; p.uiVal = v; return p; }
    public static PROPVARIANT UI4(uint v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_UI4; p.ulVal = v; return p; }
    public static PROPVARIANT I4(int v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_I4; p.lVal = v; return p; }
    public static PROPVARIANT UI8(ulong v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_UI8; p.uhVal = v; return p; }
    public static PROPVARIANT I8(long v) { var p = default(PROPVARIANT); p.vt = VARENUM.VT_I8; p.hVal = v; return p; }

    public static PROPVARIANT LpStr(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var mem = (byte*)PInvoke.CoTaskMemAlloc((nuint)bytes.Length + 1);
        bytes.CopyTo(new Span<byte>(mem, bytes.Length));
        mem[bytes.Length] = 0;
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_LPSTR;
        p.pszVal = new PSTR(mem);
        return p;
    }

    public static PROPVARIANT LpWStr(string s)
    {
        var mem = (char*)PInvoke.CoTaskMemAlloc((nuint)(s.Length + 1) * 2);
        s.AsSpan().CopyTo(new Span<char>(mem, s.Length));
        mem[s.Length] = '\0';
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_LPWSTR;
        p.pwszVal = new PWSTR(mem);
        return p;
    }

    private static T* Alloc<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        var mem = (T*)PInvoke.CoTaskMemAlloc((nuint)(Math.Max(values.Length, 1) * sizeof(T)));
        values.CopyTo(new Span<T>(mem, values.Length));
        return mem;
    }

    public static PROPVARIANT VectorUI1(ReadOnlySpan<byte> v)
    {
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_VECTOR | VARENUM.VT_UI1;
        p.caub.cElems = (uint)v.Length;
        p.caub.pElems = Alloc(v);
        return p;
    }

    public static PROPVARIANT VectorUI2(ReadOnlySpan<ushort> v)
    {
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_VECTOR | VARENUM.VT_UI2;
        p.caui.cElems = (uint)v.Length;
        p.caui.pElems = Alloc(v);
        return p;
    }

    public static PROPVARIANT VectorUI4(ReadOnlySpan<uint> v)
    {
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_VECTOR | VARENUM.VT_UI4;
        p.caul.cElems = (uint)v.Length;
        p.caul.pElems = Alloc(v);
        return p;
    }

    public static PROPVARIANT VectorUI8(ReadOnlySpan<ulong> v)
    {
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_VECTOR | VARENUM.VT_UI8;
        p.cauh.cElems = (uint)v.Length;
        p.cauh.pElems = Alloc(v);
        return p;
    }

    public static PROPVARIANT VectorI8(ReadOnlySpan<long> v)
    {
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_VECTOR | VARENUM.VT_I8;
        p.cah.cElems = (uint)v.Length;
        p.cah.pElems = Alloc(v);
        return p;
    }

    public static PROPVARIANT Blob(ReadOnlySpan<byte> v)
    {
        var p = default(PROPVARIANT);
        p.vt = VARENUM.VT_BLOB;
        p.blob.cbSize = (uint)v.Length;
        p.blob.pBlobData = Alloc(v);
        return p;
    }

    /// <summary>
    /// PROPVARIANT for a TIFF/EXIF entry, the way WIC's IFD/EXIF/GPS handlers represent values (RATIONAL as packed
    /// VT_UI8, UNDEFINED as VT_BLOB); null for types WIC has no mapping for.
    /// </summary>
    public static PROPVARIANT? FromTiffEntry(PreviewCore.Metadata.TiffEntry e, bool big)
    {
        int n = (int)e.Count;
        var d = e.Data;
        switch (e.Type)
        {
            case PreviewCore.Metadata.TiffType.Ascii:
                return LpStr(Encoding.UTF8.GetString(d).TrimEnd(' '));
            case PreviewCore.Metadata.TiffType.Byte:
                return n == 1 ? UI1(d[0]) : VectorUI1(d);
            case PreviewCore.Metadata.TiffType.Undefined:
                return Blob(d);
            case PreviewCore.Metadata.TiffType.Short:
            {
                var v = new ushort[n];
                for (int i = 0; i < n; i++) v[i] = PreviewCore.Metadata.ExifData.U16(d, i * 2, big);
                return n == 1 ? UI2(v[0]) : VectorUI2(v);
            }
            case PreviewCore.Metadata.TiffType.Long:
            {
                var v = new uint[n];
                for (int i = 0; i < n; i++) v[i] = PreviewCore.Metadata.ExifData.U32(d, i * 4, big);
                return n == 1 ? UI4(v[0]) : VectorUI4(v);
            }
            case PreviewCore.Metadata.TiffType.Rational:
            {
                var v = new ulong[n];
                for (int i = 0; i < n; i++) v[i] = PreviewCore.Metadata.ExifData.U32(d, i * 8, big) | (ulong)PreviewCore.Metadata.ExifData.U32(d, i * 8 + 4, big) << 32;
                return n == 1 ? UI8(v[0]) : VectorUI8(v);
            }
            case PreviewCore.Metadata.TiffType.SRational:
            {
                var v = new long[n];
                for (int i = 0; i < n; i++) v[i] = (long)(PreviewCore.Metadata.ExifData.U32(d, i * 8, big) | (ulong)PreviewCore.Metadata.ExifData.U32(d, i * 8 + 4, big) << 32);
                return n == 1 ? I8(v[0]) : VectorI8(v);
            }
            default:
                return null;
        }
    }

    /// <summary>Reads a value by query path; null when the path does not exist.</summary>
    public static object? Get(Windows.Win32.Graphics.Imaging.IWICMetadataQueryReader* reader, string path, bool rationals)
    {
        var pv = default(PROPVARIANT);
        fixed (char* name = path)
        {
            try
            {
                reader->GetMetadataByName(new PCWSTR(name), &pv);
            }
            catch (COMException)
            {
                return null;
            }
        }
        try
        {
            return pv.vt == VARENUM.VT_UNKNOWN ? null : Read(&pv, rationals);
        }
        finally
        {
            Clear(&pv);
        }
    }

    /// <summary>Writes a value by query path, then frees it. Returns false when the codec rejects the path or value.</summary>
    public static bool Set(Windows.Win32.Graphics.Imaging.IWICMetadataQueryWriter* writer, string path, PROPVARIANT value)
    {
        try
        {
            fixed (char* name = path) writer->SetMetadataByName(new PCWSTR(name), &value);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            Clear(&value);
        }
    }

    public static bool Remove(Windows.Win32.Graphics.Imaging.IWICMetadataQueryWriter* writer, string path)
    {
        try
        {
            fixed (char* name = path) writer->RemoveMetadataByName(new PCWSTR(name));
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }
}
