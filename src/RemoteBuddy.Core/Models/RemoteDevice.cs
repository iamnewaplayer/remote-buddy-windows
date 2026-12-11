// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.Core.Models;

public enum RemoteModelType
{
    Unknown = 0,
    XiaomiRC001,
    XiaomiRC003,
    XiaomiARN9,
    GoogleG9N9N,
    GoogleGY3LE,
    GoogleZTKAIR57,
    T1Remote
}

public enum G9N9NVoiceButtonMode
{
    HoldToTalk = 0,
    SmartToggle = 1
}

public enum OrdinaryButtonCaptureStatus
{
    Unverified,
    MissingKeyCode,
    Decoded,
    EtwStreamSilent
}

[Flags]
public enum OrdinaryButtonCaptureSource
{
    None = 0,
    RawInput = 1,
    DirectHid = 2,
    Etw = 4,
    Gatt = 8
}

public partial class RemoteDevice : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedAddress))]
    private ulong _bluetoothAddress;

    [ObservableProperty]
    private Guid? _containerId;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelDisplayName))]
    private RemoteModelType _modelType = RemoteModelType.Unknown;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isConnected;

    [ObservableProperty]
    [property: JsonIgnore]
    private int _batteryLevel = -1;

    private static readonly RemoteDeviceInformation EmptyHardwareInformation = new(0);

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(DisplayHardwareInformation))]
    private RemoteDeviceInformation? _hardwareInformation;

    [JsonIgnore]
    public RemoteDeviceInformation DisplayHardwareInformation => HardwareInformation ?? EmptyHardwareInformation;

    public const float DefaultMicrophoneGain = 3.1622777f; // +10 dB (20 * log10(3.1622777) = 10.0 dB)

    [ObservableProperty]
    private float _gain = DefaultMicrophoneGain;

    [ObservableProperty]
    private G9N9NVoiceButtonMode _voiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HasHidInfo))]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private string? _hidDevicePath;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private ushort _hidUsagePage;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private ushort _hidUsage;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private int _hidReportLength;

    private const string ReadyHidCaptureToken = "__READY__";
    private string? _hidCaptureStatusToken;

    [JsonIgnore]
    public string HidCaptureStatus
    {
        get => _hidCaptureStatusToken switch
        {
            null => AppLocalization.Get("Devices_HidStatus_Pending"),
            ReadyHidCaptureToken => AppLocalization.Get("Devices_HidStatus_Ready"),
            _ => _hidCaptureStatusToken
        };
        set
        {
            string? normalized = value;
            if (string.IsNullOrEmpty(normalized) ||
                string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.ChineseCode, "Devices_HidStatus_Pending"), StringComparison.Ordinal) ||
                string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.EnglishCode, "Devices_HidStatus_Pending"), StringComparison.Ordinal))
            {
                normalized = null;
            }
            else if (string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.ChineseCode, "Devices_HidStatus_Ready"), StringComparison.Ordinal) ||
                     string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.EnglishCode, "Devices_HidStatus_Ready"), StringComparison.Ordinal))
            {
                normalized = ReadyHidCaptureToken;
            }

            if (!string.Equals(_hidCaptureStatusToken, normalized, StringComparison.Ordinal))
            {
                _hidCaptureStatusToken = normalized;
                OnPropertyChanged();
            }
        }
    }

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(OrdinaryButtonCaptureSummary))]
    private OrdinaryButtonCaptureStatus _ordinaryButtonCapture;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(OrdinaryButtonCaptureSummary))]
    private OrdinaryButtonCaptureSource _ordinaryButtonCaptureSources;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(OrdinaryButtonCaptureSummary))]
    private bool _ordinaryEtwReportTruncated;

    [JsonIgnore]
    public string OrdinaryButtonCaptureSummary
    {
        get
        {
            if (OrdinaryButtonCapture == OrdinaryButtonCaptureStatus.EtwStreamSilent)
                return AppLocalization.Get(Definition.EtwSilentCaptureKey);
            if (OrdinaryButtonCapture == OrdinaryButtonCaptureStatus.MissingKeyCode)
                return AppLocalization.Get("Device_Capture_MissingKeyCode");

            bool gatt = OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.Gatt);
            if (OrdinaryButtonCapture != OrdinaryButtonCaptureStatus.Decoded)
                return AppLocalization.Get(gatt ? "Device_Capture_GattOnly" : "Device_Capture_Unverified");

            bool hid = (OrdinaryButtonCaptureSources &
                (OrdinaryButtonCaptureSource.RawInput | OrdinaryButtonCaptureSource.DirectHid)) != 0;
            bool etw = OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.Etw);
            if (hid && etw)
                return AppLocalization.Get(gatt ? "Device_Capture_HidAndEtwWithGatt" : "Device_Capture_HidAndEtw");
            if (etw)
                return AppLocalization.Get(gatt ? "Device_Capture_EtwWithGatt" : "Device_Capture_Etw");
            if (hid)
            {
                if (OrdinaryEtwReportTruncated)
                    return AppLocalization.Get(gatt ? "Device_Capture_HidTruncatedWithGatt" : "Device_Capture_HidTruncated");
                return AppLocalization.Get(gatt ? "Device_Capture_HidWithGatt" : "Device_Capture_Hid");
            }
            if (gatt) return AppLocalization.Get("Device_Capture_GattOnly");
            return AppLocalization.Get("Device_Capture_Other");
        }
    }

    [JsonIgnore]
    public bool HasHidInfo => !string.IsNullOrEmpty(HidDevicePath);

    [JsonIgnore]
    public string HidSpecSummary => HidUsagePage != 0
        ? AppLocalization.Format("Device_HidSpec_Format", HidUsagePage, HidUsage, HidReportLength)
        : AppLocalization.Get("Device_HidSpec_Default");

    [JsonIgnore]
    public IRemoteDefinition Definition => RemoteCatalog.Get(ModelType);

    [JsonIgnore]
    public bool SupportsVoiceButtonMode => Definition.Capabilities.SupportsSmartToggleVoiceMode;

    [JsonIgnore]
    public string UsageGuideTitle => Definition.GetUsageGuide().Title;

    [JsonIgnore]
    public IReadOnlyList<string> UsageGuideSteps => Definition.GetUsageGuide().Steps;

    [JsonIgnore]
    public bool IsG9N9N => ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleZTKAIR57;
    [JsonIgnore]
    public bool IsG9N9NLayout => ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleZTKAIR57;
    [JsonIgnore]
    public bool IsGY3LELayout => ModelType == RemoteModelType.GoogleGY3LE;
    [JsonIgnore]
    public bool IsT1 => ModelType == RemoteModelType.T1Remote;
    [JsonIgnore]
    public bool IsXiaomi => !IsG9N9N && !IsT1;

    public bool MatchesPhysicalDevice(RemoteDevice? other)
    {
        if (other == null) return false;
        if (BluetoothAddress != 0 && other.BluetoothAddress != 0)
        {
            return BluetoothAddress == other.BluetoothAddress;
        }
        return !string.IsNullOrEmpty(Id) && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase);
    }

    [JsonIgnore]
    public string FormattedAddress
    {
        get
        {
            if (BluetoothAddress == 0) return AppLocalization.Get("Device_Address_Unknown");
            byte[] bytes = BitConverter.GetBytes(BluetoothAddress);
            return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
        }
    }

    [JsonIgnore]
    public string ModelDisplayName => Definition.GetDisplayName();

    [JsonIgnore]
    public string IllustrationSource => Definition.IllustrationResourcePath;

    [JsonIgnore]
    public string VoiceModeHelp => VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle
        ? AppLocalization.Get("Device_VoiceHelp_SmartToggle")
        : AppLocalization.Get("Device_VoiceHelp_HoldToTalk");

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(HidCaptureStatus));
        OnPropertyChanged(nameof(OrdinaryButtonCaptureSummary));
        OnPropertyChanged(nameof(HidSpecSummary));
        OnPropertyChanged(nameof(FormattedAddress));
        OnPropertyChanged(nameof(ModelDisplayName));
        OnPropertyChanged(nameof(UsageGuideTitle));
        OnPropertyChanged(nameof(UsageGuideSteps));
        OnPropertyChanged(nameof(VoiceModeHelp));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(BatteryLevel));
        OnPropertyChanged(nameof(HardwareInformation));
        OnPropertyChanged(nameof(DisplayHardwareInformation));
    }

    [JsonIgnore]
    public bool IsSmartToggleMode
    {
        get => VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle;
        set
        {
            if (value && VoiceButtonMode != G9N9NVoiceButtonMode.SmartToggle)
            {
                VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsHoldToTalkMode));
            }
        }
    }

    [JsonIgnore]
    public bool IsHoldToTalkMode
    {
        get => VoiceButtonMode == G9N9NVoiceButtonMode.HoldToTalk;
        set
        {
            if (value && VoiceButtonMode != G9N9NVoiceButtonMode.HoldToTalk)
            {
                VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSmartToggleMode));
            }
        }
    }

    partial void OnVoiceButtonModeChanged(G9N9NVoiceButtonMode value)
    {
        OnPropertyChanged(nameof(VoiceModeHelp));
        OnPropertyChanged(nameof(IsSmartToggleMode));
        OnPropertyChanged(nameof(IsHoldToTalkMode));
    }

    partial void OnModelTypeChanged(RemoteModelType value)
    {
        OnPropertyChanged(nameof(Definition));
        OnPropertyChanged(nameof(SupportsVoiceButtonMode));
        OnPropertyChanged(nameof(UsageGuideTitle));
        OnPropertyChanged(nameof(UsageGuideSteps));
        OnPropertyChanged(nameof(IsG9N9N));
        OnPropertyChanged(nameof(IsG9N9NLayout));
        OnPropertyChanged(nameof(IsGY3LELayout));
        OnPropertyChanged(nameof(IsT1));
        OnPropertyChanged(nameof(IsXiaomi));
        OnPropertyChanged(nameof(IllustrationSource));
    }

    [ObservableProperty]
    private List<ButtonMapping> _mappings = CreateDefaultMappings(RemoteModelType.Unknown);

    public List<ApplicationButtonProfile> ApplicationButtonProfiles { get; set; } = [];

    public ButtonMapping? ResolveButtonMapping(RemoteButton button, string? applicationPath) =>
        ResolveButtonMapping(button, applicationPath, null, out _);

    public ButtonMapping? ResolveButtonMapping(RemoteButton button, string? applicationPath, out bool usesApplicationOverride) =>
        ResolveButtonMapping(button, applicationPath, null, out usesApplicationOverride);

    public ButtonMapping? ResolveButtonMapping(RemoteButton button, string? applicationPath, string? packageFamilyName) =>
        ResolveButtonMapping(button, applicationPath, packageFamilyName, out _);

    public ButtonMapping? ResolveButtonMapping(
        RemoteButton button,
        string? applicationPath,
        string? packageFamilyName,
        out bool usesApplicationOverride)
    {
        var inherited = Mappings?.FirstOrDefault(mapping => mapping.Button == button);
        var profile = ApplicationButtonProfiles.FirstOrDefault(profile =>
            profile.Matches(applicationPath, packageFamilyName));
        usesApplicationOverride = false;
        if (profile == null) return inherited;

        var resolved = profile.Resolve(inherited ?? new ButtonMapping { Button = button }, out usesApplicationOverride);
        return usesApplicationOverride ? resolved : inherited;
    }

    public static RemoteModelType RefineModelTypeFromHardware(RemoteModelType current, RemoteDeviceInformation? info) =>
        RemoteCatalog.RefineModelTypeFromHardware(current, info) ?? current;

    public bool ApplyHardwareModelRefinement(RemoteDeviceInformation? info)
    {
        var refined = RefineModelTypeFromHardware(ModelType, info);
        if (refined == ModelType) return false;

        var targetDefinition = RemoteCatalog.Get(refined);
        if (targetDefinition.TryMigrateMappingsOnRefinement(ModelType, Mappings, out var replacementMappings) &&
            replacementMappings != null)
        {
            Mappings = replacementMappings;
        }

        ModelType = refined;
        return true;
    }

    public static bool HasNativeKeyboardNavigation(RemoteModelType type) =>
        RemoteCatalog.Get(type).Capabilities.HasNativeKeyboardNavigation;

    public static bool IsNativeKeyboardPassthroughButton(RemoteModelType type, RemoteButton button) =>
        HasNativeKeyboardNavigation(type) &&
        button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right or RemoteButton.Ok or RemoteButton.Menu;

    public static ConfiguredButtonAction GetDefaultAction(
        RemoteModelType type,
        RemoteButton button,
        ButtonTrigger trigger)
    {
        var defaults = CreateDefaultMappings(type);
        var match = defaults.FirstOrDefault(m => m.Button == button);
        return match?.GetConfiguredAction(trigger).Clone() ?? ConfiguredButtonAction.Disabled;
    }

    public static List<ButtonMapping> CreateDefaultMappings(RemoteModelType type) =>
        RemoteCatalog.Get(type).CreateDefaultMappings();
}

