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

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ImageCodec.Default = WicImageCodec.Shared;
        var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (argv.Contains("--snapshot"))
        {
            Prefs = new Prefs(new MemorySettingsStore());
            Signatures = new SignatureStore(Prefs.Store);
            if (SnapshotRun.Parse(argv, Prefs) is { } run)
            {
                run.Start();
                return;
            }
        }
        Prefs = new Prefs(new JsonSettingsStore(JsonSettingsStore.DefaultPath));
        Signatures = new SignatureStore(Prefs.Store);
        var files = argv.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (files.Count == 0)
        {
            // Preview shows the Open panel when launched without documents; here an empty window offers Open….
            new DocumentWindow(null, Prefs, Signatures).Activate();
            return;
        }
        var first = new DocumentWindow(null, Prefs, Signatures);
        first.Activate();
        _ = first.OpenPaths(files.Select(Path.GetFullPath).ToList());
        // Copies for Revert are kept for 30 days (inferred; macOS manages its own versions).
        _ = Task.Run(() => new VersionStore(VersionStore.DefaultRoot).Prune(TimeSpan.FromDays(30)));
    }
}
