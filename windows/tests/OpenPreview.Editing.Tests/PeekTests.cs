using System.Text;
using OpenPreview.Editing.Peek;
using PreviewCore;

namespace OpenPreview.Editing.Tests;

public class PeekFocusTests
{
    private static FocusSnapshot Explorer(string focus = "DirectUIHWND", string parent = "SHELLDLL_DefView") =>
        new() { ForegroundClass = "CabinetWClass", FocusClass = focus, FocusParentClass = parent };

    [Fact]
    public void ItemViewOfExplorerAndDesktop()
    {
        Assert.True(FocusPolicy.IsItemView(Explorer()));
        Assert.True(FocusPolicy.IsItemView(Explorer("SysListView32")));
        Assert.True(FocusPolicy.IsItemView(Explorer("SysListView32") with { ForegroundClass = "Progman" }));
        Assert.True(FocusPolicy.IsItemView(Explorer("SysListView32") with { ForegroundClass = "WorkerW" }));
    }

    [Theory]
    [InlineData("Edit", "DirectUIHWND")]                                  // rename box
    [InlineData("SysTreeView32", "NamespaceTreeControl")]                 // navigation pane
    [InlineData("Microsoft.UI.Content.DesktopChildSiteBridge", "ShellTabWindowClass")] // address and search boxes
    [InlineData("DirectUIHWND", "DUIViewWndClassName")]                   // other DirectUI panes
    [InlineData("", "")]
    public void OtherFocusIsNotTheItemView(string focus, string parent) =>
        Assert.False(FocusPolicy.IsItemView(Explorer(focus, parent)));

    [Fact]
    public void CaretMenusAndOtherWindowsAreExcluded()
    {
        Assert.False(FocusPolicy.IsItemView(Explorer() with { HasCaret = true }));
        Assert.False(FocusPolicy.IsItemView(Explorer() with { InMenuOrMove = true }));
        Assert.False(FocusPolicy.IsItemView(Explorer() with { ForegroundClass = "#32770" }));     // Open/Save dialogs
        Assert.False(FocusPolicy.IsItemView(Explorer() with { ForegroundClass = "Notepad" }));
    }
}

public class PeekHotkeyTests
{
    private sealed class FakeHost : IHotkeyHost
    {
        public bool Held, Refuse;
        public readonly List<string> Calls = [];
        public bool RegisterSpace()
        {
            Calls.Add("register");
            return Held = !Refuse;
        }
        public void UnregisterSpace()
        {
            Calls.Add("unregister");
            Held = false;
        }
        public void SendSpace() => Calls.Add(Held ? "send-while-held" : "send");
    }

    [Fact]
    public void RegisteredOnlyWhileTheItemViewHasFocus()
    {
        var host = new FakeHost();
        var hotkey = new SpaceHotkey(host);
        hotkey.Update(false);
        Assert.Empty(host.Calls);
        hotkey.Update(true);
        hotkey.Update(true);
        Assert.True(host.Held);
        hotkey.Update(false);
        Assert.False(host.Held);
        Assert.Equal(["register", "unregister"], host.Calls);
    }

    [Fact]
    public void DisablingUnregisters()
    {
        var host = new FakeHost();
        var hotkey = new SpaceHotkey(host);
        hotkey.Update(true);
        hotkey.Enabled = false;
        Assert.False(host.Held);
        hotkey.Update(true);
        Assert.False(host.Held);
        hotkey.Enabled = true;
        hotkey.Update(true);
        Assert.True(host.Held);
    }

    [Fact]
    public void PassThroughReleasesTheKeyBeforeSendingAndWaitsForResume()
    {
        var host = new FakeHost();
        var hotkey = new SpaceHotkey(host);
        hotkey.Update(true);
        hotkey.PassThrough();
        Assert.Equal(["register", "unregister", "send"], host.Calls);
        hotkey.Update(true);               // the injected space must not hit our own hotkey
        Assert.False(host.Held);
        hotkey.Resume();
        hotkey.Update(true);
        Assert.True(host.Held);
    }

    [Fact]
    public void PassThroughStillSendsWhenFocusAlreadyLeft()
    {
        var host = new FakeHost();
        var hotkey = new SpaceHotkey(host);
        hotkey.PassThrough();
        Assert.Equal(["send"], host.Calls);
    }

