using YALCY.Diagnostics;
using YALCY.Lighting;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using HidSharp;
using HidSharp.Experimental;
using OpenRGB.NET;
using ReactiveUI;
using YALCY.Integrations.DMX;
using YALCY.Integrations.HomeAssistant;
using YALCY.Integrations.Hue;
using YALCY.Integrations.Lifx;
using YALCY.Integrations.OpenRGB;
using YALCY.Integrations.RB3E;
using YALCY.Integrations.Serial;
using YALCY.Integrations.StageKit;
using YALCY.Integrations.WLED;
using YALCY.Usb;
using YALCY.ViewModels.OpenRGB;
using Device = OpenRGB.NET.Device;

namespace YALCY.ViewModels;

public partial class MainWindowViewModel : ViewModelBase, INotifyPropertyChanged
{

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        this.RaisePropertyChanged(propertyName);
    }

    private string _themeVariant = SettingsManager.SystemThemeVariant;
    public IReadOnlyList<string> ThemeVariants { get; } =
        new[]
        {
            SettingsManager.SystemThemeVariant,
            SettingsManager.DarkThemeVariant,
            SettingsManager.LightThemeVariant
        };

    public string ThemeVariant
    {
        get => _themeVariant;
        set
        {
            var normalized = SettingsManager.NormalizeThemeVariant(value);
            if (_themeVariant == normalized)
            {
                return;
            }

            this.RaiseAndSetIfChanged(ref _themeVariant, normalized);
            SettingsManager.ThemeVariant = normalized;
            (Application.Current as App)?.SetThemeVariant(normalized);
        }
    }

    private readonly IClassicDesktopStyleApplicationLifetime? _desktop;
    private readonly bool _isHeadless;
    private bool _closeToTrayOnClose;
    public EnableSetting HueEnabledSetting { get; set; }
    public EnableSetting DmxEnabledSetting { get; set; }
    public EnableSetting StageKitEnabledSetting { get; set; }
    public EnableSetting UdpEnableSetting { get; set; }
    public EnableSetting Rb3eEnabledSetting { get; set; }
    public EnableSetting OpenRgbEnabledSetting { get; set; }
    public EnableSetting SerialEnabledSetting { get; set; }
    public EnableSetting LifxEnabledSetting { get; set; }
    public EnableSetting HomeAssistantEnabledSetting { get; set; }
    public EnableSetting WledEnabledSetting { get; set; }
    public readonly UsbDeviceMonitor UsbDeviceMonitor;
    public readonly HueTalker HueTalker;
    public readonly LifxTalker LifxTalker;
    public readonly HomeAssistantTalker HomeAssistantTalker;
    public readonly WledTalker WledTalker;
    public readonly DmxTalker DmxTalker;
    public readonly StageKitTalker StageKitTalker;
    public readonly LightingEngine LightingEngine;
    public readonly Rb3eTalker Rb3ETalker;
    public readonly SerialTalker SerialTalker;
    public readonly Udp.UdpIntake UdpIntake;
    public OpenRgbTalker OpenRgbTalker { get; set; }
    public bool CloseToTrayOnClose
    {
        get => _closeToTrayOnClose;
        set => this.RaiseAndSetIfChanged(ref _closeToTrayOnClose, value);
    }

    private bool _showLedLabels;
    public bool ShowLedLabels
    {
        get => _showLedLabels;
        set
        {
            this.RaiseAndSetIfChanged(ref _showLedLabels, value);
            LedDisplay.GlobalShowLabels = value;
        }
    }

    private double _windowWidth = 1700;
    public double WindowWidth
    {
        get => _windowWidth;
        set
        {
            if (Math.Abs(_windowWidth - value) > 0.1)
            {
                this.RaiseAndSetIfChanged(ref _windowWidth, value);
                UpdateLayoutBreakpoints();
            }
        }
    }

    private bool _isCompactMode;
    public bool IsCompactMode
    {
        get => _isCompactMode;
        set
        {
            this.RaiseAndSetIfChanged(ref _isCompactMode, value);
        }
    }

    private bool _isNarrowMode;
    public bool IsNarrowMode
    {
        get => _isNarrowMode;
        set
        {
            this.RaiseAndSetIfChanged(ref _isNarrowMode, value);
            this.RaisePropertyChanged(nameof(IsVisualizerCardVisible));
        }
    }

    private bool _isVisualizerDetached;
    public bool IsVisualizerDetached
    {
        get => _isVisualizerDetached;
        set
        {
            this.RaiseAndSetIfChanged(ref _isVisualizerDetached, value);
            this.RaisePropertyChanged(nameof(IsVisualizerCardVisible));
        }
    }

    public bool IsVisualizerCardVisible => !IsNarrowMode && !IsVisualizerDetached;

    private int _gridColumns4 = 4;
    public int GridColumns4
    {
        get => _gridColumns4;
        set => this.RaiseAndSetIfChanged(ref _gridColumns4, value);
    }

    private int _gridColumns3 = 3;
    public int GridColumns3
    {
        get => _gridColumns3;
        set => this.RaiseAndSetIfChanged(ref _gridColumns3, value);
    }

    private int _gridColumns2 = 2;
    public int GridColumns2
    {
        get => _gridColumns2;
        set => this.RaiseAndSetIfChanged(ref _gridColumns2, value);
    }

    private void UpdateLayoutBreakpoints()
    {
        GridColumns4 = _windowWidth < 650 ? 1 : (_windowWidth < 1050 ? 2 : 4);
        GridColumns3 = _windowWidth < 700 ? 1 : (_windowWidth < 1050 ? 2 : 3);
        GridColumns2 = _windowWidth < 1200 ? 1 : 2;
        IsCompactMode = _windowWidth < 1200;
        IsNarrowMode = GridColumns4 <= 2;
    }

    public MainWindowViewModel(bool isHeadless = false)
    {
        _isHeadless = isHeadless;

        // Register ShutdownRequested event handler only for GUI mode
        if (!isHeadless && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            _desktop.ShutdownRequested += ShutdownRequested;
        }

        HueTalker = new HueTalker();
        LifxTalker = new LifxTalker();
        HomeAssistantTalker = new HomeAssistantTalker();
        WledTalker = new WledTalker();
        DmxTalker = new DmxTalker();
        LightingEngine = new LightingEngine();
        LightingEngine.Start();
        StageKitTalker = new StageKitTalker();
        Rb3ETalker = new Rb3eTalker();
        UdpIntake = new Udp.UdpIntake();
        UsbDeviceMonitor = new UsbDeviceMonitor();
        OpenRgbTalker = new OpenRgbTalker();
        SerialTalker = new SerialTalker();
        InitializeSafety();

        // Initialize EnableSettings using loaded settings
        InitializeEnableSettings();

        // Load additional settings
        FeedInUdpSettings();
        //FeedInUsbSettings();
        //FeedInStageKitSettings();
        FeedInDmxSettings();
        //FeedInRb3eSettings();
        FeedInHueSettings();
        FeedInLifxSettings();
        FeedInHomeAssistantSettings();
        FeedInOpenRgbSettings();
        FeedInWledSettings();
        FeedInStrobeModeSettings();
        FeedInAppSettings();

        // Other initialization code
        InitializeCommands();
        InitializeSacnAdapterOptions();
        InitializeArtNetSettings();

        // Initialize collections
        InitializeUdpIntakeCollections();
        InitializeUsbCollections();
        //InitializeStageKitCollections();
        InitializeDmxCollections();
        //InitializeRb3eCollections();
        InitializeHueCollections();
        InitializeLifxCollections();
        InitializeHomeAssistantCollections();
        InitializeOpenRgbCollections();

        // Wire up DmxTalker to dimmer settings
        MasterDimmerSettings.SetDmxTalker(DmxTalker, ArtNetTalker);
        MasterDimmerValues.SetDmxTalker(DmxTalker, ArtNetTalker);

        //Things actually start after this fully completes, called from App.axaml.cs
        InitializeSettingsSaveStatus();
    }

    private void InitializeEnableSettings()
    {
        Govee.Initialize(SettingsManager.GoveeEnabled);
        Wiz.Initialize(SettingsManager.WizEnabled);
        Nanoleaf.Initialize(SettingsManager.NanoleafEnabled);
        GlowWormEnabledSetting = new EnableSetting("Glow Worm Enabled", SettingsManager.GlowWormEnabled,
            "Glow Worm enabled", "Glow Worm disabled", enabled => GlowWorm.Output.EnableAsync(enabled, GlowWorm.Options),
            "Send RGB frames to Glow Worm Luciferin over UDP");
        WledSerialEnabledSetting = new EnableSetting("WLED Serial Enabled", SettingsManager.WledSerialEnabled,
            "WLED Serial enabled", "WLED Serial disabled",
            enabled => WledSerial.Output.EnableAsync(enabled, WledSerial.Options),
            "Send Adalight RGB frames to WLED over a USB serial port");
        HueEnabledSetting = new EnableSetting(
            "Hue Enabled",
            SettingsManager.HueEnabledSettingIsEnabled,
            "YALCY is talking hue!",
            "YALCY is NOT talking hue!",
            async (isEnabled) => await HueTalker.EnableHue(isEnabled, HueBridgeIp),
            "Enable or disable output to the Hue Bridge"
        );

        DmxEnabledSetting = new EnableSetting(
            "DMX Enabled",
            SettingsManager.DmxEnabledSettingIsEnabled,
            "YALCY is talking sACN!",
            "YALCY is NOT talking sACN!",
            isEnabled => DmxTalker.EnableDmxTalkerAsync(isEnabled, this),
            "Enable or disable sACN udp output to the network"
        );

        StageKitEnabledSetting = new EnableSetting(
            "StageKit Enabled",
            SettingsManager.StageKitEnabledSettingIsEnabled,
            "YALCY is talking to the stage kits!",
            "YALCY is NOT talking to the stage kits!",
            async (isEnabled) => StageKitTalker.EnableStageKitTalker(isEnabled),
            "Enable or disable output to USB devices"
        );

        UdpEnableSetting = new EnableSetting(
            "UDP Enabled",
            SettingsManager.UdpEnableSettingIsEnabled,
            "YALCY is listening",
            "YALCY is not listening",
            async (isEnabled) => await UdpIntake.EnableUdpIntake(isEnabled),
            "Enable or disable UDP intake from the network via YARG"
        );

        Rb3eEnabledSetting = new EnableSetting(
            "RB3E Enabled",
            SettingsManager.Rb3eEnabledSettingIsEnabled,
            "YALCY is talking RB3E!",
            "YALCY is NOT talking to the RB3E!",
            async (isEnabled) => Rb3ETalker.EnableRb3eTalker(isEnabled, this),
            "Enable or disable a partial implementation of the RB3E udp protocol"
        );

        SerialEnabledSetting = new EnableSetting(
            "Serial Enabled",
            SettingsManager.SerialEnabledSettingIsEnabled,
            "YALCY is talking serial!",
            "YALCY is NOT talking serial!",
            async (isEnabled) => SerialTalker.EnableSerialTalker(isEnabled),
            "Enable or disable output to a serial device"
        );

        LifxEnabledSetting = new EnableSetting(
            "LIFX Enabled",
            SettingsManager.LifxEnabledSettingIsEnabled,
            "LIFX output enabled",
            "LIFX output disabled",
            async (isEnabled) => await LifxTalker.EnableLifxLan(isEnabled, this),
            "Enable or disable output to LIFX LAN devices"
        );

        HomeAssistantEnabledSetting = new EnableSetting(
            "Home Assistant Enabled",
            SettingsManager.HomeAssistantEnabledSettingIsEnabled,
            "YALCY is talking Home Assistant!",
            "YALCY is NOT talking Home Assistant!",
            async (isEnabled) => await HomeAssistantTalker.EnableHomeAssistant(isEnabled),
            "Enable or disable Home Assistant light service output"
        );

        OpenRgbEnabledSetting = new EnableSetting(
            "OpenRGB Enabled",
            SettingsManager.OpenRgbEnabledSettingIsEnabled,
            "YALCY is talking OpenRGB!",
            "YALCY is NOT talking to OpenRGB!",
            async (isEnabled) => await OpenRgbTalker.EnableOpenRgbTalker(isEnabled, OpenRgbServerIp ?? "127.0.0.1", OpenRgbServerPort),
            "Enable or disable output to a OpenRGB client"
        );

        WledEnabledSetting = new EnableSetting(
            "WLED Enabled",
            SettingsManager.WledEnabledSettingIsEnabled,
            "YALCY is talking WLED!",
            "YALCY is NOT talking WLED!",
            async (isEnabled) => await WledTalker.EnableWled(isEnabled, this),
            "Enable or disable ultra low-latency direct UDP output to WLED controllers"
        );
    }

    private void FeedInAppSettings()
    {
        CloseToTrayOnClose = SettingsManager.CloseToTrayOnClose;
        _themeVariant = SettingsManager.NormalizeThemeVariant(SettingsManager.ThemeVariant);
        this.RaisePropertyChanged(nameof(ThemeVariant));
        (Application.Current as App)?.SetThemeVariant(_themeVariant);
    }

    private void InitializeCommands()
    {
        RegisterHueBridgeCommand = ReactiveCommand.CreateFromTask(() => HueTalker.RegisterHueBridgeAsync(HueBridgeIp));
        DiscoverLifxDevicesCommand = ReactiveCommand.CreateFromTask(() => LifxTalker.DiscoverDevicesAsync(this));
        DiscoverHomeAssistantLightsCommand = ReactiveCommand.CreateFromTask(() => HomeAssistantTalker.DiscoverLightsAsync(this));
        AddHomeAssistantEntityCommand = ReactiveCommand.Create(AddHomeAssistantEntity);
        ConnectToOpenRgbServerCommand = ReactiveCommand.CreateFromTask(() =>
            OpenRgbTalker.ConnectToOpenRgbServerAsync(OpenRgbServerIp ?? "127.0.0.1", OpenRgbServerPort));
    }

    internal Task InitializationTask { get; set; } = Task.CompletedTask;
    private Task? _shutdownTask;
    public bool IsShutdownComplete => _shutdownTask?.IsCompleted == true;

    /// <summary>
    /// Shuts down all integrations and saves settings. Used by both GUI and CLI.
    /// </summary>
    public Task ShutdownAsync() => _shutdownTask ??= ShutdownCoreAsync();

    private async Task ShutdownCoreAsync()
    {
        // Suppress output immediately, including while initialization is still running.
        await StopSafely("Blackout", () => SafetyController.SetManualBlackout(true));
        // Finish pending connection attempts before disconnecting, so startup cannot reopen an output.
        await StopSafelyAsync("Initialization", () => InitializationTask);
        await StopSafelyAsync("UDP", () => UdpIntake.EnableUdpIntake(false, this));
        await StopSafely("Lighting", () => LightingEngine.Dispose());
        await StopSafelyAsync("UDP capture", async () => { if (UdpCapture.IsRecording) await UdpCapture.StopAsync(); });
        await StopSafely("Settings", () => SettingsManager.SaveSettings(this));
        await StopSafelyAsync("StageKit", () => StageKitTalker.StopAsync());
        await StopSafely("USB monitor", () => UsbDeviceMonitor.StopUsbDeviceMonitor());

        // A failed save or disconnected device must not prevent the remaining outputs from stopping.
        await StopSafelyAsync("OpenRGB", () => OpenRgbTalker.EnableOpenRgbTalker(false, OpenRgbServerIp ?? "127.0.0.1", OpenRgbServerPort, this));
        await StopSafely("RB3E", () => Rb3ETalker.EnableRb3eTalker(false, this));
        await StopSafelyAsync("DMX", () => DmxTalker.EnableDmxTalkerAsync(false, this));
        await StopSafelyAsync("Art-Net", () => ArtNetTalker.EnableDmxTalkerAsync(false, this));
        await StopSafely("Serial", () => SerialTalker.EnableSerialTalker(false, this));
        await StopSafelyAsync("Hue", () => HueTalker.EnableHue(false, HueBridgeIp, this));
        await StopSafelyAsync("LIFX", () => LifxTalker.EnableLifxLan(false, this));
        await StopSafelyAsync("Home Assistant", () => HomeAssistantTalker.EnableHomeAssistant(false, this));
        await StopSafelyAsync("WLED", () => WledTalker.EnableWled(false, this));
        await StopSafelyAsync("WLED Serial", () => WledSerial.Output.EnableAsync(false, WledSerial.Options));
        await StopSafelyAsync("Govee", () => Govee.StopAsync());
        await StopSafelyAsync("Wiz", () => Wiz.StopAsync());
        await StopSafelyAsync("Nanoleaf", () => Nanoleaf.StopAsync());
        await StopSafelyAsync("Glow Worm", () => GlowWorm.Output.EnableAsync(false, GlowWorm.Options));
    }

    private static Task StopSafely(string name, Action stop) => StopSafelyAsync(name, () =>
    {
        stop();
        return Task.CompletedTask;
    });

    private static async Task StopSafelyAsync(string name, Func<Task> stop)
    {
        try { await stop(); }
        catch (Exception ex)
        {
            AppLog.Write(LogLevel.Error, name, $"Shutdown failed: {ex.Message}");
        }
    }

    private bool _isShuttingDown;
    private async void ShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (IsShutdownComplete) return;
        e.Cancel = true;
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        await ShutdownAsync();
        _desktop?.Shutdown();
    }

}

