using System.Text;
using OpenPreview.Imaging;
using PreviewCore;
using PreviewCore.Tests;

namespace OpenPreview.Editing.Tests;

// Tabs (asked 2026-12-19). A tab is one member of a window's DocumentGroup. Everything here is inferred design: Preview's own
// tabs are AppKit's and are not in reference/.

public class TabGroupTests
{
    private static GroupMember Image(string name) =>
        new(ImageDocument.FromImage(TestImages.Make(8, 8, RGBAColor.White), WicImageCodec.Shared, displayName: name));

    private static DocumentGroup Group(params GroupMember[] members)
    {
        var group = new DocumentGroup();
        foreach (var m in members) group.Add(m);
        return group;
    }

    [Fact]
    public void ReorderKeepsTheShownDocumentShown()
    {
        GroupMember a = Image("a"), b = Image("b"), c = Image("c");
        var group = Group(a, b, c);
        group.Select(1);

        Assert.True(group.Reorder([c, b, a]));
        Assert.Equal([c, b, a], group.Members);
        Assert.Same(b, group.Current);
        Assert.Equal(1, group.CurrentIndex);

        Assert.True(group.Reorder([b, a, c]));
        Assert.Same(b, group.Current);
        Assert.Equal(0, group.CurrentIndex);
    }

    [Fact]
    public void ReorderRefusesAnythingButTheSameMembers()
    {
        GroupMember a = Image("a"), b = Image("b"), c = Image("c"), other = Image("other");
        var group = Group(a, b, c);

        Assert.False(group.Reorder([a, b]));
        Assert.False(group.Reorder([a, b, other]));
        Assert.False(group.Reorder([a, a, b]));
        Assert.False(group.Reorder([a, b, c, other]));
        Assert.Equal([a, b, c], group.Members);
        Assert.Same(a, group.Current);
    }

    [Fact]
    public void CycleWrapsRoundBothWays()
    {
        var group = Group(Image("a"), Image("b"), Image("c"));
        Assert.Equal(1, group.Cycle(1));
        Assert.Equal(2, group.Cycle(-1));   // before the first comes the last
        group.Select(2);
        Assert.Equal(0, group.Cycle(1));    // after the last comes the first
        Assert.Equal(1, group.Cycle(-1));
    }

    [Fact]
    public void CycleNeedsAtLeastTwoDocuments()
    {
        Assert.Null(new DocumentGroup().Cycle(1));
        Assert.Null(Group(Image("a")).Cycle(1));
    }

    [Fact]
    public void IndexOfFindsAMember()
    {
        GroupMember a = Image("a"), b = Image("b");
        var group = Group(a, b);
        Assert.Equal(1, group.IndexOf(b));
        Assert.Equal(-1, group.IndexOf(Image("c")));
    }

    [Fact]
    public void ClosingTheShownTabShowsItsRightNeighbourThenTheLeftOne()
    {
        // Same rule as browsers; DocumentGroup.Remove already implements it, this pins it for the tab strip.
        GroupMember a = Image("a"), b = Image("b"), c = Image("c");
        var group = Group(a, b, c);
        group.Select(1);
        group.Remove(b);
        Assert.Same(c, group.Current);
        group.Remove(c);
        Assert.Same(a, group.Current);
    }
}

