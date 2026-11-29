using System.Text.Json.Nodes;

namespace OpenPreview.Editing;

/// <summary>Bookmarked pages per file path (BookmarkStore in Sidebar.swift), kept in the settings, not in the PDF.</summary>
public sealed class BookmarkStore(ISettingsStore settings)
{
    public IReadOnlyList<int> Pages(string path) =>
        settings.Get(Prefs.Bookmarks) is JsonObject all && all[path] is JsonArray list
            ? list.Select(n => n is JsonValue v && v.TryGetValue(out int p) ? p : -1).Where(p => p >= 0).Order().ToList()
            : [];

    public void Toggle(int page, string path)
    {
        var all = settings.Get(Prefs.Bookmarks) as JsonObject ?? new JsonObject();
        var pages = new SortedSet<int>(Pages(path));
        if (!pages.Remove(page)) pages.Add(page);
        if (pages.Count == 0) all.Remove(path);
        else all[path] = new JsonArray(pages.Select(p => (JsonNode)JsonValue.Create(p)).ToArray());
        settings.Set(Prefs.Bookmarks, all);
    }
}

/// <summary>Where a PDF was left (Prefs.viewState in Tools.swift): page, zoom and display mode per file path.</summary>
public sealed record PdfViewState(int Page, double Scale, bool AutoScales, PdfDisplayMode Mode)
{
    /// <summary>The 200 most recently saved files are remembered.</summary>
    public const int Capacity = 200;

    public static PdfViewState? Load(ISettingsStore settings, string path)
    {
        if (settings.Get(Prefs.ViewStates) is not JsonObject all || all[path] is not JsonObject state) return null;
        T? Value<T>(string key) where T : struct => state[key] is JsonValue v && v.TryGetValue(out T t) ? t : null;
        return new PdfViewState(Value<int>("page") ?? 0, Value<double>("scale") ?? 1, Value<bool>("auto") ?? true,
            Value<int>("mode") is int m && Enum.IsDefined((PdfDisplayMode)m) ? (PdfDisplayMode)m : PdfDisplayMode.Continuous);
    }

    public void Save(ISettingsStore settings, string path)
    {
        var all = settings.Get(Prefs.ViewStates) as JsonObject ?? new JsonObject();
        all.Remove(path); // moves it to the end: the oldest entries are dropped first
        all[path] = new JsonObject { ["page"] = Page, ["scale"] = Scale, ["auto"] = AutoScales, ["mode"] = (int)Mode };
        while (all.Count > Capacity) all.RemoveAt(0);
        settings.Set(Prefs.ViewStates, all);
    }
}
