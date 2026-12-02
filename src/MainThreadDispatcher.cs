using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Sts2McpTeammate;

/// <summary>
/// Marshals MCP tool calls from HttpListener worker threads onto the Godot main thread.
/// Uses both Godot Callable.CallDeferred (works on every scene including MainMenu)
/// and a fallback pump called during NetHost.Update() for low latency in lobbies/runs.
/// </summary>
public static class MainThreadDispatcher
{
    private static readonly ConcurrentQueue<Action> Queue = new();
    private static int _drainScheduled;
    private static int _mainThreadId = -1;

    public static void CaptureMainThread()
    {
        if (_mainThreadId == -1)
            _mainThreadId = System.Environment.CurrentManagedThreadId;
    }

    public static bool IsMainThread =>
        _mainThreadId != -1 && System.Environment.CurrentManagedThreadId == _mainThreadId;

    public static Task<T> RunAsync<T>(Func<T> func, int timeoutMs = 15000)
    {
        if (IsMainThread)
        {
            try { return Task.FromResult(func()); }
            catch (Exception ex) { return Task.FromException<T>(ex); }
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });

        if (timeoutMs > 0)
        {
            var cts = new CancellationTokenSource(timeoutMs);
            cts.Token.Register(() =>
                tcs.TrySetException(new TimeoutException($"Main-thread execution timed out after {timeoutMs}ms")));
            tcs.Task.ContinueWith(_ => cts.Dispose(), TaskScheduler.Default);
        }

        return tcs.Task;
    }

    public static Task RunAsync(Action action, int timeoutMs = 15000)
    {
        return RunAsync(() =>
        {
            action();
            return true;
        }, timeoutMs);
    }

    public static void Post(Action action)
    {
        Enqueue(action);
    }

    private static void Enqueue(Action action)
    {
        Queue.Enqueue(action);
        if (Interlocked.CompareExchange(ref _drainScheduled, 1, 0) == 0)
        {
            try
            {
                Callable.From(Drain).CallDeferred();
            }
            catch
            {
                Interlocked.Exchange(ref _drainScheduled, 0);
            }
        }
    }

    public static void Drain()
    {
        CaptureMainThread();
        Interlocked.Exchange(ref _drainScheduled, 0);

        int budget = 64;
        while (budget-- > 0 && Queue.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception ex)
            {
                MegaCrit.Sts2.Core.Logging.Log.Error($"[{ModEntry.ModId}] MainThreadDispatcher error: {ex}", 0);
            }
        }

        if (!Queue.IsEmpty && Interlocked.CompareExchange(ref _drainScheduled, 1, 0) == 0)
        {
            try { Callable.From(Drain).CallDeferred(); }
            catch { Interlocked.Exchange(ref _drainScheduled, 0); }
        }
    }
}
