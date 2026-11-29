using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace OpenPreview.Pdf;

/// <summary>A MuPDF operation failed (damaged file, unsupported feature, ...).</summary>
public sealed class PdfException(string message) : Exception(message);

/// <summary>
/// The one thread that owns the MuPDF context: an fz_context is not thread-safe, so every native call is queued here.
/// Calls block the caller; the MuPDF thread never waits on the UI thread, so that cannot deadlock.
/// </summary>
internal sealed class MuPdfThread
{
    private static readonly Lazy<MuPdfThread> shared = new(() => new MuPdfThread());
    internal static MuPdfThread Shared => shared.Value;

    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread thread;
    private nint context;
    private Exception? startError;

    private MuPdfThread()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "MuPDF" };
        thread.Start();
    }

    private void Loop()
    {
        try
        {
            context = Native.opdf_create();
            if (context == 0) startError = new PdfException("MuPDF could not be started.");
        }
        catch (Exception e) // e.g. the native DLL is missing
        {
            startError = e;
        }
        foreach (var work in queue.GetConsumingEnumerable()) work();
    }

    internal T Run<T>(Func<nint, T> call)
    {
        if (Thread.CurrentThread == thread) return Call(call);
        var done = new TaskCompletionSource<T>();
        queue.Add(() =>
        {
            try { done.SetResult(Call(call)); }
            catch (Exception e) { done.SetException(e); }
        });
        try
        {
            return done.Task.GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            ExceptionDispatchInfo.Capture(e).Throw();
            throw;
        }
    }

    internal void Run(Action<nint> call) => Run(o => { call(o); return true; });

    /// <summary>Queues work without blocking; continuations run off the MuPDF thread.</summary>
    internal Task<T> RunAsync<T>(Func<nint, T> call)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() =>
        {
            try { done.SetResult(Call(call)); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>Queues clean-up without waiting (used from finalizers).</summary>
    internal void Post(Action<nint> call) => queue.Add(() =>
    {
        if (startError is null) call(context);
    });

    private T Call<T>(Func<nint, T> call)
    {
        if (startError is not null) throw new PdfException($"The PDF engine is unavailable: {startError.Message}");
        return call(context);
    }

    /// <summary>Throws the shim's error message when a call did not return success.</summary>
    internal static void Check(nint o, int status)
    {
        if (status != 0) throw new PdfException(Marshal.PtrToStringUTF8(Native.opdf_error(o)) ?? "Unknown PDF error.");
    }

    /// <summary>Copies a string returned by the shim and frees it.</summary>
    internal static unsafe string TakeString(nint o, nint p)
    {
        if (p == 0) return "";
        var s = Marshal.PtrToStringUTF8(p) ?? "";
        Native.opdf_free(o, (void*)p);
        return s;
    }
}
