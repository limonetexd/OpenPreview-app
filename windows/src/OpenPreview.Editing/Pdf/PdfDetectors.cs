using System.Globalization;
using System.Text.RegularExpressions;
using PreviewCore;

namespace OpenPreview.Editing;

public enum PdfDetectionKind { Link, Email, Phone, Date }

/// <summary>
/// Something found in page text (DetectedItem in PDFContent.swift). <see cref="Uri"/> is what opening it would launch;
/// dates have none. <see cref="Start"/> and <see cref="Length"/> refer to the searched string.
/// </summary>
public sealed record PdfDetection(PdfDetectionKind Kind, int Start, int Length, string Text, string? Uri)
{
    public int Page { get; init; } = -1;

    /// <summary>One rectangle per line, in page coordinates.</summary>
    public IReadOnlyList<RectD> Rects { get; init; } = [];
}

/// <summary>
/// Data detectors (NSDataDetector on macOS): web addresses, e-mail addresses, phone numbers and dates. Windows has no
/// built-in detector, so these are patterns (inferred behaviour). Street addresses are not detected. Detected items are
/// never opened without the user choosing to.
/// </summary>
public static partial class PdfDetectors
{
    private const string Months = "(?:January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sept|Sep|Oct|Nov|Dec)";

    [GeneratedRegex(@"(?<![\w@.])(?:https?://|www\.)[^\s<>""'`]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"(?<![\w.+-])[A-Za-z0-9._%+-]+@(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}(?![\w-])")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<![\d-])(\d{4})-(\d{2})-(\d{2})(?![\d-])")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"\b" + Months + @"\.?\s+\d{1,2}(?:st|nd|rd|th)?,?\s+\d{4}(?!\d)")]
    private static partial Regex MonthFirstDate();

    [GeneratedRegex(@"(?<!\d)\d{1,2}(?:st|nd|rd|th)?\s+" + Months + @"\.?,?\s+\d{4}(?!\d)")]
    private static partial Regex DayFirstDate();

    [GeneratedRegex(@"(?<![\d/.])\d{1,2}([/.])\d{1,2}\1\d{4}(?![\d/]|\.\d)")]
    private static partial Regex NumericDate();

    // Separators don't include line breaks, so numbers on two lines are not joined.
    [GeneratedRegex(@"(?<![\w.+-])(?:\+\d{7,15}|(?:\+\d{1,3}[  .-]?)?(?:\(\d{1,4}\)[  .-]?)?\d{2,4}(?:[  .-]\d{2,4}){1,4})(?![\w]|[.-]\d)")]
    private static partial Regex Phone();

    public static IReadOnlyList<PdfDetection> Find(string text)
    {
        var found = new List<PdfDetection>();
        void Add(PdfDetectionKind kind, int start, int length, string? uri)
        {
            if (length <= 0 || found.Any(f => start < f.Start + f.Length && f.Start < start + length)) return;
            found.Add(new PdfDetection(kind, start, length, text.Substring(start, length), uri));
        }

        foreach (Match m in Url().Matches(text))
        {
            var url = TrimUrl(m.Value);
            if (url.Length <= 4) continue;
            bool bare = url.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
            Add(PdfDetectionKind.Link, m.Index, url.Length, bare ? "http://" + url : url);
        }
        foreach (Match m in Email().Matches(text)) Add(PdfDetectionKind.Email, m.Index, m.Length, "mailto:" + m.Value);
        foreach (Match m in IsoDate().Matches(text))
        {
            if (DateTime.TryParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                Add(PdfDetectionKind.Date, m.Index, m.Length, null);
        }
        foreach (var dates in new[] { MonthFirstDate(), DayFirstDate(), NumericDate() })
            foreach (Match m in dates.Matches(text)) Add(PdfDetectionKind.Date, m.Index, m.Length, null);
        foreach (Match m in Phone().Matches(text))
        {
            if (!IsPhoneNumber(m.Value)) continue;
            var digits = string.Concat(m.Value.Where(c => char.IsAsciiDigit(c) || c == '+'));
            Add(PdfDetectionKind.Phone, m.Index, m.Length, "tel:" + digits);
        }
        return found.OrderBy(f => f.Start).ToList();
    }

    private static bool IsPhoneNumber(string s)
    {
        int digits = s.Count(char.IsAsciiDigit);
        if (digits is < 7 or > 15) return false;
        var groups = s.Split(' ', ' ', '.', '-', '(', ')').Where(g => g.Length > 0).ToList();
        // "192.168.100.200" and version-like numbers are not phone numbers.
        return !(s.All(c => char.IsAsciiDigit(c) || c == '.') && groups.Count == 4);
    }

    /// <summary>Drops trailing punctuation and closing brackets that belong to the sentence around the address.</summary>
    private static string TrimUrl(string url)
    {
        while (url.Length > 0)
        {
            char last = url[^1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?') url = url[..^1];
            else if (last is ')' or ']' or '}' && url.Count(c => c == Opening(last)) < url.Count(c => c == last)) url = url[..^1];
            else break;
        }
        return url;
    }

    private static char Opening(char closing) => closing switch { ')' => '(', ']' => '[', _ => '{' };

    /// <summary>
    /// Links this app opens: web, mail and phone addresses only. Anything else a document points at (files, scripts,
    /// app protocols) is never launched.
    /// </summary>
    public static bool CanOpen(string? uri) =>
        System.Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" or "tel";
}
