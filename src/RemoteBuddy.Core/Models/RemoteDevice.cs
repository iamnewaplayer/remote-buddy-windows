// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Models;

public enum RemoteModelType
{
    Unknown = 0,
    XiaomiRC001,
    XiaomiRC003,
    XiaomiARN9,
    GoogleG9N9N,
    GoogleGY3LE,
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
    Etw = 4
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
                return AppLocalization.Get(IsG9N9N ? "Device_Capture_SilentG9N9N" : "Device_Capture_SilentOther");
            if (OrdinaryButtonCapture == OrdinaryButtonCaptureStatus.MissingKeyCode)
                return AppLocalization.Get("Device_Capture_MissingKeyCode");
            if (OrdinaryButtonCapture != OrdinaryButtonCaptureStatus.Decoded)
                return AppLocalization.Get("Device_Capture_Unverified");

            bool hid = (OrdinaryButtonCaptureSources &
                (OrdinaryButtonCaptureSource.RawInput | OrdinaryButtonCaptureSource.DirectHid)) != 0;
            bool etw = OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.Etw);
            if (hid && etw) return AppLocalization.Get("Device_Capture_HidAndEtw");
            if (etw) return AppLocalization.Get("Device_Capture_Etw");
            if (hid) return AppLocalization.Get(OrdinaryEtwReportTruncated ? "Device_Capture_HidTruncated" : "Device_Capture_Hid");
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
    public bool IsG9N9N => ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE;
    [JsonIgnore]
    public bool IsG9N9NLayout => ModelType == RemoteModelType.GoogleG9N9N;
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
    public string ModelDisplayName => ModelType switch
    {
        RemoteModelType.GoogleG9N9N => "Chromecast Voice Remote (G9N9N)",
        RemoteModelType.GoogleGY3LE => "Google TV Streamer Remote (GY3LE)",
        RemoteModelType.T1Remote => AppLocalization.Get("Device_Model_T1"),
        RemoteModelType.XiaomiRC001 => AppLocalization.Get("Device_Model_XiaomiRC001"),
        RemoteModelType.XiaomiRC003 => AppLocalization.Get("Device_Model_XiaomiRC003"),
        RemoteModelType.XiaomiARN9 => AppLocalization.Get("Device_Model_XiaomiARN9"),
        _ => AppLocalization.Get("Device_Model_Unknown")
    };

    [JsonIgnore]
    public string IllustrationSource => IsGY3LELayout
        ? "/Resources/GoogleStreamerGY3LEIllustration.png"
        : (IsG9N9N
            ? "/Resources/ChromecastG9N9NPhoto.png"
            : (IsT1 ? "/Resources/T1RemoteIllustration.png" : "/Resources/BuddyRemoteIllustration.png"));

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

    public static RemoteModelType RefineModelTypeFromHardware(RemoteModelType current, RemoteDeviceInformation? info)
    {
        if (info?.PnpId is { } pnp &&
            G9N9NProtocol.IdentifyModelFromPnp(pnp.VendorId, pnp.ProductId) is { } fromPnp)
        {
            return fromPnp;
        }

        if (G9N9NProtocol.IdentifyModelFromDisModelNumber(info?.ModelNumber) is { } fromDis)
        {
            return fromDis;
        }

        return current;
    }

    public bool ApplyHardwareModelRefinement(RemoteDeviceInformation? info)
    {
        var refined = RefineModelTypeFromHardware(ModelType, info);
        if (refined == ModelType) return false;

        if (ModelType == RemoteModelType.GoogleG9N9N && refined == RemoteModelType.GoogleGY3LE)
        {
            var inputMapping = Mappings?.FirstOrDefault(m => m.Button == RemoteButton.Input);
            bool hasCustom = Mappings?.Any(m => m.Button == RemoteButton.Custom) == true;
            if (inputMapping != null && !hasCustom)
            {
                inputMapping.Button = RemoteButton.Custom;
            }
            else if (!hasCustom && Mappings is { Count: > 0 })
            {
                Mappings.Add(new ButtonMapping
                {
                    Button = RemoteButton.Custom,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.PlayPause },
                    DoubleClick = ConfiguredButtonAction.Disabled,
                    LongPress = ConfiguredButtonAction.Disabled
                });
            }
        }
        else if (ModelType == RemoteModelType.GoogleGY3LE && refined == RemoteModelType.GoogleG9N9N)
        {
            var customMapping = Mappings?.FirstOrDefault(m => m.Button == RemoteButton.Custom);
            bool hasInput = Mappings?.Any(m => m.Button == RemoteButton.Input) == true;
            if (customMapping != null && !hasInput)
            {
                customMapping.Button = RemoteButton.Input;
            }
        }
        else if (ModelType == RemoteModelType.Unknown &&
                 refined is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE)
        {
            Mappings = CreateDefaultMappings(refined);
        }

        ModelType = refined;
        return true;
    }

    public static bool HasNativeKeyboardNavigation(RemoteModelType type) =>
        type is RemoteModelType.XiaomiRC001
            or RemoteModelType.XiaomiRC003
            or RemoteModelType.XiaomiARN9
            or RemoteModelType.T1Remote
            or RemoteModelType.Unknown;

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

    public static List<ButtonMapping> CreateDefaultMappings(RemoteModelType type)
    {
        var list = new List<ButtonMapping>();
        void Add(
            RemoteButton btn,
            ButtonAction singleAction,
            ButtonAction? longPressOverride = null)
        {
            bool repeats = singleAction != ButtonAction.Disabled &&
                btn is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right or
                    RemoteButton.Power or RemoteButton.VolumeUp or RemoteButton.VolumeDown;
            var longPress = longPressOverride ?? (repeats ? ButtonAction.RepeatSingleClick : ButtonAction.Disabled);
            list.Add(new ButtonMapping
            {
                Button = btn,
                SingleClick = new ConfiguredButtonAction { Action = singleAction },
                DoubleClick = ConfiguredButtonAction.Disabled,
                LongPress = new ConfiguredButtonAction { Action = longPress }
            });
        }

        if (type == RemoteModelType.T1Remote)
        {
            // T1 front-panel 6 customizable buttons (Menu/OK/arrows and rear keyboard stay native).
            Add(RemoteButton.Power, ButtonAction.DeleteBackward);
            Add(RemoteButton.Back, ButtonAction.Escape);
            Add(RemoteButton.Home, ButtonAction.TaskView);
            Add(RemoteButton.VolumeUp, ButtonAction.VolumeUp);
            Add(RemoteButton.VolumeDown, ButtonAction.VolumeDown);
            Add(RemoteButton.Mute, ButtonAction.VolumeMute);
            return list;
        }

        if (type is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE)
        {
            Add(RemoteButton.Power, ButtonAction.DeleteBackward);
            Add(RemoteButton.Up, ButtonAction.ArrowUp);
            Add(RemoteButton.Left, ButtonAction.ArrowLeft);
            Add(RemoteButton.Ok, ButtonAction.ReturnKey, ButtonAction.CommandReturn);
            Add(RemoteButton.Right, ButtonAction.ArrowRight);
            Add(RemoteButton.Down, ButtonAction.ArrowDown);
            Add(RemoteButton.Back, ButtonAction.Escape);
            Add(RemoteButton.Home, ButtonAction.TaskView);
            Add(RemoteButton.VolumeUp, ButtonAction.VolumeUp);
            Add(RemoteButton.VolumeDown, ButtonAction.VolumeDown);
            Add(RemoteButton.Mute, ButtonAction.VolumeMute);
            Add(RemoteButton.YouTube, ButtonAction.PreviousTrack);
            Add(RemoteButton.Netflix, ButtonAction.NextTrack);
            if (type == RemoteModelType.GoogleG9N9N)
            {
                Add(RemoteButton.Input, ButtonAction.PlayPause);
            }
            else
            {
                Add(RemoteButton.Custom, ButtonAction.PlayPause);
            }
            return list;
        }

        // Xiaomi (RC001 / RC003 / ARN9 / Unknown) — 12-button layout.
        // Arrow keys and OK emit native Windows HID keyboard Enter/arrows that Raw Input cannot suppress per-device;
        // keep them disabled here so native input passes cleanly without overlapping synthetic actions.
        Add(RemoteButton.Power, ButtonAction.DeleteBackward);
        Add(RemoteButton.Up, ButtonAction.Disabled);
        Add(RemoteButton.Left, ButtonAction.Disabled);
        Add(RemoteButton.Ok, ButtonAction.Disabled);
        Add(RemoteButton.Right, ButtonAction.Disabled);
        Add(RemoteButton.Down, ButtonAction.Disabled);
        Add(RemoteButton.Back, ButtonAction.Escape);
        Add(RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        Add(RemoteButton.Home, ButtonAction.TaskView);
        Add(RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        Add(RemoteButton.LiveTv, ButtonAction.PlayPause);
        return list;
    }
}

public enum TargetInputTool
{
    WeChatInput,
    DoubaoInput,
    Chatterfly,
    Typeless,
    WindowsDictation,
    Custom,
    WisprFlow
}

public enum VoiceTriggerMode
{
    HoldToTalk,
    ClickToToggle
}

public class InputToolConfig
{
    public const string DefaultWeChatShortcut = "Ctrl+F5";
    public TargetInputTool Tool { get; set; } = TargetInputTool.WeChatInput;
    public VoiceTriggerMode TriggerMode { get; set; } = VoiceTriggerMode.HoldToTalk;
    public string Shortcut { get; set; } = DefaultWeChatShortcut;
    public string PreferredAudioInputDevice { get; set; } = "CABLE Output";

    [JsonIgnore]
    public bool UsesUsbIpShortcut => UsesUsbIp(Tool);

    // Doubao and Chatterfly both filter injected keystrokes, so SendInput cannot wake them.
    // They need the hardware-level USB/IP virtual keyboard instead.
    public static bool UsesUsbIp(TargetInputTool tool) =>
        tool is TargetInputTool.DoubaoInput or TargetInputTool.Chatterfly;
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
