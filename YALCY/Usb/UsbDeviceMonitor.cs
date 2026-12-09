using YALCY.Lighting;
using YALCY.Diagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using HidSharp;
using HidSharp.Experimental;
using YALCY.ViewModels;

namespace YALCY.Usb;

public class UsbDeviceMonitor
{
    private DeviceList _list = DeviceList.Local; //complete device list

    private static readonly object DeviceStateLock = new();
    private static readonly object HidIoLock = new();
    private static readonly Dictionary<string, HidStream> HidStreams = new();
    private static readonly Dictionary<string, long> HidRetryAfter = new();
    private readonly SemaphoreSlim _updateSemaphore = new(1, 1);
    private CancellationTokenSource? _updateCts;
    private EventHandler<DeviceListChangedEventArgs>? _changedHandler;

    private static List<HidDevice> _previousHidDevices = new();
    private static List<SerialDevice> _previousSerialDevices = new();
    private static List<BleDevice> _previousBLEDevices = new();

    private static List<HidDevice> _connectedHidDevices = new();
    private static List<SerialDevice> _connectedSerialDevices = new();
    private static List<BleDevice> _connectedBLEDevices = new();

    private static List<int> _connectedXInputStageKitIndices = new();

    public static Action<Device> DeviceInserted;
    public static Action<Device> DeviceRemoved;
    public static Action<SerialDevice> SerialDeviceAdded;

    private MainWindowViewModel? _mainViewModel;
    private volatile bool _isRunning;

    public void StartUsbDeviceMonitor(MainWindowViewModel? viewModel = null)
    {
        if (viewModel != null)
        {
            _mainViewModel = viewModel;
        }

        if (_mainViewModel != null)
        {
            //visual list
            DeviceInserted += _mainViewModel.OnDeviceInserted;
            DeviceRemoved += _mainViewModel.OnDeviceRemoved;
        }

        //actual device list
        _changedHandler = (sender, e) => OnDeviceListChanged();
        _list.Changed += _changedHandler;

        _isRunning = true;
        OnDeviceListChanged();
    }

    public void StopUsbDeviceMonitor()
    {
        if (!_isRunning) return;
        _isRunning = false;

        if (_mainViewModel != null)
        {
            DeviceInserted -= _mainViewModel.OnDeviceInserted;
            DeviceRemoved -= _mainViewModel.OnDeviceRemoved;
        }

        if (_changedHandler != null) _list.Changed -= _changedHandler;

        lock (DeviceStateLock)
        {
            _connectedHidDevices.Clear();
            _connectedXInputStageKitIndices.Clear();
        }

        _updateCts?.Cancel();
        _updateCts?.Dispose();
        lock (HidIoLock)
        {
            foreach (var stream in HidStreams.Values) try { stream.Dispose(); } catch { }
            HidStreams.Clear();
            HidRetryAfter.Clear();
        }
    }

    private void OnDeviceListChanged()
    {
        AppLog.Write(LogLevel.Information, "StageKit", "Device list changed, waiting for update...");

        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var token = _updateCts.Token;
        _ = Task.Run(() => RefreshDevicesAsync(token), token);
    }

