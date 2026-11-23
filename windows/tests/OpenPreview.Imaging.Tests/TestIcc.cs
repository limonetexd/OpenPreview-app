using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PreviewCore.Metadata;

namespace OpenPreview.Imaging.Tests;

/// <summary>Minimal ICC v2 display profiles for colour-management tests, and embedding them in PNG/JPEG files.</summary>
internal static class TestIcc
{
    // sRGB colourants adapted to D50 (ICC PCS white).
    private static readonly (double X, double Y, double Z) Red = (0.4361, 0.2225, 0.0139);
    private static readonly (double X, double Y, double Z) Green = (0.3851, 0.7169, 0.0971);
    private static readonly (double X, double Y, double Z) Blue = (0.1431, 0.0606, 0.7141);
    private static readonly (double X, double Y, double Z) D50 = (0.9642, 1.0, 0.8249);

    /// <summary>Matrix/TRC profile with the red and blue colourants exchanged and gamma 2.2.</summary>
    public static byte[] SwappedPrimaries(string description)
    {
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("desc", Desc(description)),
            ("cprt", Text("No copyright, test data")),
            ("wtpt", Xyz(D50)),
            ("rXYZ", Xyz(Blue)),
            ("gXYZ", Xyz(Green)),
            ("bXYZ", Xyz(Red)),
            ("rTRC", Curve(2.2)),
            ("gTRC", Curve(2.2)),
            ("bTRC", Curve(2.2)),
        };
        int tableSize = 4 + tags.Count * 12;
        int offset = 128 + tableSize;
        var body = new MemoryStream();
        var table = new MemoryStream();
        Span<byte> b4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b4, (uint)tags.Count);
        table.Write(b4);
        foreach (var (sig, data) in tags)
        {
            while ((offset + body.Length) % 4 != 0) body.WriteByte(0);
            int at = offset + (int)body.Length;
            body.Write(data);
            table.Write(Encoding.ASCII.GetBytes(sig));
            BinaryPrimitives.WriteUInt32BigEndian(b4, (uint)at);
            table.Write(b4);
            BinaryPrimitives.WriteUInt32BigEndian(b4, (uint)data.Length);
            table.Write(b4);
        }
        var header = new byte[128];
        int total = 128 + tableSize + (int)body.Length;
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)total);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 0x02100000);   // version 2.1
        "mntr"u8.CopyTo(header.AsSpan(12));
        "RGB "u8.CopyTo(header.AsSpan(16));
        "XYZ "u8.CopyTo(header.AsSpan(20));
        "acsp"u8.CopyTo(header.AsSpan(36));
        WriteXyz(header.AsSpan(68), D50);
        return [.. header, .. table.ToArray(), .. body.ToArray()];
    }

    private static byte[] Xyz((double X, double Y, double Z) v)
    {
        var d = new byte[20];
        "XYZ "u8.CopyTo(d);
        WriteXyz(d.AsSpan(8), v);
        return d;
    }

    private static void WriteXyz(Span<byte> d, (double X, double Y, double Z) v)
    {
        BinaryPrimitives.WriteInt32BigEndian(d, (int)Math.Round(v.X * 65536));
        BinaryPrimitives.WriteInt32BigEndian(d[4..], (int)Math.Round(v.Y * 65536));
        BinaryPrimitives.WriteInt32BigEndian(d[8..], (int)Math.Round(v.Z * 65536));
    }

    private static byte[] Curve(double gamma)
    {
        var d = new byte[14];
        "curv"u8.CopyTo(d);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(12), (ushort)Math.Round(gamma * 256));
        return d;
    }

    private static byte[] Text(string s) => [.. "text"u8, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(s), 0];

    private static byte[] Desc(string s)
    {
        var ascii = Encoding.ASCII.GetBytes(s + "\0");
        var d = new MemoryStream();
        d.Write("desc"u8);
        d.Write(new byte[4]);
        Span<byte> b4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b4, (uint)ascii.Length);
        d.Write(b4);
        d.Write(ascii);
        d.Write(new byte[4 + 4 + 2 + 1 + 67]);   // empty Unicode and ScriptCode descriptions
        return d.ToArray();
    }

    public static byte[] EmbedInPng(byte[] png, byte[] profile)
    {
        var chunks = PngFile.Parse(png)!;
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(profile);
        chunks.RemoveAll(c => c.Type is "sRGB" or "gAMA" or "cHRM" or "iCCP");
        chunks.Insert(1, new PngChunk("iCCP", [.. "Test\0"u8, 0, .. z.ToArray()]));
        return PngFile.Build(chunks);
    }

    public static byte[] EmbedInJpeg(byte[] jpeg, byte[] profile)
    {
        var (segments, scan) = JpegFile.Parse(jpeg)!.Value;
        segments.RemoveAll(s => s.IsIcc);
        int at = segments.FindLastIndex(s => s.Marker == JpegSegment.App0) + 1;
        segments.Insert(at, new JpegSegment(JpegSegment.App2, [.. "ICC_PROFILE\0"u8, 1, 1, .. profile]));
        return JpegFile.Build(segments, scan)!;
    }
}
