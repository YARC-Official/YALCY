using YALCY.Diagnostics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HueApi.Models.Clip;
using Newtonsoft.Json;
using YALCY.Integrations.HomeAssistant;
using YALCY.Integrations.Hue;
using YALCY.Integrations.Lifx;
using YALCY.Integrations.WLED;
using YALCY.ViewModels;

namespace YALCY;

public class SettingsContainer
{
    public bool? SetupCompleted { get; set; }
    public bool ArtNetEnabled { get; set; }
    public string ArtNetDestinationIp { get; set; } = "";
    public int ArtNetUniverse { get; set; }
    public string? ArtNetAdapterIp { get; set; }
    public Integrations.RoomLights.RoomLightOptions GoveeOptions { get; set; } = new();
    public Integrations.RoomLights.RoomLightOptions WizOptions { get; set; } = new();
    public Integrations.RoomLights.RoomLightOptions NanoleafOptions { get; set; } = new();
    public Integrations.GlowWorm.GlowWormOptions GlowWormOptions { get; set; } = new();
    public Integrations.WledSerial.WledSerialOptions WledSerialOptions { get; set; } = new();
    public LifxOptions LifxOptions { get; set; } = new();
    public List<EnableSetting> CurrentEnableSettings { get; set; }
    public List<DmxSingleSetting> CurrentSingleSettings { get; set; }
    public List<DmxChannelSetting> CurrentChannelSettings { get; set; }
    public List<LifxZoneAssignmentSetting> LifxZoneAssignments { get; set; }
    public List<HomeAssistantAssignmentSetting> HomeAssistantAssignments { get; set; }
    public DmxDimmerChannelSetting CurrentMasterDimmerChannelSettings { get; set; }
    public DmxDimmerValueSetting CurrentMasterDimmerValueChannelSettings { get; set; }
    public RegisterEntertainmentResult HueAuthResult { get; set; }
    public string? HueBridgeIP { get; set; }
    public ushort UdpListenPort { get; set; }
    public int? FogDurationPercent { get; set; }
    public int? YargPacketTimeoutSeconds { get; set; }
    public int? NetworkDmxFps { get; set; }
    public int? SerialDmxFps { get; set; }
    public int? HueFps { get; set; }
    public int? OpenRgbFps { get; set; }
    public ushort OpenRgbServerPort { get; set; }
    public string? OpenRgbServerIp { get; set; }
    public string? SacnAdapterIp { get; set; }
    public string? HomeAssistantUrl { get; set; }
    public string? HomeAssistantAccessToken { get; set; }
    public int? DmxStrobeMode { get; set; }
    public int? SerialStrobeMode { get; set; }
    public int? Rb3eStrobeMode { get; set; }
    public int? HueStrobeMode { get; set; }
    public List<HueLampAssignmentSetting>? HueLampAssignments { get; set; }
    public string? HueStrobeIdleColor { get; set; }
    public int? HueStrobeIdleBrightness { get; set; }
    public int? LifxStrobeMode { get; set; }
    public int? OpenRgbStrobeMode { get; set; }
    public int? HomeAssistantStrobeMode { get; set; }
    public bool CloseToTrayOnClose { get; set; }
    public string? ThemeVariant { get; set; }
}

public sealed class LifxZoneAssignmentSetting
{
    public string Serial { get; set; } = string.Empty;
    public int ZoneIndex { get; set; }
    public string StageLight { get; set; } = LifxStageAssignments.Unassigned;
}

internal static class SettingsManager
{
    public static bool SetupCompleted { get; set; }
    public static bool ArtNetEnabled { get; set; }
    public static string ArtNetDestinationIp { get; set; } = "";
    public static int ArtNetUniverse { get; set; }
    public static string? ArtNetAdapterIp { get; set; }
    public static bool GoveeEnabled { get; set; }
    public static Integrations.RoomLights.RoomLightOptions GoveeOptions { get; private set; } = new();
    public static bool WizEnabled { get; set; }
    public static Integrations.RoomLights.RoomLightOptions WizOptions { get; private set; } = new();
    public static bool NanoleafEnabled { get; set; }
    public static Integrations.RoomLights.RoomLightOptions NanoleafOptions { get; private set; } = new();
    public static bool GlowWormEnabled { get; set; }
    public static Integrations.GlowWorm.GlowWormOptions GlowWormOptions { get; private set; } = new();
    public static bool WledSerialEnabled { get; set; }
    public static Integrations.WledSerial.WledSerialOptions WledSerialOptions { get; private set; } = new();
    public static LifxOptions LifxOptions { get; private set; } = new();
    public const string SystemThemeVariant = "System";
    public const string DarkThemeVariant = "Dark";
    public const string LightThemeVariant = "Light";

