// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Platform.Windows.Audio;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public enum WizardMode
{
    Full,
    DeviceOnly,
    Integration
}

public enum WizardStep
{
    Welcome,
    DriverCheck,
    DeviceConnect,
    ButtonTest,
    AudioTest,
    ImeConfig,
    TranscriptionVerify,
    Complete
}

public sealed record VoiceShortcutOption(string Label, string Value, bool IsCustom = false);

public partial class OnboardingViewModel : ObservableObject, IDisposable
{
    public static string IntegrationSettingsTitle => AppLocalization.Get("Integrations_SettingsTitle");
    public static string VoiceTriggerModeLabel => AppLocalization.Get("Integrations_TriggerModeLabel");
    public static string VoiceShortcutLabel => AppLocalization.Get("Integrations_ShortcutLabel");
    public static string HoldShortcutLabel => AppLocalization.Get("Integrations_HoldShortcut");
    public static string TapShortcutLabel => AppLocalization.Get("Integrations_TapShortcut");

    public static string MicrophoneSetup => AppLocalization.Get("Integrations_MicSetup");

    private static string WindowsDictationMicrophoneSetup => AppLocalization.Get("Onboarding_Setup_WinDictationMic");

    public static string WeChatVoiceSetup => AppLocalization.Get("Integrations_WeChat_Setup");

    public static string DoubaoVoiceSetup => AppLocalization.Get("Integrations_Doubao_Setup");

    public static string ChatterflyVoiceSetup => AppLocalization.Get("Integrations_Chatterfly_Setup");

    public static string TypelessVoiceSetup => AppLocalization.Get("Integrations_Typeless_Setup");

    public static string WisprFlowVoiceSetup => AppLocalization.Get("Integrations_WisprFlow_Setup");

    private static string WizardMicrophoneSetup => AppLocalization.Get("Onboarding_Setup_WizardMic");

