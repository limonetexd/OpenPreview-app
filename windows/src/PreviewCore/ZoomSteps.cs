namespace PreviewCore;

/// <summary>
/// Zoom In/Out steps observed in Preview (table at 0x100242140, used by sub_100075b87;
/// reference/current/behavior-spec.md "Zoom"). Port of ZoomSteps.swift.
/// </summary>
public static class ZoomSteps
{
    public static readonly IReadOnlyList<double> Levels =
        [0.05, 0.1, 0.15, 0.2, 0.3, 0.4, 0.5, 0.75, 1, 1.5, 2, 3, 4, 6, 8, 10, 15, 20];

    public static double Minimum => Levels[0];
    public static double Maximum => Levels[^1];

    /// <summary>Preview rounds to 3 decimals and treats 0.995...1.005 as exactly 100% before stepping.</summary>
    internal static double Normalized(double z)
    {
        // Swift's rounded() rounds half away from zero; .NET's default would round half to even.
        double r = Math.Round(z * 1000, MidpointRounding.AwayFromZero) / 1000;
        return r > 0.995 && r < 1.005 ? 1 : r;
    }

    public static double ZoomIn(double z)
    {
        double n = Normalized(z);
        foreach (var level in Levels) if (level > n) return level;
        return n;
    }

    public static double ZoomOut(double z)
    {
        double n = Normalized(z);
        for (int i = Levels.Count - 1; i >= 0; i--) if (Levels[i] < n) return Levels[i];
        return n;
    }
}