    public const ushort DefaultUdpListenPort = 36107;
    public const int DefaultYargPacketTimeoutSeconds = 5;

    private static readonly string SettingsDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YALCY", "Settings");

    private static readonly string SettingsFilePath = Path.Combine(SettingsDirectory, "Settings.json");

    public static string ThemeVariant { get; set; } = SystemThemeVariant;

    public static string NormalizeThemeVariant(string? themeVariant)
    {
        return themeVariant?.Trim().ToLowerInvariant() switch
        {
            "dark" => DarkThemeVariant,
            "light" => LightThemeVariant,
            _ => SystemThemeVariant
        };
    }

    public static bool UdpEnableSettingIsEnabled { get; set; }
    public static bool DmxEnabledSettingIsEnabled { get; set; }
    public static bool HueEnabledSettingIsEnabled { get; set; }
    public static bool StageKitEnabledSettingIsEnabled { get; set; }
    public static bool Rb3eEnabledSettingIsEnabled { get; set; }
    public static bool SerialEnabledSettingIsEnabled { get; set; }
    public static bool OpenRgbEnabledSettingIsEnabled { get; set; }
    public static bool LifxEnabledSettingIsEnabled { get; set; }
    public static bool HomeAssistantEnabledSettingIsEnabled { get; set; }
    public static bool WledEnabledSettingIsEnabled { get; set; }
    public static WledSetting WledSettings => WledSettingsManager.Current;
    public static int BpmChannelSettingValue { get; private set; }
    public static int CueChangeChannelSettingValue { get; private set; }
    public static int PostProcessingChannelSettingValue { get; private set; }
    public static int KeyFrameChannelSettingValue { get; private set; }
    public static int BeatLineChannelSettingValue { get; private set; }
    public static int BonusEffectChannelSettingValue { get; private set; }
    public static int DrumNoteChannelSettingValue { get; private set; }
    public static int GuitarNoteChannelSettingValue { get; private set; }
    public static int BassNoteChannelSettingValue { get; private set; }
    public static int KeysNoteChannelSettingValue { get; private set; }
    public static int VocalsNoteChannelSettingValue { get; private set; }
    public static int Harmony0NoteChannelSettingValue { get; private set; }
    public static int Harmony1NoteChannelSettingValue { get; private set; }
    public static int Harmony2NoteChannelSettingValue { get; private set; }
    public static int CurrentSceneSettingValue { get; private set; }
    public static int VenueSizeSettingValue { get; private set; }
    public static int PauseStateSettingValue { get; private set; }
    public static int SongSectionSettingValue { get; private set; }
    public static int CurrentSpotlightSettingValue { get; private set; }
    public static int CurrentSingalongSettingValue { get; private set; }
    public static int BroadcastUniverseSettingValue { get; private set; }
    public static int[]? MasterDimmerSettingsChannel { get; private set; }
    public static int[]? MasterDimmerValuesChannel { get; private set; }
    public static int[]? StrobeChannelsChannel { get; private set; }
    public static int[]? FogChannelsChannel { get; private set; }
    public static int[]? RedChannelsChannel { get; private set; }
    public static int[]? BlueChannelsChannel { get; private set; }
    public static int[]? YellowChannelsChannel { get; private set; }
    public static int[]? GreenChannelsChannel { get; private set; }
    public static string? HueAuthResultUsername { get; private set; }
    public static string? HueAuthResultStreamingClientKey { get; private set; }
    public static string? HueAuthResultIp { get; private set; }
    public static string? HueBridgeIp { get; private set; }
    public static ushort UdpListenPort { get; set; }
    public static int FogDurationPercent { get; set; }
    public static int YargPacketTimeoutSeconds { get; set; } = DefaultYargPacketTimeoutSeconds;
    public static ushort OpenRgbServerPort { get; set; }
    public static string? OpenRgbServerIp { get; set; }
    public static string? SacnAdapterIp { get; set; }
    public static string? HomeAssistantUrl { get; set; }
    public static string? HomeAssistantAccessToken { get; set; }
    public static int DmxStrobeMode { get; set; }
    public static int SerialStrobeMode { get; set; }
    public static int Rb3eStrobeMode { get; set; }
    public static int HueStrobeMode { get; set; }
    public static IReadOnlyList<HueLampAssignmentSetting> HueLampAssignments { get; private set; } =
        Array.Empty<HueLampAssignmentSetting>();
    public static string HueStrobeIdleColor { get; private set; } = HueColorHelper.DefaultStrobeIdleColor;
    public static int HueStrobeIdleBrightness { get; private set; } = HueColorHelper.DefaultStrobeIdleBrightness;
    public static int LifxStrobeMode { get; set; }
    public static int OpenRgbStrobeMode { get; set; }
    public static int HomeAssistantStrobeMode { get; set; }
    public static bool CloseToTrayOnClose { get; set; }
    public static IReadOnlyList<LifxZoneAssignmentSetting> LifxZoneAssignments { get; private set; } =
        Array.Empty<LifxZoneAssignmentSetting>();
    public static IReadOnlyList<HomeAssistantAssignmentSetting> HomeAssistantAssignments { get; private set; } =
        Array.Empty<HomeAssistantAssignmentSetting>();