    public static IReadOnlyList<VoiceShortcutOption> VoiceShortcutOptions =>
    [
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RAlt"), "RAlt"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_CtrlF5"), "Ctrl+F5"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_WinH"), "Win+H"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_CtrlAltV"), "Ctrl+Alt+V"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_CtrlWin"), "Ctrl+Win"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RCtrl"), "RCtrl"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RShift"), "RShift"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_LAlt"), "LAlt"),
        new("F1", "F1"),
        new("F2", "F2"),
        new("Alt+Space", "Alt+Space"),
        new("Ctrl+Shift+V", "Ctrl+Shift+V"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_Custom"), string.Empty, true)
    ];

    public IReadOnlyList<VoiceShortcutOption> AvailableVoiceShortcutOptions => VoiceShortcutOptions;

    public string AppLanguage
    {
        get => AppLocalization.NormalizeLanguageCode(_config.Current.Language);
        set
        {
            string normalized = AppLocalization.NormalizeLanguageCode(value);
            if (string.Equals(normalized, AppLanguage, StringComparison.Ordinal))
                return;
            _config.Update(cfg => cfg.Language = normalized);
            AppLocalization.SetLanguage(normalized);
            OnPropertyChanged();
        }
    }

    private readonly ConfigService _config;
    private readonly IBluetoothManager _bt;

    private readonly WizardStep[] _activeSteps;

    private readonly Action<RemoteDevice> _onDeviceDiscovered;
    private readonly Action<ulong, bool, string> _onConnectionChanged;
    private readonly Action<ulong, float> _onAudioLevelChanged;
    private readonly Action<ulong> _onVoiceSessionEnded;
    private readonly Action<ulong> _onVoiceSessionStarted;

    public WizardMode Mode { get; }

    public WizardStep CurrentWizardStep => _activeSteps[Math.Clamp(CurrentStep - 1, 0, _activeSteps.Length - 1)];

    public string WindowTitle => Mode switch
    {
        WizardMode.DeviceOnly => AppLocalization.Get("Onboarding_Title_DeviceOnly"),
        WizardMode.Integration => AppLocalization.Get("Onboarding_Title_Integration"),
        _ => AppLocalization.Get("Onboarding_Title_Full")
    };

    public string StepProgressText => AppLocalization.Format("Onboarding_Progress", CurrentStep, TotalSteps);

    public bool IsCompleted { get; private set; } = false;

    public string CompleteSummaryTitle => Mode switch
    {
        WizardMode.DeviceOnly => AppLocalization.Get("Onboarding_Complete_Device"),
        WizardMode.Integration => AppLocalization.Get("Onboarding_Complete_Integration"),
        _ => AppLocalization.Get("Onboarding_Complete_Full")
    };

    public string CompleteSummaryDescription => Mode switch
    {
        WizardMode.DeviceOnly => SelectedDevice != null
            ? AppLocalization.Format("Onboarding_CompleteDesc_DeviceNamed", SelectedDevice.Name)
            : AppLocalization.Get("Onboarding_CompleteDesc_Device"),
        WizardMode.Integration => AppLocalization.Format(
            "Onboarding_CompleteDesc_Integration",
            GetToolDisplayName(SelectedTool),
            ShortcutText,
            IsHoldToTalk ? HoldShortcutLabel : TapShortcutLabel),
        _ => AppLocalization.Get("Onboarding_CompleteDesc_Full")
    };

    private static string GetToolDisplayName(TargetInputTool tool) => tool switch
    {
        TargetInputTool.WeChatInput => AppLocalization.Get("Integrations_WeChat_Title"),
        TargetInputTool.DoubaoInput => AppLocalization.Get("Integrations_Doubao_Title"),
        TargetInputTool.Chatterfly => AppLocalization.Get("Integrations_Chatterfly_Title"),
        TargetInputTool.Typeless => AppLocalization.Get("Integrations_Typeless_Title"),
        TargetInputTool.WisprFlow => AppLocalization.Get("Integrations_WisprFlow_Title"),
        TargetInputTool.WindowsDictation => AppLocalization.Get("Integrations_WinDictation_Title"),
        _ => AppLocalization.Get("Integrations_Custom_Title")
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipOrdinaryButtonTestCommand))]
    private int _currentStep = 1;

    [ObservableProperty]
    private int _totalSteps = 8;

    [ObservableProperty]
    private string _stepTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusMessage))]
    [NotifyPropertyChangedFor(nameof(CanInstallCable))]
    [NotifyCanExecuteChangedFor(nameof(InstallCableCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCableLoopbackCommand))]
    private DriverReadinessStatus _driverStatus = DriverReadinessStatus.NotInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusMessage))]
    [NotifyCanExecuteChangedFor(nameof(TestCableLoopbackCommand))]
    private CableOutputReadiness _cableOutputStatus = CableOutputReadiness.Unknown;

    [ObservableProperty]
    private string _cableInstallMessage = string.Empty;

    [ObservableProperty]
    private string _cableLoopbackMessage = string.Empty;

    public bool CanInstallCable => DriverStatus == DriverReadinessStatus.NotInstalled;

    public string DriverStatusMessage => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
            AppLocalization.Get("Onboarding_Driver_OutputDisabled"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
            AppLocalization.Get("Onboarding_Driver_OutputMissing"),
        DriverReadinessStatus.Ready => AppLocalization.Get("Onboarding_Driver_Ready"),
        DriverReadinessStatus.NotInstalled => AppLocalization.Get("Onboarding_Driver_NotInstalled"),
        DriverReadinessStatus.Disabled => AppLocalization.Get("Onboarding_Driver_Disabled"),
        DriverReadinessStatus.RebootRequired => AppLocalization.Get("Onboarding_Driver_RebootRequired"),
        _ => AppLocalization.Get("Onboarding_Driver_Error")
    };

    private enum ConnectionStatusState
    {
        Default,
        DeviceOnlyInit,
        ReadyInit,
        Connecting,
        ReadyNamed,
        NotReadyNamed,
        ConnectFailed,
        ConnectException
    }

    private ConnectionStatusState _connectionStatusState = ConnectionStatusState.Default;
    private string? _connectionStatusDeviceName;
    private RemoteButton? _lastPressedRemoteButton;
    private bool _voiceDetectedBeforeButtonTest;
    private bool _truncatedActivityDetected;

    [ObservableProperty]
    private bool _isScanning = false;

    [ObservableProperty]
    private ObservableCollection<RemoteDevice> _discoveredDevices = new();

    [ObservableProperty]
    private RemoteDevice? _selectedDevice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipOrdinaryButtonTestCommand))]
    private bool _isDeviceConnected = false;

    [ObservableProperty]
    private string _deviceConnectionStatus = AppLocalization.Get("Onboarding_Status_Default");

    [ObservableProperty]
    private string _lastPressedButtonName = AppLocalization.Get("Onboarding_Button_Waiting");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipOrdinaryButtonTestCommand))]
    private bool _hasButtonTested = false;

    [ObservableProperty]
    private string _truncationWarningMessage = string.Empty;

    public Visibility TruncationWarningVisibility => string.IsNullOrEmpty(TruncationWarningMessage) ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestartBluetooth))]
    private bool _isRestartingBluetooth = false;

    public bool CanRestartBluetooth => !IsRestartingBluetooth;

    [ObservableProperty]
    private string _restartBluetoothStatusText = string.Empty;

    public Visibility RestartBluetoothStatusVisibility => string.IsNullOrEmpty(RestartBluetoothStatusText) ? Visibility.Collapsed : Visibility.Visible;

    public bool IsTestingChromecast => SelectedDevice is { } device &&
        (device.IsG9N9N || G9N9NProtocol.IsCandidate(device.Name));

    public void NotifyTruncatedPacketDetected()
    {
        if (CurrentWizardStep != WizardStep.ButtonTest || !IsDeviceConnected ||
            !IsTestingChromecast || HasButtonTested || TruncationWarningMessage.Length > 0) return;

        _truncatedActivityDetected = true;
        _voiceDetectedBeforeButtonTest = false;
        UpdateLastPressedButtonName();
        TruncationWarningMessage = AppLocalization.Get("Onboarding_Button_TruncatedWarning");
        OnPropertyChanged(nameof(TruncationWarningVisibility));
    }

    [RelayCommand]
    public async Task RestartBluetoothAdapterAsync()
    {
        if (IsRestartingBluetooth) return;

        IsRestartingBluetooth = true;
        RestartBluetoothStatusText = AppLocalization.Get("Onboarding_BtRestarting");
        OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));

        try
        {
            var (success, msg) = await BluetoothAdapterHelper.RestartBluetoothAdapterAsync();
            RestartBluetoothStatusText = msg;
            OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
        }
        catch (Exception ex)
        {
            RestartBluetoothStatusText = AppLocalization.Format("Onboarding_BtRestartException", ex.Message);
            OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
        }
        finally
        {
            IsRestartingBluetooth = false;
        }
    }

    [RelayCommand]
    public void OpenDeviceManager() => BluetoothAdapterHelper.OpenDeviceManager();

    [ObservableProperty]
    private float _liveAudioLevel = 0f;

    [ObservableProperty]
    private bool _hasAudioTested = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputToolSetupInstructions))]
    [NotifyPropertyChangedFor(nameof(ShowShortcutEditor))]
    [NotifyPropertyChangedFor(nameof(TranscriptionInstructions))]
    [NotifyPropertyChangedFor(nameof(CanConfirmExternalTranscription))]
    [NotifyPropertyChangedFor(nameof(UsesUsbKeyboard))]
    private TargetInputTool _selectedTool;

    public string InputToolSetupInstructions
    {
        get
        {
            var (mode, shortcut, global, microphone) = SelectedTool switch
            {
                TargetInputTool.WeChatInput => (
                    AppLocalization.Get("Onboarding_Setup_WeChat_1"),
                    AppLocalization.Get("Onboarding_Setup_WeChat_2"),
                    AppLocalization.Get("Onboarding_Setup_WeChat_3"),
                    WizardMicrophoneSetup),
                TargetInputTool.DoubaoInput => (
                    AppLocalization.Get("Onboarding_Setup_Doubao_1"),
                    AppLocalization.Get("Onboarding_Setup_Doubao_2"),
                    AppLocalization.Get("Onboarding_Setup_Doubao_3"),
                    WizardMicrophoneSetup),
                TargetInputTool.Chatterfly => (
                    AppLocalization.Get(IsHoldToTalk ? "Onboarding_Setup_Chatterfly_1_Hold" : "Onboarding_Setup_Chatterfly_1_Tap"),
                    AppLocalization.Get("Onboarding_Setup_Chatterfly_2"),
                    AppLocalization.Get("Onboarding_Setup_Chatterfly_3"),
                    AppLocalization.Get("Onboarding_Setup_Chatterfly_4")),
                TargetInputTool.Typeless => (
                    AppLocalization.Get("Onboarding_Setup_Typeless_1"),
                    AppLocalization.Get("Onboarding_Setup_Typeless_2"),
                    AppLocalization.Get("Onboarding_Setup_Typeless_3"),
                    AppLocalization.Get("Onboarding_Setup_Typeless_4Prefix") + WizardMicrophoneSetup),
                TargetInputTool.WisprFlow => (
                    AppLocalization.Get("Onboarding_Setup_Wispr_1"),
                    AppLocalization.Get("Onboarding_Setup_Wispr_2"),
                    AppLocalization.Get("Onboarding_Setup_Wispr_3"),
                    AppLocalization.Get("Onboarding_Setup_Wispr_4Prefix") + WizardMicrophoneSetup),
                TargetInputTool.WindowsDictation => (
                    AppLocalization.Get("Onboarding_Setup_WinDict_1"),
                    AppLocalization.Get("Onboarding_Setup_WinDict_2"),
                    AppLocalization.Get("Onboarding_Setup_WinDict_3"),
                    string.Concat(
                        WindowsDictationMicrophoneSetup,
                        AppLocalization.IsChinese ? string.Empty : " ",
                        AppLocalization.Get("Onboarding_Setup_WinDictationMicExtra"))),
                _ => (
                    AppLocalization.Get("Onboarding_Setup_Custom_1"),
                    AppLocalization.Get("Onboarding_Setup_Custom_2"),
                    AppLocalization.Get("Onboarding_Setup_Custom_3"),
                    WizardMicrophoneSetup)
            };
            return AppLocalization.Format("Onboarding_Setup_Format", mode, shortcut, global, microphone);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHoldToTalk))]
    [NotifyPropertyChangedFor(nameof(IsClickToToggle))]
    [NotifyPropertyChangedFor(nameof(InputToolSetupInstructions))]
    private VoiceTriggerMode _triggerMode;

    public bool IsHoldToTalk
    {
        get => TriggerMode == VoiceTriggerMode.HoldToTalk;
        set { if (value) TriggerMode = VoiceTriggerMode.HoldToTalk; }
    }

    public bool IsClickToToggle
    {
        get => TriggerMode == VoiceTriggerMode.ClickToToggle;
        set { if (value) TriggerMode = VoiceTriggerMode.ClickToToggle; }
    }

    public string TranscriptionInstructions
    {
        get
        {
            if (SelectedTool == TargetInputTool.Custom)
            {
                string shortcut = string.IsNullOrWhiteSpace(ShortcutText)
                    ? AppLocalization.Get("Onboarding_Trans_ConfiguredFallback")
                    : ShortcutText;
                return AppLocalization.Format("Onboarding_Trans_Custom", shortcut);
            }

            return AppLocalization.Get("Onboarding_Trans_Default");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranscriptionInstructions))]
    private string _shortcutText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomShortcutSelected))]
    [NotifyPropertyChangedFor(nameof(ShowShortcutEditor))]
    private VoiceShortcutOption? _selectedShortcutOption;

    public bool IsCustomShortcutSelected => SelectedShortcutOption?.IsCustom == true;

    public bool ShowShortcutEditor => IsCustomShortcutSelected || SelectedTool == TargetInputTool.Custom;

    private bool _syncingShortcutSelection;

    partial void OnSelectedShortcutOptionChanged(VoiceShortcutOption? value)
    {
        if (_syncingShortcutSelection) return;

        if (value is { IsCustom: false })
        {
            _syncingShortcutSelection = true;
            try
            {
                ShortcutText = value.Value;
                ValidationError = string.Empty;
            }
            finally
            {
                _syncingShortcutSelection = false;
            }
        }
        else
        {
            ValidationError = string.Empty;
        }
    }

    private void SyncShortcutOptionFromText(string? shortcut)
    {
        _syncingShortcutSelection = true;
        try
        {
            string normalized = shortcut?.Trim() ?? string.Empty;
            var match = VoiceShortcutOptions.FirstOrDefault(opt =>
                !opt.IsCustom &&
                string.Equals(opt.Value, normalized, StringComparison.OrdinalIgnoreCase));
            SelectedShortcutOption = match ?? VoiceShortcutOptions.First(opt => opt.IsCustom);
        }
        finally
        {
            _syncingShortcutSelection = false;
        }
    }

    [ObservableProperty]
    private string _transcriptionTestText = string.Empty;

    [ObservableProperty]
    private bool _isTranscriptionVerified = false;

    public bool CanConfirmExternalTranscription => SelectedTool == TargetInputTool.Custom;
    public bool CanSkipSetup => Mode == WizardMode.Full && !_config.Current.HasCompletedOnboarding;
    public bool UsesUsbKeyboard => InputToolConfig.UsesUsbIp(SelectedTool);
    public string VoiceVerificationReadiness => CableOutputStatus != CableOutputReadiness.Active ||
        DriverStatus != DriverReadinessStatus.Ready ? DriverStatusMessage : string.Empty;

    [ObservableProperty]
    private UsbKeyboardDriverViewModel? _usbKeyboardDriver;

    [ObservableProperty]
    private bool _confirmExternalTranscription;

    partial void OnConfirmExternalTranscriptionChanged(bool value) => IsTranscriptionVerified = false;

    [ObservableProperty]
    private string _validationError = string.Empty;

    private bool _hasVoiceTranscriptionSessionOccurred = false;
    private bool _hasTranscriptionTextChangedThisRound = false;
    private bool _verificationTrialActive;
    private bool _loggedVerificationAudio;
    private bool _verificationAudioReceived;
    private bool _verificationSessionHadAudio;
    private bool _verificationShortcutSent;
    private bool _verificationSessionHadShortcut;
    private string? _lastShortcutDispatchError;

    internal void BeginTranscriptionTrial()
    {
        if (CurrentWizardStep != WizardStep.TranscriptionVerify || _verificationTrialActive) return;

        _verificationTrialActive = true;
        _hasVoiceTranscriptionSessionOccurred = false;
        _verificationShortcutSent = false;
        _verificationAudioReceived = false;
        _loggedVerificationAudio = false;
        _verificationSessionHadShortcut = false;
        _verificationSessionHadAudio = false;
        _lastShortcutDispatchError = null;
        TranscriptionTestText = string.Empty;
        _hasTranscriptionTextChangedThisRound = false;
        IsTranscriptionVerified = false;
        ValidationError = string.Empty;
    }

    internal void RecordVoiceShortcutDispatch(bool succeeded, string? failureReason = null)
    {
        if (CurrentWizardStep != WizardStep.TranscriptionVerify || !_verificationTrialActive) return;

        AppLogger.Info($"Transcription verification shortcut: addr=0x{SelectedDevice?.BluetoothAddress ?? 0:X12}, dispatched={succeeded}", "OnboardingViewModel");
        _verificationShortcutSent = succeeded;
        _hasVoiceTranscriptionSessionOccurred = false;
        if (succeeded)
        {
            _lastShortcutDispatchError = null;
            ValidationError = string.Empty;
        }
        else
        {
            _lastShortcutDispatchError = string.IsNullOrWhiteSpace(failureReason)
                ? AppLocalization.Get("Onboarding_Err_ShortcutSendFailed")
                : failureReason;
            ValidationError = _lastShortcutDispatchError;
        }
    }

    internal InputToolConfig? ActiveVerificationInputTool =>
        CurrentWizardStep == WizardStep.TranscriptionVerify
            ? new InputToolConfig
            {
                Tool = SelectedTool,
                TriggerMode = TriggerMode,
                Shortcut = ShortcutText
            }
            : null;

    partial void OnTranscriptionTestTextChanged(string value)
    {
        if (CurrentWizardStep != WizardStep.TranscriptionVerify) return;
        bool hasText = (_verificationShortcutSent || _verificationSessionHadShortcut) && !string.IsNullOrWhiteSpace(value);
        IsTranscriptionVerified = false;
        if (_hasTranscriptionTextChangedThisRound != hasText)
            AppLogger.Info($"Transcription verification field: hasText={hasText}", "OnboardingViewModel");
        _hasTranscriptionTextChangedThisRound = hasText;
    }

    public event Action? RequestClose;

    public OnboardingViewModel(ConfigService config, IBluetoothManager bt, WizardMode mode = WizardMode.Full)
    {
        _config = config;
        _bt = bt;
        Mode = mode;

        if (Mode == WizardMode.DeviceOnly)
        {
            _activeSteps =
            [
                WizardStep.DeviceConnect,
                WizardStep.ButtonTest,
                WizardStep.AudioTest,
                WizardStep.Complete
            ];
            SetConnectionStatus(ConnectionStatusState.DeviceOnlyInit);
        }
        else if (Mode == WizardMode.Integration)
        {
            _activeSteps =
            [
                WizardStep.ImeConfig,
                WizardStep.TranscriptionVerify,
                WizardStep.Complete
            ];
            SelectedTool = _config.Current.InputTool.Tool;
            TriggerMode = _config.Current.InputTool.TriggerMode;
            ShortcutText = _config.Current.InputTool.Shortcut;
            SyncShortcutOptionFromText(ShortcutText);
        }
        else
        {
            _activeSteps =
            [
                WizardStep.Welcome,
                WizardStep.DriverCheck,
                WizardStep.DeviceConnect,
                WizardStep.ButtonTest,
                WizardStep.AudioTest,
                WizardStep.ImeConfig,
                WizardStep.TranscriptionVerify,
                WizardStep.Complete
            ];
            SelectedTool = _config.Current.InputTool.Tool;
            TriggerMode = _config.Current.InputTool.TriggerMode;
            ShortcutText = _config.Current.InputTool.Shortcut;
            SyncShortcutOptionFromText(ShortcutText);
            IsDeviceConnected = _bt.IsReady;
            SelectedDevice = _config.Current.Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
            foreach (var device in _config.Current.Devices)
                DiscoveredDevices.Add(device);
            if (IsDeviceConnected) SetConnectionStatus(ConnectionStatusState.ReadyInit);
        }

        TotalSteps = _activeSteps.Length;

        _onDeviceDiscovered = (dev) =>
        {
            App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
            {
                if (!DiscoveredDevices.Any(d => d.BluetoothAddress == dev.BluetoothAddress))
                {
                    DiscoveredDevices.Add(dev);
                }
            }));
        };

        _onConnectionChanged = (addr, connected, name) =>
        {
            if (SelectedDevice is { BluetoothAddress: not 0 } selected && addr != 0 && addr != selected.BluetoothAddress) return;
            void Update()
            {
                bool targetReady = SelectedDevice is { BluetoothAddress: not 0 } device
                    ? (_bt.IsDeviceReady(device.BluetoothAddress) || (connected && (addr == 0 || addr == device.BluetoothAddress)))
                    : connected;
                IsDeviceConnected = targetReady;
                SetConnectionStatus(targetReady ? ConnectionStatusState.ReadyNamed : ConnectionStatusState.NotReadyNamed, name);
                if (!targetReady)
                {
                    HasButtonTested = false;
                    HasAudioTested = false;
                    LiveAudioLevel = 0f;
                    _hasVoiceTranscriptionSessionOccurred = false;
                }
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };

        _onAudioLevelChanged = (addr, level) =>
        {
            if (SelectedDevice is { BluetoothAddress: not 0 } selected && addr != 0 && addr != selected.BluetoothAddress) return;
            void Update()
            {
                LiveAudioLevel = level;
                if (CurrentWizardStep == WizardStep.AudioTest && level > 0.05f)
                {
                    HasAudioTested = true;
                }
                if (CurrentWizardStep == WizardStep.TranscriptionVerify && _verificationTrialActive && level > 0.05f && !_loggedVerificationAudio)
                {
                    _loggedVerificationAudio = true;
                    _verificationAudioReceived = true;
                    AppLogger.Info($"Transcription verification received audio signal: addr=0x{addr:X12}", "OnboardingViewModel");
                }
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };

        _onVoiceSessionEnded = (addr) =>
        {
            if (SelectedDevice is { BluetoothAddress: not 0 } selected && addr != 0 && addr != selected.BluetoothAddress) return;
            void Update()
            {
                LiveAudioLevel = 0f;
                _loggedVerificationAudio = false;
                if (CurrentWizardStep == WizardStep.TranscriptionVerify && _verificationTrialActive &&
                    string.IsNullOrEmpty(_lastShortcutDispatchError))
                {
                    _hasVoiceTranscriptionSessionOccurred = true;
                    _verificationSessionHadAudio = _verificationAudioReceived;
                    _verificationSessionHadShortcut = _verificationShortcutSent;
                    AppLogger.Info($"Transcription verification voice session ended: addr=0x{addr:X12}", "OnboardingViewModel");
                }
                _verificationTrialActive = false;
                _verificationAudioReceived = false;
                _verificationShortcutSent = false;
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };

        _onVoiceSessionStarted = (addr) =>
        {
            if (SelectedDevice is { BluetoothAddress: not 0 } selected && addr != 0 && addr != selected.BluetoothAddress) return;
            void Update()
            {
                if (CurrentWizardStep == WizardStep.ButtonTest)
                {
                    NotifyButtonPressed(RemoteButton.Voice, addr);
                }
                else if (CurrentWizardStep == WizardStep.TranscriptionVerify)
                {
                    BeginTranscriptionTrial();
                }
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };

        _bt.DeviceDiscovered += _onDeviceDiscovered;
        _bt.ConnectionStatusChanged += _onConnectionChanged;
        _bt.AudioLevelChanged += _onAudioLevelChanged;
        _bt.VoiceSessionEnded += _onVoiceSessionEnded;
        _bt.VoiceSessionStarted += _onVoiceSessionStarted;
        AppLocalization.LanguageChanged += OnAppLanguageChanged;

        RefreshDriverStatus();
        UpdateStepMetadata();
    }

    private void OnAppLanguageChanged()
    {
        var dispatcher = App.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (!_isDisposed) RefreshLocalization();
            });
            return;
        }
        if (!_isDisposed) RefreshLocalization();
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(AppLanguage));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(DriverStatusMessage));
        OnPropertyChanged(nameof(VoiceVerificationReadiness));
        OnPropertyChanged(nameof(InputToolSetupInstructions));
        OnPropertyChanged(nameof(TranscriptionInstructions));
        OnPropertyChanged(nameof(AvailableVoiceShortcutOptions));
        SyncShortcutOptionFromText(ShortcutText);
        UpdateConnectionStatusText();
        UpdateLastPressedButtonName();
        if (TruncationWarningMessage.Length > 0)
            TruncationWarningMessage = AppLocalization.Get("Onboarding_Button_TruncatedWarning");
        foreach (var dev in DiscoveredDevices)
            dev.RefreshLocalization();
        UpdateStepMetadata();
    }

    private void SetConnectionStatus(ConnectionStatusState state, string? deviceName = null)
    {
        _connectionStatusState = state;
        _connectionStatusDeviceName = deviceName;
        UpdateConnectionStatusText();
    }

    private void UpdateConnectionStatusText()
    {
        DeviceConnectionStatus = _connectionStatusState switch
        {
            ConnectionStatusState.DeviceOnlyInit => AppLocalization.Get("Onboarding_Status_DeviceOnlyInit"),
            ConnectionStatusState.ReadyInit => AppLocalization.Get("Onboarding_Status_ReadyInit"),
            ConnectionStatusState.Connecting => AppLocalization.Format("Onboarding_Status_Connecting", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.ReadyNamed => AppLocalization.Format("Onboarding_Status_ReadyNamed", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.NotReadyNamed => AppLocalization.Format("Onboarding_Status_NotReadyNamed", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.ConnectFailed => AppLocalization.Format("Onboarding_Status_ConnectFailed", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.ConnectException => AppLocalization.Format("Onboarding_Status_ConnectException", _connectionStatusDeviceName ?? string.Empty),
            _ => AppLocalization.Get("Onboarding_Status_Default")
        };
    }

    private void UpdateLastPressedButtonName()
    {
        if (_lastPressedRemoteButton is { } button)
            LastPressedButtonName = AppLocalization.Format("Onboarding_Button_Pressed", GetButtonFriendlyName(button));
        else if (_truncatedActivityDetected)
            LastPressedButtonName = AppLocalization.Get("Onboarding_Button_ActivityNoKeyCode");
        else if (_voiceDetectedBeforeButtonTest)
            LastPressedButtonName = AppLocalization.Get("Onboarding_Button_VoiceDetected");
        else
            LastPressedButtonName = AppLocalization.Get("Onboarding_Button_Waiting");
    }

    internal OnboardingElevationDraft CreateElevationDraft() =>
        new(Mode, CurrentWizardStep, SelectedTool, TriggerMode, ShortcutText, SelectedDevice);

    internal void ResumeAfterElevation(OnboardingElevationDraft draft)
    {
        SelectedTool = draft.Tool;
        TriggerMode = draft.TriggerMode;
        ShortcutText = draft.Shortcut;
        SyncShortcutOptionFromText(ShortcutText);
        if (draft.Device is { BluetoothAddress: not 0 } device)
        {
            var candidate = DiscoveredDevices.FirstOrDefault(item => item.BluetoothAddress == device.BluetoothAddress);
            if (candidate == null) DiscoveredDevices.Add(device);
            else DiscoveredDevices[DiscoveredDevices.IndexOf(candidate)] = device;
            _ = ConnectDeviceAsync(device);
        }
        CurrentStep = Array.IndexOf(_activeSteps, draft.Step) + 1;
    }

    private bool _isDisposed = false;
    private int _connectAttemptId;
    private readonly HashSet<ulong> _attemptedDeviceAddresses = [];

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        TestCableLoopbackCommand.Cancel();

        if (IsScanning)
        {
            _bt.StopScanning();
            IsScanning = false;
        }
        _bt.DeviceDiscovered -= _onDeviceDiscovered;
        _bt.ConnectionStatusChanged -= _onConnectionChanged;
        _bt.AudioLevelChanged -= _onAudioLevelChanged;
        _bt.VoiceSessionEnded -= _onVoiceSessionEnded;
        _bt.VoiceSessionStarted -= _onVoiceSessionStarted;
        AppLocalization.LanguageChanged -= OnAppLanguageChanged;

        if (!IsCompleted && Mode is WizardMode.Full or WizardMode.DeviceOnly)
        {
            foreach (ulong address in _attemptedDeviceAddresses)
            {
                if (_config.Current.Devices.All(d => d.BluetoothAddress != address))
                    _bt.RemoveDevice(address);
            }
            if (Mode == WizardMode.DeviceOnly && !string.IsNullOrEmpty(_config.Current.SelectedDeviceId))
            {
                var prevDev = _config.Current.Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
                if (prevDev != null && prevDev.BluetoothAddress != 0)
                {
                    _ = _bt.ConnectAsync(prevDev.BluetoothAddress);
                }
            }
        }
    }

    [RelayCommand]
    public void RefreshDriverStatus()
    {
        TestCableLoopbackCommand.Cancel();
        CableLoopbackMessage = string.Empty;
        DriverStatus = VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);
        CableOutputStatus = VirtualAudioAuditor.GetCableOutputStatus();
        OnPropertyChanged(nameof(DriverStatusMessage));
        OnPropertyChanged(nameof(VoiceVerificationReadiness));
    }

    private bool CanTestCableLoopback() =>
        DriverStatus == DriverReadinessStatus.Ready && CableOutputStatus == CableOutputReadiness.Active;

    [RelayCommand(CanExecute = nameof(CanTestCableLoopback))]
    private async Task TestCableLoopbackAsync(CancellationToken cancellationToken)
    {
        CableLoopbackMessage = AppLocalization.Get("Onboarding_Loopback_Running");
        try
        {
            var result = await VbCableLoopbackProbe.RunAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            CableLoopbackMessage = result switch
            {
                CableLoopbackResult.Passed => AppLocalization.Get("Onboarding_Loopback_Passed"),
                CableLoopbackResult.NoSignal => AppLocalization.Get("Onboarding_Loopback_NoSignal"),
                CableLoopbackResult.EndpointUnavailable => AppLocalization.Get("Onboarding_Loopback_Unavailable"),
                CableLoopbackResult.VoiceBusy => AppLocalization.Get("Onboarding_Loopback_VoiceBusy"),
                _ => AppLocalization.Get("Onboarding_Loopback_Failed")
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    [RelayCommand(CanExecute = nameof(CanInstallCable))]
    private async Task InstallCableAsync()
    {
        CableInstallMessage = await VbCableInstaller.InstallAsync(new Progress<string>(message => CableInstallMessage = message));
        RefreshDriverStatus();
    }

    [RelayCommand]
    public void ToggleScan()
    {
        IsScanning = !IsScanning;
        if (IsScanning)
        {
            _bt.StartScanning();
            _ = _bt.DiscoverPairedRemotesAsync();
        }
        else
        {
            _bt.StopScanning();
        }
    }

    [RelayCommand]
    public async Task ConnectDeviceAsync(RemoteDevice? device)
    {
        if (device == null) return;
        int attemptId = Interlocked.Increment(ref _connectAttemptId);
        ValidationError = string.Empty;
        IsDeviceConnected = false;
        SetConnectionStatus(ConnectionStatusState.Connecting, device.Name);
        AppLogger.Info($"Wizard connect requested: '{device.Name}' (0x{device.BluetoothAddress:X12})", "OnboardingViewModel");
        SelectedDevice = device;
        if (device.BluetoothAddress != 0) _attemptedDeviceAddresses.Add(device.BluetoothAddress);
        try
        {
            _bt.SetDeviceVoiceSettings(device);
            bool ok = await _bt.ConnectAsync(device.BluetoothAddress);
            if (attemptId != Volatile.Read(ref _connectAttemptId) || _isDisposed) return;

            if (ok)
            {
                device.IsConnected = true;
                IsDeviceConnected = true;
                device.ContainerId = _bt.GetDeviceContainerId(device.BluetoothAddress);
                device.ApplyHardwareModelRefinement(_bt.GetDeviceInformation(device.BluetoothAddress));
                if (device.Mappings == null || device.Mappings.Count == 0)
                {
                    device.Mappings = RemoteDevice.CreateDefaultMappings(device.ModelType);
                }
                SetConnectionStatus(ConnectionStatusState.ReadyNamed, device.Name);
            }
            else
            {
                SetConnectionStatus(ConnectionStatusState.ConnectFailed, device.Name);
                ValidationError = AppLocalization.Format("Onboarding_Status_ConnectError", device.Name);
                AppLogger.Warn($"Wizard connection failed: {ValidationError}", "OnboardingViewModel");
            }
        }
        catch (Exception ex)
        {
            if (attemptId != Volatile.Read(ref _connectAttemptId) || _isDisposed) return;
            AppLogger.Error($"Wizard connection exception for '{device.Name}' (0x{device.BluetoothAddress:X12})", ex, "OnboardingViewModel");
            SetConnectionStatus(ConnectionStatusState.ConnectException, device.Name);
            ValidationError = AppLocalization.Format("Onboarding_Status_ConnectExceptionDetail", device.Name, ex.Message);
        }
    }

    internal void NotifyButtonPressed(RemoteButton button, ulong sourceAddress)
    {
        if (CurrentWizardStep != WizardStep.ButtonTest || button == RemoteButton.None ||
            sourceAddress == 0 || SelectedDevice?.BluetoothAddress != sourceAddress) return;

        if (button == RemoteButton.Voice)
        {
            if (!HasButtonTested)
            {
                _voiceDetectedBeforeButtonTest = true;
                _truncatedActivityDetected = false;
                UpdateLastPressedButtonName();
            }
            return;
        }

        if (!IsDeviceConnected) return;

        _truncatedActivityDetected = false;
        _voiceDetectedBeforeButtonTest = false;
        _lastPressedRemoteButton = button;
        UpdateLastPressedButtonName();
        HasButtonTested = true;
        ValidationError = string.Empty;

        TruncationWarningMessage = string.Empty;
        RestartBluetoothStatusText = string.Empty;
        OnPropertyChanged(nameof(TruncationWarningVisibility));
        OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
    }

    private static string GetButtonFriendlyName(RemoteButton button) => button switch
    {
        RemoteButton.Up => AppLocalization.Get("Onboarding_Key_Up"),
        RemoteButton.Down => AppLocalization.Get("Onboarding_Key_Down"),
        RemoteButton.Left => AppLocalization.Get("Onboarding_Key_Left"),
        RemoteButton.Right => AppLocalization.Get("Onboarding_Key_Right"),
        RemoteButton.Ok => AppLocalization.Get("Onboarding_Key_Ok"),
        RemoteButton.Back => AppLocalization.Get("Onboarding_Key_Back"),
        RemoteButton.Home => AppLocalization.Get("Onboarding_Key_Home"),
        RemoteButton.Voice => AppLocalization.Get("Onboarding_Key_Voice"),
        RemoteButton.VolumeUp => AppLocalization.Get("Onboarding_Key_VolumeUp"),
        RemoteButton.VolumeDown => AppLocalization.Get("Onboarding_Key_VolumeDown"),
        RemoteButton.Mute => AppLocalization.Get("Onboarding_Key_Mute"),
        RemoteButton.Power => AppLocalization.Get("Onboarding_Key_Power"),
        RemoteButton.LiveTv => AppLocalization.Get("Onboarding_Key_LiveTv"),
        RemoteButton.Menu => AppLocalization.Get("Onboarding_Key_Menu"),
        RemoteButton.YouTube => AppLocalization.Get("Onboarding_Key_YouTube"),
        RemoteButton.Netflix => AppLocalization.Get("Onboarding_Key_Netflix"),
        RemoteButton.Input => AppLocalization.Get("Onboarding_Key_Input"),
        RemoteButton.Custom => AppLocalization.Get("Onboarding_Key_Custom"),
        _ => button.ToString()
    };

    partial void OnCurrentStepChanged(int value)
    {
        if (CurrentWizardStep != WizardStep.DriverCheck && TestCableLoopbackCommand.IsRunning)
        {
            TestCableLoopbackCommand.Cancel();
            CableLoopbackMessage = string.Empty;
        }
        if (CurrentWizardStep == WizardStep.ButtonTest)
        {
            HasButtonTested = false;
            _lastPressedRemoteButton = null;
            _voiceDetectedBeforeButtonTest = false;
            _truncatedActivityDetected = false;
            UpdateLastPressedButtonName();
            TruncationWarningMessage = string.Empty;
            RestartBluetoothStatusText = string.Empty;
            OnPropertyChanged(nameof(TruncationWarningVisibility));
            OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
        }
        if (CurrentWizardStep == WizardStep.AudioTest)
        {
            HasAudioTested = false;
        }
        if (CurrentWizardStep == WizardStep.TranscriptionVerify)
        {
            AppLogger.Info($"Transcription verification entered: mode={Mode}, addr=0x{SelectedDevice?.BluetoothAddress ?? 0:X12}, tool={SelectedTool}, trigger={TriggerMode}", "OnboardingViewModel");
            TranscriptionTestText = string.Empty;
            _hasVoiceTranscriptionSessionOccurred = false;
            _hasTranscriptionTextChangedThisRound = false;
            _loggedVerificationAudio = false;
            _verificationAudioReceived = false;
            _verificationTrialActive = false;
            _verificationSessionHadAudio = false;
            _verificationShortcutSent = false;
            _verificationSessionHadShortcut = false;
            _lastShortcutDispatchError = null;
            ConfirmExternalTranscription = false;
            IsTranscriptionVerified = false;
        }
        UpdateStepMetadata();
    }

    [RelayCommand]
    public void ApplyPreset(string toolName)
    {
        if (Enum.TryParse<TargetInputTool>(toolName, out var tool))
        {
            SelectedTool = tool;
            ShortcutText = tool switch
            {
                TargetInputTool.WeChatInput => InputToolConfig.DefaultWeChatShortcut,
                TargetInputTool.DoubaoInput => "RAlt",
                TargetInputTool.Chatterfly => "Ctrl+Shift+V",
                TargetInputTool.Typeless => "Ctrl+Alt+V",
                TargetInputTool.WisprFlow => "Ctrl+Win",
                TargetInputTool.WindowsDictation => "Win+H",
                TargetInputTool.Custom => "Ctrl+Shift+V",
                _ => "Ctrl+Shift+V"
            };
            SyncShortcutOptionFromText(ShortcutText);
            TriggerMode = tool is TargetInputTool.WindowsDictation or TargetInputTool.Typeless
                ? VoiceTriggerMode.ClickToToggle
                : VoiceTriggerMode.HoldToTalk;
            ValidationError = string.Empty;
        }
    }

    public bool ValidateToolConfig()
    {
        if (UsesUsbKeyboard && UsbKeyboardDriver?.NeedsElevation == true)
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_UsbNeedAdmin");
            return false;
        }
        if (!NativeInputSender.TryParseShortcut(ShortcutText, out _, out _))
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_InvalidShortcut");
            return false;
        }
        ValidationError = string.Empty;
        return true;
    }

    public string NextButtonText => AppLocalization.Get(CurrentStep == TotalSteps ? "Common_Done" : "Common_Next");
    public bool CanGoPrevious => CurrentStep > 1;

    internal void StopScanIfNeeded()
    {
        if (!IsScanning) return;
        _bt.StopScanning();
        IsScanning = false;
    }

    [RelayCommand]
    public void NextStep()
    {
        ValidationError = string.Empty;
        if (CurrentWizardStep == WizardStep.DeviceConnect && IsScanning)
        {
            _bt.StopScanning();
            IsScanning = false;
        }

        // Validation gates for each step
        switch (CurrentWizardStep)
        {
            case WizardStep.DriverCheck:
                if (DriverStatus != DriverReadinessStatus.Ready)
                {
                    RefreshDriverStatus();
                }
                if (DriverStatus != DriverReadinessStatus.Ready)
                {
                    ValidationError = AppLocalization.Get(DriverStatus == DriverReadinessStatus.Disabled
                        ? "Onboarding_Err_DriverDisabled"
                        : "Onboarding_Err_DriverNotReady");
                    return;
                }
                break;

            case WizardStep.DeviceConnect:
                if (!IsDeviceConnected)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_DeviceNotConnected");
                    AppLogger.Warn($"DeviceConnect blocked: IsDeviceConnected={IsDeviceConnected}, ManagerReady={_bt.IsReady}, Status={DeviceConnectionStatus}", "OnboardingViewModel");
                    return;
                }
                break;

            case WizardStep.ButtonTest:
                if (!HasButtonTested)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_ButtonNotTested");
                    return;
                }
                break;

            case WizardStep.AudioTest:
                if (!HasAudioTested)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_AudioNotTested");
                    return;
                }
                break;

            case WizardStep.ImeConfig:
                if (!ValidateToolConfig()) return;
                break;

            case WizardStep.TranscriptionVerify:
                AppLogger.Info($"Transcription verification submitted: shortcutError={_lastShortcutDispatchError != null}, sessionEnded={_hasVoiceTranscriptionSessionOccurred}, hasText={_hasTranscriptionTextChangedThisRound}, confirmed={IsTranscriptionVerified}", "OnboardingViewModel");
                if (!string.IsNullOrEmpty(_lastShortcutDispatchError))
                {
                    ValidationError = _lastShortcutDispatchError;
                    return;
                }
                if (!_hasVoiceTranscriptionSessionOccurred)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_NoVoiceSession");
                    return;
                }
                bool external = CanConfirmExternalTranscription && ConfirmExternalTranscription;
                if (!_verificationSessionHadShortcut || !_verificationSessionHadAudio)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_IncompleteVoiceTest");
                    return;
                }
                if (!external && (string.IsNullOrWhiteSpace(TranscriptionTestText) || !_hasTranscriptionTextChangedThisRound))
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_EmptyTranscription") +
                        (CableOutputStatus == CableOutputReadiness.Active
                            ? AppLocalization.Get("Onboarding_Err_EmptyTranscriptionHint")
                            : DriverStatusMessage);
                    return;
                }
                if (!IsTranscriptionVerified)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_NotVerified");
                    return;
                }
                break;
        }

        AdvanceStep();
    }

    private bool CanSkipOrdinaryButtonTest() =>
        CurrentWizardStep == WizardStep.ButtonTest && IsDeviceConnected && !HasButtonTested;

    [RelayCommand(CanExecute = nameof(CanSkipOrdinaryButtonTest))]
    private void SkipOrdinaryButtonTest()
    {
        if (!CanSkipOrdinaryButtonTest()) return;
        AppLogger.Info("Ordinary button verification skipped by user", "OnboardingViewModel");
        ValidationError = string.Empty;
        AdvanceStep();
    }

    private void AdvanceStep()
    {
        if (CurrentStep < TotalSteps)
        {
            AppLogger.Info($"Wizard progressing from Step {CurrentStep} to {CurrentStep + 1} ({CurrentWizardStep})", "OnboardingViewModel");
            CurrentStep++;
            UpdateStepMetadata();
        }
        else
        {
            Complete();
        }
    }

    [RelayCommand]
    public void SkipSetup()
    {
        if (!CanSkipSetup) return;
        if (CurrentWizardStep is WizardStep.AudioTest or WizardStep.TranscriptionVerify)
            _ = _bt.StopVoiceSessionAsync();
        if (!_config.TrySaveOnboarding(null, null, completed: false, out _))
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_SaveFailed");
            return;
        }
        AppLogger.Info($"First-time setup skipped at {CurrentWizardStep}", "OnboardingViewModel");
        RequestClose?.Invoke();
    }

    [RelayCommand]
    public void OpenVoiceVerificationHelp() => AppLinks.OpenExternalUrl(AppLinks.InputMethodsFaqUrl);

    [RelayCommand]
    public void PreviousStep()
    {
        ValidationError = string.Empty;
        if (CurrentStep > 1)
        {
            CurrentStep--;
            UpdateStepMetadata();
        }
    }

    [RelayCommand]
    public void Complete()
    {
        if (Mode == WizardMode.Full)
        {
            if (DriverStatus != DriverReadinessStatus.Ready)
            {
                RefreshDriverStatus();
            }
            if (DriverStatus != DriverReadinessStatus.Ready)
            {
                ValidationError = AppLocalization.Get("Onboarding_Err_DriverIncomplete");
                return;
            }
            if (!IsDeviceConnected)
            {
                ValidationError = AppLocalization.Get("Onboarding_Err_DeviceRequiredFull");
                return;
            }
        }
        else if (Mode == WizardMode.DeviceOnly)
        {
            if (!IsDeviceConnected)
            {
                ValidationError = AppLocalization.Get("Onboarding_Err_DeviceRequiredAdd");
                return;
            }
        }
        InputToolConfig? tool = null;
        if (Mode is WizardMode.Full or WizardMode.Integration)
        {
            if (!ValidateToolConfig()) return;
            tool = new InputToolConfig
            {
                Tool = SelectedTool,
                TriggerMode = TriggerMode,
                Shortcut = ShortcutText
            };
        }

        if (SelectedDevice != null)
        {
            if (string.IsNullOrEmpty(SelectedDevice.HidDevicePath) && SelectedDevice.BluetoothAddress != 0)
            {
                var info = HidDeviceReader.FindBestDevice(SelectedDevice.BluetoothAddress);
                if (info != null)
                {
                    SelectedDevice.HidDevicePath = info.Path;
                    SelectedDevice.HidUsagePage = info.UsagePage;
                    SelectedDevice.HidUsage = info.Usage;
                    SelectedDevice.HidReportLength = info.InputReportByteLength;
                    SelectedDevice.HidCaptureStatus = AppLocalization.Get("Devices_HidStatus_Ready");
                }
            }
        }

        if (!_config.TrySaveOnboarding(tool, SelectedDevice, Mode == WizardMode.Full ? true : null, out var savedDevice))
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_SaveFailed");
            return;
        }
        SelectedDevice = savedDevice;
        IsCompleted = true;
        AppLogger.Info($"Wizard completed (Mode={Mode}) and configuration saved", "OnboardingViewModel");
        RequestClose?.Invoke();
    }

    private void UpdateStepMetadata()
    {
        StepTitle = Mode switch
        {
            WizardMode.Full => CurrentWizardStep switch
            {
                WizardStep.Welcome => AppLocalization.Get("Onboarding_Step_Full_1"),
                WizardStep.DriverCheck => AppLocalization.Get("Onboarding_Step_Full_2"),
                WizardStep.DeviceConnect => AppLocalization.Get("Onboarding_Step_Full_3"),
                WizardStep.ButtonTest => AppLocalization.Get("Onboarding_Step_Full_4"),
                WizardStep.AudioTest => AppLocalization.Get("Onboarding_Step_Full_5"),
                WizardStep.ImeConfig => AppLocalization.Get("Onboarding_Step_Full_6"),
                WizardStep.TranscriptionVerify => AppLocalization.Get("Onboarding_Step_Full_7"),
                WizardStep.Complete => AppLocalization.Get("Onboarding_Step_Full_8"),
                _ => AppLocalization.Get("Onboarding_Step_Full_Default")
            },
            WizardMode.Integration => CurrentWizardStep switch
            {
                WizardStep.ImeConfig => AppLocalization.Get("Onboarding_Step_Int_1"),
                WizardStep.TranscriptionVerify => AppLocalization.Get("Onboarding_Step_Int_2"),
                WizardStep.Complete => AppLocalization.Get("Onboarding_Step_Int_3"),
                _ => AppLocalization.Get("Onboarding_Step_Int_Default")
            },
            _ => CurrentWizardStep switch
            {
                WizardStep.DeviceConnect => AppLocalization.Get("Onboarding_Step_Dev_1"),
                WizardStep.ButtonTest => AppLocalization.Get("Onboarding_Step_Dev_2"),
                WizardStep.AudioTest => AppLocalization.Get("Onboarding_Step_Dev_3"),
                WizardStep.Complete => AppLocalization.Get("Onboarding_Step_Dev_4"),
                _ => AppLocalization.Get("Onboarding_Step_Dev_Default")
            }
        };

        OnPropertyChanged(nameof(CurrentWizardStep));
        OnPropertyChanged(nameof(StepProgressText));
        OnPropertyChanged(nameof(CompleteSummaryTitle));
        OnPropertyChanged(nameof(CompleteSummaryDescription));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(CanGoPrevious));
    }
}
