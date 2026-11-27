using System.Globalization;
using OpenPreview.Imaging;
using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

/// <summary>
/// Tools › Adjust Size (AdjustSizeSheet in Panels.swift, Preview's PVImageSizer): fit-into presets, units, resolution,
/// "Scale proportionally", "Resample image", the resulting-size line and the alternate size button.
/// </summary>
public class AdjustSizeTests
{
    private static AdjustSizeModel Model(double w, double h, double dpi, long? fileSize = null) =>
        new(new SizeD(w, h), dpi, fileSize) { Culture = CultureInfo.InvariantCulture };

    [Fact]
    public void PresetsAndUnitsFollowPreview()
    {
        Assert.Equal(["320 × 240", "640 × 480", "800 × 600", "1024 × 768", "1280 × 1024", "1280 × 720", "1920 × 1080"],
            AdjustSizeModel.Presets.Select(p => $"{p.Width} × {p.Height}"));
        Assert.Equal(["pixels", "percent", "inches", "cm", "mm", "points"], AdjustSizeModel.UnitNames);
        Assert.Equal(["pixels/inch", "pixels/cm"], AdjustSizeModel.ResolutionUnitNames);
        var m = Model(1200, 800, 72);
        Assert.Equal(-1, m.Preset);
        Assert.True(m.ScaleProportionally);
        Assert.True(m.Resample);
    }

    [Fact]
    public void PresetFitsInsideTheBoxWhenProportional()
    {
        var m = Model(1200, 800, 72);
        m.ChoosePreset(1);
        Assert.Equal(1, m.Preset);
        Assert.Equal(640, m.WidthPixels, 6);
        Assert.Equal(426.6667, m.HeightPixels, 3);
        Assert.Equal(new SizeD(640, 427), m.ResultPixels);
    }

    [Fact]
    public void PresetIsExactWhenNotProportionalAndTurnsResampleOn()
    {
        var m = Model(1200, 800, 72);
        m.Resample = false;
        m.ScaleProportionally = false;
        m.ChoosePreset(0);
        Assert.True(m.Resample);
        Assert.Equal(new SizeD(320, 240), m.ResultPixels);
    }

    [Fact]
    public void PrintUnitsUseTheResolution()
    {
        var m = Model(1000, 500, 200);
        Assert.Equal(("1000", "500"), (m.WidthText, m.HeightText));
        m.Unit = SizeUnit.Percent;
        Assert.Equal(("100", "100"), (m.WidthText, m.HeightText));
        m.Unit = SizeUnit.Inches;
        Assert.Equal(("5", "2.50"), (m.WidthText, m.HeightText));
        m.Unit = SizeUnit.Centimeters;
        Assert.Equal(("12.70", "6.35"), (m.WidthText, m.HeightText));
        m.Unit = SizeUnit.Millimeters;
        Assert.Equal(("127", "63.50"), (m.WidthText, m.HeightText));
        m.Unit = SizeUnit.Points;
        Assert.Equal(("360", "180"), (m.WidthText, m.HeightText));
        Assert.Equal("200", m.ResolutionText);
        m.ResolutionUnit = ResolutionUnit.PixelsPerCentimeter;
        Assert.Equal("78.74", m.ResolutionText);
    }

    [Fact]
    public void EditingOneSideScalesTheOtherWhenProportional()
    {
        var m = Model(1000, 500, 72);
        m.SetWidth(600);
        Assert.Equal(new SizeD(600, 300), m.ResultPixels);
        m.Unit = SizeUnit.Percent;
        m.SetHeight(25);
        Assert.Equal(new SizeD(250, 125), m.ResultPixels);
        m.ScaleProportionally = false;
        m.Unit = SizeUnit.Pixels;
        m.SetWidth(400);
        Assert.Equal(new SizeD(400, 125), m.ResultPixels);
        Assert.Equal(-1, m.Preset);
    }

