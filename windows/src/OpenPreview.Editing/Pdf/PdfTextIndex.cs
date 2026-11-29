using System.Globalization;
using System.Text;
using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>
/// The characters of one page for text selection (PDFKit's selectionForWord(at:) and friends): hit testing, words,
/// lines, selection quads and the page string. Positions are character indices; an insertion position i is before
/// character i. Works along each line's baseline, so rotated text selects like upright text.
/// </summary>
public sealed class PdfTextIndex
{
    /// <summary>A line's frame: unit vector along the baseline (D) and towards the top (N), and its extent in both.</summary>
    private readonly record struct Frame(PointD D, PointD N, double MinD, double MaxD, double MinN, double MaxN)
    {
        public (double D, double N) Project(PointD p) => (p.X * D.X + p.Y * D.Y, p.X * N.X + p.Y * N.Y);
        public PointD At(double d, double n) => new(D.X * d + N.X * n, D.Y * d + N.Y * n);
    }

    private readonly IReadOnlyList<PdfCharacter> _chars;
    private readonly List<(int Start, int End)> _lines = [];
    private readonly List<Frame> _frames = [];
    private readonly int[] _lineOf;
    private readonly int[] _offsets;

    public PdfTextIndex(IReadOnlyList<PdfCharacter> chars)
    {
        _chars = chars;
        _lineOf = new int[chars.Count];
        _offsets = new int[chars.Count];
        var text = new StringBuilder();
        for (int i = 0; i < chars.Count;)
        {
            int start = i, line = chars[i].Line;
            if (_lines.Count > 0) text.Append('\n');
            for (; i < chars.Count && chars[i].Line == line; i++)
            {
                _lineOf[i] = _lines.Count;
                _offsets[i] = text.Length;
                text.Append(Char(i));
            }
            _lines.Add((start, i));
            _frames.Add(FrameOf(start, i));
        }
        Text = text.ToString();
    }

    public int Count => _chars.Count;
    public PdfQuad Quad(int i) => _chars[i].Quad;

    /// <summary>The page's text, lines separated by "\n".</summary>
    public string Text { get; }

    private string Char(int i)
    {
        int c = _chars[i].CodePoint;
        return c is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? "�" : char.ConvertFromUtf32(c);
    }

    private bool IsSpace(int i) => _chars[i].CodePoint is var c && (c is 0xA0 || (c < 0x10000 && char.IsWhiteSpace((char)c)));

    private Frame FrameOf(int start, int end)
    {
        var d = new PointD(1, 0);
        for (int i = start; i < end; i++)
        {
            var q = _chars[i].Quad;
            var v = q.BottomRight - q.BottomLeft;
            double length = Math.Sqrt(v.X * v.X + v.Y * v.Y);
            if (length > 0.01)
            {
                d = v * (1 / length);
                break;
            }
        }
        var n = new PointD(-d.Y, d.X);
        var first = _chars[start].Quad;
        var up = first.TopLeft - first.BottomLeft;
        if (up.X * n.X + up.Y * n.Y < 0) n *= -1;

        var frame = new Frame(d, n, double.MaxValue, double.MinValue, double.MaxValue, double.MinValue);
        for (int i = start; i < end; i++)
        {
            var q = _chars[i].Quad;
            foreach (var p in new[] { q.TopLeft, q.TopRight, q.BottomLeft, q.BottomRight })
            {
                var (pd, pn) = frame.Project(p);
                frame = frame with
                {
                    MinD = Math.Min(frame.MinD, pd), MaxD = Math.Max(frame.MaxD, pd),
                    MinN = Math.Min(frame.MinN, pn), MaxN = Math.Max(frame.MaxN, pn),
                };
            }
        }
        return frame;
    }

    private static double Outside(double v, double min, double max) => Math.Max(Math.Max(min - v, v - max), 0);

    /// <summary>The line closest to a point; distance across the baseline counts four times (columns, short lines).</summary>
    private int NearestLine(PointD p)
    {
        int best = -1;
        double score = double.MaxValue;
        for (int i = 0; i < _lines.Count; i++)
        {
            var f = _frames[i];
            var (pd, pn) = f.Project(p);
            double s = Outside(pd, f.MinD, f.MaxD) + 4 * Outside(pn, f.MinN, f.MaxN);
            if (s < score) (best, score) = (i, s);
        }
        return best;
    }

    /// <summary>Where a selection starting or ending at the point goes (0...Count).</summary>
    public int InsertionIndex(PointD p)
    {
        int line = NearestLine(p);
        if (line < 0) return 0;
        var f = _frames[line];
        var (pd, _) = f.Project(p);
        var (start, end) = _lines[line];
        for (int i = start; i < end; i++)
        {
            var q = _chars[i].Quad;
            var mid = new PointD((q.TopLeft.X + q.BottomRight.X) / 2, (q.TopLeft.Y + q.BottomRight.Y) / 2);
            if (pd < f.Project(mid).D) return i;
        }
        return end;
    }