public class EnableSetting : ReactiveObject
{
    internal Task PendingChange { get; private set; } = Task.CompletedTask;
    private string _label;
    private bool _isEnabled;
    private readonly string _onString;
    private readonly string _offString;
    private readonly Func<bool, Task> _onSettingChanged;

    [DataMember]
    public string Label
    {
        get => _label;
        set => this.RaiseAndSetIfChanged(ref _label, value);
    }

    [DataMember]
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            AppLog.Write(LogLevel.Information, "Settings", $"{Label}: {(value ? "enabled" : "disabled")}.");
            this.RaiseAndSetIfChanged(ref _isEnabled, value);
            this.RaisePropertyChanged(nameof(ToggleButtonContent));
            PendingChange = _onSettingChanged?.Invoke(value) ?? Task.CompletedTask;
        }
    }

    private string _toolTip;

    [JsonIgnore]
    public string ToolTip
    {
        get => _toolTip;
        set => this.RaiseAndSetIfChanged(ref _toolTip, value);
    }

    [JsonIgnore] public string ToggleButtonContent => IsEnabled ? _onString : _offString;

    public EnableSetting(string label, bool isEnabled, string onString, string offString,
        Func<bool, Task> onSettingChanged, string toolTip)
    {
        Label = label;
        _label = label;
        // Loading saved settings and constructing the live view model are not toggle events.
        // Both create EnableSetting instances, so using the setter here logged startup twice.
        _isEnabled = isEnabled;
        _onString = onString;
        _offString = offString;
        _onSettingChanged = onSettingChanged;
        _toolTip = toolTip;
        ToolTip = toolTip;
    }
}
