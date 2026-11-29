using Microsoft.UI.Xaml;
using OpenPreview.Imaging;
using PreviewCore;

namespace OpenPreview.Peek;

public partial class App : Application
{
    private readonly PeekArguments _arguments;
    private PeekController? _controller;

    internal App(PeekArguments arguments)
    {
        _arguments = arguments;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            // A broken file must not take the tray helper down.
            Log.Write($"unhandled: {e.Exception.GetType().Name}: {e.Message}");
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // No window most of the time: the helper ends only from the tray menu or --quit.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        ImageCodec.Default = WicImageCodec.Shared;
        if (_arguments.SnapshotDirectory is not null) new SnapshotRun(_arguments).Start();
        else
        {
            _controller = new PeekController();
            _controller.Start();
        }
    }
}
