using PreviewCore;

namespace OpenPreview.Editing.Tests;

/// <summary>Signature (Panels.swift) and the preferences store (Tools.swift Prefs).</summary>
public class SignatureAndSettingsTests
{
    [Fact]
    public void SignatureAspectAndFitting()
    {
        var s = new Signature([[new PointD(0, 0.1), new PointD(0.5, 0.4)], [new PointD(1, 0.2)]]);
        Assert.Equal(0.3, s.Aspect, 12);
        var fitted = s.StrokesFitting(100, new PointD(50, 50));
        // Height 30 centred on 50; y measured from the lowest point (0.1).
        Assert.Equal(new PointD(0, 35), fitted[0][0]);
        Assert.Equal(new PointD(50, 65), fitted[0][1], new PointComparer());
        Assert.Equal(new PointD(100, 45), fitted[1][0], new PointComparer());
    }

    [Fact]
    public void FlatSignatureAspectHasAFloor()
    {
        var s = new Signature([[new PointD(0, 0), new PointD(1, 0)]]);
        Assert.Equal(0.05, s.Aspect);
    }

    [Fact]
    public void PadStrokesAreNormalisedToUnitWidth()
    {
        var s = Signature.FromPad([[new PointD(10, 20), new PointD(110, 70)], [new PointD(60, 40)]]);
        Assert.NotNull(s);
        Assert.Equal(new PointD(0, 0), s!.Strokes[0][0]);
        Assert.Equal(new PointD(1, 0.5), s.Strokes[0][1]);
        Assert.Equal(new PointD(0.5, 0.2), s.Strokes[1][0], new PointComparer());
        Assert.Null(Signature.FromPad([[new PointD(1, 1), new PointD(2, 2)]]));   // needs more than two points
    }

    [Fact]
    public void SignatureStorePersists()
    {
        var settings = new MemorySettingsStore();
        var store = new SignatureStore(settings);
        Assert.Equal(0, store.Add(new Signature([[new PointD(0, 0), new PointD(1, 0.3)]])));
        Assert.Equal(1, store.Add(new Signature([[new PointD(0, 0), new PointD(1, 0.5)]])));
        store.Remove(0);
        var reloaded = new SignatureStore(settings);
        Assert.Single(reloaded.Signatures);
        Assert.Equal(0.5, reloaded.Signatures[0].Aspect, 12);
    }

    [Fact]
    public void JsonSettingsRoundTripAndDefaults()
    {
        var dir = Directory.CreateTempSubdirectory("op-settings-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var a = new JsonSettingsStore(path);
            var prefs = new Prefs(a);
            Assert.True(prefs.ShowImageBackground);          // Preview default
            Assert.False(prefs.RespectDpiForScale);
            Assert.False(prefs.OpenEachFileInOwnWindow);
            Assert.Null(prefs.BackgroundColor);
            prefs.ShowImageBackground = false;
            prefs.RespectDpiForScale = true;
            prefs.OpenEachFileInOwnWindow = true;
            prefs.BackgroundColor = new RGBAColor(0.2, 0.4, 0.6, 1);
            var b = new Prefs(new JsonSettingsStore(path));
            Assert.False(b.ShowImageBackground);
            Assert.True(b.RespectDpiForScale);
            Assert.True(b.OpenEachFileInOwnWindow);
            Assert.Equal(new RGBAColor(0.2, 0.4, 0.6, 1), b.BackgroundColor);
            var json = File.ReadAllText(path);
            Assert.Contains("PVShowImageBackground", json);
            Assert.Contains("PVImageRespectDPIForScaleMode", json);
            Assert.Contains("PVImageOpensNewWindowPerDocument", json);
            b.BackgroundColor = null;                         // Settings › General › Reset
            Assert.Null(new Prefs(new JsonSettingsStore(path)).BackgroundColor);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void CorruptSettingsFileFallsBackToDefaults()
    {
        var dir = Directory.CreateTempSubdirectory("op-settings-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, "{ not json");
            Assert.True(new Prefs(new JsonSettingsStore(path)).ShowImageBackground);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private sealed class PointComparer : IEqualityComparer<PointD>
    {
        public bool Equals(PointD a, PointD b) => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;
        public int GetHashCode(PointD p) => 0;
    }
}
