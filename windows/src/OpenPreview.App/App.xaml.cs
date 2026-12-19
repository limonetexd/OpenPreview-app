using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenPreview.Editing;
using OpenPreview.Imaging;
using OpenPreview.Pdf;
using PreviewCore;

namespace OpenPreview;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    public static Prefs Prefs { get; private set; } = null!;
    public static SignatureStore Signatures { get; private set; } = null!;

    /// <summary>Codec of image documents: WIC, plus PDF export through MuPDF.</summary>
    public static IImageCodec Codec { get; } = new PdfExportCodec(WicImageCodec.Shared);

    /// <summary>The role of "the running OpenPreview" that later launches hand their files to (tabs).</summary>
    private static SingleInstance? s_instance;

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AllowSetForegroundWindow(int processId);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ImageCodec.Default = WicImageCodec.Shared;
        var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
        // --instance <name>: a private instance name, so test runs never meet the user's own OpenPreview (test aid).
        int named = Array.IndexOf(argv, "--instance");
        string instanceName = named >= 0 && named + 1 < argv.Length ? argv[named + 1] : SingleInstance.DefaultName;
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        void OnForwarded(IReadOnlyList<string> paths) => dispatcher.TryEnqueue(() => DocumentWindow.OpenForwarded(paths));
        if (argv.Contains("--snapshot"))
        {
            Prefs = new Prefs(new MemorySettingsStore());
            Signatures = new SignatureStore(Prefs.Store);
            if (named >= 0) s_instance = SingleInstance.TryStart(instanceName, OnForwarded);
            if (SnapshotRun.Parse(argv, Prefs) is { } run)
            {
                run.Start();
                return;
            }
        }
        Prefs = new Prefs(new JsonSettingsStore(JsonSettingsStore.DefaultPath));
        Signatures = new SignatureStore(Prefs.Store);
        var files = argv.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (named < 0 || i != named + 1))
            .Select(Path.GetFullPath).ToList();

        // The first OpenPreview listens for files from later launches. With "Open documents in tabs" on, those hand their
        // files to it and quit, so Explorer's files become tabs of the window used last (inferred design).
        s_instance = SingleInstance.TryStart(instanceName, OnForwarded);
        if (s_instance is null && files.Count > 0 && Prefs.OpenDocumentsInTabs && !Prefs.OpenEachFileInOwnWindow)
        {
            AllowSetForegroundWindow(-1);   // ASFW_ANY: the running instance may come to the front
            if (SingleInstance.Forward(instanceName, files))
            {
                Exit();
                return;
            }
        }
        if (files.Count == 0)
        {
            // Preview shows the Open panel when launched without documents; here an empty window offers Open….
            new DocumentWindow(null, Prefs, Signatures).Activate();
            return;
        }
        var first = new DocumentWindow(null, Prefs, Signatures);
        first.Activate();
        _ = first.OpenPaths(files);
        // Copies for Revert are kept for 30 days (inferred; macOS manages its own versions).
        _ = Task.Run(() => new VersionStore(VersionStore.DefaultRoot).Prune(TimeSpan.FromDays(30)));
    }
}
