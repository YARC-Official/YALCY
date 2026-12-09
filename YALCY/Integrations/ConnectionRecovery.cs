using System;
using System.Threading;
using System.Threading.Tasks;
using YALCY.Diagnostics;

namespace YALCY.Integrations;

// One cancellable supervisor per enabled adapter. A failed attempt cannot spawn another loop.
internal sealed class ConnectionRecovery
{
    private readonly object _gate = new();
    private CancellationTokenSource? _source;
    internal static TimeSpan DelayFor(int failures) => TimeSpan.FromSeconds(Math.Min(30, 2 << Math.Clamp(failures, 0, 4)));

    internal void Start(string name, Func<bool> healthy, Func<CancellationToken, Task> attempt, Func<int, TimeSpan>? retryDelay = null)
    {
        CancellationTokenSource source;
        lock (_gate)
        {
            Stop();
            source = new CancellationTokenSource();
            _source = source;
        }
        _ = MonitorAsync(name, source, healthy, attempt, retryDelay ?? DelayFor);
    }

    internal void Stop()
    {
        lock (_gate)
        {
            var old = _source;
            _source = null;
            old?.Cancel();
        }
    }

    private async Task MonitorAsync(string name, CancellationTokenSource source, Func<bool> healthy, Func<CancellationToken, Task> attempt, Func<int, TimeSpan> retryDelay)
    {
        var token = source.Token;
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(retryDelay(failures), token);
                token.ThrowIfCancellationRequested();
                if (healthy()) { failures = 0; continue; }
                try { await attempt(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) { AppLog.Write(LogLevel.Warning, name, $"Reconnect failed: {ex.Message}"); }
                failures = healthy() ? 0 : Math.Min(failures + 1, 4);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write(LogLevel.Error, name, $"Connection supervisor stopped: {ex.Message}"); }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_source, source)) _source = null;
                source.Dispose();
            }
        }
    }
}
