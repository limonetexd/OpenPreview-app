namespace OpenPreview.Editing.Tests;

public class TitleBarFitTests
{
    // Natural sizes of a PDF window's title bar: title 130, subtitle 59, two tool groups of 100, a search box of 176.
    private static readonly double[] Tools = [100, 100];

    [Fact]
    public void KeepsEverythingWhenItFits()
    {
        var plan = TitleBarFit.Compute(700, 130, 59, Tools, 176);

        Assert.Equal(new TitleBarFit.Plan(176, double.PositiveInfinity, true, 0), plan);
    }

    [Fact]
    public void ShrinksTheSearchBoxFirst()
    {
        // 130 + 9 + 59 + 200 + 176 = 574 needed, 540 available.
        var plan = TitleBarFit.Compute(540, 130, 59, Tools, 176);

        Assert.Equal(new TitleBarFit.Plan(142, double.PositiveInfinity, true, 0), plan);
    }

    [Fact]
    public void ThenTrimsTheTitleAndDropsTheSubtitle()
    {
        var plan = TitleBarFit.Compute(400, 130, 59, Tools, 176);

        // Search at its minimum, the subtitle gone, and the room it freed goes back to the title.
        Assert.Equal(new TitleBarFit.Plan(TitleBarFit.MinSearch, 104, false, 0), plan);
        Assert.Equal(400, plan.TitleMax + 200 + plan.Search);
    }

    [Fact]
    public void ALongFileNameIsTrimmedBeforeAnythingElseGoes()
    {
        var plan = TitleBarFit.Compute(600, 330, 59, Tools, 176);

        Assert.Equal(TitleBarFit.MinSearch, plan.Search);
        Assert.True(plan.ShowSubtitle);
        Assert.Equal(0, plan.HiddenTools);
        Assert.Equal(600, plan.TitleMax + TitleBarFit.SubtitleGap + 59 + 200 + plan.Search);
    }

    [Fact]
    public void HidesToolsInOrderWhenVeryNarrow()
    {
        var plan = TitleBarFit.Compute(250, 130, 59, Tools, 176);

        Assert.Equal(new TitleBarFit.Plan(TitleBarFit.MinSearch, 54, false, 1), plan);
    }

    [Fact]
    public void ImageWindowsHaveNoSearchBox()
    {
        var plan = TitleBarFit.Compute(300, 130, 59, Tools, 0);

        Assert.Equal(new TitleBarFit.Plan(0, 100, false, 0), plan);
    }

    [Fact]
    public void AnEmptySubtitleTakesNoRoom()
    {
        var plan = TitleBarFit.Compute(506, 130, 0, Tools, 176);

        Assert.Equal(new TitleBarFit.Plan(176, double.PositiveInfinity, false, 0), plan);
    }

    [Fact]
    public void GivesTheMinimumWhenNothingFits()
    {
        var plan = TitleBarFit.Compute(10, 130, 59, Tools, 176);

        Assert.Equal(new TitleBarFit.Plan(TitleBarFit.MinSearch, TitleBarFit.TinyTitle, false, 2), plan);
    }

    [Fact]
    public void ShortTitlesAreNeverTrimmed()
    {
        var plan = TitleBarFit.Compute(380, 30, 59, Tools, 176);

        // Too short to trim, so the subtitle is what gives way.
        Assert.Equal(double.PositiveInfinity, plan.TitleMax);
        Assert.False(plan.ShowSubtitle);
    }
}
