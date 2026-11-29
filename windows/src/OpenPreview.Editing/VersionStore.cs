using System.Security.Cryptography;
using System.Text;

namespace OpenPreview.Editing;

/// <summary>
/// The copy that Revert to Saved… goes back to. Preview autosaves into the file and keeps versions; this port keeps one:
/// the file as it was before the first autosave since it was last saved by hand (inferred simplification).
/// </summary>
public sealed class VersionStore(string root)
{
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPreview", "Versions");

    private string Folder(string path) =>
        Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))[..32]);

    private string Copy(string path) => Path.Combine(Folder(path), "version" + Path.GetExtension(path).ToLowerInvariant());

    public bool Has(string path) => File.Exists(Copy(path));

    /// <summary>Copies the file as it is now, unless there is already a copy.</summary>
    public void Keep(string path)
    {
        if (!File.Exists(path) || Has(path)) return;
        Directory.CreateDirectory(Folder(path));
        File.Copy(path, Copy(path));
        File.SetAttributes(Copy(path), FileAttributes.Normal);
        // The age used by Prune counts from the copy, not from the file's own date.
        File.SetLastWriteTimeUtc(Copy(path), DateTime.UtcNow);
    }

    /// <summary>Puts the copy back over the file (through a temporary file next to it) and drops the copy.</summary>
    public bool Restore(string path)
    {
        if (!Has(path)) return false;
        var temp = path + ".openpreview-restore";
        File.Copy(Copy(path), temp, overwrite: true);
        File.Move(temp, path, overwrite: true);
        Forget(path);
        return true;
    }

    public void Forget(string path)
    {
        if (Directory.Exists(Folder(path))) Directory.Delete(Folder(path), recursive: true);
    }

    /// <summary>Deletes copies older than <paramref name="maxAge"/>.</summary>
    public void Prune(TimeSpan maxAge)
    {
        if (!Directory.Exists(root)) return;
        foreach (var folder in Directory.GetDirectories(root))
        {
            if (Directory.GetFiles(folder).All(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > maxAge))
                Directory.Delete(folder, recursive: true);
        }
    }
}
