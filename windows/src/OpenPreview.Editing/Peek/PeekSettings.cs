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

public static class AppLocator
{
    /// <summary>OpenPreview.exe beside the helper (installed) or in the neighbouring project's output (development).</summary>
    public static string? Find(string helperDirectory, Func<string, bool> exists)
    {
        string[] candidates =
        [
            Path.Combine(helperDirectory, "OpenPreview.exe"),
            Path.Combine(helperDirectory.Replace(@"\OpenPreview.Peek\", @"\OpenPreview.App\"), "OpenPreview.exe"),
        ];
        return candidates.FirstOrDefault(exists);
    }
}