    [Fact]
    public void WithoutResamplingPrintSizeEditsChangeOnlyTheResolution()
    {
        var m = Model(1000, 500, 72);
        m.Resample = false;
        Assert.Equal(SizeUnit.Inches, m.Unit);                 // pixels and percent are disabled
        Assert.False(m.IsUnitEnabled(SizeUnit.Pixels));
        Assert.False(m.IsUnitEnabled(SizeUnit.Percent));
        Assert.True(m.IsUnitEnabled(SizeUnit.Centimeters));
        m.Unit = SizeUnit.Pixels;
        Assert.Equal(SizeUnit.Inches, m.Unit);
        m.SetWidth(10);
        Assert.Equal(100, m.Dpi, 6);
        Assert.Equal(new SizeD(1000, 500), m.ResultPixels);
        Assert.Equal(("10", "5"), (m.WidthText, m.HeightText));
        Assert.Equal("Resolution Change", m.UndoName);
    }

    [Fact]
    public void ResolutionChangeKeepsThePrintSizeWhenResampling()
    {
        var m = Model(1000, 500, 100);
        m.SetResolution(200);
        Assert.Equal(new SizeD(2000, 1000), m.ResultPixels);
        Assert.Equal(200, m.Dpi, 6);
        m.ResolutionUnit = ResolutionUnit.PixelsPerCentimeter;
        m.SetResolution(100);
        Assert.Equal(254, m.Dpi, 6);
        Assert.Equal("Size Change", m.UndoName);
        m.Resample = false;
        Assert.Equal(new SizeD(1000, 500), m.ResultPixels);   // switching resample off restores the pixel count
    }

    [Fact]
    public void ResultingSizeScalesTheFileSize()
    {
        var m = Model(1000, 500, 72, fileSize: 100_000);
        Assert.Equal("97.6 KB (was 97.6 KB)", m.ResultText);
        m.SetWidth(500);
        Assert.Equal("24.4 KB (was 97.6 KB)", m.ResultText);
        // Without a file, the uncompressed RGBA size stands in (as the macOS port).
        Assert.Equal("1.90 MB (was 1.90 MB)", Model(1000, 500, 72).ResultText);
    }

    [Fact]
    public void AlternateSizeUsesAnotherUnitAndCycles()
    {
        var m = Model(1000, 500, 72);
        Assert.Equal(SizeUnit.Percent, m.AlternateUnit);
        Assert.Equal("100 × 100 percent", m.AlternateText);
        m.CycleAlternate();
        Assert.Equal("13.89 × 6.94 inches", m.AlternateText);
        m.Unit = SizeUnit.Inches;                              // never the unit of the fields
        Assert.Equal(SizeUnit.Centimeters, m.AlternateUnit);
        for (int i = 0; i < 12; i++)
        {
            m.CycleAlternate();
            Assert.NotEqual(m.Unit, m.AlternateUnit);
        }
    }

    [Fact]
    public void ApplyResizesTheFrameWithOneUndoStep()
    {
        var doc = ImageDocument.FromImage(TestImages.Make(100, 50, RGBAColor.White), WicImageCodec.Shared);
        var m = new AdjustSizeModel(doc.CurrentFrame!.PixelSize, doc.CurrentFrame.Dpi, null);
        m.SetWidth(50);
        Assert.True(m.Apply(doc));
        Assert.Equal(new SizeD(50, 25), doc.CurrentFrame!.PixelSize);
        Assert.Equal("Size Change", doc.UndoManager.UndoActionName);
        doc.Undo();
        Assert.Equal(new SizeD(100, 50), doc.CurrentFrame!.PixelSize);

        var r = new AdjustSizeModel(doc.CurrentFrame.PixelSize, 72, null) { Resample = false };
        r.SetResolution(144);
        Assert.True(r.Apply(doc));
        Assert.Equal(144, doc.CurrentFrame!.Dpi, 6);
        Assert.Equal(new SizeD(100, 50), doc.CurrentFrame.PixelSize);
        Assert.Equal("Resolution Change", doc.UndoManager.UndoActionName);
    }

    [Theory]
    [InlineData(532, "532 bytes")]
    [InlineData(1340, "1.30 KB")]
    [InlineData(23506, "22.9 KB")]
    [InlineData(33734, "32.9 KB")]
    [InlineData(2400016, "2.28 MB")]
    [InlineData(2400000000, "2.23 GB")]
    public void ByteSizesFollowExplorer(long bytes, string text)
    {
        // StrFormatByteSize: 1024-based units, three significant digits, truncated.
        Assert.Equal(text, ByteSize.Format(bytes, CultureInfo.InvariantCulture));
    }
}
