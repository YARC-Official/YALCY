using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using YALCY.Diagnostics;
using YALCY.Udp;

namespace YALCY.Lighting;

// A run owns its token and cue generation; restarting a primitive never revives old work.
internal sealed class PatternRun
{
    private readonly CancellationTokenSource _source = new();
    private readonly object _gate = new();
    private bool _finished;
    public CancellationToken Token { get; }
    public long Generation { get; }
    public PatternRun(long generation) { Generation = generation; Token = _source.Token; }
    public void Stop()
    {
        lock (_gate)
        {
            if (_finished) return;
            _source.Cancel();
            _source.Dispose();
            _finished = true;
        }
    }
    public void Publish(LightingCommand command, byte value) => LightingOutput.PublishForCue(command, value, Generation, Token);
}

public class BeatPattern : LightingPattern
{
    private readonly bool _continuous;
    private readonly (LightingCommand color, byte data)[] _patternList;
    private readonly float _cyclesPerBeat;
    private readonly long _generation = LightingOutput.CueGeneration;
    private PatternRun? _run;
    public BeatPattern((LightingCommand, byte)[] patternList, float cyclesPerBeat, bool continuous = true)
    {
        _continuous = continuous;
        _patternList = patternList;
        _cyclesPerBeat = cyclesPerBeat;
    }
    public override void Enable()
    {
        KillSelf();
        if (_patternList.Length == 0 || !float.IsFinite(_cyclesPerBeat) || _cyclesPerBeat <= 0) return;
        var run = new PatternRun(_generation);
        _run = run;
        _ = Task.Run(() => RunAsync(run));
    }
    private async Task RunAsync(PatternRun run)
    {
        try
        {
            await PatternClock.RunAsync(run, _patternList, _continuous, () =>
            {
                var bpm = UdpIntake.BeatsPerMinute.Value;
                var seconds = float.IsFinite(bpm) && bpm > 0 ? 60.0 / bpm : 0.5;
                return seconds / (_patternList.Length * (double)_cyclesPerBeat);
            });
        }
        finally { run.Stop(); }
    }
    public override void KillSelf() => Interlocked.Exchange(ref _run, null)?.Stop();
}

public class ListenPattern : LightingPattern
{
    private readonly ListenTypes _listenType;
    private readonly (LightingCommand color, byte data)[] _patternList;
    private readonly bool _flash;
    private readonly bool _inverse;
    private readonly object _gate = new();
    private readonly Dictionary<LightingCommand, long> _flashVersions = new();
    private int _patternIndex;
    private long _nextFlashVersion;
    private readonly long _generation = LightingOutput.CueGeneration;
    private PatternRun? _run;

