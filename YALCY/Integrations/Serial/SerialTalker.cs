using YALCY.Lighting;
using YALCY.Diagnostics;
using System;
using Dmx.Net.Controllers;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using HidSharp;
using YALCY.Integrations;
using YALCY.Usb;
using YALCY.ViewModels;
using YALCY.Views.Components;
#if LINUX || MACOS
using System.Linq;
#endif
using Timer = System.Timers.Timer;
namespace YALCY.Integrations.Serial;

public class SerialTalker: IDisposable
{
    //private DmxTimer timer;
    private OpenDmxController controller;
    // DMX spec says 44 updates per second is the max
    private Timer? _timer;
    private MainWindowViewModel? _mainViewModel;
    private volatile bool SerialEnabled;
    private OutputCommandWorker? _cueWorker;
    private readonly ManualStrobeFlasher _manualStrobeFlasher = new(ex => AppLog.Write(LogLevel.Error, "Serial", $"Serial manual strobe error: {ex.Message}"));

    // Beats and keyframes arrive as one-packet pulses, often between frames; these hold each one for long
    // enough to be sent. Fed on every packet, read once per frame.
    private readonly PulseHold _beatLine = new(value => value <= 2, maxPending: 1);
    private readonly PulseHold _keyFrame = new(value => value != 0, maxPending: 4);
    private Action<byte[]>? _packetProcessedHandler;
    private Udp.UdpIntake? _udpIntake;

    public void EnableSerialTalker(bool isEnabled, MainWindowViewModel? viewModel = null)
    {
        if (viewModel != null)
        {
            _mainViewModel = viewModel;
        }

        if (_mainViewModel == null)
        {
            AppLog.Write(LogLevel.Warning, "Serial", "SerialTalker: No ViewModel provided and none cached.");
            return;
        }

        SerialEnabled = isEnabled;
        if (SerialEnabled)
        {
            _cueWorker?.StopAsync().GetAwaiter().GetResult();
            _timer?.Stop(); _timer?.Dispose(); _timer = null;
            controller?.Dispose();
            StatusFooter.UpdateStatus("Serial", IntegrationStatus.Connected);

            // This runs again when a serial device is added, so drop any earlier subscription first
            UnsubscribePulses();
            var udpIntake = _mainViewModel.UdpIntake;
            _udpIntake = udpIntake;
            _packetProcessedHandler = _ =>
            {
                _beatLine.Add(udpIntake.Beat.Value);
                _keyFrame.Add(udpIntake.Keyframe.Value);
            };
            _udpIntake.PacketProcessed += _packetProcessedHandler;

            controller = new OpenDmxController();

            try
            {
#if LINUX || MACOS
                var devicePath = GetLinuxSerialDevicePath();
                if (string.IsNullOrWhiteSpace(devicePath))
                {
                    _mainViewModel.SerialMessage = "Error: No serial devices found for DMX output.";
                    StatusFooter.UpdateStatus("Serial", IntegrationStatus.Error,
                        "No serial device was found for DMX output. Connect the USB DMX adapter and check device permissions. Waiting for a device to be added.");
                    UsbDeviceMonitor.SerialDeviceAdded += SerialDeviceAdded;
                    return;
                }

                controller.Open(devicePath);
#else
                controller.Open(0);
#endif
                UsbDeviceMonitor.SerialDeviceAdded -= SerialDeviceAdded;  //disable the watchdog.

                _timer = new Timer(1000.0 / OutputRefreshRates.SerialDmx);
                _timer.Elapsed += (sender, e) => Sender();
                _timer.Start();
                (_cueWorker ??= new OutputCommandWorker("Serial", OnStageKitEvent)).Start();
            }
            catch (Exception e)
            {
                _mainViewModel.SerialMessage = $"Error: {e.Message}";
                StatusFooter.UpdateStatus("Serial", IntegrationStatus.Error,
                    $"Could not open or start the serial DMX controller: {e.GetType().Name}: {e.Message} Check the adapter connection, driver, and whether another application is using it.");
                UsbDeviceMonitor.SerialDeviceAdded += SerialDeviceAdded;  //start the watchdog.
            }
        }
        else
        {
            Dispose();
        }
    }

