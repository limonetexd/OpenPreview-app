using OpenPreview.Editing;
using OpenPreview.Pdf;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace OpenPreview.Services;

/// <summary>
/// Toolbar Share (NSSharingServicePickerToolbarItem): the Windows share sheet with the document's file. An edited or
/// unsaved document is shared as a temporary copy in its writable type.
/// </summary>
internal static class ShareService
{
    public static void Share(nint hwnd, ImageDocument doc) => Show(hwnd, doc.DisplayName,
        () => doc.FilePath is { } p && !doc.IsEdited ? p : WriteTemporaryCopy(doc));

    public static void Share(nint hwnd, PdfDocumentModel pdf) => Show(hwnd, pdf.DisplayName, () =>
    {
        if (pdf.FilePath is { } p && !pdf.IsEdited) return p;
        var path = TemporaryPath(Path.GetFileNameWithoutExtension(pdf.DisplayName) + ".pdf");
        pdf.Export(path, new PdfSaveOptions());
        return path;
    });

    private static void Show(nint hwnd, string title, Func<string> file)
    {
        var manager = DataTransferManagerInterop.GetForWindow(hwnd);
        TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? handler = null;
        handler = async (sender, e) =>
        {
            sender.DataRequested -= handler;
            var deferral = e.Request.GetDeferral();
            try
            {
                e.Request.Data.Properties.Title = title;
                var storage = await StorageFile.GetFileFromPathAsync(file());
                e.Request.Data.SetStorageItems([storage]);
            }
            catch (Exception ex)
            {
                e.Request.FailWithDisplayText(ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        };
        manager.DataRequested += handler;
        DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
    }

    private static string TemporaryPath(string fileName)
    {
        var root = Path.Combine(Path.GetTempPath(), "OpenPreview", "Share");
        DeleteOldCopies(root);
        var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, fileName);
    }

    private static string WriteTemporaryCopy(ImageDocument doc)
    {
        var type = doc.WritableTypes(SaveOperation.Save)[0];
        var ext = type switch
        {
            "public.jpeg" => ".jpg", "public.png" => ".png", "public.tiff" => ".tiff", "com.compuserve.gif" => ".gif",
            "com.microsoft.bmp" => ".bmp", "public.heic" => ".heic", _ => "",
        };
        var path = TemporaryPath(Path.GetFileNameWithoutExtension(doc.DisplayName) + ext);
        File.WriteAllBytes(path, doc.Data(type));
        return path;
    }

    /// <summary>
    /// Removes copies from earlier shares. A copy is kept for a day because the share target may still read the file
    /// after the sheet closes (inferred; Windows gives no signal when a target is done with it).
    /// </summary>
    private static void DeleteOldCopies(string root)
    {
        if (!Directory.Exists(root)) return;
        var limit = DateTime.UtcNow.AddDays(-1);
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) < limit) Directory.Delete(dir, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // In use or protected: try again on a later share.
            }
        }
    }
}
