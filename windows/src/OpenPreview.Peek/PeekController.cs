using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenPreview.Editing;
using OpenPreview.Editing.Peek;

namespace OpenPreview.Peek;

/// <summary>Ties the watcher to the preview window. Runs on the UI thread.</summary>
internal sealed class PeekController
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly Watcher _watcher;
    private PreviewWindow? _preview;

    public PeekController()
    {
        var store = new JsonSettingsStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPreview", "peek.json"));
        _watcher = new Watcher(new PeekSettings(store),
            new StartupRegistration(new RegistryRunKey(), Environment.ProcessPath!));
    }

    public void Start()
    {
        _watcher.SpacePressed += request => _ui.TryEnqueue(() => OnSpace(request));
        _watcher.QuitRequested += () => _ui.TryEnqueue(() =>
        {
            _watcher.Stop();                                      // lets it release the key and remove the tray icon
            Application.Current.Exit();
        });
        _watcher.Start();
    }

    private async void OnSpace(SpaceRequest request)
    {
        try
        {
            var (textInput, itemBounds) = Automation.FocusedElement();
            ExplorerView? view = null;
            IReadOnlyList<string> selected = [];
            if (_preview is null && !textInput)
            {
                view = ExplorerView.Find(request.Window, request.Focus);
                selected = view?.SelectedPaths() ?? [];
            }
            var decision = SpaceDecision.Decide(_preview is not null, textInput, selected.Count);
            Log.Write($"decision: {decision}, selected={selected.Count}, textInput={textInput}, " +
                $"itemRect={itemBounds is not null}");
            switch (decision)
            {
                case SpacePress.PassThrough:
                    _watcher.PassThrough();
                    break;
                case SpacePress.Close:
                    _preview!.Close();
                    break;
                default:
                    var list = PreviewList.Create(selected, view!.FocusedPath(), view.AllPaths)!;
                    var preview = new PreviewWindow(list, view, itemBounds, request.Window,
                        AppLocator.Find(AppContext.BaseDirectory, File.Exists));
                    preview.Closed += () =>
                    {
                        if (_preview == preview) _preview = null;
                        Log.Write("preview closed");
                    };
                    _preview = preview;
                    await preview.ShowAsync();
                    Log.Write($"preview shown: {preview.Describe()}");
                    break;
            }
        }
        catch (Exception e)
        {
            // One bad press must not end the helper.
            Log.Write($"preview failed: {e.GetType().Name}: {e.Message}");
        }
    }
}
