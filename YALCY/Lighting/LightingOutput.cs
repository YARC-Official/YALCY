using System;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using YALCY.Diagnostics;

namespace YALCY.Lighting;

// Shared command stream. Output enable flags control subscriptions, never cue generation.
public static class LightingOutput
{
    private static int _outputSuppressed;
    private static readonly object DispatchGate = new();
    private static long _cueGeneration;
    private static readonly Dictionary<LightingCommand, byte> ColorState = new();
    private static bool _colorStateKnown;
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

    // Registration and initial snapshot are ordered with publications. Replaying only
    // color state avoids restarting old fog or strobe effects on newly attached hardware.
    internal static void AttachOutput(Action<LightingCommand, byte> handler, bool replayColors = true)
    {
        lock (DispatchGate)
        {
            CommandReceived -= handler;
            CommandReceived += handler;
            if (IsOutputSuppressed) handler(LightingCommand.DisableAll, 0);
            else if (replayColors) ReplayColorsLocked(handler);
        }
    }

    internal static void ReplayColorsTo(Action<LightingCommand, byte> handler)
    {
        lock (DispatchGate)
        {
            if (IsOutputSuppressed) handler(LightingCommand.DisableAll, 0);
            else ReplayColorsLocked(handler);
        }
    }

    private static void ReplayColorsLocked(Action<LightingCommand, byte> handler)
    {
        if (!_colorStateKnown) return;
        if (ColorState.Count == 0) { handler(LightingCommand.DisableAll, 0); return; }
        handler(LightingCommand.BlueLeds, ColorState.GetValueOrDefault(LightingCommand.BlueLeds));
        handler(LightingCommand.GreenLeds, ColorState.GetValueOrDefault(LightingCommand.GreenLeds));
        handler(LightingCommand.YellowLeds, ColorState.GetValueOrDefault(LightingCommand.YellowLeds));
        handler(LightingCommand.RedLeds, ColorState.GetValueOrDefault(LightingCommand.RedLeds));
    }

    private static void DispatchReport(LightingCommand commandId, byte parameter)
    {
        if (commandId == LightingCommand.DisableAll) { ColorState.Clear(); _colorStateKnown = true; }
        else if (OutputCommandWorker.IsColor(commandId)) { ColorState[commandId] = parameter; _colorStateKnown = true; }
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