    private void OnStageKitEvent(LightingCommand commandId, byte parameter)
    {
        if (_mainViewModel == null) return;

        if (!SerialEnabled || controller == null || !controller.IsOpen)
        {
            // Don't try to reopen here - the SerialDeviceAdded watchdog handles reconnection.
            return;
        }
        {
            switch (commandId)
            {
                case LightingCommand.BlueLeds:
                    for (int i = 0; i < 8; i++)
                    {
                        if (_mainViewModel.BlueChannels.Channel != null && i < _mainViewModel.BlueChannels.Channel.Length && _mainViewModel.BlueChannels.Channel[i] is >= 1 and <= 512)
                        {
                            controller.SetChannel(_mainViewModel.BlueChannels.Channel[i], (byte)((parameter & (1 << i)) != 0 ? 255 : 0));
                        }
                    }

                    break;

                case LightingCommand.GreenLeds:
                    for (int i = 0; i < 8; i++)
                    {
                        if (_mainViewModel.GreenChannels.Channel != null && i < _mainViewModel.GreenChannels.Channel.Length && _mainViewModel.GreenChannels.Channel[i] is >= 1 and <= 512)
                        {
                            controller.SetChannel(_mainViewModel.GreenChannels.Channel[i], (byte)((parameter & (1 << i)) != 0 ? 255 : 0));
                        }
                    }

                    break;

                case LightingCommand.YellowLeds:
                    for (int i = 0; i < 8; i++)
                    {
                        if (_mainViewModel.YellowChannels.Channel != null && i < _mainViewModel.YellowChannels.Channel.Length && _mainViewModel.YellowChannels.Channel[i] is >= 1 and <= 512)
                        {
                            controller.SetChannel(_mainViewModel.YellowChannels.Channel[i], (byte)((parameter & (1 << i)) != 0 ? 255 : 0));
                        }
                    }

                    break;

                case LightingCommand.RedLeds:
                    for (int i = 0; i < 8; i++)
                    {
                        if (_mainViewModel.RedChannels.Channel != null && i < _mainViewModel.RedChannels.Channel.Length && _mainViewModel.RedChannels.Channel[i] is >= 1 and <= 512)
                        {
                            controller.SetChannel(_mainViewModel.RedChannels.Channel[i], (byte)((parameter & (1 << i)) != 0 ? 255 : 0));
                        }
                    }

                    break;

                case LightingCommand.FogOn:
                    SetChannels(_mainViewModel.FogChannels.Channel, 255);
                    break;

                case LightingCommand.FogOff:
                    SetChannels(_mainViewModel.FogChannels.Channel, 0);
                    break;

                case LightingCommand.StrobeOff:
                    _manualStrobeFlasher.Stop(SetStrobeChannelsForManualFlashAsync);
                    SetStrobeChannels(0);
                    break;

                case LightingCommand.StrobeSlow:
                    HandleStrobeCommand(commandId, 4);
                    break;

                case LightingCommand.StrobeMedium:
                    HandleStrobeCommand(commandId, 6);
                    break;

                case LightingCommand.StrobeFast:
                    HandleStrobeCommand(commandId, 8);
                    break;

                case LightingCommand.StrobeFastest:
                    HandleStrobeCommand(commandId, 10);
                    break;

                case LightingCommand.DisableAll:
                    _manualStrobeFlasher.Stop(SetStrobeChannelsForManualFlashAsync);
                    ClearAllOutputChannels();
                    break;
            }
        }
    }

