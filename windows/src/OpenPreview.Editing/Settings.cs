using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>Key/value preference storage (UserDefaults on macOS). Values are JSON nodes.</summary>
public interface ISettingsStore
{
    JsonNode? Get(string key);
    void Set(string key, JsonNode? value);
}

public sealed class MemorySettingsStore : ISettingsStore
{
    private readonly Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);
    public JsonNode? Get(string key) => _values.TryGetValue(key, out var v) ? v?.DeepClone() : null;
    public void Set(string key, JsonNode? value) => _values[key] = value?.DeepClone();
}

/// <summary>
/// Preferences in a JSON file (%LOCALAPPDATA%\OpenPreview\settings.json for the app): the development build runs
/// unpackaged, so Windows.Storage.ApplicationData is not available. A missing or corrupt file means defaults.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly string _path;
    private readonly JsonObject _root;
    private readonly object _lock = new();

    public JsonSettingsStore(string path)
    {
        _path = path;
        _root = Load(path);
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPreview", "settings.json");

    private static JsonObject Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o) return o;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
        }
        return new JsonObject();
    }

    public JsonNode? Get(string key)
    {
        lock (_lock) return _root[key]?.DeepClone();
    }

    public void Set(string key, JsonNode? value)
    {
        lock (_lock)
        {
            _root[key] = value?.DeepClone();
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, _root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
    }
}

/// <summary>Preference keys and defaults (Prefs in Tools.swift; names match Preview's defaults where observed).</summary>
public sealed class Prefs(ISettingsStore store)
{
    public const string WindowBackground = "PVGeneralWindowBackgroundColor_v4";
    public const string OpensNewWindowPerDocument = "PVImageOpensNewWindowPerDocument";
    public const string RespectDpiForScaleKey = "PVImageRespectDPIForScaleMode";
    public const string UserName = "PVGeneralUserName";
    public const string UseUserName = "PVGeneralUseUserName";
    public const string ShowImageBackgroundKey = "PVShowImageBackground";
    public const string Signatures = "OPSignatures";

    public ISettingsStore Store { get; } = store;

    public event EventHandler? Changed;

    private bool GetBool(string key, bool fallback) => Store.Get(key) is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    private void SetBool(string key, bool value)
    {
        Store.Set(key, JsonValue.Create(value));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>View › Show Image Background: checkerboard under transparent pixels (default on).</summary>
    public bool ShowImageBackground { get => GetBool(ShowImageBackgroundKey, true); set => SetBool(ShowImageBackgroundKey, value); }

    /// <summary>"Size on screen equals size on printout" (default off: one image pixel per point).</summary>
    public bool RespectDpiForScale { get => GetBool(RespectDpiForScaleKey, false); set => SetBool(RespectDpiForScaleKey, value); }

    /// <summary>Settings › Images "Open each file in its own window" (default off: groups open in one window, M7).</summary>
    public bool OpenEachFileInOwnWindow { get => GetBool(OpensNewWindowPerDocument, false); set => SetBool(OpensNewWindowPerDocument, value); }

    /// <summary>Settings › Window background; null = the system window background.</summary>
    public RGBAColor? BackgroundColor
    {
        get => Store.Get(WindowBackground) is JsonValue v && v.TryGetValue(out string? s) ? ParseColor(s) : null;
        set
        {
            Store.Set(WindowBackground, value is { } c ? JsonValue.Create(FormatColor(c)) : null);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string FormatColor(RGBAColor c) =>
        string.Create(CultureInfo.InvariantCulture, $"{c.R:R} {c.G:R} {c.B:R} {c.A:R}");

    private static RGBAColor? ParseColor(string? s)
    {
        var parts = s?.Split(' ');
        if (parts is not { Length: 4 }) return null;
        var v = new double[4];
        for (int i = 0; i < 4; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
        return new RGBAColor(v[0], v[1], v[2], v[3]);
    }
}