    private async Task RefreshDevicesAsync(CancellationToken token)
    {
        var acquired = false;
        try
        {
            await _updateSemaphore.WaitAsync(token);
            acquired = true;
            await Task.Delay(300, token); // Give Windows time to update the device list

            var newHidDevices = DeviceList.Local.GetHidDevices().ToList();
            var newSerialDevices = DeviceList.Local.GetSerialDevices().ToList();
            var newBleDevices = DeviceList.Local.GetBleDevices().ToList();

            List<HidDevice> previousHidDevices;
            List<SerialDevice> previousSerialDevices;
            List<BleDevice> previousBleDevices;

            lock (DeviceStateLock)
            {
                previousHidDevices = _previousHidDevices.ToList();
                previousSerialDevices = _previousSerialDevices.ToList();
                previousBleDevices = _previousBLEDevices.ToList();
            }

            var removedSerialDevices = previousSerialDevices
                .Where(oldDev => !newSerialDevices.Any(dev => dev.DevicePath == oldDev.DevicePath))
                .ToList();
            var removedHidDevices = previousHidDevices
                .Where(oldDev => !newHidDevices.Any(dev => dev.DevicePath == oldDev.DevicePath))
                .ToList();
            var removedBleDevices = previousBleDevices
                .Where(oldDev => !newBleDevices.Any(dev => dev.DevicePath == oldDev.DevicePath))
                .ToList();

            var addedSerialDevices = newSerialDevices
                .Where(newDev => !previousSerialDevices.Any(dev => dev.DevicePath == newDev.DevicePath))
                .ToList();
            var addedHidDevices = newHidDevices
                .Where(newDev => !previousHidDevices.Any(dev => dev.DevicePath == newDev.DevicePath))
                .Where(IsStageKitHidDevice)
                .ToList();
            var addedBleDevices = newBleDevices
                .Where(newDev => !previousBleDevices.Any(dev => dev.DevicePath == newDev.DevicePath))
                .ToList();

            lock (DeviceStateLock)
            {
                if (token.IsCancellationRequested || !_isRunning) return;
                _previousHidDevices = newHidDevices;
                _previousSerialDevices = newSerialDevices;
                _previousBLEDevices = newBleDevices;
                _connectedHidDevices = newHidDevices.Where(IsStageKitHidDevice).ToList();
                _connectedSerialDevices = newSerialDevices;
                _connectedBLEDevices = newBleDevices;
            }

            lock (HidIoLock)
            {
                foreach (var device in removedHidDevices)
                {
                    if (HidStreams.Remove(device.DevicePath, out var stream)) try { stream.Dispose(); } catch { }
                    HidRetryAfter.Remove(device.DevicePath);
                }
            }
            var stageKitAdded = addedHidDevices.Count > 0;
#if WINDOWS
            stageKitAdded |= UpdateConnectedXInputStageKits();
#endif
            if (stageKitAdded && !token.IsCancellationRequested && _isRunning)
                _mainViewModel?.StageKitTalker.ReplayCurrentColors();

            if (token.IsCancellationRequested)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var oldDev in removedSerialDevices)
                {
                    AppLog.Write(LogLevel.Information, "StageKit", "Serial device removed");
                    DeviceRemoved?.Invoke(oldDev);
                }

                foreach (var oldDev in removedHidDevices)
                {
                    AppLog.Write(LogLevel.Information, "StageKit", "HID device removed");
                    DeviceRemoved?.Invoke(oldDev);
                }

                foreach (var oldDev in removedBleDevices)
                {
                    AppLog.Write(LogLevel.Information, "StageKit", "BLE device removed");
                    DeviceRemoved?.Invoke(oldDev);
                }

                foreach (var newDev in addedSerialDevices)
                {
                    AppLog.Write(LogLevel.Information, "StageKit", "Serial device added");
                    SerialDeviceAdded?.Invoke(newDev); //this is mostly for the serial talker watch dog
                    DeviceInserted?.Invoke(newDev);
                }

                foreach (var newDev in addedHidDevices)
                {
                    AppLog.Write(LogLevel.Information, "StageKit", "HID device added");
                    DeviceInserted?.Invoke(newDev);
                }

                foreach (var newDev in addedBleDevices)
                {
                    AppLog.Write(LogLevel.Information, "StageKit", "BLE device added");
                    DeviceInserted?.Invoke(newDev);
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Swallow cancellations caused by device churn.
        }
        finally
        {
            if (acquired)
            {
                _updateSemaphore.Release();
            }
        }
    }