    private void HandleStrobeCommand(LightingCommand commandId, int commandMultiplier)
    {
        if (_mainViewModel == null) return;

        if (_mainViewModel.SerialStrobeMode == StrobeOutputModes.ManualFlash)
        {
            _manualStrobeFlasher.Start(
                commandId,
                Udp.UdpIntake.BeatsPerMinute.Value,
                SetStrobeChannelsForManualFlashAsync);
            return;
        }

        _manualStrobeFlasher.Stop(SetStrobeChannelsForManualFlashAsync);
        SetStrobeChannels(StrobeDmxFromBpm(Udp.UdpIntake.BeatsPerMinute.Value, commandMultiplier));
    }

    private Task SetStrobeChannelsForManualFlashAsync(bool isOn, CancellationToken cancellationToken)
    {
        var allowFlash = isOn && !LightingOutput.IsOutputSuppressed;
        SetStrobeChannels(allowFlash ? (byte)255 : (byte)0);
        return Task.CompletedTask;
    }

    private void SetStrobeChannels(byte value)
    {
        SetChannels(_mainViewModel?.StrobeChannels.Channel, value);
    }

    private void SetChannels(int[]? channels, byte value)
    {
        if (channels == null || controller == null || !controller.IsOpen)
        {
            return;
        }

        for (int i = 0; i < channels.Length; i++)
        {
            var channel = channels[i];
            if (channel is >= 1 and <= 512)
            {
                controller.SetChannel(channel, value);
            }
        }
    }

    private void ClearAllOutputChannels()
    {
        if (controller == null || !controller.IsOpen)
        {
            return;
        }

        for (var channel = 1; channel <= 512; channel++)
        {
            controller.SetChannel(channel, 0);
        }
    }

    private static byte StrobeDmxFromBpm(float bpm, int speed)
    {
        if (!float.IsFinite(bpm) || bpm <= 0) return 0;
        var f = bpm * speed / 60.0;
        if (f <= 0) return 0;
        if (f > 25.0) f = 25.0;
        return (byte)Math.Round((f / 25.0) * 255.0);
    }

    private void SetMappedChannel(int channel, byte value)
    {
        if (channel is >= 1 and <= 512) controller.SetChannel(channel, value);
    }

    private void Sender()
    {
        if (!SerialEnabled || controller == null || !controller.IsOpen || _mainViewModel == null)
        {
            return;
        }

        var udpIntake = _mainViewModel.UdpIntake;

        if (LightingOutput.IsOutputSuppressed)
        {
            // Don't let pulses from during the blackout fire once it ends
            _beatLine.Clear();
            _keyFrame.Clear();
            controller.ClearBuffer();
            controller.WriteSafe();
            return;
        }

        SetMappedChannel(_mainViewModel.GuitarNoteChannelSetting.Value, udpIntake.CurrentGuitarNotes.Value);
        SetMappedChannel(_mainViewModel.BassNoteChannelSetting.Value, udpIntake.CurrentBassNotes.Value);
        SetMappedChannel(_mainViewModel.DrumNoteChannelSetting.Value, udpIntake.CurrentDrumNotes.Value);
        SetMappedChannel(_mainViewModel.VocalsNoteChannelSetting.Value, (byte)udpIntake.CurrentVocalNote.Value);
        SetMappedChannel(_mainViewModel.Harmony0NoteChannelSetting.Value, (byte)udpIntake.CurrentHarmony0Note.Value);
        SetMappedChannel(_mainViewModel.Harmony1NoteChannelSetting.Value, (byte)udpIntake.CurrentHarmony1Note.Value);
        SetMappedChannel(_mainViewModel.Harmony2NoteChannelSetting.Value, (byte)udpIntake.CurrentHarmony2Note.Value);

        SetMappedChannel(_mainViewModel.BpmChannelSetting.Value, (byte)Udp.UdpIntake.BeatsPerMinute.Value);
        SetMappedChannel(_mainViewModel.KeyFrameChannelSetting.Value, _keyFrame.NextFrame());
        SetMappedChannel(_mainViewModel.VenueSizeSetting.Value, Udp.UdpIntake.Venue.Value);
        SetMappedChannel(_mainViewModel.CueChangeChannelSetting.Value, udpIntake.LightingCue.Value);
        SetMappedChannel(_mainViewModel.PostProcessingChannelSetting.Value, udpIntake.PostProcessing.Value);
        SetMappedChannel(_mainViewModel.PauseStateSetting.Value, udpIntake.Paused.Value);
        SetMappedChannel(_mainViewModel.BeatLineChannelSetting.Value, _beatLine.NextFrame());
        SetMappedChannel(_mainViewModel.CurrentSingalongSetting.Value, udpIntake.Singalong.Value);
        SetMappedChannel(_mainViewModel.CurrentSpotlightSetting.Value, udpIntake.Spotlight.Value);
        SetMappedChannel(_mainViewModel.SongSectionSetting.Value, udpIntake.CurrentSongSection.Value);
        SetMappedChannel(_mainViewModel.BonusEffectChannelSetting.Value, (byte)(udpIntake.BonusEffect.Value ? 255 : 0));
        SetMappedChannel(_mainViewModel.CurrentSceneSetting.Value, udpIntake.CurrentScene.Value);

        var channels = _mainViewModel.MasterDimmerSettings.Channel;
        var values = _mainViewModel.MasterDimmerValues.Channel;
        if (channels != null && values != null)
        {
            for (int i = 0; i < Math.Min(channels.Length, values.Length); i++)
            {
                if (channels[i] >= 1 && channels[i] <= 512)
                    controller.SetChannel(channels[i], (byte)Math.Clamp(values[i], 0, 255));
            }
        }

        controller.WriteSafe();
    }