    [Fact]
    public void AKeyHeldByAnotherProgramIsRetried()
    {
        var host = new FakeHost { Refuse = true };
        var hotkey = new SpaceHotkey(host);
        hotkey.Update(true);
        Assert.False(hotkey.IsRegistered);
        host.Refuse = false;
        hotkey.Update(true);
        Assert.True(hotkey.IsRegistered);
    }

    [Theory]
    [InlineData(false, false, 1, SpacePress.Open)]
    [InlineData(false, false, 0, SpacePress.PassThrough)]
    [InlineData(true, false, 0, SpacePress.Close)]
    [InlineData(true, false, 2, SpacePress.Close)]
    [InlineData(false, true, 1, SpacePress.PassThrough)]
    [InlineData(true, true, 1, SpacePress.PassThrough)]
    public void WhatASpacePressDoes(bool previewOpen, bool textInput, int selected, SpacePress expected) =>
        Assert.Equal(expected, SpaceDecision.Decide(previewOpen, textInput, selected));
}

public class PeekTypeAheadTests
{
    [Fact]
    public void SpaceAfterTypedCharactersBelongsToTheName()
    {
        var typing = new TypeAheadTracker(1000);
        Assert.False(typing.IsTyping(0));
        typing.KeyDown('M', false, 100);
        typing.KeyDown('Y', false, 200);
        Assert.True(typing.IsTyping(500));
        typing.KeyDown(0x20, false, 600);          // "my " keeps the search going
        Assert.True(typing.IsTyping(1500));
        Assert.False(typing.IsTyping(1600));
    }

    [Fact]
    public void ASpaceAloneStartsNothing()
    {
        var typing = new TypeAheadTracker(1000);
        typing.KeyDown(0x20, false, 100);
        Assert.False(typing.IsTyping(101));
    }

    [Fact]
    public void NavigationAndShortcutsEndTheSearch()
    {
        var typing = new TypeAheadTracker(1000);
        typing.KeyDown('A', false, 100);
        typing.KeyDown(0x28, false, 150);          // Down arrow
        Assert.False(typing.IsTyping(160));
        typing.KeyDown('C', true, 200);            // Ctrl+C
        Assert.False(typing.IsTyping(210));
        typing.Extend(300);                        // a Space passed on to the search
        Assert.True(typing.IsTyping(310));
        typing.Reset();                            // the file list lost the focus
        Assert.False(typing.IsTyping(320));
    }

    [Fact]
    public void ModifierKeysAreIgnored()
    {
        var typing = new TypeAheadTracker(1000);
        typing.KeyDown('A', false, 100);
        typing.KeyDown(0x10, false, 200);          // Shift
        typing.KeyDown(0xA0, false, 210);          // left Shift
        typing.KeyDown(0x11, true, 220);           // Ctrl itself
        Assert.True(typing.IsTyping(300));
    }
}

public class PeekKeyTests
{
    private static readonly PreviewContext One = new() { CanZoom = true, CanRotate = true };
    private static readonly PreviewContext Several = One with { CanBrowse = true, HasIndexSheet = true };

    private static PreviewCommand Map(int key, PreviewContext c, bool ctrl = false, bool alt = false) =>
        PreviewKeys.Map(key, ctrl, false, alt, c);

    [Fact]
    public void SpaceAndEscapeClose()
    {
        Assert.Equal(PreviewCommand.Close, Map(PreviewKeys.Space, One));
        Assert.Equal(PreviewCommand.Close, Map(PreviewKeys.Escape, One));
        Assert.Equal(PreviewCommand.PlayPause, Map(PreviewKeys.Space, One with { Media = true }));
        Assert.Equal(PreviewCommand.Close, Map(PreviewKeys.Escape, One with { Media = true }));
    }

    [Fact]
    public void ReturnOpensAndControlReturnShowsTheIndexSheet()
    {
        Assert.Equal(PreviewCommand.Open, Map(PreviewKeys.Return, One));
        Assert.Equal(PreviewCommand.ToggleIndexSheet, Map(PreviewKeys.Return, Several, ctrl: true));
        Assert.Equal(PreviewCommand.None, Map(PreviewKeys.Return, One, ctrl: true));
    }

