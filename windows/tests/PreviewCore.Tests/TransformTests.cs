using PreviewCore;

namespace PreviewCore.Tests;

/// <summary>Core Graphics semantics of the geometry value types (not ports of Swift tests).</summary>
public class TransformTests
{
    [Fact]
    public void ConcatenatingAppliesSelfFirst()
    {
        var t = AffineTransform.Translation(10, 0).Concatenating(AffineTransform.Scale(2, 2));
        Assert.Equal(new PointD(22, 2), t.Apply(new PointD(1, 1)));
    }

    [Fact]
    public void TranslatedAndScaledPrependLikeCoreGraphics()
    {
        // CGAffineTransformScale(CGAffineTransformTranslate(identity, 5, 0), 2, 2) maps (1, 0) to (7, 0).
        var t = AffineTransform.Identity.TranslatedBy(5, 0).ScaledBy(2, 2);
        Assert.Equal(new PointD(7, 0), t.Apply(new PointD(1, 0)));
    }

    [Fact]
    public void InvertedRoundTrips()
    {
        var t = new AffineTransform(0, -1, 1, 0, 3, 7).Concatenating(AffineTransform.Scale(2, 0.5));
        var p = new PointD(4.25, -1.5);
        var back = t.Inverted().Apply(t.Apply(p));
        Assert.Equal(p.X, back.X, 12);
        Assert.Equal(p.Y, back.Y, 12);
    }

    [Fact]
    public void RectSemantics()
    {
        var r = new RectD(0, 0, 4, 2);
        Assert.Equal(new RectD(0, 0, 2, 4), r.Applying(ImageOps.RotationTransform(new SizeD(4, 2), clockwise: true)));
        Assert.Equal(new RectD(1, 2, 3, 3), new RectD(1.2, 2.9, 2.5, 1.2).Integral());
        Assert.True(new RectD(0, 0, 1, 1).Intersection(new RectD(5, 5, 1, 1)).IsNull);
        Assert.False(new RectD(0, 0, 1, 1).Intersects(new RectD(1, 0, 1, 1)));
        Assert.Equal(new RectD(0, 0, 2, 2), RectD.Null.Union(new RectD(0, 0, 2, 2)));
        Assert.True(r.Contains(new PointD(0, 0)));
        Assert.False(r.Contains(new PointD(4, 1)));
        Assert.Equal(new RectD(-1, -1, 6, 4), r.Inset(-1, -1));
        Assert.True(new RectD(0, 0, 1, 1).Inset(1, 1).IsNull);
        Assert.Equal(new RectD(1, 1, 2, 3), RectD.FromCorners(new PointD(3, 4), new PointD(1, 1)));
    }

    [Fact]
    public void LengthScaleOfUniformScale()
    {
        Assert.Equal(3, AffineTransform.Scale(3, 3).Concatenating(ImageOps.RotationTransform(new SizeD(1, 1), true)).LengthScale, 12);
    }
}
