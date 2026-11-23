using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>
/// Codec-free parts of CodecAndPDFTests (PreviewCoreTests.swift) and LosslessSaveTests.swift.
/// The encode/decode/lossless-copy assertions of those Swift tests are ported in M2 with the WIC codec,
/// the PDF ones in M5 with MuPDF.
/// </summary>
public class MarkupAndOrientationTests
{
    [Fact]
    public void MarkupFlattenDrawsPixels()
    {
        var f = new ImageFrame(Make(40, 40, RGBAColor.White));
        f.Markup.Add(new MarkupShape(MarkupKind.Rectangle, new RectD(5, 5, 30, 30)) { FillColor = RGBAColor.Black });
        Assert.True(Pixel(f.Rendered(), 20, 20)[0] < 10);
    }

    [Fact]
    public void OrientationDetectionAndComposition()
    {
        var img = Make(40, 20, RGBAColor.White, (new RectD(0, 15, 5, 5), RGBAColor.Red));
        var (cw, _) = ImageOps.Rotate(img, clockwise: true);
        Assert.Equal(6, ImageCodec.Orientation(img, cw));
        Assert.Equal(1, ImageCodec.Orientation(img, img));
        Assert.Null(ImageCodec.Orientation(img, Make(20, 40, RGBAColor.Black)));
        Assert.Equal(6, ImageCodec.ComposeOrientation(1, 6));
        Assert.Equal(3, ImageCodec.ComposeOrientation(6, 6));   // two quarter turns = 180
        Assert.Equal(1, ImageCodec.ComposeOrientation(6, 8));   // cw then ccw = upright
    }
}