    [Fact]
    public void ArrowsChangeItemOrPage()
    {
        Assert.Equal(PreviewCommand.Previous, Map(PreviewKeys.Left, Several));
        Assert.Equal(PreviewCommand.Next, Map(PreviewKeys.Right, Several));
        Assert.Equal(PreviewCommand.Next, Map(PreviewKeys.Down, Several));
        Assert.Equal(PreviewCommand.None, Map(PreviewKeys.Left, One));
        var pages = Several with { MultiPage = true };
        Assert.Equal(PreviewCommand.PreviousPage, Map(PreviewKeys.Up, pages));
        Assert.Equal(PreviewCommand.NextPage, Map(PreviewKeys.PageDown, pages));
        Assert.Equal(PreviewCommand.FirstPage, Map(PreviewKeys.Home, pages));
        Assert.Equal(PreviewCommand.LastPage, Map(PreviewKeys.End, pages));
        Assert.Equal(PreviewCommand.Next, Map(PreviewKeys.Right, pages));
        Assert.Equal(PreviewCommand.None, Map(PreviewKeys.PageDown, One));     // text scrolls by itself
    }

    [Fact]
    public void ZoomRotateFullScreen()
    {
        Assert.Equal(PreviewCommand.ZoomIn, Map(PreviewKeys.OemPlus, One, ctrl: true));
        Assert.Equal(PreviewCommand.ZoomIn, Map(PreviewKeys.Add, One, ctrl: true));
        Assert.Equal(PreviewCommand.ZoomOut, Map(PreviewKeys.OemMinus, One, ctrl: true));
        Assert.Equal(PreviewCommand.ActualSize, Map('0', One, ctrl: true));
        Assert.Equal(PreviewCommand.ZoomToFit, Map('9', One, ctrl: true));
        Assert.Equal(PreviewCommand.RotateLeft, Map('L', One, ctrl: true));
        Assert.Equal(PreviewCommand.RotateRight, Map('R', One, ctrl: true));
        Assert.Equal(PreviewCommand.ToggleFullScreen, Map(PreviewKeys.F11, One));
        Assert.Equal(PreviewCommand.None, Map(PreviewKeys.OemPlus, One with { CanZoom = false }, ctrl: true));
        Assert.Equal(PreviewCommand.None, Map('R', One with { CanRotate = false }, ctrl: true));
        Assert.Equal(PreviewCommand.None, Map(PreviewKeys.Space, One, alt: true));
        Assert.Equal(PreviewCommand.None, Map('C', One, ctrl: true));
    }

    [Fact]
    public void IndexSheetLeavesArrowsToTheGrid()
    {
        var sheet = Several with { IndexSheet = true };
        Assert.Equal(PreviewCommand.None, Map(PreviewKeys.Left, sheet));
        Assert.Equal(PreviewCommand.Close, Map(PreviewKeys.Space, sheet));
        Assert.Equal(PreviewCommand.Open, Map(PreviewKeys.Return, sheet));
        Assert.Equal(PreviewCommand.ToggleIndexSheet, Map(PreviewKeys.Return, sheet, ctrl: true));
    }
}

public class PeekListTests
{
    private static readonly string[] Folder = ["a", "b", "c", "d"];

    [Fact]
    public void NothingSelectedGivesNoPreview() => Assert.Null(PreviewList.Create([], null, () => Folder));

