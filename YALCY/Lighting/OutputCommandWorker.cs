using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using YALCY.Diagnostics;

namespace YALCY.Lighting;

// One ordered, bounded mailbox per adapter. No hardware IO while holding the queue lock.
// Preserve ordinary cue edges; coalesce identical adjacent color states only. Under overload
// abandon outdated work and repair the four color banks, with fog/strobe explicitly off.
internal sealed class OutputCommandWorker
{
    internal const int Capacity = 128;
    private readonly object _gate = new();
    private readonly object _lifecycle = new();
    private readonly string _name;
    private readonly Action<LightingCommand, byte> _handle;
    private readonly Queue<Report> _pending = new();
    private readonly Dictionary<LightingCommand, byte> _colors = new();
    private Task? _worker;
    private bool _active;
    private long _accepted, _handled, _coalesced, _dropped, _errors, _totalWait, _maxWait, _totalWork;
    private int _peak;
    private readonly record struct Report(LightingCommand Command, byte Value, long At);

    internal OutputCommandWorker(string name, Action<LightingCommand, byte> handle)
    { _name = name; _handle = handle; OutputWorkerMetrics.Register(name, this); }

    // Call from the adapter's serialized lifecycle, once its transport and state are ready.
    internal void Start(bool replayColors = true)
    {
        lock (_lifecycle)
        {
            Task? previous;
            lock (_gate)
            {
                if (_active) return;
                previous = _worker;
            }
            previous?.GetAwaiter().GetResult();
            lock (_gate) _active = true;
            LightingOutput.AttachOutput(OnCommand, replayColors);
        }
    }

    internal void ReplayColors() => LightingOutput.ReplayColorsTo(OnCommand);

    // Wait before disposing the transport. A final local blackout is optional for adapters
    // that already implement their own disable/restore behavior.
    internal Task StopAsync(bool finalBlackout = false)
    {
        lock (_lifecycle)
        {
            lock (_gate)
            {
                if (!_active) return _worker ?? Task.CompletedTask;
                _active = false;
                _dropped += _pending.Count;
                _pending.Clear(); _colors.Clear();
                if (finalBlackout) AddLocked(LightingCommand.DisableAll, 0);
            }
            LightingOutput.CommandReceived -= OnCommand;
            lock (_gate) return _worker ?? Task.CompletedTask;
        }
    }

    private void OnCommand(LightingCommand command, byte value)
    {
        lock (_gate)
        {
            if (!_active) return;
            _accepted++;
            if (command == LightingCommand.DisableAll)
            {
                _dropped += _pending.Count;
                _pending.Clear(); _colors.Clear();
                AddLocked(command, 0);
                return;
            }
            if (LightingOutput.IsOutputSuppressed) { _dropped++; return; }
            if (IsColor(command)) _colors[command] = value;
            if (_pending.Count != 0 && IsColor(command))
            {
                // Only compare the last enqueued report, not the last sent report: intermediate
                // changes and deliberate off/on edges must still be observed.
                if (_last.Command == command && _last.Value == value) { _coalesced++; return; }
            }
            if (_pending.Count >= Capacity)
            {
                _dropped += _pending.Count + (IsColor(command) ? 0 : 1);
                _pending.Clear();
                if (_name == "StageKit") PerformanceCounters.StageKitCoalesced();
                AddLocked(LightingCommand.DisableAll, 0);
                foreach (var pair in _colors) AddLocked(pair.Key, pair.Value);
                return;
            }
            AddLocked(command, value);
        }
    }

    private Report _last;
    private void AddLocked(LightingCommand command, byte value)
    {
        _last = new Report(command, value, Stopwatch.GetTimestamp());
        _pending.Enqueue(_last);
        _peak = Math.Max(_peak, _pending.Count);
        _worker ??= Task.Run(Drain);
    }

    private void Drain()
    {
        while (true)
        {
            Report report;
            lock (_gate)
            {
                if (_pending.Count == 0) { _worker = null; return; }
                report = _pending.Dequeue();
                if (LightingOutput.IsOutputSuppressed && report.Command != LightingCommand.DisableAll)
                { _dropped++; continue; }
            }
            var started = Stopwatch.GetTimestamp();
            bool failed = false;
            try { _handle(report.Command, report.Value); }
            catch (Exception ex)
            {
                failed = true;
                AppLog.Write(LogLevel.Error, _name, $"Cue worker failed: {ex.Message}");
            }
            var finished = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                _handled++; if (failed) _errors++;
                var wait = started - report.At;
                _totalWait += wait; _maxWait = Math.Max(_maxWait, wait); _totalWork += finished - started;
            }
        }
    }

    internal static bool IsColor(LightingCommand command) => command is LightingCommand.BlueLeds or LightingCommand.RedLeds or LightingCommand.GreenLeds or LightingCommand.YellowLeds;
    internal OutputWorkerMetrics.Snapshot Read()
    {
        lock (_gate)
        {
            double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
            return new(_name, _active, _pending.Count, _peak, _accepted, _handled, _coalesced, _dropped, _errors,
                _handled == 0 ? 0 : Ms(_totalWait) / _handled, Ms(_maxWait), _handled == 0 ? 0 : Ms(_totalWork) / _handled);
        }
    }
}
