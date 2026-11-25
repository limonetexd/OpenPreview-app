using System.Text.Json;
using System.Text.Json.Nodes;
using PreviewCore;

namespace OpenPreview.Editing;

/// <summary>A drawn signature (Signature in Panels.swift): strokes normalised to a 1-unit-wide box, origin bottom-left.</summary>
public sealed record Signature(IReadOnlyList<IReadOnlyList<PointD>> Strokes)
{
    public double Aspect
    {
        get
        {
            var ys = Strokes.SelectMany(s => s).Select(p => p.Y).ToList();
            double max = ys.Count > 0 ? ys.Max() : 0.3, min = ys.Count > 0 ? ys.Min() : 0;
            return Math.Max(0.05, max - min);
        }
    }

    /// <summary>Strokes scaled to <paramref name="width"/> and centred on <paramref name="c"/> (image coordinates).</summary>
    public IReadOnlyList<IReadOnlyList<PointD>> StrokesFitting(double width, PointD c)
    {
        double h = Aspect * width;
        var all = Strokes.SelectMany(s => s).ToList();
        double minY = all.Count > 0 ? all.Min(p => p.Y) : 0;
        return Strokes.Select(s => (IReadOnlyList<PointD>)s
            .Select(p => new PointD(c.X - width / 2 + p.X * width, c.Y - h / 2 + (p.Y - minY) * width)).ToArray()).ToArray();
    }

    /// <summary>
    /// Signature from pad strokes (y-up pad coordinates), or null with fewer than three points (SignaturePad.signature).
    /// </summary>
    public static Signature? FromPad(IReadOnlyList<IReadOnlyList<PointD>> strokes)
    {
        var pts = strokes.SelectMany(s => s).ToList();
        if (pts.Count <= 2) return null;
        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y);
        double w = Math.Max(maxX - minX, 1);
        return new Signature(strokes.Select(s => (IReadOnlyList<PointD>)s
            .Select(p => new PointD((p.X - minX) / w, (p.Y - minY) / w)).ToArray()).ToArray());
    }
}

/// <summary>Saved signatures (SignatureStore in Panels.swift), persisted under the OPSignatures key.</summary>
public sealed class SignatureStore
{
    private readonly ISettingsStore _settings;
    private readonly List<Signature> _signatures = [];

    public SignatureStore(ISettingsStore settings)
    {
        _settings = settings;
        try
        {
            if (settings.Get(Prefs.Signatures) is JsonArray arr)
                foreach (var item in arr)
                {
                    var strokes = item?.AsArray().Select(s => (IReadOnlyList<PointD>)s!.AsArray()
                        .Select(p => new PointD(p![0]!.GetValue<double>(), p[1]!.GetValue<double>())).ToArray()).ToArray();
                    if (strokes is not null) _signatures.Add(new Signature(strokes));
                }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or NullReferenceException)
        {
            _signatures.Clear();
        }
    }

    public IReadOnlyList<Signature> Signatures => _signatures;

    public event EventHandler? Changed;

    public int Add(Signature s)
    {
        _signatures.Add(s);
        Save();
        return _signatures.Count - 1;
    }

    public void Remove(int index)
    {
        if (index < 0 || index >= _signatures.Count) return;
        _signatures.RemoveAt(index);
        Save();
    }

    private void Save()
    {
        var arr = new JsonArray();
        foreach (var s in _signatures)
        {
            var strokes = new JsonArray();
            foreach (var stroke in s.Strokes)
            {
                var pts = new JsonArray();
                foreach (var p in stroke) pts.Add(new JsonArray(p.X, p.Y));
                strokes.Add(pts);
            }
            arr.Add(strokes);
        }
        _settings.Set(Prefs.Signatures, arr);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
