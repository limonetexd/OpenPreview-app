using System.Runtime.InteropServices;
using OpenPreview.Imaging;
using PreviewCore;

namespace OpenPreview.Services;

/// <summary>
/// Image copy/paste on the Windows clipboard (formats and DIB conversion in <see cref="ClipboardImage"/>). Copy
/// publishes "PNG" and CF_DIB; Paste reads PNG, then the DIB the source placed, then a copied image file (CF_HDROP).
/// </summary>
internal static partial class ImageClipboard
{
    private const uint CF_DIB = ClipboardImage.CF_DIB, CF_HDROP = ClipboardImage.CF_HDROP, CF_DIBV5 = ClipboardImage.CF_DIBV5;
    private const uint GMEM_MOVEABLE = 0x0002;

    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint format, nint mem);
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint format);
    [LibraryImport("user32.dll")] private static partial uint EnumClipboardFormats(uint format);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormatW(string name);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint mem);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint mem);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint mem);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint mem);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint DragQueryFileW(nint drop, uint index, char[]? file, uint size);

    private static readonly uint s_png = RegisterClipboardFormatW("PNG");

    private const uint CF_UNICODETEXT = 13;

    [LibraryImport("user32.dll")] private static partial uint GetClipboardSequenceNumber();

    /// <summary>Changes whenever the clipboard's contents change.</summary>
    public static long SequenceNumber => GetClipboardSequenceNumber();

    /// <summary>Plain text; an empty string leaves the clipboard empty.</summary>
    public static void CopyText(nint hwnd, string text)
    {
        if (!Open(hwnd)) return;
        try
        {
            EmptyClipboard();
            if (text.Length > 0) Put(CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + "\0"));
        }
        finally
        {
            CloseClipboard();
        }
    }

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
        var png = Png(image, codec);
        var dib = ClipboardImage.EncodeDib(image);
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
        uint[] order;
        if (!Open(hwnd)) return null;
        try
        {
            order = ClipboardImage.PasteOrder(Formats(), s_png);
        }
        finally
        {
            CloseClipboard();
        }
        // The next format is read only when the previous one cannot be decoded.
        foreach (var format in order)
        {
            if (format == CF_HDROP)
            {
                foreach (var f in Read(hwnd, () => DroppedFiles(GetClipboardData(CF_HDROP))) ?? [])
                    if (FromFile(f, codec) is { } fromFile) return fromFile;
                continue;
            }
            if (Read(hwnd, () => Get(format)) is not { } data) continue;
            try
            {
                if (format == s_png) return (codec.Decode(data).Frames[0].Image, data);
                if (ClipboardImage.DecodeDib(data, codec) is { } img) return (img, Png(img, codec));
            }
            catch (Exception e) when (e is PreviewException or COMException)
            {
                // Damaged data from another application: try the next format.
            }
        }
        return null;
    }

    private static T? Read<T>(nint hwnd, Func<T?> read) where T : class
    {
        if (!Open(hwnd)) return null;
        try
        {
            return read();
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static List<uint> Formats()
    {
        var list = new List<uint>();
        for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f)) list.Add(f);
        return list;
    }

    private static byte[] Png(RGBABuffer img, IImageCodec codec) => codec.Encode([new DecodedFrame(img, new ImageProperties())], "public.png");

    private static (RGBABuffer Image, byte[] Png)? FromFile(string path, IImageCodec codec)
    {
        try
        {
            var frame = codec.Decode(File.ReadAllBytes(path)).Frames[0].Image;
            return (frame, Png(frame, codec));
        }
        catch (Exception e) when (e is PreviewException or COMException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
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
}
