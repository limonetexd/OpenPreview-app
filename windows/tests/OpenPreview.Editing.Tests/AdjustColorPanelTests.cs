using OpenPreview.Imaging;
using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>
/// Tools › Adjust Color (AdjustColorController in AdjustColor.swift, Preview's PVAdjustColor): slider rows and their
/// transformers, levels knobs (exponent 2.2), one undo step per drag, Auto Levels, Reset All, the white point dropper and
/// the histogram.
/// </summary>
public class AdjustColorPanelTests
{
    private static ImageDocument Doc(RGBABuffer img) => ImageDocument.FromImage(img, WicImageCodec.Shared);

    private static AdjustColorRow Row(string label) => AdjustColorModel.Rows.Single(r => r.Label == label);

    [Fact]
    public void RowsFollowThePanel()
    {
        Assert.Equal(["Exposure:", "Contrast:", "Highlights:", "Shadows:", "Saturation:", "Temperature:", "Tint:", "Sepia:", "Sharpness:"],
            AdjustColorModel.Rows.Select(r => r.Label));
        Assert.Equal(["Exposure Change", "Contrast Change", "Highlights Change", "Shadows Change", "Saturation Change",
            "Temperature Change", "Tint Change", "Sepia Change", "Sharpness Change"], AdjustColorModel.Rows.Select(r => r.UndoName));
        Assert.Equal([(-2.0, 2.0), (-1, 1), (-1, -0.3), (0, 1), (0, 2), (3500, 6500), (-150, 150), (0, 1), (-1, 1)],
            AdjustColorModel.Rows.Select(r => (r.Minimum, r.Maximum)));
        // Neutral adjustments put every slider at its neutral position.
        Assert.Equal([0.0, 0, -1, 0, 1, 5000, 0, 0, 0], AdjustColorModel.Rows.Select(r => r.Get(ColorAdjustments.Neutral)));
    }

    [Fact]
    public void SlidersMapThroughTheirTransformers()
    {
        Assert.Equal(0.5, Row("Highlights:").Set(ColorAdjustments.Neutral, -0.5).Highlights, 9);   // negated amount
        Assert.Equal(4, Row("Contrast:").Set(ColorAdjustments.Neutral, 1).Contrast, 9);
        Assert.Equal(0.3, Row("Contrast:").Set(ColorAdjustments.Neutral, -1).Contrast, 9);
        foreach (var row in AdjustColorModel.Rows)
        {
            double mid = row.Minimum + (row.Maximum - row.Minimum) * 0.37;
            Assert.Equal(mid, row.Get(row.Set(ColorAdjustments.Neutral, mid)), 6);
        }
    }

    [Fact]
    public void LevelsKnobsAreDisplayReferred()
    {
        Assert.Equal(Math.Pow(0.5, 2.2), AdjustColorModel.Threshold(0.5), 12);
        Assert.Equal(0, AdjustColorModel.Threshold(-1));
        Assert.Equal(1, AdjustColorModel.Threshold(2));
        Assert.Equal(0.3, AdjustColorModel.Knob(AdjustColorModel.Threshold(0.3)), 12);
        var a = AdjustColorModel.WithLevels(ColorAdjustments.Neutral, 0.1, 0.5, 0.9);
        Assert.Equal(Math.Pow(0.1, 2.2), a.LevelsLow, 12);
        Assert.Equal(Math.Pow(0.9, 2.2), a.LevelsHigh, 12);
        Assert.Equal(1, a.Gamma, 12);
        var (lo, mid, hi) = AdjustColorModel.Levels(AdjustColorModel.WithLevels(a, 0.2, 0.7, 0.8));
        Assert.Equal((0.2, 0.7, 0.8), (Math.Round(lo, 9), Math.Round(mid, 9), Math.Round(hi, 9)));
    }

    [Fact]
    public void ADragIsOneUndoStepNamedAfterTheSlider()
    {
        var doc = Doc(TestImages.Make(8, 8, new RGBAColor(0.5, 0.5, 0.5)));
        var session = new AdjustmentSession();
        var exposure = Row("Exposure:");
        foreach (var v in new[] { 0.5, 1.0, 1.5 })
            session.Change(doc, a => exposure.Set(a, v), exposure.UndoName, done: false);
        Assert.Equal(1.5, doc.CurrentFrame!.Adjustments.Exposure);
        Assert.False(doc.UndoManager.CanUndo);                 // nothing registered while dragging
        session.Change(doc, a => exposure.Set(a, 1.25), exposure.UndoName, done: true);
        Assert.Equal("Exposure Change", doc.UndoManager.UndoActionName);
        Assert.True(doc.IsEdited);
        doc.Undo();
        Assert.True(doc.CurrentFrame!.Adjustments.IsNeutral);
        Assert.False(doc.UndoManager.CanUndo);
        doc.Redo();
        Assert.Equal(1.25, doc.CurrentFrame!.Adjustments.Exposure);
    }

    [Fact]
    public void ReleasingWithoutAChangeRegistersNothing()
    {
        var doc = Doc(TestImages.Make(4, 4, RGBAColor.White));
        var session = new AdjustmentSession();
        session.Change(doc, a => a, "Sepia Change", done: true);
        Assert.False(doc.UndoManager.CanUndo);
        Assert.False(doc.IsEdited);
    }

