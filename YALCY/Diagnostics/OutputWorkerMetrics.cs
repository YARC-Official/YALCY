using System.Collections.Concurrent;
using System.Linq;
using YALCY.Lighting;

namespace YALCY.Diagnostics;

internal static class OutputWorkerMetrics
{
    private static readonly ConcurrentDictionary<string, OutputCommandWorker> Workers = new();
    internal static void Register(string name, OutputCommandWorker worker) => Workers[name] = worker;
    internal static Snapshot[] Read() => Workers.Values.Select(worker => worker.Read()).OrderBy(row => row.Name).ToArray();
    internal sealed record Snapshot(string Name, bool Active, int Pending, int PeakPending, long Accepted, long Handled,
        long Coalesced, long Dropped, long HandlerErrors, double MeanQueueMs, double MaxQueueMs, double MeanHandlerMs);
}
