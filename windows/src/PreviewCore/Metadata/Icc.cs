using System.Buffers.Binary;
using System.Text;

namespace PreviewCore.Metadata;

/// <summary>Minimal ICC profile reader: description (ImageIO "ProfileName") and data colour space ("ColorModel").</summary>
public static class Icc
{
    /// <summary>Text of the 'desc' tag (v2 textDescriptionType or v4 multiLocalizedUnicodeType, English preferred).</summary>
    public static string? Description(ReadOnlySpan<byte> profile)
    {
        if (Tag(profile, "desc"u8) is not var (offset, size)) return null;
        var t = profile.Slice(offset, size);
        if (t.Length < 12) return null;
        if (t[..4].SequenceEqual("desc"u8))
        {
            int count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(t[8..]), (uint)(t.Length - 12));
            return Encoding.ASCII.GetString(t.Slice(12, count)).TrimEnd('\0').Trim();
        }
        if (t[..4].SequenceEqual("mluc"u8) && t.Length >= 16)
        {
            int records = (int)BinaryPrimitives.ReadUInt32BigEndian(t[8..]);
            int recordSize = (int)BinaryPrimitives.ReadUInt32BigEndian(t[12..]);
            string? first = null;
            for (int r = 0; r < records && recordSize >= 12; r++)
            {
                int at = 16 + r * recordSize;
                if (at + 12 > t.Length) break;
                var lang = t.Slice(at, 2);
                int len = (int)BinaryPrimitives.ReadUInt32BigEndian(t[(at + 4)..]);
                int off = (int)BinaryPrimitives.ReadUInt32BigEndian(t[(at + 8)..]);
                if (off < 0 || len < 0 || off + len > t.Length) continue;
                string s = Encoding.BigEndianUnicode.GetString(t.Slice(off, len)).TrimEnd('\0').Trim();
                if (lang.SequenceEqual("en"u8)) return s;
                first ??= s;
            }
            return first;
        }
        return null;
    }

    /// <summary>ImageIO colour model name of the profile's data colour space ("RGB", "Gray", "CMYK", "Lab"), or null.</summary>
    public static string? ColorModel(ReadOnlySpan<byte> profile)
    {
        if (profile.Length < 20) return null;
        var sig = profile.Slice(16, 4);
        if (sig.SequenceEqual("RGB "u8)) return "RGB";
        if (sig.SequenceEqual("GRAY"u8)) return "Gray";
        if (sig.SequenceEqual("CMYK"u8)) return "CMYK";
        if (sig.SequenceEqual("Lab "u8)) return "Lab";
        return null;
    }

    private static (int Offset, int Size)? Tag(ReadOnlySpan<byte> p, ReadOnlySpan<byte> signature)
    {
        if (p.Length < 132 || !p.Slice(36, 4).SequenceEqual("acsp"u8)) return null;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(p[128..]);
        for (int i = 0; i < count && 132 + i * 12 + 12 <= p.Length; i++)
        {
            var e = p.Slice(132 + i * 12, 12);
            if (!e[..4].SequenceEqual(signature)) continue;
            uint off = BinaryPrimitives.ReadUInt32BigEndian(e[4..]), size = BinaryPrimitives.ReadUInt32BigEndian(e[8..]);
            if (off + (long)size > p.Length) return null;
            return ((int)off, (int)size);
        }
        return null;
    }
}