    [Fact]
    public void LevelsDragIsNamedLevelsChange()
    {
        var doc = Doc(TestImages.Make(4, 4, RGBAColor.White));
        var session = new AdjustmentSession();
        session.Change(doc, a => AdjustColorModel.WithLevels(a, 0.1, 0.5, 1), AdjustColorModel.LevelsUndoName, done: false);
        session.Change(doc, a => AdjustColorModel.WithLevels(a, 0.2, 0.5, 1), AdjustColorModel.LevelsUndoName, done: true);
        Assert.Equal("Levels Change", doc.UndoManager.UndoActionName);
        Assert.Equal(Math.Pow(0.2, 2.2), doc.CurrentFrame!.Adjustments.LevelsLow, 12);
    }

    [Fact]
    public void ResetAllOnlyWhenSomethingIsAdjusted()
    {
        var doc = Doc(TestImages.Make(4, 4, RGBAColor.White));
        Assert.False(AdjustColorModel.ResetAll(doc));
        Assert.False(doc.UndoManager.CanUndo);
        doc.Edit("Sepia Change", f => { f.Adjustments = f.Adjustments with { Sepia = 0.4 }; return true; });
        Assert.True(AdjustColorModel.ResetAll(doc));
        Assert.Equal("Reset All", doc.UndoManager.UndoActionName);
        Assert.True(doc.CurrentFrame!.Adjustments.IsNeutral);
    }

    [Fact]
    public void AutoLevelsSetsThresholdsFromTheHistogram()
    {
        var img = new RGBABuffer(64, 64);
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            byte v = (byte)(64 + (i / 4) % 129);   // values 64...192
            img.Pixels[i] = img.Pixels[i + 1] = img.Pixels[i + 2] = v;
            img.Pixels[i + 3] = 255;
        }
        var doc = Doc(img);
        var (lo, hi) = ColorAdjustments.AutoLevels(img);
        Assert.True(AdjustColorModel.AutoLevels(doc));
        Assert.Equal("Auto Levels Change", doc.UndoManager.UndoActionName);
        var a = doc.CurrentFrame!.Adjustments;
        Assert.Equal(AdjustColorModel.Threshold(lo), a.LevelsLow, 12);
        Assert.Equal(AdjustColorModel.Threshold(hi), a.LevelsHigh, 12);
        Assert.InRange(lo, 0.24, 0.27);
        Assert.InRange(hi, 0.74, 0.77);
    }

    [Fact]
    public void WhitePointMakesTheClickedColourNeutral()
    {
        var warm = new RGBAColor(200 / 255.0, 180 / 255.0, 150 / 255.0);
        var doc = Doc(TestImages.Make(20, 20, warm, (new RectD(0, 0, 4, 4), RGBAColor.Clear)));
        Assert.True(AdjustColorModel.SetWhitePoint(doc, new PointD(12.5, 12.5)));
        Assert.Equal("White Balance Change", doc.UndoManager.UndoActionName);
        var a = doc.CurrentFrame!.Adjustments;
        Assert.NotEqual(5000, a.Temperature);
        var px = TestImages.Pixel(doc.CurrentFrame.Adjusted(), 12, 12);
        Assert.InRange(Math.Abs(px[0] - px[1]), 0, 6);
        Assert.InRange(Math.Abs(px[1] - px[2]), 0, 6);
        // Only transparent pixels around the point: nothing to sample.
        Assert.False(AdjustColorModel.SetWhitePoint(doc, new PointD(1, 1)));
        Assert.False(AdjustColorModel.SetWhitePoint(doc, new PointD(-30, 5)));
    }

    [Fact]
    public void HistogramCountsVisiblePixelsPerChannel()
    {
        var img = TestImages.Make(3, 1, RGBAColor.Clear, (new RectD(0, 0, 2, 1), new RGBAColor(1, 0, 0)));
        var bins = AdjustColorModel.Histogram(img);
        Assert.Equal(3, bins.Length);
        Assert.All(bins, b => Assert.Equal(256, b.Length));
        Assert.Equal(1, bins[0][255]);   // two red pixels = the peak → sqrt(2/2)
        Assert.Equal(0, bins[0][0]);     // the transparent pixel is not counted
        Assert.Equal(1, bins[1][0]);
        Assert.Equal(1, bins[2][0]);
        Assert.All(bins, b => Assert.Equal(1, b.Count(v => v > 0)));
    }

    [Fact]
    public void HistogramSourceIsASmallAdjustedCopy()
    {
        var doc = Doc(TestImages.Make(1000, 500, new RGBAColor(0.5, 0.5, 0.5)));
        doc.Edit("Exposure Change", f => { f.Adjustments = f.Adjustments with { Exposure = 1 }; return true; });
        var src = AdjustColorModel.HistogramSource(doc.CurrentFrame!);
        Assert.Equal((256, 128), (src.Width, src.Height));
        Assert.True(TestImages.Pixel(src, 10, 10)[0] > 160);   // brighter than the 128 grey
    }
}
