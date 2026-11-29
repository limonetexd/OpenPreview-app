using System.Runtime.InteropServices;
using OpenPreview.Editing;
using OpenPreview.Pdf;

namespace OpenPreview.Services;

/// <summary>
/// Prints a PDF via the standard Windows print dialog (<c>PrintDlgW</c>) and GDI (<c>StretchDIBits</c>), scaling down
/// to fit the printable area and auto-rotating landscape pages when needed (matching <c>pageScaleDownToFit</c> +
/// <c>autoRotate</c> in PDFContent.swift).
/// </summary>
internal static partial class PrintService
{
    private const uint PD_ALLPAGES = 0x00000000;
    private const uint PD_SELECTION = 0x00000001;
    private const uint PD_PAGENUMS = 0x00000002;
    private const uint PD_NOSELECTION = 0x00000004;
    private const uint PD_NOPAGENUMS = 0x00000008;
    private const uint PD_RETURNDC = 0x00000100;
    private const uint PD_USEDEVMODECOPIESANDCOLLATE = 0x00040000;
    private const uint PD_CURRENTPAGE = 0x00400000;

    private const int HORZRES = 8;
    private const int VERTRES = 10;
    private const int LOGPIXELSX = 88;
    private const int LOGPIXELSY = 90;
    private const int COLORONCOLOR = 3;
    private const int HALFTONE = 4;
    private const uint DIB_RGB_COLORS = 0;
    private const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTDLGW
    {
        public uint lStructSize;
        public nint hwndOwner;
        public nint hDevMode;
        public nint hDevNames;
        public nint hDC;
        public uint Flags;
        public ushort nFromPage;
        public ushort nToPage;
        public ushort nMinPage;
        public ushort nMaxPage;
        public ushort nCopies;
        public nint hInstance;
        public nint lCustData;
        public nint lpfnPrintHook;
        public nint lpfnSetupHook;
        public nint lpPrintTemplateName;
        public nint lpSetupTemplateName;
        public nint hPrintTemplate;
        public nint hSetupTemplate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        public int cbSize;
        public string lpszDocName;
        public string? lpszOutput;
        public string? lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintDlgW(ref PRINTDLGW lppd);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint hMem);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(nint hdc, int index);

