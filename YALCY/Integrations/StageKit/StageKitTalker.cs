using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using YALCY.Diagnostics;
using YALCY.Lighting;
using YALCY.Usb;
using YALCY.Views.Components;

namespace YALCY.Integrations.StageKit;

// Keep normal Stage Kit edges in order. Only collapse to the current bank state when
// hardware cannot keep up; emergency off always clears the pending queue.
public class StageKitTalker
{
    private const int Capacity = 128;
    private readonly Action<LightingCommand, byte> _send;
    private readonly object _gate = new();
    private readonly Queue<(LightingCommand Command, byte Value)> _queue = new();
    private readonly Dictionary<int, (LightingCommand Command, byte Value)> _state = new();
    private Task? _worker;
    private bool _isEnabled;

    public StageKitTalker() : this(UsbDeviceMonitor.SendReport) { }
    internal StageKitTalker(Action<LightingCommand, byte> send) => _send = send;
    internal int PendingCount { get { lock (_gate) return _queue.Count; } }

    public void EnableStageKitTalker(bool isEnabled)
    {
        lock (_gate)
        {
            if (_isEnabled == isEnabled) return;
            _isEnabled = isEnabled;
            if (isEnabled)
            {
                LightingOutput.CommandReceived += OnCommand;
                if (LightingOutput.IsOutputSuppressed) EnqueueLocked(LightingCommand.DisableAll, 0);
            }
            else
            {
                LightingOutput.CommandReceived -= OnCommand;
                EnqueueLocked(LightingCommand.DisableAll, 0);
            }
        }
        StatusFooter.UpdateStatus("StageKit", isEnabled ? IntegrationStatus.Connected : IntegrationStatus.Off);
    }

    internal async Task StopAsync()
    {
        EnableStageKitTalker(false);
        Task? worker;
        lock (_gate) worker = _worker;
        if (worker != null) await worker.ConfigureAwait(false);
    }

    private void OnCommand(LightingCommand command, byte parameter)
    {
        lock (_gate)
            if (_isEnabled) EnqueueLocked(command, parameter);
    }

    private static int Bank(LightingCommand command) => command switch
    {
        LightingCommand.FogOn or LightingCommand.FogOff => 1,
        LightingCommand.StrobeSlow or LightingCommand.StrobeMedium or LightingCommand.StrobeFast or LightingCommand.StrobeFastest or LightingCommand.StrobeOff => 2,
        _ => (int)command
    };

    private void EnqueueLocked(LightingCommand command, byte parameter)
    {
        if (command == LightingCommand.DisableAll)
        {
            _queue.Clear();
            _state.Clear();
            _queue.Enqueue((command, parameter));
        }
        else
        {
            _state[Bank(command)] = (command, parameter);
            if (_queue.Count >= Capacity)
            {
                _queue.Clear();
                // A full-state repair is safer than discarding an arbitrary off edge.
                _queue.Enqueue((LightingCommand.DisableAll, 0));
                foreach (var state in _state.Values) _queue.Enqueue(state);
                PerformanceCounters.StageKitCoalesced();
            }
            else _queue.Enqueue((command, parameter));
        }
        _worker ??= Task.Run(Drain);
    }

    private void Drain()
    {
        while (true)
        {
            (LightingCommand Command, byte Value) next;
            lock (_gate)
            {
                if (_queue.Count == 0) { _worker = null; return; }
                next = _queue.Dequeue();
            }
            if (LightingOutput.IsOutputSuppressed && next.Command != LightingCommand.DisableAll) continue;
            try { _send(next.Command, next.Value); }
            catch (Exception ex) { AppLog.Write(LogLevel.Error, "StageKit", $"Output failed: {ex.Message}"); }
        }
    }
}
