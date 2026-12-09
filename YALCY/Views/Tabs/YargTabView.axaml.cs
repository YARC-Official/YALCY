using YALCY.Lighting;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Input;
using YALCY.Views.Components;
using YALCY.Views.Windows;
using Avalonia.Interactivity;
using YALCY.ViewModels;
using YALCY.Diagnostics;
using Avalonia.Threading;

namespace YALCY.Views.Tabs;

public partial class YargTabView : UserControl
{
    private static LedVisualizerWindow? _allDetachedWindow;
    private static StrobeVisualizerWindow? _allStrobeWindow;
    private static bool _isAppClosing;
    
    private LedVisualizerWindow? _detachedWindow;
    private StrobeVisualizerWindow? _strobeVisualizerWindow;
    private CancellationTokenSource? _testAnimationCts;
    
    public static void CloseAllDetachedWindows()
    {
        _isAppClosing = true;

        if (_allDetachedWindow != null)
        {
            var win = _allDetachedWindow;
            _allDetachedWindow = null;
            try
            {
                win.Close();
            }
            catch (Exception) { }
        }
        
        if (_allStrobeWindow != null)
        {
            var win = _allStrobeWindow;
            _allStrobeWindow = null;
            try
            {
                win.Close();
            }
            catch (Exception) { }
        }

        StageKitStatusWindow.CloseActiveInstance();
        _isAppClosing = false;
    }