    public ListenPattern((LightingCommand, byte)[] patternList, ListenTypes listenType, bool flash = false, bool inverse = false)
    {
        _flash = flash;
        _patternList = patternList;
        _listenType = listenType;
        _inverse = inverse;
    }
    public override void Enable()
    {
        KillSelf();
        if (_patternList.Length == 0) return;
        lock (_gate)
        {
            _run = new PatternRun(_generation);
            _patternIndex = 0;
            UdpIntake.OnBeat += HandleBeatlineEvent;
            UdpIntake.OnKeyFrame += HandleKeyFrameEvent;
            UdpIntake.OnDrum += HandleDrumEvent;
            if (!_inverse) return;
            _run.Publish(_patternList[0].color, _patternList[0].data);
            _patternIndex = 1 % _patternList.Length;
        }
    }
    private void HandleBeatlineEvent(byte eventName)
    {
        if (((_listenType & ListenTypes.MajorBeat) != 0 && eventName == (byte)UdpIntake.BeatByte.Measure) ||
            ((_listenType & ListenTypes.MinorBeat) != 0 && eventName == (byte)UdpIntake.BeatByte.Strong)) ProcessEvent();
    }
    private void HandleDrumEvent(byte eventName)
    {
        if ((_listenType & ListenTypes.RedFretDrums) != 0 && (eventName & (byte)UdpIntake.DrumNotesByte.RedDrum) != 0) ProcessEvent();
    }
    public void HandleKeyFrameEvent(byte eventName)
    {
        if ((_listenType & ListenTypes.Next) != 0 && eventName == (byte)UdpIntake.KeyFrameByte.KeyframeNext) ProcessEvent();
    }
    private void ProcessEvent()
    {
        lock (_gate)
        {
            var run = _run;
            if (run == null || run.Token.IsCancellationRequested) return;
            var step = _patternList[_patternIndex];
            _patternIndex = (_patternIndex + 1) % _patternList.Length;
            run.Publish(step.color, _inverse ? None : step.data);
            if (_flash)
            {
                var version = ++_nextFlashVersion;
                _flashVersions[step.color] = version;
                _ = EndFlashAsync(run, step.color, _inverse ? step.data : None, version);
            }
        }
    }
    private async Task EndFlashAsync(PatternRun run, LightingCommand color, byte value, long version)
    {
        try
        {
            await PatternScheduler.DelayAsync(TimeSpan.FromMilliseconds(200), run.Token).ConfigureAwait(false);
            lock (_gate)
            {
                // An overlapping flash of the same bank supersedes the previous off edge.
                if (!ReferenceEquals(_run, run) || !_flashVersions.TryGetValue(color, out var current) || current != version) return;
                _flashVersions.Remove(color);
                run.Publish(color, value);
            }
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write(LogLevel.Error, "Lighting", $"Flash failed: {ex.Message}"); }
    }
    public override void KillSelf()
    {
        lock (_gate)
        {
            _run?.Stop();
            _run = null;
            _flashVersions.Clear();
            UdpIntake.OnBeat -= HandleBeatlineEvent;
            UdpIntake.OnKeyFrame -= HandleKeyFrameEvent;
            UdpIntake.OnDrum -= HandleDrumEvent;
        }
    }
}

public class TimedPattern : LightingPattern
{
    private readonly float _seconds;
    private readonly (LightingCommand color, byte data)[] _patternList;
    private readonly long _generation = LightingOutput.CueGeneration;
    private PatternRun? _run;
    public TimedPattern((LightingCommand, byte)[] patternList, float seconds)
    {
        _seconds = seconds;
        _patternList = patternList;
    }
    public override void Enable()
    {
        KillSelf();
        if (_patternList.Length == 0 || !float.IsFinite(_seconds) || _seconds <= 0) return;
        var run = new PatternRun(_generation);
        _run = run;
        _ = RunAsync(run);
    }
    private async Task RunAsync(PatternRun run)
    {
        try { await PatternClock.RunAsync(run, _patternList, true, () => _seconds / (double)_patternList.Length); }
        finally { run.Stop(); }
    }
    public override void KillSelf() => Interlocked.Exchange(ref _run, null)?.Stop();
}

internal static class PatternClock
{
    internal static async Task RunAsync(PatternRun run, (LightingCommand color, byte data)[] pattern, bool repeat, Func<double> secondsPerStep)
    {
        var clock = Stopwatch.StartNew();
        double deadline = 0;
        var index = 0;
        try
        {
            while (!run.Token.IsCancellationRequested)
            {
                var step = pattern[index];
                run.Publish(step.color, step.data);
                if (++index == pattern.Length)
                {
                    if (!repeat) break;
                    index = 0;
                }
                var interval = Math.Clamp(secondsPerStep() * 1000, 1, 60000);
                if (!double.IsFinite(interval)) interval = 500;
                deadline += interval;
                var now = clock.Elapsed.TotalMilliseconds;
                // Do not burst obsolete steps if the process was suspended or badly delayed.
                if (deadline <= now) deadline = now + interval;
                await PatternScheduler.DelayAsync(TimeSpan.FromMilliseconds(Math.Max(1, deadline - now)), run.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write(LogLevel.Error, "Lighting", $"Pattern failed: {ex.Message}"); }
    }
}
