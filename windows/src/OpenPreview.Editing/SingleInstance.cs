using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace OpenPreview.Editing;

/// <summary>
/// The message one OpenPreview process sends another: "open these files". Explorer starts a process per file; with
/// "Open documents in tabs" on they hand their files to the running one and exit (inferred design).
/// </summary>
public static class OpenRequest
{
    public const int MaxPaths = 256;

    public static byte[] Serialize(IReadOnlyList<string> paths) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, IReadOnlyList<string>> { ["paths"] = paths });

    /// <summary>The absolute paths of a request; nothing for anything that is not one (the pipe is open to every program of the user).</summary>
    public static IReadOnlyList<string> Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new Utf8JsonReader(data);
            using var json = JsonDocument.ParseValue(ref reader);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("paths", out var list) || list.ValueKind != JsonValueKind.Array)
                return [];
            return [.. list.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .Where(p => p.Length > 0 && Path.IsPathFullyQualified(p))
                .Take(MaxPaths)];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>
/// One running OpenPreview takes the "instance" role (a named mutex) and listens on a named pipe; later launches forward
/// their files to it. The pipe is limited to the current user.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessageBytes = 1 << 20;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly Mutex _mutex;
    private readonly string _name;
    private readonly Action<IReadOnlyList<string>> _onOpen;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listener;
    private bool _disposed;

    /// <summary>Pipe names are machine-wide, so the session is part of the name.</summary>
    public static string DefaultName => $"OpenPreview.Open.{Process.GetCurrentProcess().SessionId}";

    private SingleInstance(Mutex mutex, string name, Action<IReadOnlyList<string>> onOpen)
    {
        _mutex = mutex;
        _name = name;
        _onOpen = onOpen;
        _listener = Task.Run(ListenAsync);
    }

    /// <summary>Takes the instance role; null when another process already has it. <paramref name="onOpen"/> runs on a pool thread.</summary>
    public static SingleInstance? TryStart(string name, Action<IReadOnlyList<string>> onOpen)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(false, @"Local\" + name, out bool created);
            if (!created)
            {
                mutex.Dispose();
                return null;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            return null;
        }
        return new SingleInstance(mutex, name, onOpen);
    }

    /// <summary>Hands files to the instance. False when none answers within <paramref name="timeoutMs"/> (the caller opens them itself).</summary>
    public static bool Forward(string name, IReadOnlyList<string> paths, int timeoutMs = 3000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            var data = OpenRequest.Serialize(paths);
            client.Write(data, 0, data.Length);
            client.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                // Each client gets its own pipe instance, and the next one is created before the connected one is
                // handled, so clients that start together never find the pipe missing.
                server = new NamedPipeServerStream(_name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var connected = server;
                server = null;
                _ = Task.Run(() => ReceiveAsync(connected));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await Task.Delay(100).ConfigureAwait(false);   // e.g. a client that left before it was accepted
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task ReceiveAsync(NamedPipeServerStream server)
    {
        using (server)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(ReadTimeout);
                var message = new MemoryStream();
                var chunk = new byte[4096];
                int n;
                while ((n = await server.ReadAsync(chunk, limit.Token).ConfigureAwait(false)) > 0)
                {
                    message.Write(chunk, 0, n);
                    if (message.Length > MaxMessageBytes) return;
                }
                var paths = OpenRequest.Parse(message.ToArray());
                if (paths.Count > 0) _onOpen(paths);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                // A client that stalls or leaves is ignored.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        try { _listener.Wait(1000); }
        catch (AggregateException) { }
        _mutex.Dispose();
        _stop.Dispose();
    }
}