public enum ColorMode
{
    System,
    Light,
    Dark
}

public class AppConfig
{
    public ColorMode ColorMode { get; set; } = ColorMode.System;
    public const int DefaultVoiceAutoStopMinutes = 5;
    public static IReadOnlyList<int> VoiceAutoStopOptions { get; } = Array.AsReadOnly(new[] { 3, 5, 10, 15, 30 });

    private int _voiceAutoStopMinutes = DefaultVoiceAutoStopMinutes;
    public int VoiceAutoStopMinutes
    {
        get => Volatile.Read(ref _voiceAutoStopMinutes);
        set => Volatile.Write(ref _voiceAutoStopMinutes,
            VoiceAutoStopOptions.Contains(value) ? value : DefaultVoiceAutoStopMinutes);
    }

    public int Version { get; set; } = 1;
    public string Language { get; set; } = "system"; // "system", "zh-CN", "en-US"
    public bool LaunchAtStartup { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ReceiveUpdateNotifications { get; set; } = true;
    public bool DiagnosticLoggingEnabled { get; set; } = true;
    public bool HideAllActionFeedback { get; set; } = false;
    public bool HideSuccessActionFeedback { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; } = false;
    public bool HasSkippedOnboarding { get; set; }
    [JsonIgnore]
    public bool NeedsInitialOnboarding => !HasCompletedOnboarding && !HasSkippedOnboarding;

    public InputToolConfig InputTool { get; set; } = new();
    public List<RemoteDevice> Devices { get; set; } = new();
    public string? SelectedDeviceId { get; set; }
    public Dictionary<string, bool> AppIntegrations { get; set; } = new();
    public List<CustomApplicationProfile> CustomApplications { get; set; } = new();
}
