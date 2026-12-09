using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace YALCY.Diagnostics;

/// <summary>Process-local, credential-free counters. Times measure software work, not lamp response.</summary>
internal static class PerformanceCounters
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static long _valid, _invalid, _commands, _coalesced, _packetTicks, _maxPacketTicks, _dispatchTicks, _lastPacket;
    internal static void ValidPacket(long elapsedTicks)
    {
        Interlocked.Increment(ref _valid);
        Interlocked.Add(ref _packetTicks, elapsedTicks);
        Interlocked.Exchange(ref _lastPacket, Stopwatch.GetTimestamp());
        long previous;
        do { previous = Interlocked.Read(ref _maxPacketTicks); if (elapsedTicks <= previous) break; }
        while (Interlocked.CompareExchange(ref _maxPacketTicks, elapsedTicks, previous) != previous);
    }
    internal static void InvalidPacket() => Interlocked.Increment(ref _invalid);
    internal static void Command(long elapsedTicks) { Interlocked.Increment(ref _commands); Interlocked.Add(ref _dispatchTicks, elapsedTicks); }
    internal static void StageKitCoalesced() => Interlocked.Increment(ref _coalesced);
    internal static Snapshot Read(int stageKitPending = 0)
    {
        var valid = Interlocked.Read(ref _valid);
        var commands = Interlocked.Read(ref _commands);
        var last = Interlocked.Read(ref _lastPacket);
        double ToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        return new Snapshot(Clock.Elapsed.TotalSeconds, valid, Interlocked.Read(ref _invalid), commands,
            valid == 0 ? 0 : ToMs(Interlocked.Read(ref _packetTicks)) / valid,
            ToMs(Interlocked.Read(ref _maxPacketTicks)), commands == 0 ? 0 : ToMs(Interlocked.Read(ref _dispatchTicks)) / commands,
            last == 0 ? null : ToMs(Stopwatch.GetTimestamp() - last), stageKitPending,
            Interlocked.Read(ref _coalesced), GC.GetTotalMemory(false), OutputWorkerMetrics.Read(), YALCY.Lighting.PatternScheduler.Read());
    }
    internal static string Export(int stageKitPending = 0)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YALCY", "Diagnostics");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"metrics-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(Read(stageKitPending), new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }
    internal sealed record Snapshot(double UptimeSeconds, long ValidPackets, long InvalidPackets, long Commands,
        double MeanPacketProcessingMs, double MaxPacketProcessingMs, double MeanCommandDispatchMs, double? LastPacketAgeMs,
        int StageKitPending, long StageKitCoalesces, long ManagedHeapBytes, OutputWorkerMetrics.Snapshot[] Outputs, YALCY.Lighting.PatternScheduler.Snapshot Scheduler);
}
