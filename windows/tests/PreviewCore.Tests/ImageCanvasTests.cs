using PreviewCore;
using static PreviewCore.Tests.TestImages;

namespace PreviewCore.Tests;

/// <summary>Port of ImageCanvasTests (ImageCanvasTests.swift).</summary>
public class ImageCanvasTests
{
    private static SelectionMask RectMask(RectD r, int w = 20, int h = 20) => SelectionMask.FromRect(r, w, h, elliptical: false);

    [Fact]
    public void MaskShiftMovesBoundsAndClips()
    {
        var m = RectMask(new RectD(2, 3, 4, 5));
        Assert.Equal(new RectD(5, 2, 4, 5), m.Shifted(3, -1).Bounds);
        Assert.Equal(0, m.Shifted(100, 0).Count);
        Assert.Equal(m, m.Shifted(0, 0));
    }

    [Fact]
    public void OutlineFollowsMaskEdgeNotBoundingBox()
    {
        // L-shaped region: the outline must include the inner corner, which a bounding box would not.
        var m = RectMask(new RectD(2, 2, 6, 2));
        var top = RectMask(new RectD(2, 4, 2, 4));
        for (int i = 0; i < m.Bits.Length; i++) if (top.Bits[i] != 0) m.Bits[i] = 255;
        var path = m.OutlinePath();
        Assert.Equal(new RectD(2, 2, 6, 6), path.Bounds);
        Assert.True(path.Bounds.Contains(new PointD(4, 4)));
        bool corner = path.Commands.Any(c => c.Point == new PointD(4, 4));
        Assert.True(corner, "inner corner (4,4) lies on the outline");
    }

    [Fact]
    public void PastedImageShapeRendersIntoFlattenedImage()
    {
        // The Swift test encodes the picture as PNG with ImageIO. The WIC codec arrives in M2 (where this test is
        // repeated with real PNG data); here a raw in-memory codec stands in for it.
        var baseImage = Make(20, 20, new RGBAColor(1, 1, 1));
        var pic = Make(4, 4, new RGBAColor(0, 0, 1));
        var codec = new RawTestCodec();
        var shape = new MarkupShape(MarkupKind.Rectangle, new RectD(5, 5, 8, 8))
        {
            ImageData = RawTestCodec.EncodeRaw(pic),
            LineWidth = 0,
        };
        var output = MarkupRenderer.Flatten([shape], baseImage, codec);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(output, 8, 8));
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, Pixel(output, 1, 1));
    }

    [Fact]
    public void ClearWithMovedMaskOnlyAffectsNewArea()
    {
        var img = Make(20, 20, new RGBAColor(1, 0, 0));
        var sel = new ImageSelection.Mask(RectMask(new RectD(0, 0, 5, 5)).Shifted(10, 10));
        var cleared = ImageOps.Clear(img, sel, inverted: false)!;
        Assert.Equal(0, Pixel(cleared, 12, 12)[3]);
        Assert.Equal(255, Pixel(cleared, 2, 2)[3]);
    }
}
