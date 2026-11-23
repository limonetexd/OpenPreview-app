using OpenPreview.Imaging.Wic;
using Xunit.Abstractions;

namespace OpenPreview.Imaging.Tests;

public class Diagnostics(ITestOutputHelper output)
{
    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("transparent.png")]
    [InlineData("frames.tiff")]
    public void DumpFixtureMetadata(string name)
    {
        var dump = MetadataTree.Dump(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)));
        output.WriteLine(dump);
        Assert.Contains("frames:", dump);
    }
}