    public static void ResetDmxChannelsToDefaults()
    {
        BpmChannelSettingValue = 57;
        CueChangeChannelSettingValue = 58;
        BeatLineChannelSettingValue = 59;
        BonusEffectChannelSettingValue = 60;
        KeyFrameChannelSettingValue = 61;
        DrumNoteChannelSettingValue = 62;
        PostProcessingChannelSettingValue = 63;
        GuitarNoteChannelSettingValue = 64;
        BassNoteChannelSettingValue = 65;
        CurrentSpotlightSettingValue = 66;
        CurrentSingalongSettingValue = 67;
        KeysNoteChannelSettingValue = 68;
        VocalsNoteChannelSettingValue = 69;
        Harmony0NoteChannelSettingValue = 70;
        Harmony1NoteChannelSettingValue = 71;
        Harmony2NoteChannelSettingValue = 72;
        CurrentSceneSettingValue = 73;
        VenueSizeSettingValue = 74;
        PauseStateSettingValue = 75;
        SongSectionSettingValue = 76;
        BroadcastUniverseSettingValue = 1;

        MasterDimmerSettingsChannel = new[] { 1, 8, 15, 22, 29, 36, 43, 50, 57, 64, 71, 78, 85, 92, 99, 106 };
        MasterDimmerValuesChannel = new[] { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255 };
        FogChannelsChannel = new[] { 6, 13, 20, 27, 34, 41, 48, 55 };
        StrobeChannelsChannel = new[] { 7, 14, 21, 28, 35, 42, 49, 56 };
        RedChannelsChannel = new[] { 2, 9, 16, 23, 30, 37, 44, 51 };
        BlueChannelsChannel = new[] { 3, 10, 17, 24, 31, 38, 45, 52 };
        YellowChannelsChannel = new[] { 4, 11, 18, 25, 32, 39, 46, 53 };
        GreenChannelsChannel = new[] { 5, 12, 19, 26, 33, 40, 47, 54 };
    }

