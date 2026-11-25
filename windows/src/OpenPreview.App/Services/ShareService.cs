using OpenPreview.Editing;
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
    public static void Share(nint hwnd, ImageDocument doc)
    {
        var manager = DataTransferManagerInterop.GetForWindow(hwnd);
        TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? handler = null;
        handler = async (sender, e) =>
        {
            sender.DataRequested -= handler;
            var deferral = e.Request.GetDeferral();
            try
            {
                e.Request.Data.Properties.Title = doc.DisplayName;
                var path = doc.FilePath is { } p && !doc.IsEdited ? p : WriteTemporaryCopy(doc);
                var file = await StorageFile.GetFileFromPathAsync(path);
                e.Request.Data.SetStorageItems([file]);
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

    private static string WriteTemporaryCopy(ImageDocument doc)
    {
        var type = doc.WritableTypes(SaveOperation.Save)[0];
        var dir = Path.Combine(Path.GetTempPath(), "OpenPreview", "Share", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var ext = type switch
        {
            "public.jpeg" => ".jpg", "public.png" => ".png", "public.tiff" => ".tiff", "com.compuserve.gif" => ".gif",
            "com.microsoft.bmp" => ".bmp", "public.heic" => ".heic", _ => "",
        };
        var path = Path.Combine(dir, Path.GetFileNameWithoutExtension(doc.DisplayName) + ext);
        File.WriteAllBytes(path, doc.Data(type));
        return path;
    }
}