    [LibraryImport("gdi32.dll")]
    private static partial int SetStretchBltMode(nint hdc, int mode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetBrushOrgEx(nint hdc, int x, int y, nint pt);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int StartDocW(nint hdc, ref DOCINFOW lpdi);

    [LibraryImport("gdi32.dll")]
    private static partial int EndDoc(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int AbortDoc(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int StartPage(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int EndPage(nint hdc);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int StretchDIBits(nint hdc, int xDest, int yDest, int destWidth, int destHeight,
        int xSrc, int ySrc, int srcWidth, int srcHeight, byte* lpBits, BITMAPINFOHEADER* lpbmi, uint iUsage, uint rop);

    public static async Task PrintPdfAsync(nint hwnd, PdfDocumentModel document, int currentPage)
    {
        if (document.IsLocked || document.PageCount == 0 || !document.Permissions.HasFlag(PdfPermissions.Print))
            return;

        int pageCount = document.PageCount;
        var pd = new PRINTDLGW
        {
            lStructSize = (uint)Marshal.SizeOf<PRINTDLGW>(),
            hwndOwner = hwnd,
            Flags = PD_RETURNDC | PD_USEDEVMODECOPIESANDCOLLATE | PD_NOSELECTION,
            nMinPage = 1,
            nMaxPage = (ushort)Math.Min(pageCount, ushort.MaxValue),
            nFromPage = (ushort)Math.Clamp(currentPage + 1, 1, Math.Min(pageCount, ushort.MaxValue)),
            nToPage = (ushort)Math.Clamp(currentPage + 1, 1, Math.Min(pageCount, ushort.MaxValue)),
            nCopies = 1,
        };

        if (!PrintDlgW(ref pd))
        {
            FreeHandles(pd);
            return;
        }

        int from = 1, to = pageCount;
        if ((pd.Flags & PD_PAGENUMS) != 0)
        {
            from = Math.Clamp(pd.nFromPage, 1, pageCount);
            to = Math.Clamp(pd.nToPage, from, pageCount);
        }
        else if ((pd.Flags & PD_CURRENTPAGE) != 0)
        {
            from = to = Math.Clamp(currentPage + 1, 1, pageCount);
        }

        nint hdc = pd.hDC;
        FreeHandles(pd);
        if (hdc == 0) return;

        await Task.Run(() => PrintPages(hdc, document, from - 1, to - 1));
    }

    private static void FreeHandles(PRINTDLGW pd)
    {
        if (pd.hDevMode != 0) GlobalFree(pd.hDevMode);
        if (pd.hDevNames != 0) GlobalFree(pd.hDevNames);
    }

    private static unsafe void PrintPages(nint hdc, PdfDocumentModel document, int firstPage, int lastPage)
    {
        bool started = false;
        try
        {
            int horzRes = GetDeviceCaps(hdc, HORZRES);
            int vertRes = GetDeviceCaps(hdc, VERTRES);
            int dpiX = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSX));
            int dpiY = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSY));
            if (horzRes <= 0 || vertRes <= 0) return;

            var di = new DOCINFOW { cbSize = Marshal.SizeOf<DOCINFOW>(), lpszDocName = document.DisplayName };
            if (StartDocW(hdc, ref di) <= 0) return;
            started = true;

            for (int page = firstPage; page <= lastPage; page++)
            {
                if (StartPage(hdc) <= 0) break;

                var info = document.Pages[page];
                var sizePt = info.DisplaySize;
                bool rotate = (sizePt.Width > sizePt.Height) != (horzRes > vertRes);
                double drawW = rotate ? sizePt.Height : sizePt.Width;
                double drawH = rotate ? sizePt.Width : sizePt.Height;

                double actualW = drawW / 72.0 * dpiX;
                double actualH = drawH / 72.0 * dpiY;
                double fit = Math.Min(1.0, Math.Min(horzRes / Math.Max(actualW, 1), vertRes / Math.Max(actualH, 1)));
                int destW = Math.Max(1, (int)Math.Round(actualW * fit));
                int destH = Math.Max(1, (int)Math.Round(actualH * fit));
                int destX = (horzRes - destW) / 2;
                int destY = (vertRes - destH) / 2;

                // Cap rasterization at 300 DPI so high-DPI printers stay fast and within reasonable memory.
                double targetDpi = Math.Clamp(Math.Max(destW / Math.Max(drawW, 1), destH / Math.Max(drawH, 1)) * 72.0, 72.0, 300.0);
                double scale = targetDpi / 72.0;
                int srcW = Math.Max(1, (int)Math.Ceiling(sizePt.Width * scale));
                int srcH = Math.Max(1, (int)Math.Ceiling(sizePt.Height * scale));
                var bgra = new byte[checked(srcW * srcH * 4)];
                document.Pdf.RenderBgra(page, scale, 0, 0, srcW, srcH, bgra, new PdfRenderOptions { Annotations = true, BlackRedactions = false });

                if (rotate)
                {
                    bgra = Rotate90Cw(bgra, srcW, srcH);
                    (srcW, srcH) = (srcH, srcW);
                }

                SetStretchBltMode(hdc, HALFTONE);
                SetBrushOrgEx(hdc, 0, 0, 0);

                var bmi = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = srcW,
                    biHeight = -srcH, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                };
                fixed (byte* bits = bgra)
                    StretchDIBits(hdc, destX, destY, destW, destH, 0, 0, srcW, srcH, bits, &bmi, DIB_RGB_COLORS, SRCCOPY);

                if (EndPage(hdc) <= 0) break;
            }

            EndDoc(hdc);
            started = false;
        }
        finally
        {
            if (started) AbortDoc(hdc);
            DeleteDC(hdc);
        }
    }

    private static byte[] Rotate90Cw(byte[] src, int w, int h)
    {
        var dst = new byte[src.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s = (y * w + x) * 4;
                int nx = h - 1 - y, ny = x;
                int d = (ny * h + nx) * 4;
                dst[d] = src[s];
                dst[d + 1] = src[s + 1];
                dst[d + 2] = src[s + 2];
                dst[d + 3] = src[s + 3];
            }
        return dst;
    }
}
