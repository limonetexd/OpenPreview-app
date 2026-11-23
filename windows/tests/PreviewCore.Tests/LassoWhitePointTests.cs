using PreviewCore;

namespace PreviewCore.Tests;

/// <summary>Port of LassoWhitePointTests (ImageCanvasTests.swift).</summary>
public class LassoWhitePointTests
{
    [Fact]
    public void LassoRasterisesClosedPolygon()
    {
        var m = Lasso.Mask([new PointD(2, 2), new PointD(12, 2), new PointD(12, 12), new PointD(2, 12)], 20, 20);
        Assert.Equal(new RectD(2, 2, 10, 10), m.Bounds);
        Assert.Equal(100, m.Count);
        Assert.True(Lasso.Mask([new PointD(1, 1), new PointD(5, 5)], 10, 10).IsEmpty);
    }

    [Fact]
    public void SmartLassoExtractsObjectAlongStroke()
    {
        // 60x60 image: red square 20...40 on blue. Stroke is a loop drawn along the square's edge, off by up to 2 px.
        int w = 60, h = 60;
        var px = new byte[w * h * 4];
        Array.Fill(px, (byte)255);
        for (int row = 0; row < h; row++)
        {
            for (int x = 0; x < w; x++)
            {
                int y = h - 1 - row;
                bool inside = x >= 20 && x < 40 && y >= 20 && y < 40;
                int o = (row * w + x) * 4;
                (px[o], px[o + 1], px[o + 2]) = inside ? ((byte)230, (byte)20, (byte)20) : ((byte)20, (byte)20, (byte)230);
            }
        }
        var buf = new RGBABuffer(w, h, px);
        PointD[] loop = [new(19, 19), new(41, 19), new(41, 41), new(19, 41)];
        var m = SmartLasso.Mask(buf, loop, penSize: 8);
        Assert.Equal(new RectD(20, 20, 20, 20), m.Bounds);
        Assert.Equal(400, m.Count);
    }

    [Fact]
    public void WhitePointSolveNeutralisesSample()
    {
        foreach (var (t0, n0) in new[] { (4200.0, 30.0), (6000.0, -60.0), (5000.0, 0.0) })
        {
            // A pixel that the (t0, n0) balance maps to grey.
            var m = WhiteBalance.Matrix(t0, n0);
            var inv = WhiteBalance.Inv(m);
            var c = WhiteBalance.Apply(inv, [0.4, 0.4, 0.4]);
            var (t, n) = WhiteBalance.Solve(c[0], c[1], c[2]);
            Assert.InRange(t, t0 - 30, t0 + 30);
            Assert.InRange(n, n0 - 8, n0 + 8);
        }
        var (t1, n1) = WhiteBalance.Solve(0.5, 0.5, 0.5);
        Assert.InRange(t1, 5000 - 30, 5000 + 30);
        Assert.InRange(n1, -8, 8);
    }
}