    /// <summary>The visible character within <paramref name="tolerance"/> points of the point, or -1.</summary>
    public int CharAt(PointD p, double tolerance)
    {
        for (int i = 0; i < _chars.Count; i++)
        {
            if (IsSpace(i)) continue;
            var f = _frames[_lineOf[i]];
            var (pd, pn) = f.Project(p);
            if (Outside(pn, f.MinN, f.MaxN) > tolerance) continue;
            var q = _chars[i].Quad;
            double a = f.Project(q.BottomLeft).D, b = f.Project(q.BottomRight).D;
            if (Outside(pd, Math.Min(a, b), Math.Max(a, b)) <= tolerance) return i;
        }
        return -1;
    }

    private bool IsWordChar(int i)
    {
        int c = _chars[i].CodePoint;
        if (c >= 0x10000) return char.IsLetterOrDigit(char.ConvertFromUtf32(c), 0);
        if (char.IsLetterOrDigit((char)c) || c == '_') return true;
        return char.GetUnicodeCategory((char)c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>The word (or run of spaces, or single symbol) containing character <paramref name="i"/>.</summary>
    public (int Start, int End) WordAt(int i)
    {
        if (i < 0 || i >= _chars.Count) return (0, 0);
        var (lineStart, lineEnd) = _lines[_lineOf[i]];
        Func<int, bool>? same = IsWordChar(i) ? IsWordPart : IsSpace(i) ? IsSpace : null;
        if (same is null) return (i, i + 1);
        int start = i, end = i + 1;
        while (start > lineStart && same(start - 1)) start--;
        while (end < lineEnd && same(end)) end++;
        return (start, end);
    }

    // Apostrophes inside a word ("don't") belong to it.
    private bool IsWordPart(int i) => IsWordChar(i) || (_chars[i].CodePoint is '\'' or 0x2019 && i > 0 && i + 1 < _chars.Count
        && IsWordChar(i - 1) && IsWordChar(i + 1) && _lineOf[i - 1] == _lineOf[i + 1]);

    public (int Start, int End) LineAt(int i) => _chars.Count == 0 ? (0, 0) : _lines[_lineOf[Math.Clamp(i, 0, _chars.Count - 1)]];

    /// <summary>Text of characters [start, end), lines separated by "\n".</summary>
    public string Substring(int start, int end)
    {
        start = Math.Clamp(start, 0, _chars.Count);
        end = Math.Clamp(end, 0, _chars.Count);
        if (end <= start) return "";
        int from = _offsets[start];
        int to = end == _chars.Count ? Text.Length : _offsets[end];
        return Text[from..to].TrimEnd('\n');
    }

    /// <summary>The characters covering [offset, offset + length) of <see cref="Text"/>.</summary>
    public (int Start, int End) Characters(int offset, int length)
    {
        int start = Array.BinarySearch(_offsets, offset);
        if (start < 0) start = ~start;
        int end = Array.BinarySearch(_offsets, offset + length);
        if (end < 0) end = ~end;
        return (start, Math.Max(start, end));
    }

    /// <summary>One quad per line covered by characters [start, end), oriented along the line.</summary>
    public IReadOnlyList<(PdfQuad Quad, string Text)> Lines(int start, int end)
    {
        var result = new List<(PdfQuad, string)>();
        start = Math.Max(0, start);
        end = Math.Min(_chars.Count, end);
        for (int i = start; i < end;)
        {
            int line = _lineOf[i], from = i, to = Math.Min(end, _lines[line].End);
            var f = _frames[line];
            double minD = double.MaxValue, maxD = double.MinValue, minN = double.MaxValue, maxN = double.MinValue;
            for (; i < to; i++)
            {
                var q = _chars[i].Quad;
                foreach (var p in new[] { q.TopLeft, q.TopRight, q.BottomLeft, q.BottomRight })
                {
                    var (pd, pn) = f.Project(p);
                    (minD, maxD) = (Math.Min(minD, pd), Math.Max(maxD, pd));
                    (minN, maxN) = (Math.Min(minN, pn), Math.Max(maxN, pn));
                }
            }
            var quad = new PdfQuad(f.At(minD, maxN), f.At(maxD, maxN), f.At(minD, minN), f.At(maxD, minN));
            var text = Substring(from, to).Trim();
            if (text.Length > 0) result.Add((quad, text));
        }
        return result;
    }
}