    [Fact]
    public void OneSelectedItemBrowsesItsFolder()
    {
        int asked = 0;
        var list = PreviewList.Create(["b"], "b", () => { asked++; return Folder; })!;
        Assert.Equal("b", list.Current);
        Assert.True(list.CanBrowse);
        Assert.True(list.BrowsesFolder);
        Assert.False(list.HasIndexSheet);
        Assert.Equal(0, asked);                      // the folder is listed only when needed
        Assert.True(list.Move(1));
        Assert.Equal("c", list.Current);
        Assert.True(list.Move(1));
        Assert.False(list.Move(1));                  // stops at the end
        Assert.Equal("d", list.Current);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void SeveralSelectedItemsStayTogether()
    {
        var list = PreviewList.Create(["a", "c", "d"], "c", () => Folder)!;
        Assert.Equal("c", list.Current);
        Assert.False(list.BrowsesFolder);
        Assert.True(list.HasIndexSheet);
        Assert.True(list.Move(-1));
        Assert.Equal("a", list.Current);
        Assert.False(list.Move(-1));
        Assert.True(list.Select(2));
        Assert.Equal("d", list.Current);
        Assert.False(list.Select(7));
    }

    [Fact]
    public void AnItemMissingFromTheFolderStaysAlone()
    {
        var list = PreviewList.Create(["z"], "z", () => Folder)!;
        Assert.False(list.Move(1));
        Assert.Equal("z", list.Current);
        Assert.False(list.CanBrowse);
    }
}

public class PeekContentTests
{
    [Theory]
    [InlineData("photo.JPG", PreviewKind.Image)]
    [InlineData("scan.heic", PreviewKind.Image)]
    [InlineData("paper.pdf", PreviewKind.Pdf)]
    [InlineData("clip.mp4", PreviewKind.Video)]
    [InlineData("song.flac", PreviewKind.Audio)]
    [InlineData("notes.md", PreviewKind.Text)]
    [InlineData("Program.cs", PreviewKind.Text)]
    [InlineData("report.docx", PreviewKind.Other)]
    [InlineData("noextension", PreviewKind.Other)]
    public void KindByName(string name, PreviewKind kind) => Assert.Equal(kind, ContentKinds.Classify(name, false));

    [Fact]
    public void FoldersWinOverNames() => Assert.Equal(PreviewKind.Folder, ContentKinds.Classify("pictures.jpg", true));

    [Fact]
    public void TextSniffing()
    {
        Assert.True(ContentKinds.LooksLikeText("hello\r\n\tworld"u8));
        Assert.True(ContentKinds.LooksLikeText([]));
        Assert.True(ContentKinds.LooksLikeText([0xFF, 0xFE, (byte)'a', 0]));
        Assert.False(ContentKinds.LooksLikeText([1, 2, 0, 3, 4]));
        Assert.False(ContentKinds.LooksLikeText([0x1, 0x2, 0x3, 0x4, (byte)'a']));
    }

    private static (string Text, bool Truncated) Read(byte[] data, int max = 1 << 20) =>
        TextPreview.Read(new MemoryStream(data), max);

    [Fact]
    public void ReadsTheCommonEncodings()
    {
        Assert.Equal("año", Read(Encoding.UTF8.GetBytes("año")).Text);
        Assert.Equal("año", Read([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("año")]).Text);
        Assert.Equal("año", Read([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("año")]).Text);
        Assert.Equal("año", Read([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("año")]).Text);
        Assert.Equal("año", Read(Encoding.Latin1.GetBytes("año")).Text);     // not valid UTF-8
    }

    [Fact]
    public void LongFilesAreCutOnACharacterBoundary()
    {
        var (text, truncated) = Read(Encoding.UTF8.GetBytes("aaññ"), 3);
        Assert.True(truncated);
        Assert.Equal("aa", text);
        Assert.False(Read(Encoding.UTF8.GetBytes("abc"), 3).Truncated);
    }
}

public class PeekLayoutTests
{
    private static readonly SizeD Work = new(1920, 1040);

    [Fact]
    public void SmallImagesAreNotEnlargedAndLargeOnesFit()
    {
        var small = PreviewSizing.WindowSize(PreviewKind.Image, new SizeD(800, 600), Work);
        Assert.Equal(new SizeD(800, 600 + PreviewSizing.HeaderHeight), small);
        var large = PreviewSizing.WindowSize(PreviewKind.Image, new SizeD(8000, 4000), Work);
        Assert.Equal(1536, large.Width, 0.5);
        Assert.Equal(768 + PreviewSizing.HeaderHeight, large.Height, 0.5);
        var tiny = PreviewSizing.WindowSize(PreviewKind.Image, new SizeD(16, 16), Work);
        Assert.Equal(PreviewSizing.Minimum, tiny);
    }