    internal static SettingsContainer CaptureSettings(MainWindowViewModel mainViewModel)
    {
        var settings = new SettingsContainer
        {
            SetupCompleted = SetupCompleted,
            CurrentEnableSettings = new(), CurrentSingleSettings = new(), CurrentChannelSettings = new()
        };
        settings.CurrentEnableSettings.Add(mainViewModel.UdpEnableSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.DmxEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.HueEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.StageKitEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.Rb3eEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.OpenRgbEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.SerialEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.LifxEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.HomeAssistantEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.WledEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.WledSerialEnabledSetting);
        settings.WledSerialOptions = mainViewModel.WledSerial.Options;
        settings.CurrentEnableSettings.Add(mainViewModel.GlowWormEnabledSetting);
        settings.CurrentEnableSettings.Add(mainViewModel.GoveeEnabledSetting);
        settings.GoveeOptions = mainViewModel.Govee.Options;
        settings.CurrentEnableSettings.Add(mainViewModel.WizEnabledSetting);
        settings.WizOptions = mainViewModel.Wiz.Options;
        settings.CurrentEnableSettings.Add(mainViewModel.NanoleafEnabledSetting);
        settings.NanoleafOptions = mainViewModel.Nanoleaf.Options;
        settings.GlowWormOptions = mainViewModel.GlowWorm.Options;

        settings.CurrentSingleSettings.Add(mainViewModel.BpmChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.CueChangeChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.PostProcessingChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.KeyFrameChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.BeatLineChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.BonusEffectChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.DrumNoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.GuitarNoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.BassNoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.CurrentSpotlightSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.CurrentSingalongSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.KeysNoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.VocalsNoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.Harmony0NoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.Harmony1NoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.Harmony2NoteChannelSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.BroadcastUniverseSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.CurrentSceneSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.VenueSizeSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.PauseStateSetting);
        settings.CurrentSingleSettings.Add(mainViewModel.SongSectionSetting);

        settings.CurrentChannelSettings.Add(mainViewModel.StrobeChannels);
        settings.CurrentChannelSettings.Add(mainViewModel.FogChannels);
        settings.CurrentChannelSettings.Add(mainViewModel.RedChannels);
        settings.CurrentChannelSettings.Add(mainViewModel.BlueChannels);
        settings.CurrentChannelSettings.Add(mainViewModel.YellowChannels);
        settings.CurrentChannelSettings.Add(mainViewModel.GreenChannels);

        settings.CurrentMasterDimmerChannelSettings = mainViewModel.MasterDimmerSettings;
        settings.CurrentMasterDimmerValueChannelSettings = mainViewModel.MasterDimmerValues;

        settings.HueAuthResult = mainViewModel.HueAuthResult;
        settings.HueBridgeIP = mainViewModel.HueBridgeIp;
        settings.UdpListenPort = mainViewModel.UdpListenPort;
        settings.FogDurationPercent = mainViewModel.FogDurationPercent;
        settings.YargPacketTimeoutSeconds = mainViewModel.YargPacketTimeoutSeconds;
        settings.NetworkDmxFps = mainViewModel.NetworkDmxFps;
        settings.SerialDmxFps = mainViewModel.SerialDmxFps;
        settings.HueFps = mainViewModel.HueFps;
        settings.OpenRgbFps = mainViewModel.OpenRgbFps;
        settings.LifxZoneAssignments = new List<LifxZoneAssignmentSetting>(mainViewModel.GetLifxZoneAssignments());
        settings.HomeAssistantAssignments =
            new List<HomeAssistantAssignmentSetting>(mainViewModel.GetHomeAssistantAssignments());

        settings.OpenRgbServerIp = mainViewModel.OpenRgbServerIp;
        settings.OpenRgbServerPort = mainViewModel.OpenRgbServerPort;
        settings.SacnAdapterIp = mainViewModel.SelectedSacnAdapter?.IpAddress;
        settings.ArtNetEnabled = mainViewModel.ArtNetEnabledSetting.IsEnabled;
        settings.ArtNetDestinationIp = mainViewModel.ArtNetDestinationIp;
        settings.ArtNetUniverse = mainViewModel.ArtNetUniverse;
        settings.ArtNetAdapterIp = mainViewModel.SelectedArtNetAdapter?.IpAddress;
        settings.HomeAssistantUrl = mainViewModel.HomeAssistantUrl;
        settings.HomeAssistantAccessToken = mainViewModel.HomeAssistantAccessToken;
        settings.DmxStrobeMode = mainViewModel.DmxStrobeMode;
        settings.SerialStrobeMode = mainViewModel.SerialStrobeMode;
        settings.Rb3eStrobeMode = mainViewModel.Rb3eStrobeMode;
        settings.HueStrobeMode = mainViewModel.HueStrobeMode;
        settings.HueLampAssignments = new List<HueLampAssignmentSetting>(mainViewModel.GetHueLampAssignments());
        settings.HueStrobeIdleColor = HueColorHelper.NormalizeHex(mainViewModel.HueStrobeIdleColor) ?? HueColorHelper.DefaultStrobeIdleColor;
        settings.HueStrobeIdleBrightness = (int)Math.Round(mainViewModel.HueStrobeIdleBrightness);
        settings.LifxStrobeMode = mainViewModel.LifxStrobeMode;
        settings.LifxOptions = mainViewModel.LifxOptions;
        settings.OpenRgbStrobeMode = mainViewModel.OpenRgbStrobeMode;
        settings.HomeAssistantStrobeMode = mainViewModel.HomeAssistantStrobeMode;
        settings.CloseToTrayOnClose = mainViewModel.CloseToTrayOnClose;
        settings.ThemeVariant = NormalizeThemeVariant(ThemeVariant);

        return settings;
    }

