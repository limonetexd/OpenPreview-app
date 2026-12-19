using System.Reflection;

namespace OpenPreview.Editing.Tests;

// Version numbers (asked 2026-12-19: Explorer opened the installed copy instead of the new build and nothing told the two
// apart). The program's own design, not Preview behaviour: the build stamps "number+build.commit[.modified]" into the
// program (windows/build/StampVersion.targets) and AppVersion reads it back for Settings > About.

public class AppVersionTests
{
    [Fact]
    public void ReadsWhatTheBuildStamps()
    {
        var v = AppVersion.Parse("1.1.0+58.16a136b");
        Assert.Equal("1.1.0", v.Number);
        Assert.Equal(58, v.Build);
        Assert.Equal("16a136b", v.Commit);
        Assert.False(v.Modified);
    }

    [Fact]
    public void ReadsTheModifiedMark()
    {
        var v = AppVersion.Parse("1.1.0+58.16a136b.modified");
        Assert.Equal(new AppVersion("1.1.0", 58, "16a136b", true), v);
    }

    [Fact]
    public void ANumberWithoutAStampHasNoBuildOrCommit()
    {
        // A build outside git, and the "1.0.0" every build carried before version numbers.
        Assert.Equal(new AppVersion("1.0.0", 0, null, false), AppVersion.Parse("1.0.0"));
    }

    [Fact]
    public void AFullCommitHashAsTheSdkWritesItIsKeptAndLowercased()
    {
        var v = AppVersion.Parse("1.0.0+0123456789ABCDEF0123456789abcdef01234567");
        Assert.Equal(0, v.Build);
        Assert.Equal("0123456789abcdef0123456789abcdef01234567", v.Commit);
    }

    [Fact]
    public void ACommitMadeOfDigitsIsStillTheCommitAfterTheBuild()
    {
        var v = AppVersion.Parse("1.1.0+7.1234567");
        Assert.Equal(7, v.Build);
        Assert.Equal("1234567", v.Commit);
    }

    [Theory]
    [InlineData("1.1.0+99999999999.16a136b")]   // does not fit an int: no build, but the commit is still read
    [InlineData("1.1.0+x.16a136b")]             // a word that is not hex is ignored
    public void NonsenseInTheStampIsIgnoredNotFatal(string text)
    {
        var v = AppVersion.Parse(text);
        Assert.Equal("1.1.0", v.Number);
        Assert.Equal(0, v.Build);
        Assert.Equal("16a136b", v.Commit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+58.16a136b")]
    public void NothingUsableIsUnknown(string? text) => Assert.Equal(AppVersion.Unknown, AppVersion.Parse(text));

    [Fact]
    public void ShowsTheNumberAndTheBuild() => Assert.Equal("1.1.0 (build 58)", AppVersion.Parse("1.1.0+58.16a136b").Display);

    [Fact]
    public void ShowsJustTheNumberWithoutABuild() => Assert.Equal("1.0.0", AppVersion.Parse("1.0.0").Display);

    [Fact]
    public void UnknownSaysSo() => Assert.Equal("unknown", AppVersion.Unknown.Display);

    [Fact]
    public void CommitTextIsShortAndMarksChangesMadeAfterIt()
    {
        Assert.Equal("16a136b", AppVersion.Parse("1.1.0+58.16a136b").CommitText);
        Assert.Equal("16a136b, with changes made since", AppVersion.Parse("1.1.0+58.16a136b.modified").CommitText);
        Assert.Equal("0123456", AppVersion.Parse("1.0.0+0123456789abcdef0123456789abcdef01234567").CommitText);
        Assert.Null(AppVersion.Parse("1.0.0").CommitText);
    }

    [Fact]
    public void TheReportIsOneLineForABugReport()
    {
        Assert.Equal("OpenPreview 1.1.0 (build 58), commit 16a136b", AppVersion.Parse("1.1.0+58.16a136b").Report);
        Assert.Equal("OpenPreview 1.1.0 (build 58), commit 16a136b, with changes made since",
            AppVersion.Parse("1.1.0+58.16a136b.modified").Report);
        Assert.Equal("OpenPreview 1.0.0", AppVersion.Parse("1.0.0").Report);
    }

    [Fact]
    public void ReadsAnAssembliesInformationalVersion()
    {
        var assembly = typeof(AppVersionTests).Assembly;
        var text = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Equal(AppVersion.Parse(text), AppVersion.Of(assembly));
    }

    [Fact]
    public void EveryProjectCarriesTheNumberOfDirectoryBuildProps()
    {
        var library = AppVersion.Of(typeof(AppVersion).Assembly);
        var tests = AppVersion.Of(typeof(AppVersionTests).Assembly);
        Assert.Matches(@"^\d+\.\d+\.\d+$", library.Number);
        Assert.Equal(library.Number, tests.Number);
    }

    [Fact]
    public void NoAssemblyIsUnknown() => Assert.Equal(AppVersion.Unknown, AppVersion.Of(null));
}