    private void UnsubscribePulses()
    {
        if (_udpIntake != null && _packetProcessedHandler != null)
        {
            _udpIntake.PacketProcessed -= _packetProcessedHandler;
        }

        _packetProcessedHandler = null;
        _udpIntake = null;
        _beatLine.Clear();
        _keyFrame.Clear();
    }

    public void Dispose()
    {
        SerialEnabled = false;
        UsbDeviceMonitor.SerialDeviceAdded -= SerialDeviceAdded;
        _timer?.Stop();
        _cueWorker?.StopAsync().GetAwaiter().GetResult();
        UnsubscribePulses();
        _manualStrobeFlasher.Stop(SetStrobeChannelsForManualFlashAsync);
        StatusFooter.UpdateStatus("Serial", IntegrationStatus.Off);
        if (controller != null)
        {
            try { if (controller.IsOpen) { controller.ClearBuffer(); controller.WriteSafe().GetAwaiter().GetResult(); } }
            finally { controller.Dispose(); }
        }
        _timer?.Stop();
        _timer?.Dispose();

        SerialEnabled = false;
        _timer = null;
    }

#if LINUX || MACOS
    private static string? GetLinuxSerialDevicePath()
    {
        var devices = DeviceList.Local.GetSerialDevices().ToList();
        if (devices.Count == 0)
        {
            return null;
        }

        var byIdDevice = devices.FirstOrDefault(device => device.GetFileSystemName().StartsWith("/dev/serial/by-id/", StringComparison.OrdinalIgnoreCase));
        if (byIdDevice != null)
        {
            return byIdDevice.GetFileSystemName();
        }

        var ttyDevice = devices.FirstOrDefault(device => device.GetFileSystemName().StartsWith("/dev/tty", StringComparison.OrdinalIgnoreCase));
        return ttyDevice?.GetFileSystemName() ?? devices[0].GetFileSystemName();
    }
#endif

    private void SerialDeviceAdded(SerialDevice device)
    {
        //When a serial device is added, will try to start again, if the state is enabled.
        EnableSerialTalker(SettingsManager.SerialEnabledSettingIsEnabled, _mainViewModel);
    }
}
