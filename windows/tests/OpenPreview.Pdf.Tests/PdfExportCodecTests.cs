using PreviewCore;

namespace OpenPreview.Pdf.Tests;

public class PdfExportCodecTests
{
    private sealed class FakeCodec : IImageCodec
    {
        public DecodedImage Decode(byte[] data) => throw new NotSupportedException();
        public byte[] Encode(IReadOnlyList<DecodedFrame> frames, string typeIdentifier, double? quality = null, ImageProperties? container = null) => [1];
        public byte[] CopyLosslessly(byte[] data, bool removingGps, int? orientation = null) => data;
        public IReadOnlyList<ExportFormat> ExportFormats =>
        [
            new("public.heic", "HEIC", true, true, false), new("public.jpeg", "JPEG", true, false, false),
            new("public.png", "PNG", false, true, false),
        ];
        public bool CanWrite(string typeIdentifier) => typeIdentifier == "public.png";
        public int FileOrientation(byte[] data) => 6;
    }

    private readonly PdfExportCodec codec = new(new FakeCodec());

    [Fact]
    public void ListsPdfInPreviewOrder()
    {
        Assert.Equal(["public.heic", "public.jpeg", "com.adobe.pdf", "public.png"], codec.ExportFormats.Select(f => f.Identifier));
        Assert.True(codec.CanWrite(PdfExportCodec.PdfType));
        Assert.True(codec.CanWrite("public.png"));
        Assert.Equal(6, codec.FileOrientation([]));
        Assert.Equal([1], codec.Encode([], "public.png"));
    }

    [Fact]
    public void WritesOnePagePerFrameAtItsResolution()
    {
        var first = new DecodedFrame(RGBABuffer.Filled(300, 150, RGBAColor.Red), ImageCodec.SettingDpi(150, new ImageProperties()));
        var second = new DecodedFrame(RGBABuffer.Filled(40, 20, RGBAColor.Clear), new ImageProperties());
        using var doc = PdfDocument.Load(codec.Encode([first, second], PdfExportCodec.PdfType));
        Assert.Equal(2, doc.PageCount);
        Assert.Equal(new SizeD(144, 72), doc.GetPageInfo(0).MediaBox.Size);
        Assert.Equal(new SizeD(40, 20), doc.GetPageInfo(1).MediaBox.Size);
        Assert.Equal((255, 255, 255), TestPdf.Pixel(doc.Render(1), 10, 10)); // transparency shows the white page
        Assert.Throws<PreviewException>(() => codec.Encode([], PdfExportCodec.PdfType));
    }
}
