using System.Reflection;

namespace OpenPreview.Editing;

// Version numbers (asked 2026-12-19: the installed copy opened instead of the new build and nothing told them apart).
// The program's own design, not Preview behaviour.

/// <summary>
/// Which build of OpenPreview this is: the number (OpenPreviewVersion in windows/Directory.Build.props), the build (how many
/// commits the repository had) and the commit. The build stamps them into the two programs as "1.1.0+58.16a136b", with
/// ".modified" added when their files differ from that commit (windows/build/StampVersion.targets); the file properties
/// and Settings › Apps show "1.1.0.58", and Settings › About shows what is read back here.
/// </summary>
/// <param name="Number">"1.1.0".</param>
/// <param name="Build">The commit count, 0 when unknown (a copy of the files without git).</param>
/// <param name="Commit">The commit the program was built from, or null.</param>
/// <param name="Modified">Files of the program were changed after that commit.</param>
public sealed record AppVersion(string Number, int Build, string? Commit, bool Modified)
{
    public static AppVersion Unknown { get; } = new("unknown", 0, null, false);

    /// <summary>The running program's version (its entry assembly: OpenPreview.exe or the spacebar helper).</summary>
    public static AppVersion Current { get; } = Of(Assembly.GetEntryAssembly());

    /// <summary>"1.1.0 (build 58)", or just the number without a build.</summary>
    public string Display => Build > 0 ? $"{Number} (build {Build})" : Number;

    /// <summary>"16a136b" (seven digits), "16a136b, with changes made since", or null without a commit.</summary>
    public string? CommitText => Commit is null
        ? null
        : (Commit.Length > 7 ? Commit[..7] : Commit) + (Modified ? ", with changes made since" : "");

    /// <summary>One line for a bug report: "OpenPreview 1.1.0 (build 58), commit 16a136b".</summary>
    public string Report => $"OpenPreview {Display}" + (CommitText is { } commit ? $", commit {commit}" : "");

    public static AppVersion Of(Assembly? assembly) =>
        assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { } text ? Parse(text) : Unknown;

    /// <summary>
    /// Reads "number", "number+build.commit" or "number+build.commit.modified". The SDK's own "number+&lt;full hash&gt;" works
    /// too. Anything it cannot read is left out rather than failing: the number alone is still worth showing.
    /// </summary>
    public static AppVersion Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Unknown;
        int plus = text.IndexOf('+');
        string number = (plus < 0 ? text : text[..plus]).Trim();
        if (number.Length == 0) return Unknown;

        int build = 0;
        bool buildSeen = false, modified = false;
        string? commit = null;
        if (plus >= 0)
            foreach (var id in text[(plus + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (id.Equals("modified", StringComparison.OrdinalIgnoreCase)) modified = true;
                else if (!buildSeen && id.All(char.IsAsciiDigit)) { buildSeen = true; _ = int.TryParse(id, out build); }
                else if (commit is null && id.Length is >= 4 and <= 40 && id.All(char.IsAsciiHexDigit)) commit = id.ToLowerInvariant();
            }
        return new AppVersion(number, build, commit, modified);
    }
}
