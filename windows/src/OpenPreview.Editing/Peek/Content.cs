using System.Text;
using PreviewCore;

namespace OpenPreview.Editing.Peek;

public enum PreviewKind { Image, Pdf, Text, Video, Audio, Folder, Other }

public static class ContentKinds
{
    private static readonly HashSet<string> Images = Set(
        "jpg jpeg jpe jfif png gif tif tiff bmp dib heic heif hif avif webp ico jxl jxr wdp dds " +
        "dng cr2 cr3 nef arw raf orf rw2 pef srw");
    private static readonly HashSet<string> Videos = Set("mp4 m4v mov avi wmv mkv webm mpg mpeg 3gp 3g2 m2ts mts");
    private static readonly HashSet<string> Audio = Set("mp3 m4a aac wav flac wma ogg opus aif aiff");
    // HTML and SVG show their source (Quick Look renders them).
    private static readonly HashSet<string> Text = Set(
        "txt text log md markdown csv tsv json xml yaml yml toml ini cfg conf c h cpp hpp cs java js mjs tsx jsx py rb go " +
        "rs swift kt php sh ps1 psm1 bat cmd sql css scss html htm svg gitignore editorconfig props targets csproj sln " +
        "reg inf srt vtt tex m mm lua pl vue");

    private static HashSet<string> Set(string list) => new(list.Split(' '), StringComparer.OrdinalIgnoreCase);

    public static PreviewKind Classify(string path, bool isDirectory)
    {
        if (isDirectory) return PreviewKind.Folder;
        var ext = Path.GetExtension(path).TrimStart('.');
        if (ext.Equals("pdf", StringComparison.OrdinalIgnoreCase)) return PreviewKind.Pdf;
        if (Images.Contains(ext)) return PreviewKind.Image;
        if (Videos.Contains(ext)) return PreviewKind.Video;
        if (Audio.Contains(ext)) return PreviewKind.Audio;
        return Text.Contains(ext) ? PreviewKind.Text : PreviewKind.Other;
    }

    /// <summary>Whether the start of an unknown file reads as text (used when nothing else can show it).</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 2 && (head[0] == 0xFF && head[1] == 0xFE || head[0] == 0xFE && head[1] == 0xFF)) return true;
        int control = 0;
        foreach (var b in head)
        {
            if (b == 0) return false;
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0C or 0x0D or 0x1B)) control++;
        }
        return control * 50 <= head.Length;
    }
}

public static class TextPreview
{
    /// <summary>
    /// Reads at most <paramref name="maxBytes"/> of a text file: UTF-8 or UTF-16 by its byte order mark, else UTF-8,
    /// else Latin-1.
    /// </summary>
    public static (string Text, bool Truncated) Read(Stream stream, int maxBytes = 1 << 20)
    {
        var buffer = new byte[maxBytes + 1];
        int length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        bool truncated = length > maxBytes;
        var data = buffer.AsSpan(0, Math.Min(length, maxBytes));

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return (Encoding.Unicode.GetString(data[2..(data.Length & ~1)]), truncated);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return (Encoding.BigEndianUnicode.GetString(data[2..(data.Length & ~1)]), truncated);
        if (data.StartsWith("﻿"u8)) data = data[3..];

        // A cut may leave part of a character at the end: stop before it.
        if (truncated)
        {
            int next = buffer[maxBytes], end = data.Length;
            if ((next & 0xC0) == 0x80)
            {
                while (end > 0 && (data[end - 1] & 0xC0) == 0x80) end--;
                if (end > 0 && data[end - 1] >= 0xC0) end--;
                data = data[..end];
            }
        }
        try
        {
            return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data), truncated);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(data), truncated);
        }
    }
}

/// <summary>Window size and placement (autosizesAndCenters). All sizes and rules here are inferred.</summary>
public static class PreviewSizing
{
    public const double HeaderHeight = 44;
    private const double Share = 0.8;                             // of the work area
    public static readonly SizeD Minimum = new(480, 360);

    /// <param name="content">Natural size of the content in DIPs, when known.</param>
    public static SizeD WindowSize(PreviewKind kind, SizeD? content, SizeD workArea)
    {
        double maxW = workArea.Width * Share, maxH = workArea.Height * Share;
        SizeD size;
        switch (kind)
        {
            case PreviewKind.Image or PreviewKind.Video when content is { Width: > 0, Height: > 0 } c:
                double scale = Math.Min(1, Math.Min(maxW / c.Width, (maxH - HeaderHeight) / c.Height));
                size = new SizeD(c.Width * scale, c.Height * scale + HeaderHeight);
                break;
            case PreviewKind.Pdf when content is { Width: > 0, Height: > 0 } page:
                double w = Math.Min(maxW, page.Width);
                size = new SizeD(w, page.Height * (w / page.Width) + HeaderHeight);
                break;
            case PreviewKind.Pdf or PreviewKind.Text:
                size = new SizeD(800, 900);
                break;
            case PreviewKind.Audio:
                return new SizeD(Math.Min(520, maxW), Math.Min(180 + HeaderHeight, maxH));
            case PreviewKind.Image or PreviewKind.Video:
                size = new SizeD(960, 540 + HeaderHeight);
                break;
            default:
                size = new SizeD(520, 360);
                break;
        }
        return new SizeD(Math.Round(Math.Clamp(size.Width, Math.Min(Minimum.Width, maxW), maxW)),
                         Math.Round(Math.Clamp(size.Height, Math.Min(Minimum.Height, maxH), maxH)));
    }

    public static RectD Centre(SizeD size, RectD workArea) => new(
        workArea.MinX + Math.Round((workArea.Width - size.Width) / 2),
        workArea.MinY + Math.Round((workArea.Height - size.Height) / 2), size.Width, size.Height);
}

/// <summary>The zoom from the file's icon to the window and back (_openWithEffect:). Easing and duration inferred.</summary>
public static class ZoomTransition
{
    public const int DurationMs = 200;

    public static RectD Frame(RectD from, RectD to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        double e = 1 - Math.Pow(1 - t, 3);
        double Mix(double a, double b) => a + (b - a) * e;
        return new RectD(Mix(from.MinX, to.MinX), Mix(from.MinY, to.MinY), Mix(from.Width, to.Width),
            Mix(from.Height, to.Height));
    }

    /// <summary>Start of the "pop" used when the item has no rectangle on screen.</summary>
    public static RectD PopSource(RectD to) =>
        new(to.MidX - to.Width * 0.425, to.MidY - to.Height * 0.425, to.Width * 0.85, to.Height * 0.85);
}