    [Fact]
    public void DocumentsAndUnknownSizes()
    {
        var pdf = PreviewSizing.WindowSize(PreviewKind.Pdf, new SizeD(612 * 96 / 72.0, 792 * 96 / 72.0), Work);
        Assert.Equal(816, pdf.Width, 0.5);
        Assert.Equal(832, pdf.Height, 0.5);          // 80 % of the work area; the rest scrolls
        Assert.True(PreviewSizing.WindowSize(PreviewKind.Text, null, Work).Height > 600);
        Assert.True(PreviewSizing.WindowSize(PreviewKind.Audio, null, Work).Height < 300);
        var narrow = PreviewSizing.WindowSize(PreviewKind.Other, null, new SizeD(400, 300));
        Assert.True(narrow.Width <= 400 && narrow.Height <= 300);
    }

    [Fact]
    public void WindowIsCentredOnTheWorkArea() =>
        Assert.Equal(new RectD(150, 100, 100, 200), PreviewSizing.Centre(new SizeD(100, 200), new RectD(0, 0, 400, 400)));
}

public class PeekSettingsTests
{
    private sealed class FakeRunKey : IRunKey
    {
        public readonly Dictionary<string, string> Values = [];
        public string? Get(string name) => Values.GetValueOrDefault(name);
        public void Set(string name, string value) => Values[name] = value;
        public void Delete(string name) => Values.Remove(name);
    }

    [Fact]
    public void StartWithWindowsWritesAndRemovesTheRunValue()
    {
        var key = new FakeRunKey();
        var startup = new StartupRegistration(key, @"C:\Apps\Open Preview\Peek.exe");
        Assert.False(startup.IsEnabled);
        startup.Set(true);
        Assert.True(startup.IsEnabled);
        Assert.Equal("\"C:\\Apps\\Open Preview\\Peek.exe\" --background", key.Values[StartupRegistration.ValueName]);
        startup.Set(false);
        Assert.Empty(key.Values);
    }

    [Fact]
    public void PreviewIsOnByDefaultAndRemembered()
    {
        var store = new MemorySettingsStore();
        Assert.True(new PeekSettings(store).Enabled);
        new PeekSettings(store).Enabled = false;
        Assert.False(new PeekSettings(store).Enabled);
    }

    [Fact]
    public void FindsTheAppBesideTheHelperOrInTheDevelopmentTree()
    {
        var dev = @"C:\r\windows\src\OpenPreview.Peek\bin\x64\Debug\net10.0-windows10.0.22621.0\";
        var expected = @"C:\r\windows\src\OpenPreview.App\bin\x64\Debug\net10.0-windows10.0.22621.0\OpenPreview.exe";
        Assert.Equal(expected, AppLocator.Find(dev, p => p == expected));
        Assert.Equal(@"C:\p\OpenPreview.exe", AppLocator.Find(@"C:\p\", p => p == @"C:\p\OpenPreview.exe"));
        Assert.Null(AppLocator.Find(@"C:\p\", _ => false));
    }

    [Theory]
    [InlineData(PreviewKind.Image, "Open with OpenPreview")]
    [InlineData(PreviewKind.Pdf, "Open with OpenPreview")]
    [InlineData(PreviewKind.Text, "Open with Notepad")]
    public void ImagesAndPdfsOpenWithOpenPreview(PreviewKind kind, string label)
    {
        bool own = OpenButton.UsesOpenPreview(kind, @"C:\i\OpenPreview.exe");
        Assert.Equal(label, OpenButton.Label(own, "Notepad"));
    }

    [Fact]
    public void WithoutTheAppTheDefaultProgramOpensTheFile()
    {
        Assert.False(OpenButton.UsesOpenPreview(PreviewKind.Image, null));
        Assert.Equal("Open", OpenButton.Label(false, null));
    }

    [Fact]
    public void FindsTheInstalledAppAboveTheHelpersFolder()
    {
        var installed = @"C:\i\OpenPreview.exe";
        Assert.Equal(installed, AppLocator.Find(@"C:\i\Peek\", p => p == installed));
        // Only from a folder named Peek: any other parent could hold an unrelated program of the same name.
        Assert.Null(AppLocator.Find(@"C:\i\other\", p => p == installed));
    }
}
