using System.Text.Json.Nodes;

namespace OpenPreview.Editing.Peek;

public sealed class PeekSettings(ISettingsStore store)
{
    private const string EnabledKey = "OPPeekEnabled";

    public bool Enabled
    {
        get => store.Get(EnabledKey) is not JsonValue v || !v.TryGetValue(out bool b) || b;
        set => store.Set(EnabledKey, JsonValue.Create(value));
    }
}

/// <summary>The current user's "Run" registry key.</summary>
public interface IRunKey
{
    string? Get(string name);
    void Set(string name, string value);
    void Delete(string name);
}

/// <summary>"Start with Windows": off until the user turns it on.</summary>
public sealed class StartupRegistration(IRunKey key, string executable)
{
    public const string ValueName = "OpenPreviewSpacebarPreview";

    public bool IsEnabled => key.Get(ValueName) is not null;

    public void Set(bool enabled)
    {
        if (enabled) key.Set(ValueName, $"\"{executable}\" --background");
        else key.Delete(ValueName);
    }
}

/// <summary>The preview window's main button (also Return and double-click).</summary>
public static class OpenButton
{
    // OpenPreview opens images and PDF documents itself, whatever the type's default app is; the rest goes to that app.
    public static bool UsesOpenPreview(PreviewKind kind, string? appPath) =>
        appPath is not null && kind is PreviewKind.Image or PreviewKind.Pdf;

    public static string Label(bool openPreview, string? defaultApp) =>
        openPreview ? "Open with OpenPreview" : defaultApp is null ? "Open" : $"Open with {defaultApp}";
}

public static class AppLocator
{
    /// <summary>
    /// OpenPreview.exe beside the helper, above its Peek folder (installed: the two programs have files of the same
    /// name, such as App.xbf) or in the neighbouring project's output (development).
    /// </summary>
    public static string? Find(string helperDirectory, Func<string, bool> exists)
    {
        var folder = Path.TrimEndingDirectorySeparator(helperDirectory);
        var above = Path.GetFileName(folder).Equals("Peek", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(folder)
            : null;
        string?[] candidates =
        [
            Path.Combine(helperDirectory, "OpenPreview.exe"),
            above is null ? null : Path.Combine(above, "OpenPreview.exe"),
            Path.Combine(helperDirectory.Replace(@"\OpenPreview.Peek\", @"\OpenPreview.App\"), "OpenPreview.exe"),
        ];
        return candidates.FirstOrDefault(p => p is not null && exists(p));
    }
}
