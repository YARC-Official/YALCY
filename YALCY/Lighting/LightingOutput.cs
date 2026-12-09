using System;
using System.Threading;
using System.Diagnostics;
using YALCY.Diagnostics;

namespace YALCY.Lighting;

// Shared command stream. Output enable flags control subscriptions, never cue generation.
public static class LightingOutput
{
    private static int _outputSuppressed;
    private static readonly object DispatchGate = new();
    private static long _cueGeneration;
    internal static long CueGeneration => Interlocked.Read(ref _cueGeneration);
    internal static void InvalidateCue() { lock (DispatchGate) Interlocked.Increment(ref _cueGeneration); }
    public static event Action<LightingCommand, byte>? CommandReceived;
    internal static bool IsOutputSuppressed => Volatile.Read(ref _outputSuppressed) != 0;

    public static void Publish(LightingCommand commandId, byte parameter)
    {
        lock (DispatchGate)
        {
            if (!IsOutputSuppressed) DispatchReport(commandId, parameter);
        }
    }

    internal static void PublishForCue(LightingCommand commandId, byte parameter, long generation, CancellationToken token)
    {
        lock (DispatchGate)
        {
            if (!IsOutputSuppressed && generation == _cueGeneration && !token.IsCancellationRequested)
                DispatchReport(commandId, parameter);
        }
    }

    internal static void EnterSafetyBlackout()
    {
        lock (DispatchGate)
        {
            if (Interlocked.Exchange(ref _outputSuppressed, 1) != 0) return;
            Interlocked.Increment(ref _cueGeneration);
            DispatchReport(LightingCommand.DisableAll, 0);
        }
    }

    internal static void ExitSafetyBlackout()
    {
        lock (DispatchGate) Interlocked.Exchange(ref _outputSuppressed, 0);
    }

    public static void Preview(LightingCommand commandId, byte parameter)
    {
        // Hardware previews must obey the same blackout gate as game cues.
        Publish(commandId, parameter);
    }

    private static void DispatchReport(LightingCommand commandId, byte parameter)
    {
        var started = Stopwatch.GetTimestamp();
        var subscribers = CommandReceived?.GetInvocationList();
        if (subscribers != null)
        {
            foreach (var subscriber in subscribers)
            {
                try
                {
                    ((Action<LightingCommand, byte>)subscriber)(commandId, parameter);
                }
                catch (Exception ex)
                {
                    AppLog.Write(LogLevel.Error, "Lighting", $"Lighting command subscriber failed: {ex.Message}");
                }
            }
        }
        PerformanceCounters.Command(Stopwatch.GetTimestamp() - started);
    }
}