    private void OnDataGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Button)
        {
            e.Handled = true;
        }
    }

    private readonly DispatcherTimer _performanceTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _previousPacketCount;
    private long _previousSample = Environment.TickCount64;

    public YargTabView()
    {
        InitializeComponent();
        _performanceTimer.Tick += (_, _) => RefreshPerformance();
        AttachedToVisualTree += (_, _) => _performanceTimer.Start();
        DetachedFromVisualTree += (_, _) => _performanceTimer.Stop();
    }

    private void RefreshPerformance()
    {
        if (!IsVisible) return;
        var metrics = PerformanceCounters.Read((DataContext as MainWindowViewModel)?.StageKitTalker.PendingCount ?? 0);
        var now = Environment.TickCount64;
        var hz = (metrics.ValidPackets - _previousPacketCount) * 1000.0 / Math.Max(1, now - _previousSample);
        _previousSample = now;
        _previousPacketCount = metrics.ValidPackets;
        PerformanceSummary.Text = $"UDP {hz:F1} Hz | {metrics.ValidPackets:N0} valid / {metrics.InvalidPackets:N0} invalid | packet work {metrics.MeanPacketProcessingMs:F2} ms avg | dispatch {metrics.MeanCommandDispatchMs:F2} ms avg | Stage Kit queue {metrics.StageKitPending} | heap {metrics.ManagedHeapBytes / 1048576.0:F1} MiB | scheduler {metrics.Scheduler.Pending} pending, {metrics.Scheduler.MeanLateMs:F1}/{metrics.Scheduler.MaxLateMs:F1} ms avg/max late";
        OutputWorkerSummary.Text = string.Join("\n", metrics.Outputs.Where(output => output.Active || output.Handled > 0).Select(output =>
            $"{output.Name}: {(output.Active ? "active" : "off")} | queue {output.Pending}/{output.PeakPending} peak | wait {output.MeanQueueMs:F1}/{output.MaxQueueMs:F1} ms avg/max | handler {output.MeanHandlerMs:F1} ms avg | skipped {output.Coalesced + output.Dropped:N0} | exceptions {output.HandlerErrors:N0}"));
    }

    private void OnStartCaptureClicked(object? sender, RoutedEventArgs e)
    {
        try { CaptureSummary.Text = $"Recording validated UDP packets: {UdpCapture.Start()}"; }
        catch (Exception ex) { CaptureSummary.Text = $"Recording failed: {ex.Message}"; }
    }

    private async void OnStopCaptureClicked(object? sender, RoutedEventArgs e)
    {
        try { CaptureSummary.Text = await UdpCapture.StopAsync(); }
        catch (Exception ex) { CaptureSummary.Text = $"Could not finish capture: {ex.Message}"; }
    }

    private void OnExportPerformanceClicked(object? sender, RoutedEventArgs e)
    {
        try { CaptureSummary.Text = $"Metrics saved: {PerformanceCounters.Export((DataContext as MainWindowViewModel)?.StageKitTalker.PendingCount ?? 0)}"; }
        catch (Exception ex) { CaptureSummary.Text = $"Export failed: {ex.Message}"; }
    }

    private void OnToggleHighlightClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is Udp.UdpIntake.IDatapacketMember member)
        {
            member.IsHighlighted = !member.IsHighlighted;
            if (DataContext is MainWindowViewModel vm)
            {
                vm.ReorderCombinedCollection();
            }
        }
    }

    private void OnResetUdpListenPortClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ResetUdpListenPort();
        }
    }

    private void OnTestAllLedsClicked(object? sender, RoutedEventArgs e)
    {
        _testAnimationCts?.Cancel();
        LightingOutput.Preview(LightingCommand.BlueLeds, 0xFF);
        LightingOutput.Preview(LightingCommand.GreenLeds, 0xFF);
        LightingOutput.Preview(LightingCommand.YellowLeds, 0xFF);
        LightingOutput.Preview(LightingCommand.RedLeds, 0xFF);
    }

    private void OnClearLedsClicked(object? sender, RoutedEventArgs e)
    {
        _testAnimationCts?.Cancel();
        LightingOutput.Preview(LightingCommand.DisableAll, 0x00);
    }

    private async void OnTestRotateLedsClicked(object? sender, RoutedEventArgs e)
    {
        _testAnimationCts?.Cancel();
        _testAnimationCts = new CancellationTokenSource();
        var ct = _testAnimationCts.Token;

        try
        {
            for (int cycle = 0; cycle < 3 && !ct.IsCancellationRequested; cycle++)
            {
                for (int i = 0; i < 8 && !ct.IsCancellationRequested; i++)
                {
                    byte b = (byte)(1 << i);
                    byte g = (byte)(1 << ((i + 2) % 8));
                    byte y = (byte)(1 << ((i + 4) % 8));
                    byte r = (byte)(1 << ((i + 6) % 8));

                    LightingOutput.Preview(LightingCommand.BlueLeds, b);
                    LightingOutput.Preview(LightingCommand.GreenLeds, g);
                    LightingOutput.Preview(LightingCommand.YellowLeds, y);
                    LightingOutput.Preview(LightingCommand.RedLeds, r);

                    await Task.Delay(85, ct);
                }
            }

            if (!ct.IsCancellationRequested)
            {
                LightingOutput.Preview(LightingCommand.DisableAll, 0x00);
            }
        }
        catch (TaskCanceledException) { }
    }

    public static void OpenLedVisualizer(MainWindowViewModel? vm = null)
    {
        if (_allDetachedWindow != null)
        {
            if (!_allDetachedWindow.IsVisible)
            {
                _allDetachedWindow.Show();
            }
            if (_allDetachedWindow.WindowState == WindowState.Minimized)
            {
                _allDetachedWindow.WindowState = WindowState.Normal;
            }
            _allDetachedWindow.Activate();
            SingleInstanceManager.BringWindowToForeground(_allDetachedWindow);
            return;
        }

        vm ??= (Application.Current as App)?.MainViewModel;
        if (vm != null)
        {
            vm.IsVisualizerDetached = true;
        }

        var window = new LedVisualizerWindow
        {
            DataContext = vm
        };
        _allDetachedWindow = window;

        window.Closed += (s, args) =>
        {
            _allDetachedWindow = null;
            if (!_isAppClosing && vm != null)
            {
                vm.IsVisualizerDetached = false;
            }
        };

        window.Show();
        SingleInstanceManager.BringWindowToForeground(window);
    }

    public static void CloseLedVisualizer()
    {
        if (_allDetachedWindow != null)
        {
            var win = _allDetachedWindow;
            _allDetachedWindow = null;
            try { win.Close(); } catch (Exception) { }
        }
    }

    public static void OpenStrobeVisualizer()
    {
        if (_allStrobeWindow != null)
        {
            if (!_allStrobeWindow.IsVisible)
            {
                _allStrobeWindow.Show();
            }
            if (_allStrobeWindow.WindowState == WindowState.Minimized)
            {
                _allStrobeWindow.WindowState = WindowState.Normal;
            }
            _allStrobeWindow.Activate();
            SingleInstanceManager.BringWindowToForeground(_allStrobeWindow);
            return;
        }

        var window = new StrobeVisualizerWindow();
        _allStrobeWindow = window;

        window.Closed += (s, args) =>
        {
            _allStrobeWindow = null;
        };

        window.Show();
        SingleInstanceManager.BringWindowToForeground(window);
    }

    public static void CloseStrobeVisualizer()
    {
        if (_allStrobeWindow != null)
        {
            var win = _allStrobeWindow;
            _allStrobeWindow = null;
            try { win.Close(); } catch (Exception) { }
        }
    }

    public static void OpenStageKitStatus()
    {
        var window = StageKitStatusWindow.ActiveInstance;
        if (window != null)
        {
            if (!window.IsVisible)
            {
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }
            window.Activate();
            SingleInstanceManager.BringWindowToForeground(window);
            return;
        }

        window = new StageKitStatusWindow();
        window.Show();
        SingleInstanceManager.BringWindowToForeground(window);
    }

    private void OnDetachVisualizerClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var toggleButton = sender as Avalonia.Controls.Primitives.ToggleButton;
        if (toggleButton?.IsChecked == false)
        {
            CloseLedVisualizer();
            _detachedWindow = null;
        }
        else
        {
            OpenLedVisualizer(this.DataContext as MainWindowViewModel);
            _detachedWindow = _allDetachedWindow;
            if (_detachedWindow != null && toggleButton != null)
            {
                _detachedWindow.Closed += (s, args) =>
                {
                    toggleButton.IsChecked = false;
                };
            }
        }
    }
    
    private void OnStrobeVisualizerClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var toggleButton = sender as Avalonia.Controls.Primitives.ToggleButton;
        if (toggleButton?.IsChecked == false)
        {
            CloseStrobeVisualizer();
            _strobeVisualizerWindow = null;
        }
        else
        {
            OpenStrobeVisualizer();
            _strobeVisualizerWindow = _allStrobeWindow;
            if (_strobeVisualizerWindow != null && toggleButton != null)
            {
                _strobeVisualizerWindow.Closed += (s, args) =>
                {
                    toggleButton.IsChecked = false;
                };
            }
        }
    }
}
