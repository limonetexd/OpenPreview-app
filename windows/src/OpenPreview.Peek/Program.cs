using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace OpenPreview.Peek;

/// <summary>
/// Command line: no arguments or --background start the tray helper; --quit ends the running one;
/// --log &lt;file&gt; records what the helper decides; --snapshot &lt;dir&gt; &lt;file&gt;... [--do &lt;action&gt;]... is the test aid.
/// </summary>
internal sealed record PeekArguments(bool Quit, string? LogFile, string? SnapshotDirectory,
    IReadOnlyList<string> Files, IReadOnlyList<string> Actions)
{
    public static PeekArguments Parse(string[] args)
    {
        bool quit = false;
        string? log = null, snapshot = null;
        var files = new List<string>();
        var actions = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--quit": quit = true; break;
                case "--background": break;
                case "--log": log = Next(); break;
                case "--snapshot": snapshot = Next(); break;
                case "--do": if (Next() is { } action) actions.Add(action); break;
                default: if (!args[i].StartsWith("--", StringComparison.Ordinal)) files.Add(Path.GetFullPath(args[i])); break;
            }
        }
        return new PeekArguments(quit, log, snapshot, files, actions);
    }
}

internal static class Log
{
    private static readonly object Gate = new();
    private static string? _file;

    public static void Open(string? file) => _file = file is null ? null : Path.GetFullPath(file);

    public static void Write(string line)
    {
        if (_file is null) return;
        lock (Gate)
        {
            try
            {
                File.AppendAllText(_file, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
            catch (IOException)
            {
                // The log is a diagnostic aid only.
            }
        }
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var arguments = PeekArguments.Parse(args);
        Log.Open(arguments.LogFile);
        if (arguments.Quit)
        {
            Watcher.QuitRunning();
            return 0;
        }

        using var single = new Mutex(true, @"Local\OpenPreview.Peek", out bool first);
        if (!first && arguments.SnapshotDirectory is null) return 0;   // already running

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App(arguments);
        });
        return 0;
    }
}