    public static void SaveSettings(MainWindowViewModel mainViewModel)
    {
        var settings = CaptureSettings(mainViewModel);
        Directory.CreateDirectory(SettingsDirectory);
        WledSettingsManager.Save(mainViewModel);
        AtomicSettingsFile.Write(SettingsFilePath, settings);
        LifxZoneAssignments = settings.LifxZoneAssignments
            .Select(assignment => new LifxZoneAssignmentSetting
            {
                Serial = assignment.Serial,
                ZoneIndex = assignment.ZoneIndex,
                StageLight = LifxStageAssignments.Normalize(assignment.StageLight)
            })
            .ToList();

        HomeAssistantAssignments = settings.HomeAssistantAssignments
            .Where(assignment => !string.IsNullOrWhiteSpace(assignment.EntityId))
            .Select(assignment => new HomeAssistantAssignmentSetting
            {
                EntityId = assignment.EntityId.Trim(),
                StageLight = HomeAssistantStageAssignments.Normalize(assignment.StageLight)
            })
            .ToList();

        HueLampAssignments = settings.HueLampAssignments ?? new();
        HueStrobeIdleColor = settings.HueStrobeIdleColor ?? HueColorHelper.DefaultStrobeIdleColor;
        HueStrobeIdleBrightness = settings.HueStrobeIdleBrightness ?? HueColorHelper.DefaultStrobeIdleBrightness;
        mainViewModel.MarkSettingsSaved();
    }

    public static void LoadSettings()
    {
        LoadSettingsFile(SettingsFilePath);
        WledSettingsManager.Load();
    }

    // Kept separate from WLED's file so recovery can be tested without user settings.
    internal static void LoadSettingsFile(string filePath)
    {
        LoadDefaults();
        AppLog.Write(LogLevel.Information, "Settings", $"Loading settings: {filePath}");
        foreach (var candidate in new[] { filePath, filePath + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                ApplySettings(AtomicSettingsFile.Read<SettingsContainer>(candidate));
                if (candidate != filePath) AppLog.Write(LogLevel.Warning, "Settings", "Recovered settings from backup.");
                return;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                LoadDefaults();
                AppLog.Write(LogLevel.Warning, "Settings", $"Could not load {candidate} ({ex.GetType().Name}).");
            }
        }
        AppLog.Write(LogLevel.Information, "Settings", "Using default settings.");
    }