public class TabStripTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Fact]
    public void TheStripAppearsWithTwoDocuments()
    {
        Assert.False(TabStrip.IsVisible(0));
        Assert.False(TabStrip.IsVisible(1));
        Assert.True(TabStrip.IsVisible(2));
        Assert.True(TabStrip.IsVisible(9));
    }

    [Fact]
    public void ATabShowsTheFileNameAndItsPathAsToolTip()
    {
        var doc = ImageDocument.Open(Fixture("photo.jpg"), WicImageCodec.Shared);
        var info = TabStrip.Describe(new GroupMember(doc));

        Assert.Equal("photo.jpg", info.Title);
        Assert.False(info.Edited);
        Assert.Equal(doc.FilePath, info.ToolTip);
        Assert.Equal("photo.jpg", info.FullTitle);
    }

    [Fact]
    public void AnEditedDocumentIsMarkedLikeTheTitleSays()
    {
        var doc = ImageDocument.FromImage(TestImages.Make(8, 8, RGBAColor.White), WicImageCodec.Shared, displayName: "Untitled");
        var member = new GroupMember(doc);
        Assert.False(TabStrip.Describe(member).Edited);

        doc.Edit("Flip Horizontal", f => f.Flip(horizontal: true));
        var info = TabStrip.Describe(member);

        Assert.True(info.Edited);
        Assert.Equal("Untitled — Edited", info.FullTitle);   // the window title's text
        Assert.Equal("Untitled", info.Title);
        Assert.Equal("Untitled", info.ToolTip);               // no file yet: the name
    }

    [Fact]
    public void DescribingAGroupKeepsItsOrder()
    {
        var group = new DocumentGroup();
        foreach (var name in new[] { "b", "a", "c" })
            group.Add(new GroupMember(ImageDocument.FromImage(TestImages.Make(4, 4, RGBAColor.White), WicImageCodec.Shared, displayName: name)));

        Assert.Equal(["b", "a", "c"], TabStrip.Describe(group).Select(t => t.Title));
    }
}

public class OpenRoutingTests
{
    [Theory]
    [InlineData(true, false, false, true)]    // Open documents in tabs: files join the window as tabs
    [InlineData(false, false, false, false)]  // off: a window of their own, as before the tabs existed
    [InlineData(true, true, false, false)]    // "Open each file in its own window" is the older, explicit choice and wins
    [InlineData(false, false, true, true)]    // New Tab and "+" always make tabs
    [InlineData(true, true, true, true)]
    public void FilesJoinAsTabsOrOpenInNewWindows(bool inTabs, bool eachInOwnWindow, bool requested, bool expected) =>
        Assert.Equal(expected, OpenRouting.AddAsTabs(inTabs, eachInOwnWindow, requested));

    [Fact]
    public void AFileThatIsAlreadyOpenIsFoundByItsFullPath()
    {
        // Two copies of one file would autosave over each other, so opening it again shows the tab it is in.
        string?[] open = [null, @"C:\a\One.png", @"C:\a\two.pdf"];
        Assert.Equal(1, OpenRouting.IndexOfOpenFile(open, @"c:\A\one.PNG"));        // Windows paths ignore case
        Assert.Equal(1, OpenRouting.IndexOfOpenFile(open, @"C:\a\b\..\One.png"));   // and are compared in full form
        Assert.Equal(2, OpenRouting.IndexOfOpenFile(open, @"C:\a\two.pdf"));
        Assert.Equal(-1, OpenRouting.IndexOfOpenFile(open, @"C:\a\three.png"));
        Assert.Equal(-1, OpenRouting.IndexOfOpenFile([], @"C:\a\One.png"));
    }

