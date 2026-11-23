using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;

namespace OpenPreview.Imaging.Wic;

/// <summary>
/// Owns one COM interface pointer and releases it on dispose. A class (not a struct) so <c>using</c> variables and
/// copies share one owner. For out-parameters write into a local pointer, then wrap it.
/// </summary>
internal sealed unsafe class ComPtr<T> : IDisposable where T : unmanaged
{
    public T* Ptr { get; private set; }

    public ComPtr(T* ptr) => Ptr = ptr;

    public bool IsNull => Ptr == null;

    /// <summary>QueryInterface to another interface; the result wraps null when not supported.</summary>
    public ComPtr<TOther> As<TOther>() where TOther : unmanaged, IComIID
    {
        if (Ptr == null) return new ComPtr<TOther>(null);
        void* result = null;
        Guid iid = TOther.Guid;
        var hr = ((IUnknown*)Ptr)->QueryInterface(&iid, &result);
        return new ComPtr<TOther>(hr.Succeeded ? (TOther*)result : null);
    }

    public void Dispose()
    {
        if (Ptr != null)
        {
            ((IUnknown*)Ptr)->Release();
            Ptr = null;
        }
    }
}

/// <summary>WIC factory, streams and error codes.</summary>
internal static unsafe class WicApi
{
    public const int WINCODEC_ERR_COMPONENTNOTFOUND = unchecked((int)0x88982F50);
    public const int WINCODEC_ERR_UNSUPPORTEDOPERATION = unchecked((int)0x88982F81);
    public const int WINCODEC_ERR_PROPERTYNOTFOUND = unchecked((int)0x88982F40);
    public const int WINCODEC_ERR_TOOMUCHMETADATA = unchecked((int)0x88982F52);
    public const int WINCODEC_ERR_INSUFFICIENTBUFFER = unchecked((int)0x88982F8C);
    public const int WINCODEC_ERR_UNKNOWNIMAGEFORMAT = unchecked((int)0x88982F07);
    public const int WINCODEC_ERR_BADHEADER = unchecked((int)0x88982F61);
    public const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);

    [ThreadStatic] private static IWICImagingFactory* t_factory;

    /// <summary>Per-thread factory (COM initialised on first use; an existing STA is kept).</summary>
    public static IWICImagingFactory* Factory
    {
        get
        {
            if (t_factory != null) return t_factory;
            var init = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED);
            if (init.Failed && init.Value != RPC_E_CHANGED_MODE) Marshal.ThrowExceptionForHR(init.Value);
            Guid clsid = PInvoke.CLSID_WICImagingFactory2;
            Guid iid = IWICImagingFactory.IID_Guid;
            void* f;
            PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, &f).ThrowOnFailure();
            t_factory = (IWICImagingFactory*)f;
            return t_factory;
        }
    }

    /// <summary>Growable read/write memory stream holding a copy of <paramref name="data"/>, positioned at 0.</summary>
    public static ComPtr<IStream> StreamFrom(ReadOnlySpan<byte> data)
    {
        IStream* s;
        PInvoke.CreateStreamOnHGlobal(default, true, &s).ThrowOnFailure();
        var stream = new ComPtr<IStream>(s);
        if (data.Length > 0)
        {
            fixed (byte* p = data)
            {
                uint written;
                stream.Ptr->Write(p, (uint)data.Length, &written).ThrowOnFailure();
            }
        }
        stream.Ptr->Seek(0, global::System.IO.SeekOrigin.Begin, null);
        return stream;
    }

    public static ComPtr<IStream> EmptyStream() => StreamFrom([]);

    /// <summary>Whole stream content.</summary>
    public static byte[] ReadAll(IStream* stream)
    {
        STATSTG stat;
        stream->Stat(&stat, 1 /* STATFLAG_NONAME */);
        var data = new byte[checked((int)stat.cbSize)];
        stream->Seek(0, global::System.IO.SeekOrigin.Begin, null);
        fixed (byte* p = data)
        {
            uint total = 0;
            while (total < data.Length)
            {
                uint read;
                stream->Read(p + total, (uint)data.Length - total, &read).ThrowOnFailure();
                if (read == 0) break;
                total += read;
            }
            if (total != data.Length) Array.Resize(ref data, (int)total);
        }
        return data;
    }

    public static bool IsHResult(Exception e, int hr) => e is COMException c && c.HResult == hr;

    public static PCWSTR Str(char* p) => new(p);
}
