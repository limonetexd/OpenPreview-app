using System.Buffers.Binary;
using System.Runtime.InteropServices;
using PreviewCore;

namespace OpenPreview.Services;

/// <summary>
/// Image copy/paste on the Windows clipboard. Copy publishes "PNG" (keeps transparency, as Preview's PNG type) and
/// CF_DIB (32-bit, flattened on white for applications that ignore alpha: inferred). Paste reads PNG, then
/// CF_DIBV5/CF_DIB, then an image file (CF_HDROP).
/// </summary>
internal static partial class ImageClipboard
{
    private const uint CF_DIB = 8, CF_HDROP = 15, CF_DIBV5 = 17, GMEM_MOVEABLE = 0x0002;

    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint format, nint mem);
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint format);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormatW(string name);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint mem);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint mem);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint mem);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint mem);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint DragQueryFileW(nint drop, uint index, char[]? file, uint size);

    private static readonly uint s_png = RegisterClipboardFormatW("PNG");

    private static bool Open(nint hwnd)
    {
        // Another application may hold the clipboard for a moment.
        for (int i = 0; i < 10; i++)
        {
            if (OpenClipboard(hwnd)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    public static bool HasImage()
    {
        if (IsClipboardFormatAvailable(s_png) || IsClipboardFormatAvailable(CF_DIBV5) || IsClipboardFormatAvailable(CF_DIB)) return true;
        return IsClipboardFormatAvailable(CF_HDROP);
    }

    public static void Copy(nint hwnd, RGBABuffer image, IImageCodec codec)
    {
        var png = codec.Encode([new DecodedFrame(image, new ImageProperties())], "public.png");
        var dib = Dib(image);
        if (!Open(hwnd)) return;
        try
        {
            EmptyClipboard();
            Put(s_png, png);
            Put(CF_DIB, dib);
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void Put(uint format, byte[] data)
    {
        var mem = GlobalAlloc(GMEM_MOVEABLE, (nuint)data.Length);
        if (mem == 0) return;
        var p = GlobalLock(mem);
        Marshal.Copy(data, 0, p, data.Length);
        GlobalUnlock(mem);
        if (SetClipboardData(format, mem) == 0) GlobalFree(mem);
    }

    private static byte[]? Get(uint format)
    {
        var mem = GetClipboardData(format);
        if (mem == 0) return null;
        var p = GlobalLock(mem);
        if (p == 0) return null;
        try
        {
            var data = new byte[(int)GlobalSize(mem)];
            Marshal.Copy(p, data, 0, data.Length);
            return data;
        }
        finally
        {
            GlobalUnlock(mem);
        }
    }

    /// <summary>The clipboard picture as pixels plus PNG bytes for the image annotation, or null.</summary>
    public static (RGBABuffer Image, byte[] Png)? Paste(nint hwnd, IImageCodec codec)
    {
        byte[]? png = null, dib = null;
        string[] files = [];
        if (!Open(hwnd)) return null;
        try
        {
            if (IsClipboardFormatAvailable(s_png)) png = Get(s_png);
            if (png is null && IsClipboardFormatAvailable(CF_DIBV5)) dib = Get(CF_DIBV5);
            if (png is null && dib is null && IsClipboardFormatAvailable(CF_DIB)) dib = Get(CF_DIB);
            if (png is null && dib is null && IsClipboardFormatAvailable(CF_HDROP)) files = DroppedFiles(GetClipboardData(CF_HDROP));
        }
        finally
        {
            CloseClipboard();
        }
        try
        {
            if (png is not null) return (codec.Decode(png).Frames[0].Image, png);
            if (dib is not null && FromDib(dib) is { } img) return (img, codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.png"));
            foreach (var f in files)
            {
                try
                {
                    var data = File.ReadAllBytes(f);
                    var frame = codec.Decode(data).Frames[0].Image;
                    return (frame, codec.Encode([new DecodedFrame(frame, new ImageProperties())], "public.png"));
                }
                catch (Exception e) when (e is PreviewException or IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (PreviewException)
        {
        }
        return null;
    }

    private static string[] DroppedFiles(nint drop)
    {
        if (drop == 0) return [];
        uint n = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
        var list = new List<string>();
        for (uint i = 0; i < n; i++)
        {
            uint len = DragQueryFileW(drop, i, null, 0);
            var buf = new char[len + 1];
            DragQueryFileW(drop, i, buf, len + 1);
            list.Add(new string(buf, 0, (int)len));
        }
        return [.. list];
    }

    /// <summary>BITMAPINFOHEADER + bottom-up 32-bit BGRA rows, composited on white, alpha 255.</summary>
    private static byte[] Dib(RGBABuffer img)
    {
        int w = img.Width, h = img.Height;
        var data = new byte[40 + w * h * 4];
        var s = data.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, 40);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], w);
        BinaryPrimitives.WriteInt32LittleEndian(s[8..], h);
        BinaryPrimitives.WriteInt16LittleEndian(s[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[14..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(s[20..], w * h * 4);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], 2835);   // 72 dpi
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], 2835);
        var px = img.Pixels;
        for (int row = 0; row < h; row++)
        {
            int src = (h - 1 - row) * w * 4, dst = 40 + row * w * 4;
            for (int x = 0; x < w; x++, src += 4, dst += 4)
            {
                int a = px[src + 3];
                data[dst] = (byte)((px[src + 2] * a + 255 * (255 - a) + 127) / 255);
                data[dst + 1] = (byte)((px[src + 1] * a + 255 * (255 - a) + 127) / 255);
                data[dst + 2] = (byte)((px[src] * a + 255 * (255 - a) + 127) / 255);
                data[dst + 3] = 255;
            }
        }
        return data;
    }

    /// <summary>Uncompressed 24/32-bit DIB (BI_RGB or BI_BITFIELDS with the usual masks) → pixels.</summary>
    private static RGBABuffer? FromDib(byte[] d)
    {
        if (d.Length < 40) return null;
        var s = d.AsSpan();
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(s);
        int w = BinaryPrimitives.ReadInt32LittleEndian(s[4..]);
        int hRaw = BinaryPrimitives.ReadInt32LittleEndian(s[8..]);
        int bpp = BinaryPrimitives.ReadInt16LittleEndian(s[14..]);
        int compression = BinaryPrimitives.ReadInt32LittleEndian(s[16..]);
        if (w <= 0 || hRaw == 0 || (bpp != 24 && bpp != 32) || (compression != 0 && compression != 3)) return null;
        int h = Math.Abs(hRaw);
        bool topDown = hRaw < 0;
        int offset = headerSize + (compression == 3 && headerSize == 40 ? 12 : 0);
        int stride = (w * bpp / 8 + 3) & ~3;
        if (d.Length < offset + stride * h) return null;
        var img = new RGBABuffer(w, h);
        var px = img.Pixels;
        bool anyAlpha = false;
        for (int row = 0; row < h; row++)
        {
            int srcRow = offset + (topDown ? row : h - 1 - row) * stride;
            for (int x = 0; x < w; x++)
            {
                int si = srcRow + x * (bpp / 8), di = (row * w + x) * 4;
                px[di] = d[si + 2];
                px[di + 1] = d[si + 1];
                px[di + 2] = d[si];
                px[di + 3] = bpp == 32 ? d[si + 3] : (byte)255;
                if (bpp == 32 && d[si + 3] != 0) anyAlpha = true;
            }
        }
        // 32-bit BI_RGB usually leaves the fourth byte at zero: treat such pictures as opaque.
        if (bpp == 32 && !anyAlpha)
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        return img;
    }
}