    [Fact]
    public void OpeningInTabsIsOnByDefaultAndRemembered()
    {
        var dir = Directory.CreateTempSubdirectory("op-settings-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var prefs = new Prefs(new JsonSettingsStore(path));
            Assert.True(prefs.OpenDocumentsInTabs);
            prefs.OpenDocumentsInTabs = false;
            Assert.False(new Prefs(new JsonSettingsStore(path)).OpenDocumentsInTabs);
            Assert.Contains("OPOpenDocumentsInTabs", File.ReadAllText(path));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}

public class RecentListTests
{
    [Fact]
    public void TheLatestIsTheLastOneTouched()
    {
        var list = new RecentList<string>();
        Assert.Null(list.Latest);
        list.Touch("a");
        list.Touch("b");
        Assert.Equal("b", list.Latest);
        list.Touch("a");
        Assert.Equal("a", list.Latest);
        Assert.Equal(["a", "b"], list.Items);
    }

    [Fact]
    public void RemovingTheLatestFallsBackToThePreviousOne()
    {
        var list = new RecentList<string>();
        list.Touch("a");
        list.Touch("b");
        list.Touch("c");
        list.Remove("c");
        Assert.Equal("b", list.Latest);
        list.Remove("zzz");   // unknown items are ignored
        list.Remove("b");
        list.Remove("a");
        Assert.Null(list.Latest);
    }
}

public class OpenRequestTests
{
    [Fact]
    public void PathsSurviveTheRoundTrip()
    {
        string[] paths = [@"C:\folder with spaces\ñandú — 1.pdf", @"D:\x\y.png"];
        Assert.Equal(paths, OpenRequest.Parse(OpenRequest.Serialize(paths)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"paths\": 5}")]
    [InlineData("{\"other\": [\"C:\\\\a.png\"]}")]
    public void ThingsThatAreNotRequestsGiveNoPaths(string text) =>
        Assert.Empty(OpenRequest.Parse(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void OnlyAbsolutePathsAreKept()
    {
        // The sender resolved them against its own folder; a relative path here would mean something else.
        var data = Encoding.UTF8.GetBytes("{\"paths\": [\"rel\\\\a.png\", \"C:\\\\ok.png\", 7, null, \"\"]}");
        Assert.Equal([@"C:\ok.png"], OpenRequest.Parse(data));
    }

    [Fact]
    public void ARunawayRequestIsCapped()
    {
        var many = Enumerable.Range(0, OpenRequest.MaxPaths + 50).Select(i => $@"C:\f\{i}.png").ToList();
        Assert.Equal(OpenRequest.MaxPaths, OpenRequest.Parse(OpenRequest.Serialize(many)).Count);
    }
}

public class SingleInstanceTests
{
    private static string NewName() => "OpenPreview.Test." + Guid.NewGuid().ToString("N");

    [Fact]
    public void OnlyTheFirstProcessBecomesTheInstance()
    {
        var name = NewName();
        using var first = SingleInstance.TryStart(name, _ => { });
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryStart(name, _ => { }));
        first!.Dispose();
        using var again = SingleInstance.TryStart(name, _ => { });   // the role is free once the first one ends
        Assert.NotNull(again);
    }

    [Fact]
    public async Task ForwardedPathsReachTheInstance()
    {
        var name = NewName();
        var received = new TaskCompletionSource<IReadOnlyList<string>>();
        using var instance = SingleInstance.TryStart(name, paths => received.TrySetResult(paths));
        Assert.NotNull(instance);

        Assert.True(SingleInstance.Forward(name, [@"C:\a b\one.png", @"C:\two.pdf"], 3000));

        Assert.Equal([@"C:\a b\one.png", @"C:\two.pdf"], await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task SeveralLaunchesAtOnceAreAllDelivered()
    {
        // Selecting five files in Explorer starts five processes at the same moment.
        var name = NewName();
        var received = new System.Collections.Concurrent.ConcurrentBag<string>();
        var all = new CountdownEvent(5);
        using var instance = SingleInstance.TryStart(name, paths =>
        {
            foreach (var p in paths) received.Add(p);
            all.Signal();
        });
        Assert.NotNull(instance);

        var results = Enumerable.Range(0, 5).Select(i => Task.Run(() => SingleInstance.Forward(name, [$@"C:\f\{i}.png"], 5000))).ToArray();
        Assert.All(await Task.WhenAll(results), Assert.True);
        Assert.True(await Task.Run(() => all.Wait(TimeSpan.FromSeconds(10))));
        Assert.Equal(Enumerable.Range(0, 5).Select(i => $@"C:\f\{i}.png").Order(), received.Order());
    }

    [Fact]
    public void ForwardingWithoutAnInstanceFailsQuickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(SingleInstance.Forward(NewName(), [@"C:\a.png"], 300));
        Assert.True(clock.ElapsedMilliseconds < 3000);
    }

    [Fact]
    public async Task ABadMessageDoesNotStopTheInstance()
    {
        var name = NewName();
        var received = new TaskCompletionSource<IReadOnlyList<string>>();
        using var instance = SingleInstance.TryStart(name, paths => received.TrySetResult(paths));
        Assert.NotNull(instance);

        using (var raw = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.Out, System.IO.Pipes.PipeOptions.CurrentUserOnly))
        {
            raw.Connect(3000);
            raw.Write("this is not a request"u8);
        }
        Assert.True(SingleInstance.Forward(name, [@"C:\ok.png"], 3000));

        Assert.Equal([@"C:\ok.png"], await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
