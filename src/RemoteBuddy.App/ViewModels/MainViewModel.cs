// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private record struct ActiveVoiceSession(ulong DeviceAddress, long Token, VoiceTriggerMode TriggerMode, string Shortcut, TargetInputTool Tool, bool UsesUsbIp, Action? ReleaseAudio, bool ShortcutSent = false);

    private readonly ConfigService _configService;
    private readonly IBluetoothManager _bluetoothManager;
    private readonly RawInputReceiver _rawInputReceiver = new();
    private readonly Dictionary<ulong, HidDeviceReader> _hidReaders = new();
    private readonly ChromecastButtonReceiver _chromecastButtonReceiver = new();
    private readonly RemoteVoiceKeyGuard _voiceKeyGuard;
    internal IAppComposerFocus AppComposerFocusForTest { get; set; } = new AppComposerFocus();
    private CancellationTokenSource? _pendingAppFocus;
    private readonly UsbKeyboardDriverViewModel _usbKeyboardDriver;
    private readonly object _voiceLifecycleLock = new();
    private ActiveVoiceSession? _activeVoiceSession;
    private long _voiceEventSeq;
    private ulong _liveVoiceAddress;
    private long _liveVoiceToken;
    private ulong _voiceKeyGuardOwnerAddress;

    internal Func<bool> IsAdministratorForTest { get; set; } = BluetoothAdapterHelper.IsAdministrator;
    internal Func<string, bool> SendShortcutClickForTest { get; set; } = NativeInputSender.SendShortcutClick;
    internal Func<string, bool> SendVoiceShortcutDownForTest { get; set; } = NativeInputSender.SendShortcutDown;
    internal Func<string, bool> SendVoiceShortcutUpForTest { get; set; } = NativeInputSender.SendShortcutUp;
    internal Func<string, bool> SendVoiceShortcutClickForTest { get; set; } = NativeInputSender.SendShortcutClick;
    internal Func<MediaCommand, bool> SendMediaForTest { get; set; } = NativeInputSender.SendMedia;
    internal Func<bool> RestartAsAdministratorForTest { get; set; } = BluetoothAdapterHelper.RestartAppAsAdministrator;
    internal Func<Guid, bool> ResumeOnboardingAsAdministrator { get; set; } = id => BluetoothAdapterHelper.RestartAppAsAdministrator(id);
    internal Func<Task<(bool Success, string Message)>> RestartBluetoothAdapterForTest { get; set; } = BluetoothAdapterHelper.RestartBluetoothAdapterAsync;
    private Func<bool>? _isBthPortConfiguredForTest;
    internal Func<bool>? IsBthPortConfiguredForTest
    {
        get => _isBthPortConfiguredForTest;
        set
        {
            _isBthPortConfiguredForTest = value;
            EnvironmentVm?.ResetBthPortRegistryBaselineForTest();
        }
    }

    private Func<int>? _bthPortRevisionForTest;
    internal Func<int>? BthPortRevisionForTest
    {
        get => _bthPortRevisionForTest;
        set
        {
            _bthPortRevisionForTest = value;
            EnvironmentVm?.ResetBthPortRegistryBaselineForTest();
        }
    }

    internal Func<bool>? IsBthPortJustConfiguredForTest { get; set; }
    internal ActionFeedbackCenter ActionFeedbackCenter { get; }
    internal IUsbKeyboardSender? UsbKeyboardForTest
    {
        get => _usbKeyboardDriver.ReadyKeyboard;
        set => _usbKeyboardDriver.SetKeyboardForTest(value);
    }

    internal enum InputSource { Direct, RawInput, HidReader, Etw, Gatt }

    private const int DirectPassthroughWatchdogMilliseconds = 60_000;

    private sealed class HeldDirectPassthrough(
        ulong address,
        RemoteButton button,
        ushort virtualKey,
        bool usesApplicationOverride,
        ForegroundApplication? capturedForeground)
    {
        public ulong Address { get; } = address;
        public RemoteButton Button { get; } = button;
        public ushort VirtualKey { get; } = virtualKey;
        public bool UsesApplicationOverride { get; } = usesApplicationOverride;
        public ForegroundApplication? CapturedForeground { get; } = capturedForeground;
        public Action? CancelRepeatTimer { get; set; }
        public Action? CancelWatchdogTimer { get; set; }
        public bool HasActiveRepeat => CancelRepeatTimer != null;

        public void CancelRepeat()
        {
            CancelRepeatTimer?.Invoke();
            CancelRepeatTimer = null;
        }

        public void CancelTimers()
        {
            CancelRepeat();
            CancelWatchdogTimer?.Invoke();
            CancelWatchdogTimer = null;
        }
    }

    private readonly Dictionary<ulong, RemoteButtonGestures> _gestures = new();
    private readonly Dictionary<ulong, Dictionary<(RemoteButton Button, bool Down), (long Time, InputSource Source)>> _dedup = new();
    private readonly Dictionary<(ulong Address, RemoteButton Button), bool> _buttonLogicalDown = new();
    private readonly HashSet<(ulong Address, RemoteButton Button, InputSource Source)> _realtimeHidButtons = [];
    internal Func<long> GetTickCount64ForTest { get; set; } = static () => Environment.TickCount64;
    private readonly Dictionary<(ulong Address, RemoteButton Button), HeldDirectPassthrough> _heldDirectPassthrough = new();
    private readonly CommonPhraseStore _commonPhraseStore;
    private readonly CommonPhraseRouting _commonPhraseRouting = new();
    private bool _isCommonPhraseOverlayOpen;
    private CommonPhraseTarget? _commonPhraseTarget;
    private readonly HashSet<ulong> _voiceOverlayDismissHeld = new();
    internal ICommonPhraseInserter CommonPhraseInserterForTest { get; set; } = new WindowsCommonPhraseInserter();
    internal nint CommonPhraseTargetWindowHandle => _commonPhraseTarget?.WindowHandle ?? 0;
    private readonly HashSet<ulong> _readyAddresses = new();
    private readonly Dictionary<IntPtr, ulong> _rawAddresses = new();
    private readonly HashSet<IntPtr> _nonTargetRawHandles = new();
    private readonly HashSet<(ulong Address, InputSource Source, string Outcome)> _loggedButtonRoutes = [];
    // Key-mapping diagnostics are deduplicated by the full resolution signature
    // so repeated presses of the same button in the same app do not flood the log.
    private readonly HashSet<(ulong Address, RemoteButton Button, string Signature)> _loggedMappingResolutions = [];
    private readonly Action<ConfiguredButtonAction>? _executeMappingOverride;
    private EtwButtonSource[] _etwSources = [];
    private Task<bool>? _etwStartTask;
    private Task? _etwConfigurationTask;
    private bool _etwSourceUpdateFailed;
    private volatile bool _etwPacketEventSeen;
    private bool _isEtwStreamSilent;
    private int _probeRetryCompletedGeneration;
    internal Func<EtwButtonSource[], Task<bool>>? StartEtwCaptureForTest { get; set; }
    internal Func<EtwButtonSource[], Task<bool>>? UpdateEtwSourcesForTest { get; set; }
    internal Func<Task>? RefreshEtwProviderForTest { get; set; }
    internal Func<Task<bool>>? RestartEtwSessionForTest { get; set; }
    internal int[] ProbeRetryDelaysMsForTest { get; set; } = [1500, 3000, 6000];
    internal bool IsEtwRunningForTest { get; set; }
    private bool IsEtwEffectivelyRunning => IsEtwRunningForTest || _chromecastButtonReceiver.IsRunning;
    private CancellationTokenSource? _etwStartCts;
    private CancellationTokenSource? _probeRetryCts;
    private readonly HashSet<ulong> _unboundEtwAddresses = [];
    private readonly HashSet<ulong> _boundEtwAddresses = [];
    private readonly HashSet<ulong> _confirmedBleTrafficAddresses = [];
    private readonly object _etwProbeLock = new();
    private readonly SemaphoreSlim _etwProbeSerializeLock = new(1, 1);
    private long _etwProbeRound;
    private bool _etwSessionRecoveryAttempted;
    private bool _etwElevationDeclined;
    private bool _voiceKeyGuardInstalled;
    internal Func<ushort, bool, bool, bool> SendDirectPassthroughKeyForTest { get; set; } =
        (vk, isKeyUp, _) => NativeInputSender.SendKey(vk, isKeyUp);
    internal Func<int, Action, Action> ScheduleDirectPassthroughTimerForTest { get; set; } = ScheduleButtonGesture;
    internal Func<DirectPassthroughRepeatTiming?> DirectPassthroughRepeatTimingForTest { get; set; } =
        NativeInputSender.GetSystemDirectPassthroughRepeatTiming;
    internal Func<ForegroundApplication?> CaptureForegroundApplicationForTest { get; set; } = ForegroundApplication.Capture;

    private bool HasRealtimeHidButton(ulong address, RemoteButton button) =>
        _realtimeHidButtons.Contains((address, button, InputSource.HidReader)) ||
        _realtimeHidButtons.Contains((address, button, InputSource.RawInput));

    private void ClearRealtimeHidButtons() => _realtimeHidButtons.Clear();

    private void ClearRealtimeHidButtons(ulong address) =>
        _realtimeHidButtons.RemoveWhere(key => key.Address == address);

    private void ClearRealtimeHidButtons(ulong address, InputSource source) =>
        _realtimeHidButtons.RemoveWhere(key => key.Address == address && key.Source == source);

    internal void SimulateRealtimeHidSourceExitForTest(ulong address, InputSource source)
    {
        ClearRealtimeHidButtons(address, source);
        ResetDeviceGestures(address);
    }

    private void ResetGestures()
    {
        foreach (var gestures in _gestures.Values) gestures.Reset();
        _gestures.Clear();
        _dedup.Clear();
        _buttonLogicalDown.Clear();
        ReleaseHeldDirectPassthrough(null);
    }

    private void ResetDeviceGestures(ulong address)
    {
        if (_gestures.Remove(address, out var gestures)) gestures.Reset();
        _dedup.Remove(address);
        foreach (var key in _buttonLogicalDown.Keys.Where(k => k.Address == address).ToArray())
            _buttonLogicalDown.Remove(key);
        ReleaseHeldDirectPassthrough(address);
        _voiceOverlayDismissHeld.Remove(address);
        string phraseSource = GetPhraseRoutingSource(address);
        if (string.Equals(_commonPhraseRouting.Owner, phraseSource, StringComparison.Ordinal))
        {
            CloseCommonPhraseOverlay();
        }
        _commonPhraseRouting.Reset(phraseSource);
    }

    private void ReleaseHeldDirectPassthrough(ulong? address)
    {
        foreach (var key in _heldDirectPassthrough.Keys.Where(e => address == null || e.Address == address.Value).ToArray())
        {
            ReleaseDirectPassthroughKey(key.Address, key.Button, clearLogicalDown: false, reason: "reset");
        }
    }

    private bool ReleaseDirectPassthroughKey(
        ulong address,
        RemoteButton button,
        bool clearLogicalDown = false,
        string reason = "release")
    {
        if (!_heldDirectPassthrough.Remove((address, button), out var entry)) return false;

        bool hadActiveRepeat = entry.HasActiveRepeat;
        entry.CancelTimers();
        if (clearLogicalDown)
        {
            _buttonLogicalDown[(address, button)] = false;
        }

        var remaining = _heldDirectPassthrough.Values.FirstOrDefault(e => e.VirtualKey == entry.VirtualKey);
        if (remaining == null)
        {
            SendDirectPassthroughKeyForTest(entry.VirtualKey, true, false);
            AppLogger.Info(
                $"Direct passthrough release: addr=0x{address:X12}, button={button}, vk=0x{entry.VirtualKey:X2}, reason={reason}",
                "MainViewModel");
        }
        else if (hadActiveRepeat && !_heldDirectPassthrough.Values.Any(e => e.VirtualKey == entry.VirtualKey && e.HasActiveRepeat))
        {
            var remainingDevice = KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == remaining.Address);
            if (remainingDevice != null && _bluetoothManager.IsDeviceReady(remaining.Address))
            {
                var currentForeground = CaptureForegroundApplicationForTest();
                StartDirectPassthroughRepeatIfNeeded(remaining, remainingDevice, currentForeground, useRepeatIntervalImmediately: true);
            }
        }
        return true;
    }

    private void StartDirectPassthroughRepeatIfNeeded(
        HeldDirectPassthrough entry,
        RemoteDevice sourceDevice,
        ForegroundApplication? currentForeground,
        bool useRepeatIntervalImmediately)
    {
        entry.CancelRepeat();
        if (currentForeground is { IsRemoteBuddyProcess: true }) return;
        if (DirectPassthroughRepeatTimingForTest() is not { } timing) return;

        int nextDelay = useRepeatIntervalImmediately ? timing.RepeatIntervalMilliseconds : timing.InitialDelayMilliseconds;
        ScheduleNextTick(nextDelay);

        void ScheduleNextTick(int delayMilliseconds)
        {
            entry.CancelRepeatTimer = ScheduleDirectPassthroughTimerForTest(delayMilliseconds, OnRepeatTick);
        }

        void OnRepeatTick()
        {
            entry.CancelRepeatTimer = null;
            if (!_heldDirectPassthrough.TryGetValue((entry.Address, entry.Button), out var activeEntry) ||
                !ReferenceEquals(activeEntry, entry) ||
                !_buttonLogicalDown.GetValueOrDefault((entry.Address, entry.Button), false) ||
                !_bluetoothManager.IsDeviceReady(entry.Address))
            {
                return;
            }

            if (ActiveOnboardingVm != null || IsMappingPreviewSuppressed() || _isCommonPhraseOverlayOpen)
            {
                ReleaseDirectPassthroughKey(entry.Address, entry.Button, clearLogicalDown: false, reason: "ui_interrupted");
                return;
            }

            var nowForeground = CaptureForegroundApplicationForTest();
            if (nowForeground is { IsRemoteBuddyProcess: true })
            {
                ReleaseDirectPassthroughKey(entry.Address, entry.Button, clearLogicalDown: false, reason: "self_app_frontmost");
                return;
            }

            if (entry.UsesApplicationOverride &&
                entry.CapturedForeground is { } captured &&
                !IsSameForegroundApplication(captured, nowForeground))
            {
                ReleaseDirectPassthroughKey(entry.Address, entry.Button, clearLogicalDown: false, reason: "frontmost_application_changed");
                return;
            }

            var liveDevice = KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == entry.Address) ?? sourceDevice;
            var liveMapping = liveDevice.ResolveButtonMapping(entry.Button, nowForeground?.ExecutablePath, nowForeground?.PackageFamilyName);
            if (liveMapping == null ||
                !ButtonActionCatalog.SupportsDirectPassthrough(entry.Button) ||
                liveMapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action != ButtonAction.DirectPassthrough)
            {
                ReleaseDirectPassthroughKey(entry.Address, entry.Button, clearLogicalDown: false, reason: "mapping_changed");
                return;
            }

            if (!SendDirectPassthroughKeyForTest(entry.VirtualKey, false, true))
            {
                return;
            }

            ScheduleNextTick(timing.RepeatIntervalMilliseconds);
        }
    }

    private static bool IsSameForegroundApplication(ForegroundApplication captured, ForegroundApplication? current)
    {
        if (current is not { } now) return false;
        return now.ProcessId == captured.ProcessId ||
            (captured.PackageFamilyName is not null &&
             string.Equals(captured.PackageFamilyName, now.PackageFamilyName, StringComparison.OrdinalIgnoreCase)) ||
            (captured.ExecutablePath is not null &&
             string.Equals(captured.ExecutablePath, now.ExecutablePath, StringComparison.OrdinalIgnoreCase));
    }

    private static string GetPhraseRoutingSource(ulong address) => $"hid:{address:X12}";

    [ObservableProperty]
    private string _currentTitle = "Remote Buddy (Windows)";

    [ObservableProperty]
    private string _activePageName = "General";

    [ObservableProperty]
    private bool _isConnected = false;

    [ObservableProperty]
    private string _connectedDeviceName = AppLocalization.Get("Sidebar_NoDevice");

    [ObservableProperty]
    private float _currentAudioLevel = 0f;

    [ObservableProperty]
    private bool _isVoiceActive = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarningBanner))]
    private string _warningBannerMessage = string.Empty;

    [ObservableProperty]
    private string _warningBannerActionText = string.Empty;

    public bool HasWarningBanner => !string.IsNullOrEmpty(WarningBannerMessage);
    public bool HasSettingsSaveFailure => _configService.HasSaveFailure;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EtwIndicatorText))]
    [NotifyPropertyChangedFor(nameof(EtwIndicatorColor))]
    private EtwCaptureStatus _etwCaptureStatus = EtwCaptureStatus.Idle;

    private enum WarningKind { None, Audio, Etw, UsbKeyboard, TruncatedInput, EtwSilent }
    private enum TruncatedBannerVariant { Pending, Admin, NeedAdmin, BtRestartFailed }
    private WarningKind _activeWarningKind;
    private bool _truncatedBannerActionIsElevation;
    private string? _activeWarningAudioReason;
    private string? _activeWarningUsbMessageKey;
    private string? _activeWarningUsbRecoveryKey;
    private bool _activeWarningEtwSilentPrimary;
    private TruncatedBannerVariant _activeTruncatedVariant;
    private string? _activeBtRestartError;
    private bool _isRestartingBluetoothAdapter;

    public string EtwIndicatorText => EtwCaptureStatus switch
    {
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker when _isEtwStreamSilent => AppLocalization.Get("Etw_Indicator_Silent"),
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker => AppLocalization.Get("Etw_Indicator_Running"),
        EtwCaptureStatus.Starting => AppLocalization.Get("Etw_Indicator_Starting"),
        EtwCaptureStatus.ElevationDeclined => AppLocalization.Get("Etw_Indicator_Declined"),
        EtwCaptureStatus.Disconnected => AppLocalization.Get("Etw_Indicator_Disconnected"),
        EtwCaptureStatus.Failed => AppLocalization.Get("Etw_Indicator_Failed"),
        _ => AppLocalization.Get("Etw_Indicator_Idle")
    };

    public string EtwIndicatorColor => EtwCaptureStatus switch
    {
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker when _isEtwStreamSilent => "#FFB347",
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker => "#44FF88",
        EtwCaptureStatus.Starting => "#88CCFF",
        EtwCaptureStatus.ElevationDeclined or EtwCaptureStatus.Disconnected => "#FFB347",
        EtwCaptureStatus.Failed => "#FF6666",
        _ => "#888888"
    };

    public GeneralViewModel GeneralVm { get; }
    public DevicesViewModel DevicesVm { get; }
    public MappingViewModel MappingVm { get; }
    public CommonPhrasesViewModel CommonPhrasesVm { get; }
    public IntegrationsViewModel IntegrationsVm { get; }
    public EnvironmentViewModel EnvironmentVm { get; }
    public AppIntegrationViewModel AppIntegrationVm { get; }
    public AboutViewModel AboutVm { get; }
    public SettingsViewModel SettingsVm { get; }
    internal CommonPhraseStore CommonPhraseStore => _commonPhraseStore;

    private OnboardingViewModel? _activeOnboardingVm;
    public OnboardingViewModel? ActiveOnboardingVm
    {
        get => _activeOnboardingVm;
        set
        {
            if (ReferenceEquals(_activeOnboardingVm, value)) return;
            CancelPendingAppFocus();
            bool leavingVoiceOnboarding = _activeOnboardingVm is { Mode: not WizardMode.DeviceOnly };
            if (_activeOnboardingVm != null)
            {
                _activeOnboardingVm.UsbKeyboardDriver = null;
                _activeOnboardingVm.PropertyChanged -= OnOnboardingPropertyChanged;
            }
            _activeOnboardingVm = value;
            bool enteringVoiceOnboarding = _activeOnboardingVm is { Mode: not WizardMode.DeviceOnly };
            if (_activeOnboardingVm != null)
            {
                _activeOnboardingVm.UsbKeyboardDriver = _usbKeyboardDriver;
                _activeOnboardingVm.PropertyChanged += OnOnboardingPropertyChanged;
            }
            if (leavingVoiceOnboarding || enteringVoiceOnboarding)
            {
                ResetVoiceShortcutToPrimary();
            }
            ResetGestures();
            RefreshInputSources();
            UpdateUsbKeyboardRequirement();
            UpdateVoiceKeyGuard();
            if (value == null)
            {
                ApplyPendingTemporaryVoiceShortcut();
                ReconnectDeferredProbeDevicesAfterOnboarding();
            }
        }
    }

    private InputToolConfig GetEffectiveInputToolConfig()
    {
        var saved = _configService.Current.InputTool;
        if (ActiveOnboardingVm is { } onboarding) return onboarding.ActiveVerificationInputTool ?? saved;
        if (_voiceShortcutState.IsPrimary) return saved;
        return new InputToolConfig
        {
            Tool = saved.Tool,
            TriggerMode = saved.TriggerMode,
            PreferredAudioInputDevice = saved.PreferredAudioInputDevice,
            Shortcut = _voiceShortcutState.ResolveEffectiveShortcut(saved.Shortcut)
        };
    }

    private void OnOnboardingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(OnboardingViewModel.SelectedTool)) UpdateUsbKeyboardRequirement();
        if (args.PropertyName is nameof(OnboardingViewModel.CurrentStep)
            or nameof(OnboardingViewModel.ShortcutText)
            or nameof(OnboardingViewModel.SelectedTool)
            or nameof(OnboardingViewModel.TriggerMode))
        {
            UpdateVoiceKeyGuard();
        }
    }

    private void UpdateUsbKeyboardRequirement()
    {
        var tool = ActiveOnboardingVm is { Mode: WizardMode.Full or WizardMode.Integration } onboarding
            ? onboarding.SelectedTool
            : _configService.Current.InputTool.Tool;
        _usbKeyboardDriver.IsRequired = InputToolConfig.UsesUsbIp(tool);
    }

    internal void ShowVoiceShortcutStartupNotice()
    {
        if (!_configService.Current.InputTool.UsesUsbIpShortcut || IsAdministratorForTest() || HasWarningBanner)
            return;

        _activeWarningKind = WarningKind.UsbKeyboard;
        _activeWarningUsbMessageKey = "Warning_UsbKeyboardAdmin";
        _activeWarningUsbRecoveryKey = "Warning_Action_RestartAdmin";
        ApplyActiveWarningLocalization();
    }

    private volatile bool _isMainWindowOpen;

    public bool IsMainWindowOpen
    {
        get => _isMainWindowOpen;
        set
        {
            _isMainWindowOpen = value;
            if (!value && CurrentAudioLevel != 0f)
            {
                RunOnUi(() => CurrentAudioLevel = 0f);
            }
        }
    }

    public bool IsMainWindowActive { get; set; }

    public bool IsModalConfirmationOpen { get; set; }

    internal bool IsMappingPreviewSuppressed() =>
        ActiveOnboardingVm == null && (IsMainWindowActive || IsModalConfirmationOpen) && ActivePageName == "Mapping";

    private int _buttonSourceGeneration;

    public event Action<WizardMode>? RequestOpenWizard;
    public event Action<object?>? RequestOpenNewRemoteProbe;
    public event Action<RemoteModelType?, CommonPhraseStore>? RequestToggleCommonPhraseOverlay;
    public event Action? RequestCloseCommonPhraseOverlay;
    public event Action? RequestActivateMainWindow;

    public MainViewModel(ConfigService configService, IBluetoothManager bluetoothManager)
        : this(configService, bluetoothManager, null) { }

    internal MainViewModel(ConfigService configService, IBluetoothManager bluetoothManager, Action<ConfiguredButtonAction>? executeMapping,
        Func<IUsbKeyboardSender?>? loadUsbKeyboard = null, Func<bool>? isAdministrator = null)
    {
        if (isAdministrator != null) IsAdministratorForTest = isAdministrator;
        _executeMappingOverride = executeMapping;
        _configService = configService;
        _bluetoothManager = bluetoothManager;
        ActionFeedbackCenter = new ActionFeedbackCenter(
            hideAllFeedback: () => _configService.Current.HideAllActionFeedback,
            hideSuccessFeedback: () => _configService.Current.HideSuccessActionFeedback);
        _commonPhraseStore = new CommonPhraseStore(
            CommonPhraseStore.ResolveDefaultPathForConfigDirectory(_configService.ConfigFilePath));
        _voiceKeyGuard = new RemoteVoiceKeyGuard(
            () => _voiceKeyGuardOwnerAddress != 0 &&
                _bluetoothManager.SessionState is BluetoothSessionState.Opening or BluetoothSessionState.Streaming or BluetoothSessionState.Draining,
            DescribeVoiceSession);
        _rawInputReceiver.PhysicalVoiceKeyPressed += OnRawVoiceKey;

        GeneralVm = new GeneralViewModel(_configService, _bluetoothManager, mode => RequestOpenWizard?.Invoke(mode), Navigate);
        DevicesVm = new DevicesViewModel(_configService, _bluetoothManager, mode => RequestOpenWizard?.Invoke(mode));
        MappingVm = new MappingViewModel(_configService, mode => RequestOpenWizard?.Invoke(mode), Navigate);
        CommonPhrasesVm = new CommonPhrasesViewModel(_commonPhraseStore, () => MappingVm.SelectedDevice?.ModelType, () => Navigate("Mapping"));
        DevicesVm.DevicesChanged += OnDevicesChanged;
        IntegrationsVm = new IntegrationsViewModel(_configService, mode => RequestOpenWizard?.Invoke(mode));
        _usbKeyboardDriver = new UsbKeyboardDriverViewModel(
            () => IsAdministratorForTest(), FinishUsbKeyboardVoiceSession, loadUsbKeyboard,
            restartAsAdministrator: RestartAsAdministrator);
        EnvironmentVm = new EnvironmentViewModel(
            () => IsAdministratorForTest(),
            () => IsBthPortConfiguredForTest?.Invoke() ?? BthPortRegistryHelper.IsConfigured(),
            () => BthPortRevisionForTest?.Invoke() ?? BthPortRegistryHelper.ConfigurationRevision)
        {
            UsbKeyboardDriver = _usbKeyboardDriver,
            RestartBluetoothAdapter = () => RestartBluetoothAdapterForTest(),
            RestartApplicationAsAdministrator = RestartAsAdministrator,
            RetryFailedButtonCapture = () =>
            {
                if (EtwCaptureStatus is EtwCaptureStatus.Failed or EtwCaptureStatus.Disconnected)
                    RetryEtwCapture();
            }
        };
        GeneralVm.ObservePermissionDetails(EnvironmentVm);
        UpdateUsbKeyboardRequirement();
        AppIntegrationVm = new AppIntegrationViewModel(_configService);
        AppIntegrationVm.SettingsChanged += CancelPendingAppFocus;
        AboutVm = new AboutViewModel(
            _configService,
            Services.WindowsRelease.FetchAsync,
            BuildDiagnosticSnapshot,
            openNewRemoteProbe: () => RequestOpenNewRemoteProbe?.Invoke(null));
        SettingsVm = new SettingsViewModel(_configService, mode => RequestOpenWizard?.Invoke(mode));
        GeneralVm.PreferencesChanged += OnGeneralPreferencesChanged;
        SettingsVm.PreferencesChanged += OnSettingsPreferencesChanged;
        AboutVm.PreferencesChanged += OnAboutPreferencesChanged;
        UpdateVoiceKeyGuard();

        _rawInputReceiver.DeviceFilter = IsTargetDevice;
        _rawInputReceiver.DeviceModelResolver = ResolveRawModelType;

        _bluetoothManager.ConnectionStatusChanged += OnConnectionStatusChanged;
        _bluetoothManager.AudioLevelChanged += OnAudioLevelChanged;
        _bluetoothManager.VoiceSessionStarted += OnVoiceSessionStarted;
        _bluetoothManager.VoiceSessionEnded += OnVoiceSessionEnded;
        _bluetoothManager.VoiceButtonPressed += OnVoiceButtonPressed;
        _bluetoothManager.AudioOutputFailed += OnAudioOutputFailed;
        _bluetoothManager.GattButtonEvent += OnGattButtonEvent;
        _rawInputReceiver.ButtonEvent += OnRawButtonEvent;
        _chromecastButtonReceiver.ButtonEvent += OnChromecastButtonEvent;
        _chromecastButtonReceiver.TruncatedPacketDetected += OnChromecastTruncatedPacketDetected;
        _chromecastButtonReceiver.DeviceDisconnected += OnEtwDeviceDisconnected;
        _chromecastButtonReceiver.SourceBound += OnEtwSourceBound;
        _chromecastButtonReceiver.PacketEventSeen += OnEtwPacketEventSeen;
        _chromecastButtonReceiver.UnexpectedDisconnect += OnEtwUnexpectedDisconnect;
        _chromecastButtonReceiver.StatusChanged += OnEtwStatusChanged;
        _configService.SaveFailureChanged += OnSettingsSaveFailureChanged;
        AppLocalization.LanguageChanged += OnAppLocalizationChanged;
    }

    private void OnAppLocalizationChanged() => RunOnUi(RefreshLocalization);

    internal void RefreshLocalization()
    {
        UpdateConnectedDeviceName(false, string.Empty);
        OnPropertyChanged(nameof(EtwIndicatorText));
        OnPropertyChanged(nameof(TemporaryVoiceShortcutStatus));
        if (_activeWarningKind != WarningKind.None)
        {
            if (_activeWarningKind == WarningKind.TruncatedInput && _isRestartingBluetoothAdapter)
                WarningBannerMessage = AppLocalization.Get("Warning_Bt_Restarting");
            else
                ApplyActiveWarningLocalization();
        }

        GeneralVm.RefreshLocalization();
        DevicesVm.RefreshLocalization();
        MappingVm.RefreshLocalization();
        CommonPhrasesVm.RefreshLocalization();
        IntegrationsVm.RefreshLocalization();
        EnvironmentVm.RefreshLocalization();
        AppIntegrationVm.RefreshLocalization();
        AboutVm.RefreshLocalization();
        SettingsVm.RefreshLocalization();
        _usbKeyboardDriver.RefreshLocalization();
    }

    private void ApplyActiveWarningLocalization()
    {
        switch (_activeWarningKind)
        {
            case WarningKind.UsbKeyboard:
                WarningBannerMessage = AppLocalization.Get(_activeWarningUsbMessageKey ?? "Warning_UsbKeyboardAdmin");
                WarningBannerActionText = AppLocalization.Get(_activeWarningUsbRecoveryKey ?? "Warning_Action_RestartAdmin");
                break;
            case WarningKind.Audio:
                WarningBannerMessage = string.IsNullOrWhiteSpace(_activeWarningAudioReason)
                    ? AppLocalization.Get("Warning_AudioOutput_NotReady")
                    : AppLocalization.Format("Warning_AudioOutput_Failed", _activeWarningAudioReason);
                WarningBannerActionText = AppLocalization.Get("Warning_Action_ViewDriver");
                break;
            case WarningKind.Etw:
                WarningBannerMessage = EtwCaptureStatus switch
                {
                    EtwCaptureStatus.ElevationDeclined => AppLocalization.Get("Warning_Etw_Declined"),
                    EtwCaptureStatus.Disconnected => AppLocalization.Get("Warning_Etw_Disconnected"),
                    _ => AppLocalization.Get("Warning_Etw_Failed")
                };
                WarningBannerActionText = EtwCaptureStatus switch
                {
                    EtwCaptureStatus.ElevationDeclined => AppLocalization.Get("Warning_Action_Reelevate"),
                    EtwCaptureStatus.Disconnected => AppLocalization.Get("Warning_Action_RestartService"),
                    _ => AppLocalization.Get("Warning_Action_RetryStart")
                };
                break;
            case WarningKind.EtwSilent:
                WarningBannerMessage = AppLocalization.Get(_activeWarningEtwSilentPrimary
                    ? "Warning_EtwSilent_Primary"
                    : "Warning_EtwSilent_Supplementary");
                WarningBannerActionText = string.Empty;
                break;
            case WarningKind.TruncatedInput:
                (WarningBannerMessage, WarningBannerActionText) = _activeTruncatedVariant switch
                {
                    TruncatedBannerVariant.Pending => (AppLocalization.Get("Warning_Truncated_Pending"), AppLocalization.Get("Warning_Action_RestartBluetooth")),
                    TruncatedBannerVariant.Admin => (AppLocalization.Get("Warning_Truncated_Admin"), AppLocalization.Get("Warning_Action_RestartBluetooth")),
                    TruncatedBannerVariant.NeedAdmin => (AppLocalization.Get("Warning_Truncated_NeedAdmin"), AppLocalization.Get("Warning_Action_RestartAdmin")),
                    TruncatedBannerVariant.BtRestartFailed => (AppLocalization.Format("Warning_Bt_RestartFailed", _activeBtRestartError ?? string.Empty), AppLocalization.Get("Warning_Action_RestartBluetooth")),
                    _ => (string.Empty, string.Empty)
                };
                break;
        }
    }

    private void OnSettingsSaveFailureChanged() => RunOnUi(() => OnPropertyChanged(nameof(HasSettingsSaveFailure)));

    [RelayCommand]
    private void RetrySettingsSave() => _configService.Save();

    private void OnDevicesChanged()
    {
        _bluetoothManager.SetAutoReconnectTargets(_configService.Current.Devices.Select(d => d.BluetoothAddress));
        MappingVm.SyncWithDevices();
        RefreshInputSources();
    }

    private void OnAudioOutputFailed(ulong address, string reason) => RunOnUi(() =>
    {
        _activeWarningKind = WarningKind.Audio;
        _activeWarningAudioReason = reason;
        ApplyActiveWarningLocalization();
        EnvironmentVm.RefreshStatus();
    });

    private void OnEtwStatusChanged(EtwCaptureStatus status) => RunOnUi(() =>
    {
        EtwCaptureStatus = status;
        EnvironmentVm.UpdateEtwStatus(status);

        switch (status)
        {
            case EtwCaptureStatus.ElevationDeclined:
            case EtwCaptureStatus.Disconnected:
            case EtwCaptureStatus.Failed:
                ClearEtwStreamSilentState(dismissWarningBanner: false);
                _activeWarningKind = WarningKind.Etw;
                ApplyActiveWarningLocalization();
                break;
            case EtwCaptureStatus.RunningInProcess:
            case EtwCaptureStatus.RunningElevatedWorker:
            case EtwCaptureStatus.Idle:
                if (_activeWarningKind == WarningKind.Etw)
                {
                    DismissWarningBanner();
                }
                break;
        }
    });

    internal void SimulateEtwStatusForTest(EtwCaptureStatus status) => OnEtwStatusChanged(status);
    internal void SimulateEtwPacketEventSeenForTest() => OnEtwPacketEventSeen();

    [RelayCommand]
    public void DismissWarningBanner()
    {
        _activeWarningKind = WarningKind.None;
        _truncatedBannerActionIsElevation = false;
        WarningBannerMessage = string.Empty;
        WarningBannerActionText = string.Empty;
    }

    [RelayCommand]
    public void ExecuteWarningBannerAction()
    {
        switch (_activeWarningKind)
        {
            case WarningKind.UsbKeyboard:
                if (IsAdministratorForTest()) Navigate("Permissions");
                else RestartAsAdministrator();
                break;
            case WarningKind.Audio:
                Navigate("Permissions");
                break;
            case WarningKind.Etw:
                RetryEtwCapture();
                break;
            case WarningKind.TruncatedInput:
                if (_truncatedBannerActionIsElevation)
                    RestartAsAdministrator();
                else
                    _ = RestartBluetoothAdapterFromBannerAsync();
                break;
        }
    }

    private async Task RestartBluetoothAdapterFromBannerAsync()
    {
        if (_isRestartingBluetoothAdapter) return;
        _isRestartingBluetoothAdapter = true;
        _activeWarningKind = WarningKind.TruncatedInput;
        _truncatedBannerActionIsElevation = false;
        WarningBannerMessage = AppLocalization.Get("Warning_Bt_Restarting");
        WarningBannerActionText = string.Empty;

        try
        {
            var (success, message) = await EnvironmentVm.RestartBthPortAsync();
            if (_activeWarningKind != WarningKind.TruncatedInput) return;
            WarningBannerMessage = message;
            bool configured = IsBthPortConfiguredForTest?.Invoke() ?? BthPortRegistryHelper.IsConfigured();
            _truncatedBannerActionIsElevation = !success && !IsAdministratorForTest() && !configured;
            WarningBannerActionText = _truncatedBannerActionIsElevation
                ? AppLocalization.Get("Warning_Action_RestartAdmin")
                : string.Empty;
        }
        catch (Exception ex)
        {
            if (_activeWarningKind != WarningKind.TruncatedInput) return;
            _activeTruncatedVariant = TruncatedBannerVariant.BtRestartFailed;
            _activeBtRestartError = ex.Message;
            _truncatedBannerActionIsElevation = false;
            ApplyActiveWarningLocalization();
        }
        finally
        {
            _isRestartingBluetoothAdapter = false;
        }
    }

    private void RestartAsAdministrator()
    {
        var onboarding = ActiveOnboardingVm;
        bool restarted = onboarding is { UsesUsbKeyboard: true, CurrentWizardStep: WizardStep.ImeConfig or WizardStep.TranscriptionVerify }
            ? RestartOnboardingAsAdministrator(onboarding)
            : RestartAsAdministratorForTest();
        if (!restarted) return;

        if (System.Windows.Application.Current is App app)
        {
            app.ExitApplication();
            return;
        }

        if (System.Windows.Application.Current?.MainWindow is Views.MainWindow mw)
        {
            mw.IsExplicitExit = true;
        }
        System.Windows.Application.Current?.Shutdown();
    }

    private bool RestartOnboardingAsAdministrator(OnboardingViewModel onboarding)
    {
        Guid resumeId = Guid.NewGuid();
        var draft = onboarding.CreateElevationDraft();
        if (!draft.TrySave(_configService.ConfigFilePath, resumeId))
        {
            onboarding.ValidationError = AppLocalization.Get("Onboarding_Err_SaveElevationDraft");
            return false;
        }

        if (ResumeOnboardingAsAdministrator(resumeId)) return true;
        OnboardingElevationDraft.Delete(_configService.ConfigFilePath, resumeId);
        return false;
    }

    [RelayCommand]
    public void RetryEtwCapture()
    {
        RefreshInputSources(forceRetry: true);
    }

    private IEnumerable<RemoteDevice> KnownRemotes()
    {
        if (ActiveOnboardingVm?.SelectedDevice is { BluetoothAddress: not 0 } onboarding)
            yield return onboarding;
        foreach (var device in _configService.Current.Devices)
            if (device.BluetoothAddress != 0)
                yield return device;
    }

    internal void RefreshInputSources() => RefreshInputSources(forceRetry: false);

    internal void RefreshInputSources(bool forceRetry)
    {
        if (_isNewRemoteProbeActive) return;
        if (forceRetry)
        {
            _etwElevationDeclined = false;
            _etwSourceUpdateFailed = false;
            ClearEtwStreamSilentState(dismissWarningBanner: true);
        }
        _nonTargetRawHandles.Clear();

        var devices = KnownRemotes().DistinctBy(device => device.BluetoothAddress).ToArray();
        var ready = devices.Where(device => _bluetoothManager.IsDeviceReady(device.BluetoothAddress)).ToArray();
        bool t1SearchSuppressionEnabled = ready.Any(device => device.Definition.Capabilities.SuppressesAcSearchKey);
        if (_voiceKeyGuard.IsT1SearchSuppressionEnabled != t1SearchSuppressionEnabled)
        {
            _voiceKeyGuard.IsT1SearchSuppressionEnabled = t1SearchSuppressionEnabled;
            AppLogger.Info($"T1 native AC Search guard enabled={t1SearchSuppressionEnabled}, hookInstalled={_voiceKeyGuardInstalled}, tick={Environment.TickCount64}", "MainViewModel");
        }
        bool browserHomeSuppressionEnabled = ready.Any(device => device.Definition.Capabilities.SuppressesBrowserHomeKey);
        if (_voiceKeyGuard.IsBrowserHomeSuppressionEnabled != browserHomeSuppressionEnabled)
        {
            _voiceKeyGuard.IsBrowserHomeSuppressionEnabled = browserHomeSuppressionEnabled;
            AppLogger.Info($"Native Browser Home guard enabled={browserHomeSuppressionEnabled}, hookInstalled={_voiceKeyGuardInstalled}, tick={Environment.TickCount64}", "MainViewModel");
        }
        bool hadReadyAddresses = _readyAddresses.Count > 0;
        var addresses = ready.Select(device => device.BluetoothAddress).ToHashSet();
        _chromecastButtonReceiver.SetReadyAddresses(addresses);
        if (hadReadyAddresses && addresses.Count == 0)
        {
            lock (_etwProbeLock)
            {
                _etwPacketEventSeen = false;
                if (IsEtwEffectivelyRunning)
                    _etwSessionRecoveryAttempted = false;
            }
        }
        foreach (ulong address in _readyAddresses.Except(addresses).ToArray())
        {
            _loggedButtonRoutes.RemoveWhere(entry => entry.Address == address);
            _loggedMappingResolutions.RemoveWhere(entry => entry.Address == address);
            ClearRealtimeHidButtons(address);
            ResetDeviceGestures(address);
            lock (_etwProbeLock)
            {
                _unboundEtwAddresses.Remove(address);
                _confirmedBleTrafficAddresses.Remove(address);
            }
            foreach (var handle in _rawAddresses.Where(pair => pair.Value == address).Select(pair => pair.Key).ToArray())
            {
                _rawAddresses.Remove(handle);
                _rawInputReceiver.ResetDeviceState(handle);
            }
            if (_hidReaders.Remove(address, out var reader)) reader.Dispose();
        }

        var currentEtwSources = Volatile.Read(ref _etwSources);
        var existingByAddress = currentEtwSources
            .GroupBy(source => source.Address)
            .ToDictionary(group => group.Key, group => group.First());
        var wanted = devices.Select(device =>
        {
            var effectiveModel = device.ModelType != RemoteModelType.Unknown
                ? device.ModelType
                : RemoteCatalog.DetectModelTypeByName(device.Name);
            // Refine by DIS model number (2A24): ZTKA-IR57 shares VID/PID 18D1:9451
            // with GY3LE but uses a compact key protocol and 8 kHz in-band-header audio.
            // MultiRemoteBluetoothManager.ConnectedDeviceInformation only describes
            // the current device; DIS refinement must use this device's own info.
            var readyInfo = _bluetoothManager.IsDeviceReady(device.BluetoothAddress)
                ? _bluetoothManager.GetDeviceInformation(device.BluetoothAddress)
                : null;
            if (RemoteCatalog.RefineModelTypeFromHardware(effectiveModel, readyInfo) is { } refinedModel)
            {
                effectiveModel = refinedModel;
            }
            var definition = RemoteCatalog.Get(effectiveModel);
            var protocol = ChromecastEtwReceiver.FromStrategy(definition.EtwStrategy);
            EtwAttributeFilter filter = default;
            if (definition.Capabilities.UsesGoogleEtwCapture)
            {
                if (_bluetoothManager.IsDeviceReady(device.BluetoothAddress))
                {
                    filter = _bluetoothManager.GetEtwAttributeFilter(device.BluetoothAddress);
                }
                else if (existingByAddress.TryGetValue(device.BluetoothAddress, out var prior) &&
                         prior.Protocol == protocol)
                {
                    // Preserve the cached Google remote filter while asleep so sibling remotes do not restart ETW.
                    filter = new EtwAttributeFilter(prior.HidHandleStart, prior.HidHandleEnd, prior.ExcludedAttributes);
                }
            }
            return new EtwButtonSource(
                device.BluetoothAddress,
                Guid.NewGuid(),
                protocol,
                filter.HidHandleStart,
                filter.HidHandleEnd,
                filter.ExcludedAttributes);
        }).ToArray();
        bool shouldStartCapture = !IsEtwEffectivelyRunning && _etwStartTask is not { IsCompleted: false };
        bool rebuild = !EtwSourcesMatch(currentEtwSources, wanted) || shouldStartCapture;
        if (rebuild)
        {
            int generation = Interlocked.Increment(ref _buttonSourceGeneration);
            CancelEtwTasks();
            foreach (var oldSource in currentEtwSources)
            {
                if (!wanted.Any(source => EtwSourcesMatch([source], [oldSource])))
                    ResetDeviceGestures(oldSource.Address);
            }
            Volatile.Write(ref _etwSources, wanted);
            lock (_etwProbeLock)
            {
                _etwPacketEventSeen = false;
                _etwSessionRecoveryAttempted = false;
                _probeRetryCompletedGeneration = 0;
                _confirmedBleTrafficAddresses.Clear();
                _boundEtwAddresses.Clear();
                _unboundEtwAddresses.Clear();
                foreach (ulong addr in addresses) _unboundEtwAddresses.Add(addr);
            }

            if (!_etwElevationDeclined && !_etwSourceUpdateFailed)
            {
                var startCts = new CancellationTokenSource();
                _etwStartCts = startCts;
                if (shouldStartCapture)
                    _etwStartTask = StartEtwCaptureAsync(wanted);

                _etwConfigurationTask = ConfigureAndProbeEtwAsync(
                    _etwStartTask,
                    wanted,
                    generation,
                    startCts.Token,
                    refreshProviderFirst: !shouldStartCapture && !hadReadyAddresses);
            }
        }

        var newlyReadyToProbe = new List<ulong>();
        foreach (var device in ready)
        {
            ulong address = device.BluetoothAddress;
            if (!rebuild && _etwConfigurationTask is not { IsCompleted: false } && !_readyAddresses.Contains(address))
            {
                var source = Volatile.Read(ref _etwSources).FirstOrDefault(entry => entry.Address == address);
                if (source.Address != 0 && IsEtwEffectivelyRunning)
                {
                    newlyReadyToProbe.Add(address);
                }
            }

            if (!_readyAddresses.Contains(address)) LogRemoteShortcutConfiguration(device);
            EnsureHidReader(device);
        }
        if (newlyReadyToProbe.Count > 0)
        {
            int currentGen = Volatile.Read(ref _buttonSourceGeneration);
            bool refreshProviderBeforeProbe = !hadReadyAddresses;
            lock (_etwProbeLock)
            {
                if (refreshProviderBeforeProbe) _etwSessionRecoveryAttempted = false;
                foreach (ulong address in newlyReadyToProbe)
                {
                    _unboundEtwAddresses.Add(address);
                    _confirmedBleTrafficAddresses.Remove(address);
                }
                _probeRetryCompletedGeneration = 0;
            }
            _ = ProbeAddressesSerializedAsync(newlyReadyToProbe.ToArray(), currentGen, CancellationToken.None, refreshProviderBeforeProbe);
            StartProbeRetryLoop(currentGen);
        }
        _readyAddresses.Clear();
        _readyAddresses.UnionWith(addresses);
    }

    private void EnsureHidReader(RemoteDevice device, string? verifiedArrivalPath = null)
    {
        ulong address = device.BluetoothAddress;
        if (_hidReaders.TryGetValue(address, out var existing))
        {
            if (existing.IsRunning) return;
            RemoveHidReader(address, existing);
        }

        var info = HidDeviceReader.FindBestDevice(address);
        if (info == null && verifiedArrivalPath != null)
            info = HidDeviceReader.QueryDeviceInfo(verifiedArrivalPath);
        if (info == null)
        {
            AppLogger.Debug($"HID input collection unavailable: addr=0x{address:X12}, model={device.ModelType}", "MainViewModel");
            return;
        }
        AppLogger.Info($"HID input collection selected: addr=0x{address:X12}, model={device.ModelType}, vid={info.VendorId?.ToString("X4") ?? "unavailable"}, pid={info.ProductId?.ToString("X4") ?? "unavailable"}, hidVersion={info.VersionNumber?.ToString("X4") ?? "unavailable"}, usagePage=0x{info.UsagePage:X4}, usage=0x{info.Usage:X4}, reportLengths(input/output/feature)={info.InputReportByteLength}/{info.OutputReportByteLength}/{info.FeatureReportByteLength}", "MainViewModel");
        device.HidDevicePath = info.Path;
        device.HidUsagePage = info.UsagePage;
        device.HidUsage = info.Usage;
        device.HidReportLength = info.InputReportByteLength;
        var reader = new HidDeviceReader();
        _hidReaders[address] = reader;
        reader.ButtonEvent += (button, down) => RunOnUi(() =>
        {
            if (_hidReaders.GetValueOrDefault(address) == reader)
                HandleDeviceButton(address, button, down, InputSource.HidReader);
        });
        reader.ReadEnded += () => RunOnUi(() => RemoveHidReader(address, reader));
        if (!reader.Start(info.Path, info.InputReportByteLength, device.ModelType, info))
        {
            _hidReaders.Remove(address);
            reader.Dispose();
        }
    }

    private void RemoveHidReader(ulong address, HidDeviceReader reader)
    {
        if (_hidReaders.GetValueOrDefault(address) != reader) return;
        _hidReaders.Remove(address);
        reader.Dispose();
        ClearRealtimeHidButtons(address, InputSource.HidReader);
        ResetDeviceGestures(address);
    }

    private void LogRemoteShortcutConfiguration(RemoteDevice device)
    {
        var inputTool = GetEffectiveInputToolConfig();
        var shortcuts = new List<string>();
        foreach (var mapping in device.Mappings ?? [])
        {
            foreach (var trigger in Enum.GetValues<ButtonTrigger>())
            {
                var assignment = mapping.GetEffectiveAction(trigger);
                if (assignment.Action == ButtonAction.CustomShortcut && !string.IsNullOrWhiteSpace(assignment.Shortcut))
                {
                    shortcuts.Add($"{mapping.Button}/{trigger}={assignment.Shortcut}");
                }
                else if (ButtonActionCatalog.GetExecutionShortcut(assignment.Action) is { } presetShortcut)
                {
                    shortcuts.Add($"{mapping.Button}/{trigger}={presetShortcut}");
                }
            }
        }
        AppLogger.Info($"Remote shortcut configuration: addr=0x{device.BluetoothAddress:X12}, model={device.ModelType}, tool={inputTool.Tool}, trigger={inputTool.TriggerMode}, voiceShortcut='{inputTool.Shortcut}', mappedShortcuts=[{string.Join(", ", shortcuts)}]", "MainViewModel");
    }

    private void CancelEtwTasks()
    {
        var startCts = _etwStartCts;
        _etwStartCts = null;
        try { startCts?.Cancel(); } catch { }

        CancellationTokenSource? retryCts;
        lock (_etwProbeLock)
        {
            retryCts = _probeRetryCts;
            _probeRetryCts = null;
        }
        try { retryCts?.Cancel(); } catch { }
    }

    internal EtwButtonSource[] EtwSourcesForTest => Volatile.Read(ref _etwSources);

    internal static bool EtwSourcesMatch(EtwButtonSource[] existing, EtwButtonSource[] wanted)
    {
        if (existing.Length != wanted.Length) return false;
        for (int i = 0; i < existing.Length; i++)
        {
            ref readonly var a = ref existing[i];
            ref readonly var b = ref wanted[i];
            if (a.Address != b.Address ||
                a.Protocol != b.Protocol ||
                a.HidHandleStart != b.HidHandleStart ||
                a.HidHandleEnd != b.HidHandleEnd)
            {
                return false;
            }
            if (!(a.ExcludedAttributes ?? []).SequenceEqual(b.ExcludedAttributes ?? []))
            {
                return false;
            }
        }
        return true;
    }

    private async Task<bool> StartEtwCaptureAsync(EtwButtonSource[] sources)
    {
        bool started = await (StartEtwCaptureForTest?.Invoke(sources) ?? _chromecastButtonReceiver.StartAsync(sources));
        if (!started && _chromecastButtonReceiver.Status == EtwCaptureStatus.ElevationDeclined)
            _etwElevationDeclined = true;
        return started;
    }

    private async Task ConfigureAndProbeEtwAsync(
        Task<bool>? startup,
        EtwButtonSource[] sources,
        int generation,
        CancellationToken ct,
        bool refreshProviderFirst = false)
    {
        bool updated;
        try
        {
            if (startup != null && !await startup) return;
            if (ct.IsCancellationRequested || generation != Volatile.Read(ref _buttonSourceGeneration)) return;

            // Source changes can arrive while Windows is still waiting on the first UAC response.
            // Reconfigure the existing capture session instead of starting another worker.
            updated = await (UpdateEtwSourcesForTest?.Invoke(sources) ?? _chromecastButtonReceiver.UpdateSourcesAsync(sources));
        }
        catch (Exception error)
        {
            AppLogger.Error("Could not update ETW capture sources", error, "MainViewModel");
            updated = false;
        }

        if (ct.IsCancellationRequested || generation != Volatile.Read(ref _buttonSourceGeneration)) return;
        if (!updated)
        {
            AppLogger.Warn("ETW capture source update failed. Retry is available from Permissions and Drivers.", "MainViewModel");
            _etwSourceUpdateFailed = true;
            _chromecastButtonReceiver.ReportSourceUpdateFailure();
            return;
        }

        var targetAddresses = sources
            .Where(source => !ct.IsCancellationRequested && _bluetoothManager.IsDeviceReady(source.Address))
            .Select(source => source.Address)
            .ToArray();
        if (targetAddresses.Length > 0)
        {
            _ = ProbeAddressesSerializedAsync(targetAddresses, generation, ct, refreshProviderFirst);
        }

        StartProbeRetryLoop(generation);
    }

    private async Task ProbeAddressesSerializedAsync(
        ulong[] targetAddresses,
        int generation,
        CancellationToken ct,
        bool refreshProviderFirst = false)
    {
        if (targetAddresses.Length == 0) return;

        try
        {
            await _etwProbeSerializeLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (refreshProviderFirst &&
                !ct.IsCancellationRequested &&
                generation == Volatile.Read(ref _buttonSourceGeneration) &&
                IsEtwEffectivelyRunning)
            {
                try
                {
                    await (RefreshEtwProviderForTest?.Invoke() ?? _chromecastButtonReceiver.RefreshProviderAsync(ct)).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Could not refresh BthPort ETW provider before probe: {ex.Message}", "MainViewModel");
                }
            }
            for (int i = 0; i < targetAddresses.Length; i++)
            {
                ulong address = targetAddresses[i];
                if (ct.IsCancellationRequested ||
                    generation != Volatile.Read(ref _buttonSourceGeneration) ||
                    !IsEtwEffectivelyRunning ||
                    !_bluetoothManager.IsDeviceReady(address))
                {
                    continue;
                }

                bool stillUnbound;
                lock (_etwProbeLock) stillUnbound = _unboundEtwAddresses.Contains(address);
                if (!stillUnbound) continue;

                var source = Volatile.Read(ref _etwSources).FirstOrDefault(s => s.Address == address);
                if (source.Address == 0) continue;

                ulong round = (ulong)Interlocked.Increment(ref _etwProbeRound);
                await _chromecastButtonReceiver.BeginProbeAsync(address, round, ct).ConfigureAwait(false);
                bool probeSucceeded = false;
                try
                {
                    probeSucceeded = await _bluetoothManager.ProbeButtonSourceAsync(source.Marker, address).ConfigureAwait(false);
                }
                finally
                {
                    await _chromecastButtonReceiver.EndProbeAsync(address, round, CancellationToken.None).ConfigureAwait(false);
                }

                if (probeSucceeded)
                {
                    lock (_etwProbeLock)
                    {
                        _confirmedBleTrafficAddresses.Add(address);
                    }
                }

                if (i + 1 < targetAddresses.Length && !ct.IsCancellationRequested)
                {
                    try { await Task.Delay(150, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _etwProbeSerializeLock.Release();
        }
    }

    private void StartProbeRetryLoop(int generation)
    {
        CancellationToken token;
        CancellationTokenSource? oldCts;
        lock (_etwProbeLock)
        {
            oldCts = _probeRetryCts;
            _probeRetryCts = new CancellationTokenSource();
            token = _probeRetryCts.Token;
        }
        try { oldCts?.Cancel(); } catch { }

        _ = Task.Run(async () =>
        {
            int[] delaysMs = ProbeRetryDelaysMsForTest;
            int retryIndex = 0;
            foreach (int delayMs in delaysMs)
            {
                try { await Task.Delay(delayMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }

                if (token.IsCancellationRequested ||
                    generation != Volatile.Read(ref _buttonSourceGeneration) ||
                    !IsEtwEffectivelyRunning)
                {
                    return;
                }

                EtwButtonSource[] remaining;
                var sourcesSnapshot = Volatile.Read(ref _etwSources);
                bool shouldAttemptSessionRestart = false;
                lock (_etwProbeLock)
                {
                    if (_unboundEtwAddresses.Count == 0)
                    {
                        Volatile.Write(ref _probeRetryCompletedGeneration, generation);
                        return;
                    }
                    remaining = sourcesSnapshot
                        .Where(s => _unboundEtwAddresses.Contains(s.Address) && _bluetoothManager.IsDeviceReady(s.Address))
                        .ToArray();
                    if (remaining.Length > 0 &&
                        retryIndex == 0 &&
                        !_etwPacketEventSeen &&
                        !_etwSessionRecoveryAttempted &&
                        remaining.Any(s => _confirmedBleTrafficAddresses.Contains(s.Address)))
                    {
                        _etwSessionRecoveryAttempted = true;
                        shouldAttemptSessionRestart = true;
                    }
                }

                if (remaining.Length == 0)
                {
                    Volatile.Write(ref _probeRetryCompletedGeneration, generation);
                    return;
                }

                if (shouldAttemptSessionRestart)
                {
                    bool restarted = false;
                    try
                    {
                        restarted = await (RestartEtwSessionForTest?.Invoke() ?? _chromecastButtonReceiver.RestartSessionAsync(token)).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"Automatic ETW session restart failed: {ex.Message}", "MainViewModel");
                    }
                    string outcomeLabel = _chromecastButtonReceiver.Status == EtwCaptureStatus.RunningElevatedWorker
                        ? $"workerCommandSent={restarted}"
                        : $"restarted={restarted}";
                    AppLogger.Info($"ETW stream silent after confirmed BLE traffic; automatic session restart requested ({outcomeLabel}, mode={_chromecastButtonReceiver.Status})", "MainViewModel");

                    if (token.IsCancellationRequested ||
                        generation != Volatile.Read(ref _buttonSourceGeneration) ||
                        !IsEtwEffectivelyRunning)
                    {
                        return;
                    }
                }

                await ProbeAddressesSerializedAsync(
                    remaining.Select(s => s.Address).ToArray(),
                    generation,
                    token).ConfigureAwait(false);
                retryIndex++;
            }

            if (token.IsCancellationRequested ||
                generation != Volatile.Read(ref _buttonSourceGeneration) ||
                !IsEtwEffectivelyRunning)
            {
                return;
            }

            Volatile.Write(ref _probeRetryCompletedGeneration, generation);
            if (_etwPacketEventSeen) return;

            ulong[] affected;
            lock (_etwProbeLock)
            {
                affected = _unboundEtwAddresses
                    .Where(addr => _confirmedBleTrafficAddresses.Contains(addr) && _bluetoothManager.IsDeviceReady(addr))
                    .ToArray();
            }
            if (affected.Length > 0)
            {
                ReportEtwStreamSilence(generation, affected);
            }
        }, CancellationToken.None);
    }

    private void ReportEtwStreamSilence(int generation, ulong[] affectedAddresses)
    {
        if (generation != Volatile.Read(ref _buttonSourceGeneration) ||
            !IsEtwEffectivelyRunning ||
            _etwPacketEventSeen ||
            _isEtwStreamSilent)
        {
            return;
        }

        ulong[] liveAffected = affectedAddresses.Where(addr => _bluetoothManager.IsDeviceReady(addr)).ToArray();
        if (liveAffected.Length == 0) return;

        string addressList = string.Join(", ", liveAffected.Select(a => $"0x{a:X12}"));
        AppLogger.Warn(
            $"BthPort ETW stream silent after confirmed BLE traffic (event402Seen=False, addresses=[{addressList}], uptimeSeconds={Environment.TickCount64 / 1000}); advising Windows reboot",
            "MainViewModel");

        RunOnUi(() =>
        {
            if (generation != Volatile.Read(ref _buttonSourceGeneration) ||
                _etwPacketEventSeen ||
                !IsEtwEffectivelyRunning ||
                _isEtwStreamSilent)
            {
                return;
            }

            _isEtwStreamSilent = true;
            OnPropertyChanged(nameof(EtwIndicatorText));
            OnPropertyChanged(nameof(EtwIndicatorColor));
            EnvironmentVm.ReportEtwStreamSilent();

            foreach (var device in KnownRemotes().Where(d => liveAffected.Contains(d.BluetoothAddress) && _bluetoothManager.IsDeviceReady(d.BluetoothAddress)))
            {
                if (device.OrdinaryButtonCapture == OrdinaryButtonCaptureStatus.Unverified)
                {
                    device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.EtwStreamSilent;
                }
            }

            if (_isRestartingBluetoothAdapter ||
                _activeWarningKind is not (WarningKind.None or WarningKind.EtwSilent or WarningKind.TruncatedInput))
            {
                return;
            }

            bool affectsPrimaryButtons = KnownRemotes().Any(d => liveAffected.Contains(d.BluetoothAddress) && d.IsG9N9N);
            _activeWarningKind = WarningKind.EtwSilent;
            _activeWarningEtwSilentPrimary = affectsPrimaryButtons;
            ApplyActiveWarningLocalization();
        });
    }

    private void OnEtwPacketEventSeen()
    {
        bool needsUiClear = _isEtwStreamSilent;
        _etwPacketEventSeen = true;
        if (needsUiClear)
        {
            RunOnUi(() => ClearEtwStreamSilentState(dismissWarningBanner: true));
        }
    }

    private void ClearEtwStreamSilentState(bool dismissWarningBanner)
    {
        if (_isEtwStreamSilent)
        {
            _isEtwStreamSilent = false;
            OnPropertyChanged(nameof(EtwIndicatorText));
            OnPropertyChanged(nameof(EtwIndicatorColor));
        }
        EnvironmentVm.ClearEtwStreamSilent();
        foreach (var device in KnownRemotes().Where(d => d.OrdinaryButtonCapture == OrdinaryButtonCaptureStatus.EtwStreamSilent))
        {
            device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Unverified;
        }
        if (dismissWarningBanner && _activeWarningKind == WarningKind.EtwSilent)
        {
            DismissWarningBanner();
        }
    }

    private void OnEtwSourceBound(ulong address)
    {
        OnEtwPacketEventSeen();
        lock (_etwProbeLock)
        {
            _unboundEtwAddresses.Remove(address);
            if (address != 0) _boundEtwAddresses.Add(address);
        }
    }

    private void OnEtwUnexpectedDisconnect() => RunOnUi(() =>
    {
        AppLogger.Warn("ETW button capture disconnected unexpectedly; clearing held button gestures", "MainViewModel");
        ResetGestures();
        lock (_etwProbeLock)
        {
            _unboundEtwAddresses.Clear();
            _boundEtwAddresses.Clear();
            _confirmedBleTrafficAddresses.Clear();
            _etwSessionRecoveryAttempted = true;
        }
    });

    internal void TriggerEtwUnexpectedDisconnectForTest() => OnEtwUnexpectedDisconnect();

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(action);
        else action();
    }

    internal void OnChromecastTruncatedPacketDetected(ulong address)
    {
        OnEtwPacketEventSeen();
        int generation = Volatile.Read(ref _buttonSourceGeneration);
        RunOnUi(() =>
        {
            if (generation != Volatile.Read(ref _buttonSourceGeneration) || !_bluetoothManager.IsDeviceReady(address))
                return;

            EnvironmentVm.ReportTruncatedEtwButton(address);

            foreach (var device in KnownRemotes().Where(device => device.BluetoothAddress == address))
            {
                device.OrdinaryEtwReportTruncated = true;
                if (device.OrdinaryButtonCapture == OrdinaryButtonCaptureStatus.Unverified)
                    device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.MissingKeyCode;
            }

            if (ActiveOnboardingVm?.SelectedDevice?.BluetoothAddress == address)
            {
                ActiveOnboardingVm.NotifyTruncatedPacketDetected();
                return;
            }

            if (EnvironmentVm.BthPortRestartPending &&
                (_activeWarningKind is WarningKind.None or WarningKind.TruncatedInput) && !_isRestartingBluetoothAdapter)
            {
                bool justConfigured = IsBthPortJustConfiguredForTest?.Invoke() ?? BthPortRegistryHelper.JustConfigured;
                bool configured = IsBthPortConfiguredForTest?.Invoke() ?? BthPortRegistryHelper.IsConfigured();
                bool isAdmin = IsAdministratorForTest();
                _activeWarningKind = WarningKind.TruncatedInput;
                if (justConfigured || configured)
                {
                    _activeTruncatedVariant = TruncatedBannerVariant.Pending;
                    _truncatedBannerActionIsElevation = false;
                }
                else if (isAdmin)
                {
                    _activeTruncatedVariant = TruncatedBannerVariant.Admin;
                    _truncatedBannerActionIsElevation = false;
                }
                else
                {
                    _activeTruncatedVariant = TruncatedBannerVariant.NeedAdmin;
                    _truncatedBannerActionIsElevation = true;
                }
                ApplyActiveWarningLocalization();
            }
        });
    }

    private void OnEtwDeviceDisconnected(ulong address) => RunOnUi(() =>
    {
        ResetDeviceGestures(address);
        lock (_etwProbeLock)
        {
            _boundEtwAddresses.Remove(address);
            _confirmedBleTrafficAddresses.Remove(address);
        }
        if (_bluetoothManager.IsDeviceReady(address) && IsEtwEffectivelyRunning)
        {
            var source = _etwSources.FirstOrDefault(s => s.Address == address);
            if (source.Address != 0)
            {
                int currentGen = Volatile.Read(ref _buttonSourceGeneration);
                lock (_etwProbeLock)
                {
                    _unboundEtwAddresses.Add(address);
                    _probeRetryCompletedGeneration = 0;
                }
                _ = ProbeAddressesSerializedAsync([address], currentGen, CancellationToken.None);
                StartProbeRetryLoop(currentGen);
            }
        }
    });

    private void OnChromecastButtonEvent(ulong address, RemoteButton button, bool isDown)
    {
        OnEtwPacketEventSeen();
        int generation = Volatile.Read(ref _buttonSourceGeneration);
        RunOnUi(() =>
        {
            if (generation == Volatile.Read(ref _buttonSourceGeneration))
                HandleDeviceButton(address, button, isDown, InputSource.Etw);
        });
    }

    private void OnGattButtonEvent(ulong address, RemoteButton button, bool isDown)
    {
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.Gatt));
    }

    private void OnConnectionStatusChanged(ulong address, bool connected, string name) => RunOnUi(() =>
    {
        var (anyConnected, connectedAddresses) = UpdateConnectedDeviceName(connected, name);

        if (!connected)
        {
            foreach (var device in KnownRemotes().Where(device =>
                address == 0 ? !_bluetoothManager.IsDeviceReady(device.BluetoothAddress) : device.BluetoothAddress == address))
            {
                device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Unverified;
                device.OrdinaryButtonCaptureSources = OrdinaryButtonCaptureSource.None;
                device.OrdinaryEtwReportTruncated = false;
                EnvironmentVm.ForgetButtonCapture(device.BluetoothAddress);
            }
            if (_activeWarningKind == WarningKind.TruncatedInput &&
                !_isRestartingBluetoothAdapter &&
                !EnvironmentVm.BthPortRestartPending)
            {
                DismissWarningBanner();
            }
            if ((!anyConnected || !connectedAddresses.Any(_bluetoothManager.IsDeviceReady)) && !_isRestartingBluetoothAdapter)
            {
                ClearEtwStreamSilentState(dismissWarningBanner: true);
            }

            bool matchesActiveVoice = address == 0 || !anyConnected || _activeVoiceSession?.DeviceAddress == address;
            if (matchesActiveVoice)
            {
                lock (_voiceLifecycleLock)
                {
                    if (address == 0 || !anyConnected || _liveVoiceAddress == address)
                    {
                        _liveVoiceAddress = 0;
                        _liveVoiceToken = 0;
                    }
                }
                IsVoiceActive = false;
                CurrentAudioLevel = 0;
                ReleaseHeldVoiceShortcut();
                CloseCommonPhraseOverlay();
                ApplyPendingTemporaryVoiceShortcut();
            }

            if (address == 0 || !anyConnected || _voiceKeyGuardOwnerAddress == address)
            {
                _voiceKeyGuard.Clear();
                _voiceKeyGuardOwnerAddress = 0;
            }

            if (!anyConnected || address == 0)
            {
                ClearRealtimeHidButtons();
                ResetGestures();
                _rawInputReceiver.ResetDeviceState();
                lock (_etwProbeLock)
                {
                    _boundEtwAddresses.Clear();
                    _confirmedBleTrafficAddresses.Clear();
                }
            }
            else
            {
                ClearRealtimeHidButtons(address);
                ResetDeviceGestures(address);
                lock (_etwProbeLock)
                {
                    _boundEtwAddresses.Remove(address);
                    _confirmedBleTrafficAddresses.Remove(address);
                }
                foreach (var handle in _rawAddresses.Where(pair => pair.Value == address).Select(pair => pair.Key).ToArray())
                {
                    _rawAddresses.Remove(handle);
                    _rawInputReceiver.ResetDeviceState(handle);
                }
            }
        }

        // The selection is the mapping editor's selection, independent of connection state.
        if (_bluetoothManager is not MultiRemoteBluetoothManager && connected)
        {
            ulong resolvedAddr = address != 0 ? address : _bluetoothManager.ConnectedDeviceAddress;
            var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == resolvedAddr)
                ?? _configService.Current.Devices.FirstOrDefault(d => d.Id == _configService.Current.SelectedDeviceId);
            if (device != null)
            {
                _configService.Update(cfg => cfg.SelectedDeviceId = device.Id, save: false);
                _bluetoothManager.VoiceButtonMode = device.VoiceButtonMode;
                _bluetoothManager.CurrentGain = device.Gain;
                MappingVm.SyncSelectedDeviceWithConfig();
            }
        }
        DevicesVm.Reload();
        RefreshInputSources();
    });

    private void OnAudioLevelChanged(ulong address, float level)
    {
        if (!_isMainWindowOpen && ActiveOnboardingVm == null)
            return;

        if (address != 0 && _bluetoothManager.VoiceDeviceAddress is { } activeOwner && activeOwner != 0 && activeOwner != address)
            return;

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
            {
                CurrentAudioLevel = level;
            });
        }
        else
        {
            CurrentAudioLevel = level;
        }
    }

    private void OnVoiceSessionStarted(ulong address)
    {
        ulong owner = address != 0 ? address : _bluetoothManager.VoiceDeviceAddress;
        Action? releaseAudio = _bluetoothManager.CaptureVoiceAudioRelease(owner);
        long token;
        lock (_voiceLifecycleLock)
        {
            token = ++_voiceEventSeq;
            _liveVoiceAddress = owner;
            _liveVoiceToken = token;
        }

        void Update()
        {
            lock (_voiceLifecycleLock)
            {
                if (_liveVoiceToken != token) return;
            }

            if (owner != 0)
            {
                bool triggerSilenceEvaluation;
                int currentGen = Volatile.Read(ref _buttonSourceGeneration);
                lock (_etwProbeLock)
                {
                    _confirmedBleTrafficAddresses.Add(owner);
                    triggerSilenceEvaluation = IsEtwEffectivelyRunning &&
                        !_etwPacketEventSeen &&
                        _bluetoothManager.IsDeviceReady(owner) &&
                        _unboundEtwAddresses.Contains(owner) &&
                        Volatile.Read(ref _probeRetryCompletedGeneration) == currentGen;
                }
                if (triggerSilenceEvaluation)
                {
                    ReportEtwStreamSilence(currentGen, [owner]);
                }
            }

            IsVoiceActive = true;
            MappingVm.IsVoiceActive = true;
            if (_activeWarningKind == WarningKind.Audio)
            {
                _activeWarningKind = WarningKind.None;
                WarningBannerMessage = string.Empty;
                WarningBannerActionText = string.Empty;
            }
            if (ActiveOnboardingVm is { } onboarding && (onboarding.CurrentWizardStep != WizardStep.TranscriptionVerify ||
                (owner != 0 && onboarding.SelectedDevice is { BluetoothAddress: not 0 } selected && selected.BluetoothAddress != owner)))
            {
                return;
            }

            // Clean up any orphaned prior session that wasn't closed on the UI thread yet
            if (_activeVoiceSession != null)
            {
                ReleaseHeldVoiceShortcut();
        CloseCommonPhraseOverlay();
            }

            UpdateVoiceKeyGuard();
            // RC003 can emit a native F5 without a source-bearing Raw Input
            // event. Scope the fallback to the verified affected model.
            if (NeedsPhysicalF5Guard(owner))
            {
                _voiceKeyGuardOwnerAddress = owner;
                _voiceKeyGuard.Arm();
            }
            var currentConfig = GetEffectiveInputToolConfig();
            var session = new ActiveVoiceSession(owner, token, currentConfig.TriggerMode, currentConfig.Shortcut,
                currentConfig.Tool, currentConfig.UsesUsbIpShortcut, releaseAudio);
            _activeVoiceSession = session;
            ActiveOnboardingVm?.BeginTranscriptionTrial();
            AppLogger.Info($"Voice session started: Device=0x{owner:X12}, Tool={session.Tool}, Mode={session.TriggerMode}, Shortcut='{session.Shortcut}'", "MainViewModel");
            if (ActiveOnboardingVm == null &&
                AppComposerFocusForTest.Capture(_configService.Current.AppIntegrations) is { } target)
                _ = PrepareAppFocusAsync(session, target);
            else
                _ = StartVoiceShortcutAsync(session);
        }

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Update);
        }
        else
        {
            Update();
        }
    }

    private void OnVoiceSessionEnded(ulong address)
    {
        long endedToken = 0;
        lock (_voiceLifecycleLock)
        {
            if (address == 0 || _liveVoiceAddress == address || _liveVoiceAddress == 0)
            {
                endedToken = _liveVoiceToken;
                _liveVoiceAddress = 0;
                _liveVoiceToken = 0;
            }
        }

        void Update()
        {
            if (_activeVoiceSession is { } session)
            {
                bool matchesAddress = address == 0 || session.DeviceAddress == 0 || session.DeviceAddress == address;
                bool matchesToken = endedToken == 0 || session.Token == endedToken;
                if (!matchesAddress || !matchesToken)
                {
                    AppLogger.Debug($"Ignoring stale VoiceSessionEnded for 0x{address:X12} (active=0x{session.DeviceAddress:X12}, token={session.Token}, endedToken={endedToken})", "MainViewModel");
                    return;
                }

                CancelPendingAppFocus();
                _voiceKeyGuard.Clear();
                _voiceKeyGuardOwnerAddress = 0;
                IsVoiceActive = false;
                MappingVm.IsVoiceActive = false;
                CurrentAudioLevel = 0f;
                _activeVoiceSession = null;
                AppLogger.Info($"Voice session ended: Device=0x{session.DeviceAddress:X12}, Mode={session.TriggerMode}, Shortcut='{session.Shortcut}'", "MainViewModel");
                EndVoiceShortcut(session);
            }
            else if (_liveVoiceToken == 0)
            {
                _voiceKeyGuard.Clear();
                _voiceKeyGuardOwnerAddress = 0;
                IsVoiceActive = false;
                MappingVm.IsVoiceActive = false;
                CurrentAudioLevel = 0f;
            }
            ApplyPendingTemporaryVoiceShortcut();
        }

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Update);
        }
        else
        {
            Update();
        }
    }

    private void OnVoiceButtonPressed(ulong address)
    {
        ulong resolved = address != 0 ? address :
            (_bluetoothManager.VoiceDeviceAddress != 0 ? _bluetoothManager.VoiceDeviceAddress : _bluetoothManager.ConnectedDeviceAddress);
        RunOnUi(() =>
        {
            var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == resolved);
            if (ActiveOnboardingVm is { CurrentWizardStep: WizardStep.ButtonTest } onboarding)
                onboarding.NotifyButtonPressed(RemoteButton.Voice, resolved);
            else if (ActiveOnboardingVm == null && device != null)
                ShowMappingPress(RemoteButton.Voice, true, device);
        });
    }

    partial void OnActivePageNameChanged(string value)
    {
        _ = AboutVm.SetUpdatePageActiveAsync(value == "About");
        ResetGestures();
        if (value == "General")
        {
            GeneralVm.RefreshState();
        }
        else if (value is "Permissions" or "Environment")
        {
            EnvironmentVm.RefreshStatus();
        }
        else if (value is "Devices" or "Connection")
        {
            // Device view active
        }
        else if (value == "Mapping")
        {
            MappingVm.LoadMappings();
        }
        else if (value == "CommonPhrases")
        {
            CommonPhrasesVm.Refresh();
        }
        else if (value == "Integrations")
        {
            IntegrationsVm.Reload();
            UpdateVoiceKeyGuard();
        }
        else if (value == "AppIntegration")
        {
            AppIntegrationVm.LoadIntegrations();
        }
    }

    public void UpdateVoiceKeyGuard()
    {
        string shortcut = GetEffectiveInputToolConfig().Shortcut ?? string.Empty;
        bool usesF5 = NativeInputSender.TryParseShortcut(shortcut, out _, out var key) && key == 0x74;
        _voiceKeyGuard.IsSuppressionEnabled = !usesF5;
        AppLogger.Debug($"VoiceKeyGuard updated: SuppressionEnabled={_voiceKeyGuard.IsSuppressionEnabled} (Shortcut='{shortcut}')", "MainViewModel");
    }

    private IntPtr _registeredHwnd = IntPtr.Zero;
    private bool _isNewRemoteProbeActive;
    private ulong[] _probeSuspendedConnectedAddresses = [];

    internal bool IsNewRemoteProbeActive => _isNewRemoteProbeActive;

    internal void SuspendForNewRemoteProbe()
    {
        if (_isNewRemoteProbeActive) return;
        _isNewRemoteProbeActive = true;
        CancelPendingAppFocus();
        _probeSuspendedConnectedAddresses = _probeSuspendedConnectedAddresses
            .Concat(_bluetoothManager.ConnectedDeviceAddresses)
            .Where(addr => addr != 0)
            .Distinct()
            .ToArray();
        _bluetoothManager.StopScanning();
        _bluetoothManager.SetAutoReconnectTargets([]);
        _bluetoothManager.Disconnect();

        foreach (var entry in _hidReaders.ToArray())
        {
            RemoveHidReader(entry.Key, entry.Value);
        }

        CancelEtwTasks();
        _chromecastButtonReceiver.Stop();
        _readyAddresses.Clear();
        ClearRealtimeHidButtons();
        ResetGestures();
        _voiceKeyGuard.Clear();
        _voiceKeyGuardOwnerAddress = 0;
        UpdateVoiceKeyGuard();
    }

    internal void ResumeAfterNewRemoteProbe(IntPtr rawInputHwnd)
    {
        if (!_isNewRemoteProbeActive) return;
        _isNewRemoteProbeActive = false;

        if (rawInputHwnd != IntPtr.Zero)
        {
            RegisterRawInput(rawInputHwnd);
        }

        var savedAddresses = _configService.Current.Devices
            .Where(d => d.BluetoothAddress != 0)
            .Select(d => d.BluetoothAddress)
            .Distinct()
            .ToArray();
        _bluetoothManager.SetAutoReconnectTargets(savedAddresses);

        if (ActiveOnboardingVm == null)
        {
            ReconnectProbeSuspendedDevices(savedAddresses);
        }
        else if (ActiveOnboardingVm.SelectedDevice is { BluetoothAddress: not 0 } selected &&
                 _probeSuspendedConnectedAddresses.Contains(selected.BluetoothAddress))
        {
            _probeSuspendedConnectedAddresses = _probeSuspendedConnectedAddresses
                .Where(addr => addr != selected.BluetoothAddress)
                .ToArray();
            if (!_bluetoothManager.IsDeviceReady(selected.BluetoothAddress))
            {
                _ = _bluetoothManager.ConnectAsync(selected.BluetoothAddress);
            }
        }

        RefreshInputSources();
        DevicesVm.Reload();
        UpdateVoiceKeyGuard();
    }

    private void ReconnectProbeSuspendedDevices(ulong[] savedAddresses)
    {
        var pending = _probeSuspendedConnectedAddresses;
        _probeSuspendedConnectedAddresses = [];
        foreach (ulong addr in pending)
        {
            if (addr != 0 && savedAddresses.Contains(addr) && !_bluetoothManager.IsDeviceReady(addr))
            {
                _ = _bluetoothManager.ConnectAsync(addr);
            }
        }
    }

    private void ReconnectDeferredProbeDevicesAfterOnboarding()
    {
        if (_isNewRemoteProbeActive || _probeSuspendedConnectedAddresses.Length == 0) return;

        var savedAddresses = _configService.Current.Devices
            .Where(d => d.BluetoothAddress != 0)
            .Select(d => d.BluetoothAddress)
            .Distinct()
            .ToArray();
        _bluetoothManager.SetAutoReconnectTargets(savedAddresses);
        ReconnectProbeSuspendedDevices(savedAddresses);
    }

    public void RegisterRawInput(IntPtr hwnd)
    {
        _registeredHwnd = hwnd;
        if (!_voiceKeyGuardInstalled)
        {
            bool installed = _voiceKeyGuard.Install();
            int win32Error = installed ? 0 : Marshal.GetLastPInvokeError();
            _voiceKeyGuardInstalled = installed;
            AppLogger.Info($"Remote voice keyboard hook installed={installed}, win32Error={win32Error}, " +
                $"t1SearchGuardEnabled={_voiceKeyGuard.IsT1SearchSuppressionEnabled}, " +
                $"browserHomeGuardEnabled={_voiceKeyGuard.IsBrowserHomeSuppressionEnabled}, tick={Environment.TickCount64}", "MainViewModel");
        }
        _rawInputReceiver.Register(hwnd);
    }
    public void ProcessRawInput(IntPtr lParam)
    {
        if (_isNewRemoteProbeActive) return;
        _rawInputReceiver.ProcessMessage(lParam);
    }

    private string DescribeVoiceSession() =>
        $"voiceState={_bluetoothManager.SessionState}, voiceAddress=0x{_bluetoothManager.VoiceDeviceAddress:X12}";

    internal void ObserveAppCommand(IntPtr lParam)
    {
        const int browserSearchCommand = 5;
        const int browserHomeCommand = 7;
        int commandAndDevice = (int)(lParam.ToInt64() >> 16) & 0xFFFF;
        int command = commandAndDevice & 0x0FFF;

        if (command == browserSearchCommand && _voiceKeyGuard.IsT1SearchSuppressionEnabled)
        {
            AppLogger.Info($"T1 search WM_APPCOMMAND received by Remote Buddy: command={browserSearchCommand}, " +
                $"deviceFlags=0x{commandAndDevice & 0xF000:X4}, hookInstalled={_voiceKeyGuardInstalled}, " +
                $"{DescribeVoiceSession()}, tick={Environment.TickCount64}", "MainViewModel");
        }
        else if (command == browserHomeCommand && _voiceKeyGuard.IsBrowserHomeSuppressionEnabled)
        {
            AppLogger.Info($"Browser Home WM_APPCOMMAND received by Remote Buddy: command={browserHomeCommand}, " +
                $"deviceFlags=0x{commandAndDevice & 0xF000:X4}, hookInstalled={_voiceKeyGuardInstalled}, " +
                $"tick={Environment.TickCount64}", "MainViewModel");
        }
    }

    internal void HandleRawButtonEvent(IntPtr hDevice, RemoteButton button, bool isDown) => OnRawButtonEvent(hDevice, button, isDown);

    private RemoteDevice? ResolveRawSource(IntPtr handle, string path) =>
        KnownRemotes().FirstOrDefault(device => _bluetoothManager.IsDeviceReady(device.BluetoothAddress) &&
            RawInputReceiver.EvaluateDeviceMatch(_bluetoothManager.GetDeviceContainerId(device.BluetoothAddress) ?? device.ContainerId,
                handle, path, device.BluetoothAddress, requireExactIdentity: true));

    private RemoteModelType ResolveRawModelType(IntPtr handle, string path)
    {
        if (_rawAddresses.TryGetValue(handle, out ulong address) &&
            KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address) is { } known)
            return known.ModelType;
        return ResolveRawSource(handle, path)?.ModelType ?? RemoteModelType.Unknown;
    }

    private bool IsTargetDevice(IntPtr handle, string path)
    {
        if (_rawAddresses.TryGetValue(handle, out ulong address) &&
            _bluetoothManager.IsDeviceReady(address)) return true;
        if (_nonTargetRawHandles.Contains(handle)) return false;
        var device = ResolveRawSource(handle, path);
        if (device == null)
        {
            _nonTargetRawHandles.Add(handle);
            if (RawInputReceiver.IsKnownRemoteDevice(handle, path))
                AppLogger.Info($"RawInput remote identity unmatched: hDevice=0x{handle:X}, model={RawInputReceiver.InferModelTypeFromDevice(handle, path)}", "MainViewModel");
            return false;
        }
        _rawAddresses[handle] = device.BluetoothAddress;
        AppLogger.Info($"RawInput remote identity matched: hDevice=0x{handle:X}, addr=0x{device.BluetoothAddress:X12}, model={device.ModelType}", "MainViewModel");
        return true;
    }

    private void OnRawVoiceKey(IntPtr handle)
    {
        ulong source = _rawAddresses.GetValueOrDefault(handle);
        ulong owner = _bluetoothManager.VoiceDeviceAddress;
        if (NeedsPhysicalF5Guard(source) && (owner == 0 || source == owner))
        {
            _voiceKeyGuardOwnerAddress = source;
            _voiceKeyGuard.Arm();
        }
    }

    internal bool NeedsPhysicalF5Guard(ulong address) => address != 0 &&
        KnownRemotes().Any(device => device.BluetoothAddress == address &&
            device.ModelType == RemoteModelType.XiaomiRC003);

    private void OnRawButtonEvent(IntPtr handle, RemoteButton button, bool isDown)
    {
        if (_isNewRemoteProbeActive) return;
        if (handle != IntPtr.Zero && _rawAddresses.TryGetValue(handle, out ulong address))
            HandleDeviceButton(address, button, isDown, InputSource.RawInput);
    }

    internal void HandleDeviceButton(ulong address, RemoteButton button, bool isDown, InputSource source = InputSource.Direct)
    {
        if (_isNewRemoteProbeActive) return;
        if (!_bluetoothManager.IsDeviceReady(address))
        {
            LogButtonRoute("device not ready");
            return;
        }
        var sourceDevice = KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address);
        if (sourceDevice == null)
        {
            LogButtonRoute("unknown device");
            return;
        }
        if (isDown && button is not (RemoteButton.Voice or RemoteButton.None))
            RecordOrdinaryButton(sourceDevice, button, source);

        if (ActiveOnboardingVm is { } onboarding)
        {
            if (onboarding.SelectedDevice?.BluetoothAddress != address)
            {
                LogButtonRoute("different remote selected in wizard");
                return;
            }
            LogButtonRoute("routed to wizard");
            if (isDown) onboarding.NotifyButtonPressed(button, address);
            if (button != RemoteButton.Voice || onboarding.CurrentWizardStep is not
                (WizardStep.AudioTest or WizardStep.TranscriptionVerify)) return;
        }

        // Once a real-time HID source (DirectHid/RawInput) delivers a button on this
        // connection, ETW reports for the same (device, button) are delayed kernel-buffered
        // echoes (often >150ms later after the HID release) and must not re-trigger or
        // prematurely release a subsequent press.
        // Assumption: for a connected device, the set of buttons deliverable by an active
        // real-time HID source stays consistent while that source remains attached.
        // Ownership is tracked per real-time source and cleared only when that source
        // exits or the device disconnects, not on ETW rebuilds or UI gesture resets.
        if (source is InputSource.HidReader or InputSource.RawInput)
        {
            _realtimeHidButtons.Add((address, button, source));
        }
        else if (source == InputSource.Etw && HasRealtimeHidButton(address, button))
        {
            LogButtonRoute("suppressed ETW echo (real-time HID active)");
            return;
        }

        long now = GetTickCount64ForTest();
        if (!_dedup.TryGetValue(address, out var deviceDedup))
        {
            deviceDedup = new Dictionary<(RemoteButton, bool), (long, InputSource)>();
            _dedup[address] = deviceDedup;
        }
        bool wasDown = _buttonLogicalDown.GetValueOrDefault((address, button), false);
        if (wasDown == isDown)
        {
            LogButtonRoute("duplicate edge");
            return;
        }
        // Duplicate reports can arrive as a complete second burst after the first
        // source has released. Filter that second press, but every accepted press
        // must be allowed to end even when only a different source sees its release.
        if (isDown && !ButtonActionCatalog.IsDirectional(button) &&
            deviceDedup.TryGetValue((button, true), out var last) &&
            last.Source != source && now - last.Time < 150)
        {
            LogButtonRoute("duplicate press from another input source");
            return;
        }
        deviceDedup[(button, isDown)] = (now, source);
        _buttonLogicalDown[(address, button)] = isDown;
        if (ActiveOnboardingVm == null) ShowMappingPress(button, isDown, sourceDevice);

        if (button == RemoteButton.Menu && RemoteDevice.IsNativeKeyboardPassthroughButton(sourceDevice.ModelType, button))
        {
            LogButtonRoute("native context-menu passthrough");
            return;
        }

        string phraseSource = GetPhraseRoutingSource(address);
        if (button == RemoteButton.Voice)
        {
            if (_isCommonPhraseOverlayOpen && isDown && string.Equals(_commonPhraseRouting.Owner, phraseSource, StringComparison.Ordinal))
            {
                _voiceOverlayDismissHeld.Add(address);
                CloseCommonPhraseOverlay();
                return;
            }
            if (!isDown && _voiceOverlayDismissHeld.Remove(address))
            {
                return;
            }
        }
        if (_commonPhraseRouting.Claims(button, phraseSource))
        {
            var decision = _commonPhraseRouting.Handle(button, isDown, phraseSource);
            switch (decision.Action)
            {
                case CommonPhraseRoutingAction.Insert:
                    InsertCommonPhrase(decision.Button);
                    return;
                case CommonPhraseRoutingAction.Close:
                    CloseCommonPhraseOverlay();
                    return;
                case CommonPhraseRoutingAction.Consumed:
                    return;
            }
        }

        if (button == RemoteButton.Voice)
        {
            HandleRemoteVoiceButton(sourceDevice, isDown);
            return;
        }

        if (IsMappingPreviewSuppressed())
        {
            LogButtonRoute("mapping preview active");
            if (!isDown)
            {
                ReleaseHeldDirectPassthrough(address);
                if (_gestures.TryGetValue(address, out var activeGestures))
                {
                    activeGestures.Reset();
                }
            }
            return;
        }

        if (RemoteDevice.IsNativeKeyboardPassthroughButton(sourceDevice.ModelType, button))
        {
            LogButtonRoute("native keyboard passthrough");
            return;
        }

        if (!isDown)
        {
            if (!ReleaseDirectPassthroughKey(address, button) &&
                _gestures.TryGetValue(address, out var receivingGestures))
            {
                receivingGestures.HandleUp(button);
            }
            return;
        }

        if (wasDown) return;

        var foreground = sourceDevice.ApplicationButtonProfiles.Count == 0 ? null : CaptureForegroundApplicationForTest();
        var mapping = sourceDevice.ResolveButtonMapping(button, foreground?.ExecutablePath, foreground?.PackageFamilyName, out bool usesApplicationOverride);
        LogMappingResolution(sourceDevice, button, source, foreground, mapping, usesApplicationOverride);
        if (mapping != null &&
            ButtonActionCatalog.SupportsDirectPassthrough(button) &&
            mapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action == ButtonAction.DirectPassthrough)
        {
            if (_gestures.TryGetValue(address, out var pendingGestures)) pendingGestures.CancelButton(button);
            if (!RemoteDevice.HasNativeKeyboardNavigation(sourceDevice.ModelType) &&
                NativeInputSender.TryGetDirectPassthroughVirtualKey(button, out ushort vk) &&
                !_heldDirectPassthrough.ContainsKey((address, button)))
            {
                bool alreadyHeld = _heldDirectPassthrough.Values.Any(entry => entry.VirtualKey == vk);
                var currentForeground = foreground ?? CaptureForegroundApplicationForTest();
                if (alreadyHeld || SendDirectPassthroughKeyForTest(vk, false, false))
                {
                    var heldEntry = new HeldDirectPassthrough(address, button, vk, usesApplicationOverride, currentForeground);
                    _heldDirectPassthrough[(address, button)] = heldEntry;
                    heldEntry.CancelWatchdogTimer = ScheduleDirectPassthroughTimerForTest(DirectPassthroughWatchdogMilliseconds, () =>
                    {
                        if (_heldDirectPassthrough.TryGetValue((address, button), out var current) && ReferenceEquals(current, heldEntry))
                        {
                            AppLogger.Warn($"Direct passthrough watchdog timeout after {DirectPassthroughWatchdogMilliseconds}ms: addr=0x{address:X12}, button={button}, vk=0x{vk:X2}", "MainViewModel");
                            ReleaseDirectPassthroughKey(address, button, clearLogicalDown: true, reason: "watchdog_timeout");
                        }
                    });
                    if (!alreadyHeld)
                    {
                        AppLogger.Info($"Direct passthrough press: addr=0x{address:X12}, button={button}, vk=0x{vk:X2}", "MainViewModel");
                        StartDirectPassthroughRepeatIfNeeded(heldEntry, sourceDevice, currentForeground, useRepeatIntervalImmediately: false);
                    }
                }
            }
            LogButtonRoute("direct passthrough");
            return;
        }

        if (!_gestures.TryGetValue(address, out var gestures))
        {
            gestures = new RemoteButtonGestures(ScheduleButtonGesture, (btn, assignment) =>
            {
                if (_bluetoothManager.IsDeviceReady(address))
                    ExecuteMappedButton(address, btn, assignment);
            });
            _gestures[address] = gestures;
        }
        if (mapping is not null)
        {
            LogButtonRoute("mapping gesture queued");
            if (usesApplicationOverride && foreground is { } target)
                gestures.HandleDown(mapping, target.IsCurrentApplication, target.ExecutablePath);
            else
                gestures.HandleDown(mapping);
        }
        else LogButtonRoute("no mapping assigned");

        void LogButtonRoute(string outcome)
        {
            if (isDown && button != RemoteButton.Voice && _loggedButtonRoutes.Add((address, source, outcome)))
                AppLogger.Info($"Remote button routing: addr=0x{address:X12}, source={source}, button={button}, outcome={outcome}", "MainViewModel");
        }
    }

    /// <summary>
    /// Emits one diagnostic line per distinct key-mapping resolution. PFN and
    /// foreground application are included so it is possible to tell from the
    /// log whether an app-specific mapping matched by stable package identity
    /// or by legacy path fallback. Signatures are deduplicated per device to
    /// avoid flooding the log on repeated presses in the same application.
    /// </summary>
    internal void LogMappingResolution(
        RemoteDevice device,
        RemoteButton button,
        InputSource source,
        ForegroundApplication? foreground,
        ButtonMapping? mapping,
        bool usesApplicationOverride)
    {
        ulong address = device.BluetoothAddress;
        string? foregroundPath = foreground?.ExecutablePath;
        string foregroundExe = string.IsNullOrEmpty(foregroundPath) ? "<none>" : Path.GetFileName(foregroundPath);
        string foregroundPfn = foreground?.PackageFamilyName ?? "<none>";

        var matchedProfile = device.ApplicationButtonProfiles.FirstOrDefault(profile =>
            profile.Matches(foreground?.ExecutablePath, foreground?.PackageFamilyName));
        string matchReason = matchedProfile?.GetMatchReason(foreground?.ExecutablePath, foreground?.PackageFamilyName)
            ?? "<none>";
        string profilePfn = matchedProfile?.PackageFamilyName ?? "<none>";
        string resolvedAction = mapping?.GetEffectiveAction(ButtonTrigger.SingleClick).Action.ToString() ?? "<none>";

        var resolution = $"kind={(usesApplicationOverride ? "app" : "generic")}, profilePfn={profilePfn}, " +
            $"matchBy={matchReason}, action={resolvedAction}";
        string signature = $"{foregroundPath}|{foregroundPfn}|{resolution}";
        if (!_loggedMappingResolutions.Add((address, button, signature))) return;

        AppLogger.Info(
            $"Key mapping resolved: addr=0x{address:X12}, source={source}, button={button}, " +
            $"foregroundExe={foregroundExe}, foregroundPfn={foregroundPfn}, " +
            $"profiles={device.ApplicationButtonProfiles.Count}, {resolution}",
            "KeyMapping");
    }

    private void RecordOrdinaryButton(RemoteDevice sourceDevice, RemoteButton button, InputSource source)
    {
        ulong address = sourceDevice.BluetoothAddress;
        var captureSource = source switch
        {
            InputSource.RawInput => OrdinaryButtonCaptureSource.RawInput,
            InputSource.HidReader => OrdinaryButtonCaptureSource.DirectHid,
            InputSource.Etw => OrdinaryButtonCaptureSource.Etw,
            InputSource.Gatt => OrdinaryButtonCaptureSource.Gatt,
            _ => OrdinaryButtonCaptureSource.None
        };
        if (source == InputSource.Gatt)
        {
            bool newlyObservedGatt = (sourceDevice.OrdinaryButtonCaptureSources & OrdinaryButtonCaptureSource.Gatt) == 0;
            if (!newlyObservedGatt) return;

            foreach (var device in KnownRemotes().Where(device => device.BluetoothAddress == address))
            {
                device.OrdinaryButtonCaptureSources |= OrdinaryButtonCaptureSource.Gatt;
            }

            AppLogger.Info($"Vendor GATT TV-control button decoded: addr=0x{address:X12}, button={button}", "MainViewModel");
            return;
        }

        if (captureSource == OrdinaryButtonCaptureSource.Etw)
            EnvironmentVm.ReportDecodedEtwButton(address);
        else if (captureSource is OrdinaryButtonCaptureSource.RawInput or OrdinaryButtonCaptureSource.DirectHid)
            EnvironmentVm.ReportDecodedStandardButton(address);

        bool newlyObserved = sourceDevice.OrdinaryButtonCapture != OrdinaryButtonCaptureStatus.Decoded ||
            (sourceDevice.OrdinaryButtonCaptureSources & captureSource) != captureSource;
        bool clearedEtwTruncation = source == InputSource.Etw && sourceDevice.OrdinaryEtwReportTruncated;
        if (!newlyObserved && !clearedEtwTruncation) return;

        foreach (var device in KnownRemotes().Where(device => device.BluetoothAddress == address))
        {
            device.OrdinaryButtonCaptureSources |= captureSource;
            device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Decoded;
            if (source == InputSource.Etw) device.OrdinaryEtwReportTruncated = false;
        }

        if (_activeWarningKind == WarningKind.TruncatedInput &&
            !EnvironmentVm.BthPortRestartPending)
        {
            DismissWarningBanner();
        }

        if (newlyObserved)
            AppLogger.Info($"Ordinary button decoded: addr=0x{address:X12}, source={source}, button={button}", "MainViewModel");
    }

    private void HandleRemoteVoiceButton(RemoteDevice device, bool isDown)
    {
        ulong address = device.BluetoothAddress;
        ulong owner = _bluetoothManager.VoiceDeviceAddress;
        AppLogger.Info($"Remote voice key: addr=0x{address:X12}, isDown={isDown}, owner=0x{owner:X12}", "MainViewModel");
        if (owner != 0 && owner != address) return;
        bool clickToToggle = device.IsT1 ||
            (device.IsG9N9N && device.VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle);
        if (!clickToToggle)
        {
            if (isDown) _ = _bluetoothManager.StartVoiceSessionAsync(address);
            else _ = _bluetoothManager.StopVoiceSessionAsync(address);
        }
        else if (isDown)
        {
            if (_bluetoothManager.IsStreaming || _bluetoothManager.SessionState == BluetoothSessionState.Opening)
                _ = _bluetoothManager.StopVoiceSessionAsync(address);
            else
                _ = _bluetoothManager.StartVoiceSessionAsync(address);
        }
    }

    private void ExecuteMappedButton(ulong address, RemoteButton button, ConfiguredButtonAction assignment)
    {
        if (IsMappingPreviewSuppressed()) return;

        var dev = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address);
        if (dev != null && RemoteDevice.IsNativeKeyboardPassthroughButton(dev.ModelType, button))
        {
            AppLogger.Debug($"Skipping synthetic action '{assignment.Action}' for native keyboard passthrough button {dev.ModelType} {button}", "MainViewModel");
            return;
        }

        if (_executeMappingOverride != null)
            _executeMappingOverride(assignment);
        else
            ExecuteButtonAction(address, button, assignment);
    }

    private void ShowMappingPress(RemoteButton button, bool isDown, RemoteDevice? sourceDevice = null)
    {
        if (ActivePageName == "Mapping" && MappingVm.SelectedDevice != null)
        {
            if (sourceDevice != null &&
                sourceDevice.Id != MappingVm.SelectedDevice.Id &&
                sourceDevice.BluetoothAddress != MappingVm.SelectedDevice.BluetoothAddress)
            {
                return;
            }
            MappingVm.NotifyHardwareButtonState(button, isDown);
        }
    }

    private void ReleaseHeldVoiceShortcut()
    {
        CancelPendingAppFocus();
        if (_activeVoiceSession is { } session)
        {
            _activeVoiceSession = null;
            EndVoiceShortcut(session);
        }
        _voiceKeyGuard.EndShortcutHold();
        _voiceKeyGuardOwnerAddress = 0;
        NativeInputSender.ReleaseAllHeldSyntheticKeys();
    }

    public void ResetVoiceState() => RunOnUi(() =>
    {
        AppLogger.Info("Manual voice state reset requested", "MainViewModel");
        CancelPendingAppFocus();
        lock (_voiceLifecycleLock)
        {
            _liveVoiceAddress = 0;
            _liveVoiceToken = 0;
        }

        var session = _activeVoiceSession;
        _activeVoiceSession = null;
        IsVoiceActive = false;
        MappingVm.IsVoiceActive = false;
        CurrentAudioLevel = 0f;
        _voiceKeyGuard.Clear();
        _voiceKeyGuardOwnerAddress = 0;
        CloseCommonPhraseOverlay();

        // Pure reset: never emit a ClickToToggle stop click (which would flip an out-of-phase
        // third-party voice tool back ON). Still release any physically held HoldToTalk shortcut.
        if (session is { TriggerMode: VoiceTriggerMode.HoldToTalk } activeSession)
        {
            if (activeSession.ShortcutSent)
            {
                EndVoiceShortcut(activeSession);
            }
            NativeInputSender.ReleaseAllHeldSyntheticKeys();
        }

        _bluetoothManager.ResetVoiceState();
        ApplyPendingTemporaryVoiceShortcut();
    });

    internal void CancelPendingAppFocus() => _pendingAppFocus?.Cancel();

    private async Task PrepareAppFocusAsync(ActiveVoiceSession session, AppFocusTarget target)
    {
        using var cancellation = new CancellationTokenSource();
        _pendingAppFocus = cancellation;
        var focus = AppComposerFocusForTest;
        AppFocusResult result;
        try
        {
            result = await focus.FocusAsync(target, IsVoiceLive, cancellation.Token)
                .WaitAsync(AppComposerFocus.FocusTimeout, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                StopUndispatchedVoiceSession(session);
                return;
            }
        }
        catch (TimeoutException)
        {
            cancellation.Cancel();
            result = AppFocusResult.TimedOut;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StopUndispatchedVoiceSession(session);
            return;
        }
        catch (Exception error)
        {
            AppLogger.Error("Could not prepare the target for voice input", error, "MainViewModel");
            StopUndispatchedVoiceSession(session);
            return;
        }
        finally
        {
            if (ReferenceEquals(_pendingAppFocus, cancellation))
                _pendingAppFocus = null;
        }

        if (!focus.IsForeground(target))
            result = AppFocusResult.ForegroundChanged;

        AppLogger.Info($"Application integration focus: app={target.IntegrationId}, result={result}", "MainViewModel");
        if (result == AppFocusResult.ForegroundChanged)
        {
            if (StopUndispatchedVoiceSession(session))
                ActionFeedbackCenter.RecordFailure("voice_shortcut", AppLocalization.Get("Feedback_VoiceInput"), AppLocalization.Get("Feedback_Voice_ForegroundChanged"));
        }
        else if (IsVoiceLive())
            await StartVoiceShortcutAsync(session);

        bool IsVoiceLive()
        {
            lock (_voiceLifecycleLock)
            {
                return _liveVoiceToken == session.Token && _bluetoothManager.IsStreaming &&
                    (_liveVoiceAddress == 0 || _liveVoiceAddress == session.DeviceAddress);
            }
        }
    }

    private async Task StartVoiceShortcutAsync(ActiveVoiceSession session)
    {
        lock (_voiceLifecycleLock)
        {
            if (_liveVoiceToken != session.Token || _activeVoiceSession?.Token != session.Token) return;
        }

        if (session.UsesUsbIp)
        {
            await _usbKeyboardDriver.ActivateForVoiceAsync();
            lock (_voiceLifecycleLock)
            {
                if (_liveVoiceToken != session.Token || _activeVoiceSession?.Token != session.Token) return;
            }
        }

        if (_voiceKeyGuardOwnerAddress != 0 && _voiceKeyGuardOwnerAddress == session.DeviceAddress)
        {
            if (session.UsesUsbIp)
                _voiceKeyGuard.BeginUsbShortcutHold(session.Shortcut, session.TriggerMode == VoiceTriggerMode.HoldToTalk);
            else if (session.TriggerMode == VoiceTriggerMode.HoldToTalk)
                _voiceKeyGuard.BeginShortcutHold(session.Shortcut);
        }
        var (shortcutSent, failureReason) = SendVoiceShortcut(session);
        if (shortcutSent) session.ReleaseAudio?.Invoke();
        else _voiceKeyGuard.EndShortcutHold();
        _activeVoiceSession = session with { ShortcutSent = shortcutSent };
        if (ActiveOnboardingVm is { CurrentWizardStep: WizardStep.TranscriptionVerify } activeOnboarding)
            activeOnboarding.RecordVoiceShortcutDispatch(shortcutSent, failureReason);
        if (!shortcutSent) StopUndispatchedVoiceSession(session);
    }

    private bool StopUndispatchedVoiceSession(ActiveVoiceSession session)
    {
        lock (_voiceLifecycleLock)
        {
            if (_liveVoiceToken != session.Token || _activeVoiceSession?.Token != session.Token ||
                !_bluetoothManager.IsStreaming) return false;
            _ = session.DeviceAddress == 0
                ? _bluetoothManager.StopVoiceSessionAsync()
                : _bluetoothManager.StopVoiceSessionAsync(session.DeviceAddress);
            return true;
        }
    }

    private (bool Sent, string? FailureReason) SendVoiceShortcut(ActiveVoiceSession session)
    {
        bool hold = session.TriggerMode == VoiceTriggerMode.HoldToTalk;
        bool administrator = IsAdministratorForTest();
        var usbKeyboard = session.UsesUsbIp && administrator ? _usbKeyboardDriver.ReadyKeyboard : null;
        bool sent = session.UsesUsbIp
            ? usbKeyboard != null && (hold ? usbKeyboard.SendDown(session.Shortcut) : usbKeyboard.SendClick(session.Shortcut))
            : hold ? SendVoiceShortcutDownForTest(session.Shortcut) : SendVoiceShortcutClickForTest(session.Shortcut);
        string backend = session.UsesUsbIp ? "USB/IP" : "SendInput";
        string? failureCode = sent
            ? null
            : !session.UsesUsbIp
                ? "SendInputFailed"
                : !administrator
                    ? "NotAdministrator"
                    : usbKeyboard == null
                        ? "KeyboardNotReady"
                        : "KeyboardSendFailed";
        AppLogger.Info($"{backend} voice shortcut start: Tool={session.Tool}, Mode={session.TriggerMode}, Shortcut='{session.Shortcut}', Success={sent}, Reason={failureCode ?? "none"}, Administrator={administrator}, KeyboardReady={usbKeyboard != null}, addr=0x{session.DeviceAddress:X12}", "MainViewModel");
        if (sent)
        {
            if (_activeWarningKind == WarningKind.UsbKeyboard) DismissWarningBanner();
            return (true, null);
        }

        string messageKey = session.UsesUsbIp
            ? !administrator
                ? "Feedback_Voice_UsbNeedAdmin"
                : usbKeyboard == null
                    ? "Feedback_Voice_UsbNotReady"
                    : "Feedback_Voice_UsbSendFailed"
            : "Feedback_Voice_SendInputFailed";
        string message = AppLocalization.Get(messageKey);
        string? recoveryKey = session.UsesUsbIp ? (administrator ? "Warning_Action_OpenPermissions" : "Warning_Action_RestartAdmin") : null;
        string? recoveryText = recoveryKey != null ? AppLocalization.Get(recoveryKey) : null;
        if (session.UsesUsbIp)
        {
            _usbKeyboardDriver.RefreshReadiness();
            _activeWarningKind = WarningKind.UsbKeyboard;
            _activeWarningUsbMessageKey = messageKey;
            _activeWarningUsbRecoveryKey = recoveryKey;
            ApplyActiveWarningLocalization();
        }
        ActionFeedbackCenter.RecordFailure(
            actionId: "voice_shortcut",
            actionName: AppLocalization.Get("Feedback_VoiceInput"),
            reason: message,
            recoveryActionText: recoveryText,
            recoveryAction: session.UsesUsbIp ? ExecuteWarningBannerAction : null);
        return (false, message);
    }

    private void EndVoiceShortcut(ActiveVoiceSession session)
    {
        if (!session.ShortcutSent) return;
        bool hold = session.TriggerMode == VoiceTriggerMode.HoldToTalk;
        var usbKeyboard = session.UsesUsbIp ? _usbKeyboardDriver.ReadyKeyboard : null;
        bool sent = session.UsesUsbIp
            ? usbKeyboard != null && (hold ? usbKeyboard.Release() : usbKeyboard.SendClick(session.Shortcut))
            : hold ? SendVoiceShortcutUpForTest(session.Shortcut) : SendVoiceShortcutClickForTest(session.Shortcut);
        string backend = session.UsesUsbIp ? "USB/IP" : "SendInput";
        AppLogger.Info($"{backend} voice shortcut end: Tool={session.Tool}, Mode={session.TriggerMode}, Shortcut='{session.Shortcut}', Success={sent}, addr=0x{session.DeviceAddress:X12}", "MainViewModel");
        if (!sent)
        {
            ActionFeedbackCenter.RecordFailure(
                actionId: "voice_shortcut_end",
                actionName: AppLocalization.Get("Feedback_VoiceInputEnd"),
                reason: AppLocalization.Format("Feedback_Voice_EndFailed", backend));
            if (session.UsesUsbIp) _usbKeyboardDriver.RefreshReadiness();
        }
    }

    private void FinishUsbKeyboardVoiceSession()
    {
        if (_activeVoiceSession is not { UsesUsbIp: true } session) return;
        ReleaseHeldVoiceShortcut();
        _ = session.DeviceAddress == 0
            ? _bluetoothManager.StopVoiceSessionAsync()
            : _bluetoothManager.StopVoiceSessionAsync(session.DeviceAddress);
    }

    internal Func<IntPtr, string?> RawDevicePathResolverForTest { get; set; } = RawInputReceiver.GetDevicePath;

    public void HandleDeviceArrival(IntPtr hDevice)
    {
        AppLogger.Info($"Device arrival notification received for hDevice=0x{hDevice:X}", "MainViewModel");
        _nonTargetRawHandles.Remove(hDevice);
        _rawAddresses.Remove(hDevice);
        _rawInputReceiver.InvalidateDeviceCache(hDevice);
        string? path = RawDevicePathResolverForTest(hDevice);
        var (shouldNotify, targetAddress) = ClassifyHidArrival(hDevice, path);
        if (shouldNotify)
        {
            _bluetoothManager.NotifyHidDeviceArrival(targetAddress);
            if (targetAddress is ulong address && path != null && _bluetoothManager.IsDeviceReady(address) &&
                KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address) is { } remote)
            {
                Guid? container = _bluetoothManager.GetDeviceContainerId(address) ?? remote.ContainerId;
                if (RawInputReceiver.EvaluateDeviceMatch(container, hDevice, path, address, requireExactIdentity: true))
                    EnsureHidReader(remote, path);
            }
        }
    }

    internal (bool ShouldNotify, ulong? TargetAddress) ClassifyHidArrival(IntPtr hDevice, string? devicePath)
    {
        if (hDevice == IntPtr.Zero || string.IsNullOrWhiteSpace(devicePath))
        {
            return (false, null);
        }

        var remotes = KnownRemotes().DistinctBy(d => d.BluetoothAddress).ToArray();
        if (remotes.Length == 0)
        {
            return (false, null);
        }

        foreach (var remote in remotes)
        {
            Guid? containerId = _bluetoothManager.GetDeviceContainerId(remote.BluetoothAddress) ?? remote.ContainerId;
            if (RawInputReceiver.EvaluateDeviceMatch(containerId, hDevice, devicePath, remote.BluetoothAddress, requireExactIdentity: true))
            {
                return (true, remote.BluetoothAddress);
            }
        }

        if (RawInputReceiver.IsKnownRemoteDevice(hDevice, devicePath))
        {
            var inferredModel = RawInputReceiver.InferModelTypeFromDevice(hDevice, devicePath);
            if (inferredModel != RemoteModelType.Unknown)
            {
                var modelMatches = remotes.Where(r => r.ModelType == inferredModel).ToArray();
                if (modelMatches.Length == 1)
                {
                    return (true, modelMatches[0].BluetoothAddress);
                }
            }
            return (true, null);
        }

        return (false, null);
    }

    public void HandleSystemResume()
    {
        AppLogger.Info("System resume notification received; refreshing Bluetooth remote connections", "MainViewModel");
        lock (_etwProbeLock)
        {
            _etwPacketEventSeen = false;
            _confirmedBleTrafficAddresses.Clear();
        }
        _bluetoothManager.NotifySystemResume();
    }

    internal WindowsDiagnosticSnapshot BuildDiagnosticSnapshot()
    {
        var connectedAddresses = _bluetoothManager.ConnectedDeviceAddresses;
        var known = KnownRemotes().DistinctBy(d => d.BluetoothAddress).ToDictionary(d => d.BluetoothAddress);
        var modelDescriptions = new List<string>();

        foreach (ulong addr in connectedAddresses)
        {
            var modelType = known.TryGetValue(addr, out var dev) ? dev.ModelType.ToString() : "Unknown";
            var hwInfo = _bluetoothManager.GetDeviceInformation(addr);
            string hwDetail = !string.IsNullOrWhiteSpace(hwInfo?.ModelNumber)
                ? $"/{hwInfo.ModelNumber}"
                : string.Empty;
            string fwDetail = !string.IsNullOrWhiteSpace(hwInfo?.FirmwareRevision)
                ? $" fw={hwInfo.FirmwareRevision}"
                : string.Empty;
            string identity = $"addr=0x{addr:X12} name='{dev?.Name ?? "unknown"}'";
            string details = $"manufacturer='{hwInfo?.ManufacturerName ?? "unknown"}' " +
                $"vidPid={hwInfo?.VendorProductId ?? "unknown"} hid={hwInfo?.HidVersionText ?? "unknown"} " +
                $"hardware={hwInfo?.HardwareRevision ?? "unknown"} software={hwInfo?.SoftwareRevision ?? "unknown"} " +
                $"voice='{hwInfo?.VoiceProtocol ?? "unknown"}' audio='{hwInfo?.AudioFormat ?? "unknown"}' " +
                $"voiceMode={dev?.VoiceButtonMode.ToString() ?? "unknown"} " +
                $"buttonCapture={dev?.OrdinaryButtonCapture.ToString() ?? "unknown"} " +
                $"captureSources={dev?.OrdinaryButtonCaptureSources.ToString() ?? "None"}";
            modelDescriptions.Add($"{modelType}{hwDetail}{fwDetail} {identity} {details}");
        }

        if (modelDescriptions.Count == 0 &&
            _configService.Current.Devices.FirstOrDefault(d => d.Id == _configService.Current.SelectedDeviceId) is { } selected)
        {
            modelDescriptions.Add($"{selected.ModelType} (selected) addr=0x{selected.BluetoothAddress:X12} name='{selected.Name}'");
        }

        string remoteModelSummary = modelDescriptions.Count > 0 ? string.Join(", ", modelDescriptions) : "none";
        string logPath = AppLogger.CurrentLogFilePath;
        bool logExists = System.IO.File.Exists(logPath);
        long? logSize = null;
        if (logExists)
        {
            try { logSize = new System.IO.FileInfo(logPath).Length; } catch { }
        }

        var driverStatus = Platform.Windows.Audio.VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);
        var cableOutputStatus = Platform.Windows.Audio.VirtualAudioAuditor.GetCableOutputStatus();
        EnvironmentVm.DriverStatus = driverStatus;
        EnvironmentVm.CableOutputStatus = cableOutputStatus;

        string etwDiagnosticStatus = _isEtwStreamSilent
            ? $"{EtwCaptureStatus} (silent, event402Seen={_etwPacketEventSeen}, uptimeSec={Environment.TickCount64 / 1000})"
            : $"{EtwCaptureStatus} (event402Seen={_etwPacketEventSeen})";

        var cfg = _configService.Current;
        var input = cfg.InputTool;
        var enabledApps = cfg.AppIntegrations
            .Where(kv => kv.Value)
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        int appProfileCount = known.Values.Sum(d => d.ApplicationButtonProfiles.Count);
        string selectedRemoteId = string.IsNullOrWhiteSpace(cfg.SelectedDeviceId) ? "none" : cfg.SelectedDeviceId;

        return new WindowsDiagnosticSnapshot(
            AppVersion: AboutVm.AppVersion,
            OsVersion: Environment.OSVersion.VersionString,
            Architecture: AboutVm.Architecture,
            IsAdministrator: BluetoothAdapterHelper.IsAdministrator(),
            RemoteConnected: _bluetoothManager.IsConnected,
            ConnectedRemoteCount: connectedAddresses.Count,
            RemoteModel: remoteModelSummary,
            VirtualMicrophoneStatus: driverStatus.ToString(),
            CableOutputStatus: cableOutputStatus.ToString(),
            EtwCaptureStatus: etwDiagnosticStatus,
            VoiceTool: input.Tool.ToString(),
            VoiceTriggerMode: input.TriggerMode.ToString(),
            VoiceShortcutName: string.IsNullOrWhiteSpace(input.Shortcut) ? "unknown" : input.Shortcut,
            PreferredAudioInput: string.IsNullOrWhiteSpace(input.PreferredAudioInputDevice) ? "default" : input.PreferredAudioInputDevice,
            RuntimeLogEnabled: AboutVm.DiagnosticLoggingEnabled,
            RuntimeLogAvailable: logExists,
            RuntimeLogPath: logPath,
            RuntimeLogSizeBytes: logSize,
            SystemUptimeSeconds: Environment.TickCount64 / 1000,
            AppLanguage: string.IsNullOrWhiteSpace(cfg.Language) ? "system" : cfg.Language,
            ColorMode: cfg.ColorMode.ToString(),
            OnboardingCompleted: cfg.HasCompletedOnboarding,
            OnboardingSkipped: cfg.HasSkippedOnboarding,
            SavedRemoteCount: cfg.Devices.Count,
            SelectedRemoteId: selectedRemoteId,
            BthPortRegistryStatus: EnvironmentVm.BthPortRegistryStatus,
            UsbKeyboardStatus: _usbKeyboardDriver.StatusSummary,
            VoiceKeyHookInstalled: _voiceKeyGuardInstalled,
            T1SearchGuardEnabled: _voiceKeyGuard.IsT1SearchSuppressionEnabled,
            TemporaryVoiceShortcut: _voiceShortcutState.SecondaryShortcut,
            VoiceUsesUsbIp: input.UsesUsbIpShortcut,
            VoiceAutoStopMinutes: cfg.VoiceAutoStopMinutes,
            EnabledAppIntegrations: enabledApps,
            ApplicationButtonProfileCount: appProfileCount,
            SettingsSaveFailed: _configService.HasSaveFailure,
            BrowserHomeGuardEnabled: _voiceKeyGuard.IsBrowserHomeSuppressionEnabled);
    }

    public void HandleDeviceRemoval(IntPtr hDevice)
    {
        AppLogger.Info($"Device removal notification received for hDevice=0x{hDevice:X}", "MainViewModel");
        _nonTargetRawHandles.Remove(hDevice);
        _rawInputReceiver.ResetDeviceState(hDevice);
        if (_rawAddresses.Remove(hDevice, out ulong address))
        {
            ClearRealtimeHidButtons(address, InputSource.RawInput);
            ResetDeviceGestures(address);
        }
    }

    private static Action ScheduleButtonGesture(int delayMilliseconds, Action callback)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(delayMilliseconds)
        };
        timer.Tick += OnTick;
        timer.Start();
        return Cancel;

        void OnTick(object? sender, EventArgs args)
        {
            Cancel();
            callback();
        }

        void Cancel()
        {
            timer.Stop();
            timer.Tick -= OnTick;
        }
    }

    internal void ExecuteButtonAction(ulong address, RemoteButton button, ConfiguredButtonAction assignment)
    {
        if (!_bluetoothManager.IsConnected || ActiveOnboardingVm != null) return;

        string feedbackActionName = ButtonActionCatalog.FormatFeedbackActionName(
            assignment,
            id => _configService.Current.CustomApplications.FirstOrDefault(a =>
                string.Equals(a.Id, id, StringComparison.Ordinal))?.DisplayName);
        string feedbackActionId = assignment.Action.ToString();
        bool failureReported = false;

        switch (assignment.Action)
        {
            case ButtonAction.Disabled:
            case ButtonAction.DirectPassthrough:
            case ButtonAction.RepeatSingleClick:
                break;

            case ButtonAction.CustomShortcut:
                if (string.IsNullOrWhiteSpace(assignment.Shortcut))
                {
                    ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("Feedback_Shortcut_Unconfigured"));
                }
                else
                {
                    LogDispatch("custom shortcut", SendShortcutClickForTest(assignment.Shortcut), $", shortcut='{assignment.Shortcut}'");
                }
                break;

            case ButtonAction.TemporaryVoiceShortcut:
                ToggleTemporaryVoiceShortcut(assignment.Shortcut);
                break;

            case ButtonAction.DeleteLine:
                LogDispatch("delete line", NativeInputSender.SendDeleteLine());
                break;

            case ButtonAction.ScrollUp:
                LogDispatch("scroll up", NativeInputSender.SendMouseWheel(3));
                break;

            case ButtonAction.ScrollDown:
                LogDispatch("scroll down", NativeInputSender.SendMouseWheel(-3));
                break;

            case ButtonAction.LockScreen:
                LogDispatch("lock screen", NativeInputSender.TryLockWorkStation());
                break;

            case ButtonAction.MinimizeWindow:
                LogDispatch("minimize window", NativeInputSender.TryMinimizeForegroundWindow());
                break;

            case ButtonAction.FocusInput:
                _ = TriggerExplicitInputFocusAsync(feedbackActionName);
                LogDispatch("focus input", true, reportSuccess: false);
                break;

            case ButtonAction.ToggleVoice:
                if (_bluetoothManager.IsStreaming || _bluetoothManager.SessionState == BluetoothSessionState.Opening)
                    _ = _bluetoothManager.StopVoiceSessionAsync(address);
                else
                    _ = _bluetoothManager.StartVoiceSessionAsync(address);
                LogDispatch("toggle voice", true, reportSuccess: false);
                break;

            case ButtonAction.OpenCommonPhrases:
                ToggleCommonPhraseOverlay(address);
                LogDispatch("open common phrases", true, reportSuccess: false);
                break;

            case ButtonAction.TextSnippet:
                if (string.IsNullOrEmpty(assignment.Text))
                {
                    ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("Feedback_Snippet_Empty"));
                }
                else
                {
                    LogDispatch("text snippet", CommonPhraseInserterForTest.InsertText(assignment.Text));
                }
                break;

            case ButtonAction.OpenUrl:
                LogDispatch("open url", WindowsApplicationLauncher.OpenUrl(assignment.Url, ReportLauncherFailure));
                break;

            case ButtonAction.OpenCustomApplication:
                var profile = _configService.Current.CustomApplications.FirstOrDefault(a =>
                    string.Equals(a.Id, assignment.ApplicationProfileId, StringComparison.Ordinal));
                LogDispatch("open custom application", WindowsApplicationLauncher.LaunchOrActivateCustom(profile, ReportLauncherFailure));
                break;

            default:
                if (ButtonActionCatalog.GetPresetApplication(assignment.Action) is { } presetApp)
                {
                    LogDispatch("open preset application",
                        WindowsApplicationLauncher.LaunchOrActivatePreset(
                            presetApp,
                            () => RequestActivateMainWindow?.Invoke(),
                            ReportLauncherFailure),
                        $", app={presetApp}");
                }
                else if (ButtonActionCatalog.GetMediaCommand(assignment.Action) is var mediaCmd && mediaCmd != MediaCommand.None)
                {
                    LogDispatch("media command", SendMediaForTest(mediaCmd), $", command={mediaCmd}");
                }
                else if (ButtonActionCatalog.GetExecutionShortcut(assignment.Action) is { } presetShortcut)
                {
                    LogDispatch("preset shortcut", SendShortcutClickForTest(presetShortcut), $", shortcut='{presetShortcut}'");
                }
                break;
        }

        void ReportLauncherFailure(string reason)
        {
            failureReported = true;
            ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, reason);
        }

        void LogDispatch(string action, bool sent, string details = "", bool reportSuccess = true)
        {
            string lastDownSource = _dedup.TryGetValue(address, out var deviceDedup) &&
                deviceDedup.TryGetValue((button, true), out var lastDown)
                ? lastDown.Source.ToString()
                : "unknown";
            AppLogger.Info($"Mapped {action}: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}{details}, sent={sent}", "MainViewModel");
            if (sent)
            {
                if (reportSuccess && ButtonActionCatalog.ShowsSuccessFeedback(assignment.Action))
                {
                    ActionFeedbackCenter.RecordSuccess(feedbackActionId, feedbackActionName);
                }
                return;
            }

            if (failureReported) return;

            bool isAdmin = IsAdministratorForTest();
            string reason = AppLocalization.Get(isAdmin ? "Feedback_Action_AdminRejected" : "Feedback_Action_NeedAdminRejected");
            ActionFeedbackCenter.RecordFailure(
                feedbackActionId,
                feedbackActionName,
                reason,
                isAdmin ? null : AppLocalization.Get("Warning_Action_RestartAdmin"),
                isAdmin ? null : RestartAsAdministrator);
        }
    }

    private async Task TriggerExplicitInputFocusAsync(string actionName)
    {
        var target = AppComposerFocusForTest.CaptureForegroundForExplicitFocus();
        if (target == null)
        {
            ActionFeedbackCenter.RecordFailure(nameof(ButtonAction.FocusInput), actionName, AppLocalization.Get("Feedback_Focus_Unsupported"));
            return;
        }
        try
        {
            var result = await AppComposerFocusForTest.FocusAsync(target.Value, () => true, CancellationToken.None).ConfigureAwait(false);
            if (result is AppFocusResult.ExistingInput or AppFocusResult.ComposerFocused)
            {
                ActionFeedbackCenter.RecordSuccess(nameof(ButtonAction.FocusInput), actionName);
            }
            else if (result != AppFocusResult.ForegroundChanged)
            {
                ActionFeedbackCenter.RecordFailure(nameof(ButtonAction.FocusInput), actionName, AppLocalization.Get("Feedback_Focus_CaretNotFound"));
            }
        }
        catch
        {
            ActionFeedbackCenter.RecordFailure(nameof(ButtonAction.FocusInput), actionName, AppLocalization.Get("Feedback_Focus_Failed"));
        }
    }

    internal void ToggleCommonPhraseOverlay(ulong address)
    {
        string source = GetPhraseRoutingSource(address);
        if (_isCommonPhraseOverlayOpen && string.Equals(_commonPhraseRouting.Owner, source, StringComparison.Ordinal))
        {
            CloseCommonPhraseOverlay();
            return;
        }

        var target = CommonPhraseInserterForTest.CaptureTarget();
        if (target == null)
        {
            CloseCommonPhraseOverlay();
            AppLogger.Info($"Common phrase overlay skipped: no external foreground target (addr=0x{address:X12})", "MainViewModel");
            return;
        }

        var dev = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address) ?? MappingVm.SelectedDevice;
        var model = dev?.ModelType;
        var buttons = CommonPhraseStore.GetButtons(model);
        if (buttons.Count == 0)
        {
            CloseCommonPhraseOverlay();
            return;
        }

        _commonPhraseTarget = target;
        _commonPhraseRouting.Open(source, buttons);
        _isCommonPhraseOverlayOpen = true;
        RequestToggleCommonPhraseOverlay?.Invoke(model, _commonPhraseStore);
    }

    public void CloseCommonPhraseOverlay()
    {
        _commonPhraseTarget = null;
        if (!_isCommonPhraseOverlayOpen) return;
        _isCommonPhraseOverlayOpen = false;
        _commonPhraseRouting.Close();
        RequestCloseCommonPhraseOverlay?.Invoke();
    }

    public void InsertCommonPhrase(RemoteButton button)
    {
        var target = _commonPhraseTarget;
        var phrase = _commonPhraseStore.GetPhrase(button);
        CloseCommonPhraseOverlay();
        if (target == null || !CommonPhraseInserterForTest.IsTargetActive(target))
        {
            AppLogger.Info($"Common phrase insertion cancelled: foreground target changed before inserting {button}", "MainViewModel");
            return;
        }

        if (phrase != null && !string.IsNullOrEmpty(phrase.InsertionText))
        {
            bool inserted = CommonPhraseInserterForTest.InsertText(phrase.InsertionText, target);
            string phraseActionName = AppLocalization.Get("Feedback_CommonPhrase_Action");
            if (inserted)
                ActionFeedbackCenter.RecordSuccess("common_phrase", phraseActionName);
            else
                ActionFeedbackCenter.RecordFailure("common_phrase", phraseActionName, AppLocalization.Get("Feedback_CommonPhrase_Failed"));
        }
    }

    [RelayCommand]
    public void Navigate(string pageName)
    {
        ActivePageName = pageName;
    }

    private (bool AnyConnected, IReadOnlyCollection<ulong> ConnectedAddresses) UpdateConnectedDeviceName(bool connected, string name)
    {
        bool anyConnected = _bluetoothManager.IsConnected;
        IsConnected = anyConnected;
        var connectedAddresses = _bluetoothManager.ConnectedDeviceAddresses;
        if (!anyConnected)
        {
            ConnectedDeviceName = AppLocalization.Get("Sidebar_NoDevice");
        }
        else if (connectedAddresses.Count > 1)
        {
            ConnectedDeviceName = AppLocalization.Format("Sidebar_MultiDevices", connectedAddresses.Count);
        }
        else
        {
            ulong activeAddr = connectedAddresses.FirstOrDefault();
            var activeDev = activeAddr != 0 ? KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == activeAddr) : null;
            ConnectedDeviceName = !string.IsNullOrEmpty(activeDev?.Name) ? activeDev.Name :
                (!string.IsNullOrEmpty(_bluetoothManager.ConnectedDeviceName) ? _bluetoothManager.ConnectedDeviceName :
                (connected && !string.IsNullOrEmpty(name) ? name : AppLocalization.Get("Sidebar_ConnectedFallback")));
        }
        return (anyConnected, connectedAddresses);
    }

    public void Dispose()
    {
        AppLocalization.LanguageChanged -= OnAppLocalizationChanged;
        _configService.SaveFailureChanged -= OnSettingsSaveFailureChanged;
        _bluetoothManager.ConnectionStatusChanged -= OnConnectionStatusChanged;
        _bluetoothManager.AudioLevelChanged -= OnAudioLevelChanged;
        _bluetoothManager.VoiceSessionStarted -= OnVoiceSessionStarted;
        _bluetoothManager.VoiceSessionEnded -= OnVoiceSessionEnded;
        _bluetoothManager.VoiceButtonPressed -= OnVoiceButtonPressed;
        _bluetoothManager.AudioOutputFailed -= OnAudioOutputFailed;
        _bluetoothManager.GattButtonEvent -= OnGattButtonEvent;
        _rawInputReceiver.ButtonEvent -= OnRawButtonEvent;
        _rawInputReceiver.PhysicalVoiceKeyPressed -= OnRawVoiceKey;
        foreach (var reader in _hidReaders.Values) reader.Dispose();
        _hidReaders.Clear();
        _chromecastButtonReceiver.ButtonEvent -= OnChromecastButtonEvent;
        _chromecastButtonReceiver.TruncatedPacketDetected -= OnChromecastTruncatedPacketDetected;
        _chromecastButtonReceiver.DeviceDisconnected -= OnEtwDeviceDisconnected;
        _chromecastButtonReceiver.SourceBound -= OnEtwSourceBound;
        _chromecastButtonReceiver.UnexpectedDisconnect -= OnEtwUnexpectedDisconnect;
        _chromecastButtonReceiver.StatusChanged -= OnEtwStatusChanged;
        CancelEtwTasks();
        _chromecastButtonReceiver.Dispose();

        ResetVoiceShortcutToPrimary();
        ReleaseHeldVoiceShortcut();
        CloseCommonPhraseOverlay();
        _usbKeyboardDriver.Dispose();
        _voiceKeyGuard.Dispose();
        ClearRealtimeHidButtons();
        ResetGestures();
        GeneralVm.PreferencesChanged -= OnGeneralPreferencesChanged;
        AppIntegrationVm.SettingsChanged -= CancelPendingAppFocus;
        SettingsVm.PreferencesChanged -= OnSettingsPreferencesChanged;
        AboutVm.ResetUpdateCheck();
        AboutVm.PreferencesChanged -= OnAboutPreferencesChanged;
        if (_activeOnboardingVm != null)
        {
            _activeOnboardingVm.PropertyChanged -= OnOnboardingPropertyChanged;
            _activeOnboardingVm.UsbKeyboardDriver = null;
            _activeOnboardingVm = null;
        }
        GeneralVm.Dispose();
        DevicesVm.DevicesChanged -= OnDevicesChanged;
        DevicesVm.Dispose();
        _rawInputReceiver.Dispose();
    }

    private void OnGeneralPreferencesChanged()
    {
        SettingsVm.SyncFromConfig();
        SyncActionFeedbackVisibility();
    }

    private void OnSettingsPreferencesChanged()
    {
        GeneralVm.SyncFromConfig();
        AboutVm.SyncFromConfig();
        SyncActionFeedbackVisibility();
    }

    private void SyncActionFeedbackVisibility()
    {
        if (_configService.Current.HideAllActionFeedback)
        {
            ActionFeedbackCenter.Dismiss();
        }
        else if (_configService.Current.HideSuccessActionFeedback)
        {
            ActionFeedbackCenter.DismissIfSuccess();
        }
    }

    private void OnAboutPreferencesChanged() => SettingsVm.SyncFromConfig();

    internal void ReleaseVoiceKeysOnCrash()
    {
        try { ReleaseHeldDirectPassthrough(null); } catch { }
        try { ReleaseHeldVoiceShortcut(); } catch { }
        try { _voiceKeyGuard.Clear(); } catch { }
    }
}
