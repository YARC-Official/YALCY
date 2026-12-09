using System;
using System.Threading.Tasks;
using YALCY.Lighting;
using YALCY.Usb;
using YALCY.Views.Components;

namespace YALCY.Integrations.StageKit;

public class StageKitTalker
{
    private readonly OutputCommandWorker _output;
    private readonly object _lifecycle = new();
    private bool _isEnabled;
    private Task _stop = Task.CompletedTask;

    public StageKitTalker() : this(UsbDeviceMonitor.SendReport) { }
    internal StageKitTalker(Action<LightingCommand, byte> send) => _output = new("StageKit", send);
    internal int PendingCount => _output.Read().Pending;
    internal void ReplayCurrentColors() => _output.ReplayColors();

    public void EnableStageKitTalker(bool isEnabled)
    {
        lock (_lifecycle)
        {
            if (_isEnabled == isEnabled) return;
            if (isEnabled)
            {
                _stop.GetAwaiter().GetResult();
                _output.Start();
            }
            else _stop = _output.StopAsync(finalBlackout: true);
            _isEnabled = isEnabled;
        }
        StatusFooter.UpdateStatus("StageKit", isEnabled ? IntegrationStatus.Connected : IntegrationStatus.Off);
    }

    internal Task StopAsync()
    {
        EnableStageKitTalker(false);
        lock (_lifecycle) return _stop;
    }
}