    private static void ApplySettings(SettingsContainer container)
    {
        // Existing installations predate the wizard. Preserve their choices and
        // avoid showing onboarding merely because the marker is absent.
        SetupCompleted = container.SetupCompleted ?? container.CurrentEnableSettings?.Any(item => item != null) == true;
        foreach (var enable in (container.CurrentEnableSettings ?? new List<EnableSetting>()).Where(item => item != null))
        {
            switch (enable.Label)
            {
                case "Govee LAN Enabled":
                    GoveeEnabled = enable.IsEnabled;
                    break;
                case "WiZ Enabled":
                    WizEnabled = enable.IsEnabled;
                    break;
                case "Nanoleaf Enabled":
                    NanoleafEnabled = enable.IsEnabled;
                    break;
                case "Glow Worm Enabled":
                    GlowWormEnabled = enable.IsEnabled;
                    break;
                case "WLED Serial Enabled":
                    WledSerialEnabled = enable.IsEnabled;
                    break;
                case "UDP Enabled":
                    UdpEnableSettingIsEnabled = enable.IsEnabled;
                    break;

                case "DMX Enabled":
                    DmxEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "Hue Enabled":
                    HueEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "StageKit Enabled":
                    StageKitEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "RB3E Enabled":
                    Rb3eEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "Serial Enabled":
                    SerialEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "OpenRGB Enabled":
                    OpenRgbEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "LIFX Enabled":
                    LifxEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "Home Assistant Enabled":
                    HomeAssistantEnabledSettingIsEnabled = enable.IsEnabled;
                    break;

                case "WLED Enabled":
                    WledEnabledSettingIsEnabled = enable.IsEnabled;
                    break;
            }
        }

        //These might need to be constructed like the above, but this seems to work for now.
        foreach (var single in (container.CurrentSingleSettings ?? new List<DmxSingleSetting>()).Where(item => item != null))
        {
            switch (single.Label)
            {
                case "BPM Channel":
                    BpmChannelSettingValue = single.Value;
                    break;

                case "Cue Change Channel":
                    CueChangeChannelSettingValue = single.Value;
                    break;

                case "Post-Processing Channel":
                    PostProcessingChannelSettingValue = single.Value;
                    break;

                case "KeyFrame Channel":
                    KeyFrameChannelSettingValue = single.Value;
                    break;

                case "BeatLine Channel":
                    BeatLineChannelSettingValue = single.Value;
                    break;

                case "Bonus Effect Channel":
                    BonusEffectChannelSettingValue = single.Value;
                    break;

                case "Drum Note Channel":
                    DrumNoteChannelSettingValue = single.Value;
                    break;

                case "Guitar Note Channel":
                    GuitarNoteChannelSettingValue = single.Value;
                    break;

                case "Bass Note Channel":
                    BassNoteChannelSettingValue = single.Value;
                    break;

                case "Keys Note Channel":
                    KeysNoteChannelSettingValue = single.Value;
                    break;

                case "Vocals Note Channel":
                    VocalsNoteChannelSettingValue = single.Value;
                    break;

                case "Harmony 0 Note Channel":
                    Harmony0NoteChannelSettingValue = single.Value;
                    break;

                case "Harmony 1 Note Channel":
                    Harmony1NoteChannelSettingValue = single.Value;
                    break;

                case "Harmony 2 Note Channel":
                    Harmony2NoteChannelSettingValue = single.Value;
                    break;

                case "Current Scene":
                    CurrentSceneSettingValue = single.Value;
                    break;

                case "Venue Size":
                    VenueSizeSettingValue = single.Value;
                    break;

                case "Pause State":
                    PauseStateSettingValue = single.Value;
                    break;

                case "Song Section":
                    SongSectionSettingValue = single.Value;
                    break;

                case "Current Spotlight":
                    CurrentSpotlightSettingValue = single.Value;
                    break;

                case "Current Singalong":
                    CurrentSingalongSettingValue = single.Value;
                    break;

                case "Broadcast Universe":
                    BroadcastUniverseSettingValue = single.Value;
                    break;
            }
        }

        foreach (var channel in (container.CurrentChannelSettings ?? new List<DmxChannelSetting>()).Where(item => item != null))
        {
            if (channel.Channel == null) continue;
            switch (channel.Label)
            {
                case "Fog Channels":
                    FogChannelsChannel = channel.Channel;
                    break;

                case "Strobe Channels":
                    StrobeChannelsChannel = channel.Channel;
                    break;

                case "Red Channels":
                    RedChannelsChannel = channel.Channel;
                    break;

                case "Blue Channels":
                    BlueChannelsChannel = channel.Channel;
                    break;

                case "Yellow Channels":
                    YellowChannelsChannel = channel.Channel;
                    break;

                case "Green Channels":
                    GreenChannelsChannel = channel.Channel;
                    break;
            }
        }

        MasterDimmerValuesChannel = container.CurrentMasterDimmerValueChannelSettings?.Channel ?? MasterDimmerValuesChannel;
        MasterDimmerSettingsChannel = container.CurrentMasterDimmerChannelSettings?.Channel ?? MasterDimmerSettingsChannel;

        HueAuthResultUsername = container.HueAuthResult?.Username ?? "";
        HueAuthResultStreamingClientKey = container.HueAuthResult?.StreamingClientKey ?? "";
        HueAuthResultIp = container.HueAuthResult?.Ip ?? "";
        HueBridgeIp = container.HueBridgeIP;

        UdpListenPort = container.UdpListenPort == 0 ? DefaultUdpListenPort : container.UdpListenPort;
        FogDurationPercent = Math.Clamp(container.FogDurationPercent ?? 100, 0, 100);
        Integrations.OutputRefreshRates.NetworkDmx = container.NetworkDmxFps ?? 44;
        Integrations.OutputRefreshRates.SerialDmx = container.SerialDmxFps ?? 44;
        Integrations.OutputRefreshRates.Hue = container.HueFps ?? 20;
        Integrations.OutputRefreshRates.OpenRgb = container.OpenRgbFps ?? 60;
        YargPacketTimeoutSeconds = Math.Clamp(
            container.YargPacketTimeoutSeconds ?? DefaultYargPacketTimeoutSeconds,
            1,
            30);
        LifxZoneAssignments = (container.LifxZoneAssignments ?? new List<LifxZoneAssignmentSetting>())
            .Where(assignment => assignment != null && !string.IsNullOrWhiteSpace(assignment.Serial) && assignment.ZoneIndex >= 0)
            .Select(assignment => new LifxZoneAssignmentSetting
            {
                Serial = assignment.Serial.Trim().ToLowerInvariant(),
                ZoneIndex = assignment.ZoneIndex,
                StageLight = LifxStageAssignments.Normalize(assignment.StageLight)
            })
            .ToList();
        HomeAssistantAssignments = (container.HomeAssistantAssignments ?? new List<HomeAssistantAssignmentSetting>())
            .Where(assignment => assignment != null && !string.IsNullOrWhiteSpace(assignment.EntityId))
            .Select(assignment => new HomeAssistantAssignmentSetting
            {
                EntityId = assignment.EntityId.Trim(),
                StageLight = HomeAssistantStageAssignments.Normalize(assignment.StageLight)
            })
            .ToList();

        OpenRgbServerIp = container.OpenRgbServerIp ?? "127.0.0.1";
        OpenRgbServerPort = container.OpenRgbServerPort == 0 ? (ushort)6742 : container.OpenRgbServerPort;
        SacnAdapterIp = container.SacnAdapterIp;
        ArtNetEnabled = container.ArtNetEnabled;
        ArtNetDestinationIp = container.ArtNetDestinationIp ?? "";
        ArtNetUniverse = Math.Clamp(container.ArtNetUniverse, 0, 32767);
        ArtNetAdapterIp = container.ArtNetAdapterIp;
        HomeAssistantUrl = string.IsNullOrWhiteSpace(container.HomeAssistantUrl)
            ? "http://homeassistant.local:8123"
            : container.HomeAssistantUrl;
        HomeAssistantAccessToken = container.HomeAssistantAccessToken ?? "";
        DmxStrobeMode = StrobeOutputModes.Normalize(container.DmxStrobeMode ?? StrobeOutputModes.StrobeCommand);
        SerialStrobeMode = StrobeOutputModes.Normalize(container.SerialStrobeMode ?? StrobeOutputModes.StrobeCommand);
        Rb3eStrobeMode = StrobeOutputModes.Normalize(container.Rb3eStrobeMode ?? StrobeOutputModes.StrobeCommand);
        HueStrobeMode = StrobeOutputModes.Normalize(container.HueStrobeMode ?? StrobeOutputModes.StrobeCommand);
        HueLampAssignments = (container.HueLampAssignments ?? new List<HueLampAssignmentSetting>())
            .Where(assignment => assignment != null)
            .Select(assignment => new HueLampAssignmentSetting
            {
                ChannelId = assignment.ChannelId,
                Name = assignment.Name ?? string.Empty,
                Role = HueLampRoles.Normalize(assignment.Role)
            })
            .ToList();
        HueStrobeIdleColor = HueColorHelper.NormalizeHex(container.HueStrobeIdleColor) ?? HueColorHelper.DefaultStrobeIdleColor;
        HueStrobeIdleBrightness = Math.Clamp(container.HueStrobeIdleBrightness ?? HueColorHelper.DefaultStrobeIdleBrightness, 0, 100);
        LifxStrobeMode = StrobeOutputModes.Normalize(container.LifxStrobeMode ?? StrobeOutputModes.StrobeCommand);
        LifxOptions = container.LifxOptions ?? new();
        OpenRgbStrobeMode = StrobeOutputModes.Normalize(container.OpenRgbStrobeMode ?? StrobeOutputModes.ManualFlash);
        HomeAssistantStrobeMode =
            StrobeOutputModes.Normalize(container.HomeAssistantStrobeMode ?? StrobeOutputModes.StrobeCommand);
        WledSerialOptions = container.WledSerialOptions ?? new();
        GoveeOptions = container.GoveeOptions ?? new();
        WizOptions = container.WizOptions ?? new();
        NanoleafOptions = container.NanoleafOptions ?? new();
        GlowWormOptions = container.GlowWormOptions ?? new();
        CloseToTrayOnClose = container.CloseToTrayOnClose;
        ThemeVariant = NormalizeThemeVariant(container.ThemeVariant);
    }