    public static void SendReport(LightingCommand commandId, byte parameter)
    {
#if WINDOWS
        List<int> stageKitIndices;
        lock (DeviceStateLock)
        {
            stageKitIndices = _connectedXInputStageKitIndices.ToList();
        }

        foreach (var stageKitIndex in stageKitIndices)
        {
            SendXInputStageKitReport(stageKitIndex, parameter, (byte)commandId);
        }
#endif

        List<HidDevice> hidDevices;
        lock (DeviceStateLock)
        {
            hidDevices = _connectedHidDevices.ToList();
        }

        foreach (var device in hidDevices)
        {
            if (!IsStageKitHidDevice(device))
            {
                continue;
            }

            var report = new byte[4];
            report[0] = 0x01;
            report[1] = 0x5A;
            report[2] = parameter;
            report[3] = (byte)commandId;

            lock (HidIoLock)
            {
                var path = device.DevicePath;
                if (commandId != LightingCommand.DisableAll && HidRetryAfter.TryGetValue(path, out var retry) && Environment.TickCount64 < retry) continue;
                try
                {
                    if (!HidStreams.TryGetValue(path, out var stream))
                    {
                        stream = device.Open();
                        HidStreams[path] = stream;
                        stream.WriteTimeout = 500;
                    }
                    stream.Write(report);
                    HidRetryAfter.Remove(path);
                }
                catch (Exception ex)
                {
                    if (HidStreams.Remove(path, out var failedStream)) try { failedStream.Dispose(); } catch { }
                    HidRetryAfter[path] = Environment.TickCount64 + 1000;
                    AppLog.Write(LogLevel.Error, "StageKit", $"HID report failed; will retry: {ex.Message}");
                }
            }
        }
    }

    private static bool IsStageKitHidDevice(HidDevice device)
    {
        return (device.VendorID == 0x1209 && device.ProductID == 0x2882 && device.ReleaseNumberBcd == 0x0900)
               || (device.VendorID == 0x0E6F && device.ProductID == 0x0103);
    }
#if WINDOWS
    private const byte XInputDeviceSubtypeStageKit = 0x09;
    private const int XInputSuccess = 0;
    private const int XInputMaxControllers = 4;

    private bool UpdateConnectedXInputStageKits()
    {
        AppLog.Write(LogLevel.Debug, "StageKit", "Updating connected XInput Stage Kits...");
        var stageKitIndices = new List<int>();

        for (var controllerIndex = 0; controllerIndex < XInputMaxControllers; controllerIndex++)
        {
            var capabilities = new XINPUT_CAPABILITIES();
            var result = XInputGetCapabilities(controllerIndex, 0, ref capabilities);

            if (result == XInputSuccess && capabilities.SubType == XInputDeviceSubtypeStageKit)
            {
                stageKitIndices.Add(controllerIndex);
            }
        }

        lock (DeviceStateLock)
        {
            var added = stageKitIndices.Except(_connectedXInputStageKitIndices).Any();
            _connectedXInputStageKitIndices = stageKitIndices;
            return added;
        }
    }

    private static void SendXInputStageKitReport(int controllerIndex, byte parameter, byte commandId)
    {
        var report = new XINPUT_VIBRATION
        {
            wLeftMotorSpeed = (ushort)(parameter << 8),
            wRightMotorSpeed = (ushort)(commandId << 8)
        };
        XInputSetState(controllerIndex, ref report);
    }

    [DllImport("XInput1_4.dll", EntryPoint = "XInputSetState")]
    private static extern int XInputSetState(int dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [DllImport("XInput1_4.dll", EntryPoint = "XInputGetCapabilities")]
    private static extern int XInputGetCapabilities(
        int dwUserIndex,
        uint dwFlags,
        ref XINPUT_CAPABILITIES pCapabilities);

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_CAPABILITIES
    {
        public byte Type;
        public byte SubType;
        public ushort Flags;
        public XINPUT_GAMEPAD Gamepad;
        public XINPUT_VIBRATION Vibration;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }
#endif
}