    private static void LoadDefaults()
    {
        SetupCompleted = false;
        UdpEnableSettingIsEnabled = true;
        DmxEnabledSettingIsEnabled = false;
        ArtNetEnabled = false;
        ArtNetDestinationIp = "";
        ArtNetUniverse = 0;
        ArtNetAdapterIp = null;
        HueEnabledSettingIsEnabled = false;
        StageKitEnabledSettingIsEnabled = false;
        Rb3eEnabledSettingIsEnabled = false;
        OpenRgbEnabledSettingIsEnabled = false;
        SerialEnabledSettingIsEnabled = false;
        LifxEnabledSettingIsEnabled = false;
        HomeAssistantEnabledSettingIsEnabled = false;

        ResetDmxChannelsToDefaults();

        BroadcastUniverseSettingValue = 1;

        MasterDimmerValuesChannel = new[] { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255 };

        HueAuthResultUsername = "";
        HueAuthResultStreamingClientKey = "";
        HueAuthResultIp = "";
        HueBridgeIp = "";

        UdpListenPort = DefaultUdpListenPort;
        FogDurationPercent = 100;
        Integrations.OutputRefreshRates.NetworkDmx = 44;
        Integrations.OutputRefreshRates.SerialDmx = 44;
        Integrations.OutputRefreshRates.Hue = 20;
        Integrations.OutputRefreshRates.OpenRgb = 60;
        YargPacketTimeoutSeconds = DefaultYargPacketTimeoutSeconds;
        LifxZoneAssignments = Array.Empty<LifxZoneAssignmentSetting>();
        HomeAssistantAssignments = Array.Empty<HomeAssistantAssignmentSetting>();

        OpenRgbServerIp = "127.0.0.1";
        OpenRgbServerPort = 6742;
        SacnAdapterIp = "";
        HomeAssistantUrl = "http://homeassistant.local:8123";
        HomeAssistantAccessToken = "";
        DmxStrobeMode = StrobeOutputModes.StrobeCommand;
        SerialStrobeMode = StrobeOutputModes.StrobeCommand;
        Rb3eStrobeMode = StrobeOutputModes.StrobeCommand;
        HueStrobeMode = StrobeOutputModes.StrobeCommand;
        HueLampAssignments = Array.Empty<HueLampAssignmentSetting>();
        HueStrobeIdleColor = HueColorHelper.DefaultStrobeIdleColor;
        HueStrobeIdleBrightness = HueColorHelper.DefaultStrobeIdleBrightness;
        LifxStrobeMode = StrobeOutputModes.StrobeCommand;
        LifxOptions = new();
        OpenRgbStrobeMode = StrobeOutputModes.ManualFlash;
        HomeAssistantStrobeMode = StrobeOutputModes.StrobeCommand;
        WledEnabledSettingIsEnabled = false;
        GoveeEnabled = false;
        GoveeOptions = new();
        WizEnabled = false;
        WizOptions = new();
        NanoleafEnabled = false;
        NanoleafOptions = new();
        GlowWormEnabled = false;
        GlowWormOptions = new();
        WledSerialEnabled = false;
        WledSerialOptions = new();
        CloseToTrayOnClose = false;
        ThemeVariant = SystemThemeVariant;
    }
}
