// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class MainViewModelTests
{
    private sealed class FakeUsbKeyboardSender : IUsbKeyboardSender
    {
        public List<string> DownCalls { get; } = [];
        public List<string> ClickCalls { get; } = [];
        public int ReleaseCalls { get; private set; }
        public bool IsReady { get; set; } = true;
        public bool NextResult { get; set; } = true;

        public bool SendDown(string shortcut)
        {
            DownCalls.Add(shortcut);
            return NextResult;
        }

        public bool Release()
        {
            ReleaseCalls++;
            return NextResult;
        }

        public bool SendClick(string shortcut)
        {
            ClickCalls.Add(shortcut);
            return NextResult;
        }

        public void Dispose() { }
    }

    private sealed class FakeCommonPhraseInserter : ICommonPhraseInserter
    {
        public CommonPhraseTarget? CapturedTarget { get; set; } = new(new nint(0x1001), 4242, new nint(0x2002), "1.2");
        public bool TargetActive { get; set; } = true;
        public List<string> InsertedTexts { get; } = [];
        public List<CommonPhraseTarget?> InsertedTargets { get; } = [];

        public CommonPhraseTarget? CaptureTarget() => CapturedTarget;
        public bool IsTargetActive(CommonPhraseTarget target) => TargetActive && Equals(CapturedTarget, target);
        public void RestorePendingClipboard() { }
        public bool InsertText(string text, CommonPhraseTarget? expectedTarget = null)
        {
            if (expectedTarget != null && !IsTargetActive(expectedTarget)) return false;
            InsertedTexts.Add(text);
            InsertedTargets.Add(expectedTarget);
            return true;
        }
    }

    private sealed class FakeAppComposerFocus : IAppComposerFocus
    {
        private static readonly AppFocusTarget Target = new(1, 2, "chatgpt");
        public TaskCompletionSource<AppFocusResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public bool Foreground { get; set; } = true;
        public AppFocusTarget? Capture(IReadOnlyDictionary<string, bool>? enabledIntegrations) =>
            enabledIntegrations?.GetValueOrDefault("chatgpt") == true ? Target : null;
        public bool IsForeground(AppFocusTarget target) => Foreground;
        public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return Completion.Task;
        }
    }

    private sealed class TestBluetoothManager : IBluetoothManager
    {
        public bool IsScanning { get; private set; }
        public bool IsConnected { get; set; } = false;
        public bool IsReady { get; set; } = false;
        public bool IsStreaming => VoiceDeviceAddress != 0;
        public HashSet<ulong> ReadyAddresses { get; } = [];
        public Dictionary<ulong, EtwAttributeFilter> EtwFilters { get; } = [];
        public EtwAttributeFilter GetEtwAttributeFilter(ulong address) => EtwFilters.GetValueOrDefault(address);
        public ulong VoiceDeviceAddress { get; set; }
        public IReadOnlyCollection<ulong> ConnectedDeviceAddresses => ReadyAddresses.Count > 0
            ? ReadyAddresses.ToArray()
            : (IsConnected && ConnectedDeviceAddress != 0 ? [ConnectedDeviceAddress] : []);
        public bool IsDeviceReady(ulong address) => ReadyAddresses.Contains(address) ||
            (IsReady && IsConnected && address != 0 && address == ConnectedDeviceAddress);
        public Task<bool> StartVoiceSessionAsync(ulong address)
        {
            if (VoiceDeviceAddress != 0) return Task.FromResult(false);
            VoiceDeviceAddress = address;
            return StartVoiceSessionAsync();
        }
        public Task<bool> StopVoiceSessionAsync(ulong address)
        {
            if (VoiceDeviceAddress != address) return Task.FromResult(false);
            VoiceDeviceAddress = 0;
            return StopVoiceSessionAsync();
        }
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName { get; set; } = string.Empty;
        public ulong ConnectedDeviceAddress { get; set; } = 0;
        public Guid? ConnectedDeviceContainerId { get; set; } = null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed;
        public event Action<ulong>? VoiceSessionStarted;
        public event Action<ulong>? VoiceSessionEnded;
        public event Action<ulong, string>? AudioOutputFailed;
        public event Action<ulong, RemoteButton, bool>? GattButtonEvent;

        public int StartVoiceSessionCount { get; private set; }
        public int StopVoiceSessionCount { get; private set; }
        public int ResetVoiceStateCount { get; private set; }
        public bool ProbeResult { get; set; }
        private int _probeCallCount;
        public int ProbeCallCount => Volatile.Read(ref _probeCallCount);

        public Task<bool> ProbeButtonSourceAsync(Guid marker, ulong address)
        {
            Interlocked.Increment(ref _probeCallCount);
            return Task.FromResult(ProbeResult);
        }

        public void RaiseConnectionStatusChanged(bool connected, string name, ulong address = 0) =>
            ConnectionStatusChanged?.Invoke(address != 0 ? address : ConnectedDeviceAddress, connected, name);
        public void RaiseVoiceButtonPressed(ulong address) => VoiceButtonPressed?.Invoke(address);
        public void RaiseVoiceSessionStarted(ulong address)
        {
            VoiceDeviceAddress = address;
            VoiceSessionStarted?.Invoke(address);
        }
        public void RaiseVoiceSessionEnded(ulong address)
        {
            if (VoiceDeviceAddress == address) VoiceDeviceAddress = 0;
            VoiceSessionEnded?.Invoke(address);
        }
        public void RaiseAudioOutputFailed(ulong address, string reason) => AudioOutputFailed?.Invoke(address, reason);
        public void RaiseGattButtonEvent(ulong address, RemoteButton button, bool isDown) => GattButtonEvent?.Invoke(address, button, isDown);

        public void StartScanning() => IsScanning = true;
        public void StopScanning() => IsScanning = false;
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() => StartScanning();
        public void StopScan() => StopScanning();
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(true);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync()
        {
            StartVoiceSessionCount++;
            return Task.FromResult(true);
        }
        public Task<bool> StopVoiceSessionAsync()
        {
            StopVoiceSessionCount++;
            return Task.FromResult(true);
        }
        public void ResetVoiceState()
        {
            ResetVoiceStateCount++;
            VoiceDeviceAddress = 0;
        }
        public void Dispose() { }
    }

    [Theory]
    [InlineData((int)AppFocusResult.ExistingInput)]
    [InlineData((int)AppFocusResult.ComposerFocused)]
    [InlineData((int)AppFocusResult.ComposerUnavailable)]
    public async Task AppIntegration_WaitsForFocusResultBeforeSendingVoiceShortcut(int result)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-{Guid.NewGuid():N}.json"));
        config.Current.AppIntegrations["chatgpt"] = true;
        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus();
        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            SendVoiceShortcutDownForTest = shortcut => sent.TrySetResult(shortcut),
            SendVoiceShortcutUpForTest = _ => true
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        Assert.True(focus.Token.CanBeCanceled);
        Assert.False(sent.Task.IsCompleted);
        focus.Completion.SetResult((AppFocusResult)result);
        Assert.Equal(InputToolConfig.DefaultWeChatShortcut, await sent.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        bluetooth.RaiseVoiceSessionEnded(1);
    }

    [Fact]
    public void AppIntegration_DoesNotSendShortcutToChangedForeground()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-{Guid.NewGuid():N}.json"));
        config.Current.AppIntegrations["chatgpt"] = true;
        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus { Foreground = false };
        focus.Completion.SetResult(AppFocusResult.ComposerFocused);
        var sent = new List<string>();
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            SendVoiceShortcutDownForTest = shortcut => { sent.Add(shortcut); return true; },
            SendVoiceShortcutUpForTest = shortcut => { sent.Add(shortcut); return true; }
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.Empty(sent);
    }

    [Fact]
    public void AppIntegration_VoiceEndCancelsPendingFocusWithoutDispatch()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-{Guid.NewGuid():N}.json"));
        config.Current.AppIntegrations["chatgpt"] = true;
        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus();
        var sent = new List<string>();
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            SendVoiceShortcutDownForTest = shortcut => { sent.Add(shortcut); return true; },
            SendVoiceShortcutUpForTest = shortcut => { sent.Add(shortcut); return true; }
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.True(focus.Token.IsCancellationRequested);
        focus.Completion.SetResult(AppFocusResult.ComposerFocused);
        Assert.Empty(sent);
        Assert.Equal(0, bluetooth.StopVoiceSessionCount);
    }

    [Fact]
    public void F5Guard_IsScopedToTheAffectedRemoteModel()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-f5-scope-{Guid.NewGuid():N}.json"));
        config.Current.Devices.Add(new RemoteDevice { Id = "rc003", BluetoothAddress = 1, ModelType = RemoteModelType.XiaomiRC003 });
        config.Current.Devices.Add(new RemoteDevice { Id = "g9n9n", BluetoothAddress = 2, ModelType = RemoteModelType.GoogleG9N9N });
        using var vm = new MainViewModel(config, new TestBluetoothManager());

        Assert.True(vm.NeedsPhysicalF5Guard(1));
        Assert.False(vm.NeedsPhysicalF5Guard(2));
        Assert.False(vm.NeedsPhysicalF5Guard(0));
        Assert.False(vm.NeedsPhysicalF5Guard(3));
    }

    [Fact]
    public void T1SearchAppCommand_LogsOnlyBrowserSearchWhileT1Ready()
    {
        const ulong t1Address = 0x1234;
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-t1-search-{Guid.NewGuid():N}.json"));
        config.Current.Devices.Add(new RemoteDevice { Id = "t1", BluetoothAddress = t1Address, ModelType = RemoteModelType.T1Remote });
        var bluetooth = new TestBluetoothManager();
        using var vm = new MainViewModel(config, bluetooth);

        static IEnumerable<string> SearchEntries() => AppLogger.GetRecentLogLines()
            .Where(line => line.Contains("T1 search WM_APPCOMMAND received by Remote Buddy", StringComparison.Ordinal));

        int existing = SearchEntries().Count();
        var browserSearch = new IntPtr(0x1005_0000); // OEM source bits and APPCOMMAND_BROWSER_SEARCH.
        vm.ObserveAppCommand(browserSearch);
        Assert.Equal(existing, SearchEntries().Count());

        bluetooth.ReadyAddresses.Add(t1Address);
        vm.RefreshInputSources();
        vm.ObserveAppCommand(new IntPtr(0x1006_0000)); // Browser Favorites.
        Assert.Equal(existing, SearchEntries().Count());
        vm.ObserveAppCommand(browserSearch);
        Assert.Contains("command=5, deviceFlags=0x1000, hookInstalled=False, voiceState=Idle",
            Assert.Single(SearchEntries().Skip(existing)));

        bluetooth.ReadyAddresses.Clear();
        vm.RefreshInputSources();
        vm.ObserveAppCommand(browserSearch);
        Assert.Equal(existing + 1, SearchEntries().Count());
    }

    [Fact]
    public void BrowserHomeGuard_EnablesForConsumerHomeRemotesOnly_AndLogsAppCommand()
    {
        const ulong xiaomiAddress = 0x1111;
        const ulong g9Address = 0x2222;
        const ulong gy3leAddress = 0x2223;
        const ulong t1Address = 0x3333;
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-browser-home-{Guid.NewGuid():N}.json"));
        config.Current.Devices.Add(new RemoteDevice { Id = "rc003", BluetoothAddress = xiaomiAddress, ModelType = RemoteModelType.XiaomiRC003 });
        config.Current.Devices.Add(new RemoteDevice { Id = "g9", BluetoothAddress = g9Address, ModelType = RemoteModelType.GoogleG9N9N });
        config.Current.Devices.Add(new RemoteDevice { Id = "gy3le", BluetoothAddress = gy3leAddress, ModelType = RemoteModelType.GoogleGY3LE });
        config.Current.Devices.Add(new RemoteDevice { Id = "t1", BluetoothAddress = t1Address, ModelType = RemoteModelType.T1Remote });
        var bluetooth = new TestBluetoothManager();
        using var vm = new MainViewModel(config, bluetooth);

        static IEnumerable<string> HomeEntries() => AppLogger.GetRecentLogLines()
            .Where(line => line.Contains("Browser Home WM_APPCOMMAND received by Remote Buddy", StringComparison.Ordinal));

        int existing = HomeEntries().Count();
        var browserHome = new IntPtr(0x1007_0000); // OEM source bits and APPCOMMAND_BROWSER_HOME.

        bluetooth.ReadyAddresses.Add(xiaomiAddress);
        vm.RefreshInputSources();
        Assert.False(vm.BuildDiagnosticSnapshot().BrowserHomeGuardEnabled);
        vm.ObserveAppCommand(browserHome);
        Assert.Equal(existing, HomeEntries().Count());

        bluetooth.ReadyAddresses.Clear();
        bluetooth.ReadyAddresses.Add(g9Address);
        vm.RefreshInputSources();
        Assert.True(vm.BuildDiagnosticSnapshot().BrowserHomeGuardEnabled);
        vm.ObserveAppCommand(new IntPtr(0x1006_0000)); // Browser Favorites.
        vm.ObserveAppCommand(new IntPtr(0x1005_0000)); // Browser Search (T1 guard is off).
        Assert.Equal(existing, HomeEntries().Count());
        vm.ObserveAppCommand(browserHome);
        Assert.Contains("command=7, deviceFlags=0x1000, hookInstalled=False",
            Assert.Single(HomeEntries().Skip(existing)));

        bluetooth.ReadyAddresses.Clear();
        bluetooth.ReadyAddresses.Add(gy3leAddress);
        vm.RefreshInputSources();
        Assert.True(vm.BuildDiagnosticSnapshot().BrowserHomeGuardEnabled);

        bluetooth.ReadyAddresses.Clear();
        bluetooth.ReadyAddresses.Add(t1Address);
        vm.RefreshInputSources();
        Assert.True(vm.BuildDiagnosticSnapshot().BrowserHomeGuardEnabled);

        bluetooth.ReadyAddresses.Clear();
        vm.RefreshInputSources();
        Assert.False(vm.BuildDiagnosticSnapshot().BrowserHomeGuardEnabled);
        vm.ObserveAppCommand(browserHome);
        Assert.Equal(existing + 1, HomeEntries().Count());
    }

    [Fact]
    public void AppIntegration_ComposerMatchingUsesOnlyExplicitControlMetadata()
    {
        Assert.Equal("wechat", AppComposerFocus.GetIntegrationId("Weixin"));
        Assert.Equal("chatgpt", AppComposerFocus.GetIntegrationId("ChatGPT"));
        Assert.Null(AppComposerFocus.GetIntegrationId("WeType"));
        Assert.Null(AppComposerFocus.GetIntegrationId("msedge"));
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "prompt-textarea", "Ask anything") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("antigravity", "", "Message input") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "描述你想要构建的内容, / 调用指令, @ 文件或对话") > 0);
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("deepseek", "", "搜索会话名称"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("wechat", "chat-input-field", "搜索"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("claude", "", "Password"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Type here"));
    }

    [Fact]
    public void AppIntegration_RecognizesWorkBuddyAppProcess()
    {
        // WorkBuddy.exe in the install root is only a launcher; the window that
        // actually takes foreground belongs to versions\<version>\WorkBuddy-app.exe.
        Assert.Equal("workbuddy", AppComposerFocus.GetIntegrationId("WorkBuddy-app"));
        Assert.Equal("workbuddy", AppComposerFocus.GetIntegrationId("workbuddy-app"));
        Assert.Equal("workbuddy", AppComposerFocus.GetIntegrationId("WorkBuddy"));
        var processNames = WindowsApplicationLauncher.GetPresetProcessNames(PresetApplication.WorkBuddy);
        Assert.Contains("WorkBuddy-app", processNames);
        Assert.Contains("WorkBuddy", processNames);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [Fact]
    public void NativeUiAutomation_CreatesUia3ClientAndReadsDesktopBounds()
    {
        var uia = NativeUiAutomation.Create(connectionTimeoutMs: 200, transactionTimeoutMs: 350);
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UiaIds.TreeScopeElement;
        cache.AutomationElementMode = UiaIds.AutomationElementModeFull;
        cache.AddProperty(UiaIds.PropertyControlType);
        cache.AddProperty(UiaIds.PropertyBoundingRectangle);

        var editCond = uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeEdit);
        var enabledCond = uia.CreatePropertyCondition(UiaIds.PropertyIsEnabled, true);
        var andCond = uia.CreateAndCondition(editCond, enabledCond);
        var orCond = uia.CreateOrCondition(editCond, andCond);
        Assert.NotNull(orCond);

        var root = uia.GetRootElementBuildCache(cache);
        Assert.NotEqual(0, root.CurrentControlType);
        Assert.NotEqual(0, root.CachedControlType);

        var currentRect = root.CurrentBoundingRectangle;
        var cachedRect = root.CachedBoundingRectangle;
        Assert.True(currentRect.Right >= currentRect.Left && currentRect.Bottom >= currentRect.Top);
        if (GetSystemMetrics(0) > 0 && GetSystemMetrics(1) > 0)
        {
            Assert.True(currentRect.Width > 0 && currentRect.Height > 0);
        }
        Assert.Equal(currentRect.Left, cachedRect.Left);
        Assert.Equal(currentRect.Top, cachedRect.Top);
        Assert.Equal(currentRect.Right, cachedRect.Right);
        Assert.Equal(currentRect.Bottom, cachedRect.Bottom);
    }

    [Fact]
    public void AppIntegration_WorkBuddyCandidateSelectionPrefersExplicitThenButtonThenBottom()
    {
        var explicitWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: true, Width: 1298, Bottom: 1400),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: true, HasComposerButton: false, Width: 1298, Bottom: 800)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(1, explicitWins);

        var buttonWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 1400),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: false, HasComposerButton: true, Width: 1298, Bottom: 1000)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(1, buttonWins);

        var bottomWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 900),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 1350)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(1, bottomWins);

        var rejectsTopOrNarrow = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 200),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: false, HasComposerButton: false, Width: 100, Bottom: 1350)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(-1, rejectsTopOrNarrow);

        var rejectsMissingWindowBounds = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 1350)
        ], windowTop: 0, windowHeight: 0);
        Assert.Equal(-1, rejectsMissingWindowBounds);

        var upperHalfNewSessionWithButtonWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: true, Width: 1317, Bottom: 675)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(0, upperHalfNewSessionWithButtonWins);

        var upperHalfNewSessionWithoutButtonRejects = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1317, Bottom: 675)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(-1, upperHalfNewSessionWithoutButtonRejects);

        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["语音输入 Ctrl+D 或长按 Alt"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["Voice input Ctrl+D"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["发送"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["Send message"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["停止"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["Stop generating"]));
        Assert.False(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["搜索", "新建任务"]));
    }

    [Fact]
    public void AppIntegration_IsButtonAdjacentToEditorMatchesNearbyAndRejectsDistant()
    {
        var workBuddyEdit = new NativeRect { Left = 915, Top = 528, Right = 2232, Bottom = 675 };
        var workBuddyVoice = new NativeRect { Left = 2136, Top = 696, Right = 2193, Bottom = 753 };
        var workBuddySend = new NativeRect { Left = 2206, Top = 695, Right = 2265, Bottom = 754 };
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(workBuddyEdit, workBuddyVoice));
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(workBuddyEdit, workBuddySend));

        var deepSeekEdit = new NativeRect { Left = 829, Top = 795, Right = 2204, Bottom = 887 };
        var deepSeekSend = new NativeRect { Left = 2136, Top = 907, Right = 2197, Bottom = 968 };
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(deepSeekEdit, deepSeekSend));

        var inlineEdit = new NativeRect { Left = 500, Top = 1300, Right = 1800, Bottom = 1360 };
        var inlineSend = new NativeRect { Left = 1812, Top = 1305, Right = 1860, Bottom = 1355 };
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(inlineEdit, inlineSend));

        var deepSeekSidebarSearch = new NativeRect { Left = 362, Top = 455, Right = 370, Bottom = 490 };
        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(deepSeekSidebarSearch, deepSeekSend));

        var distantTopEdit = new NativeRect { Left = 700, Top = 100, Right = 1500, Bottom = 140 };
        var distantBottomSend = new NativeRect { Left = 2200, Top = 1400, Right = 2260, Bottom = 1460 };
        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(distantTopEdit, distantBottomSend));

        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(default, workBuddySend));
        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(workBuddyEdit, default));
    }

    [Fact]
    public void AppIntegration_TryComputeClickPointValidatesBounds()
    {
        Assert.True(AppComposerFocus.TryComputeClickPoint(938, 1245, 1298, 113, out int x, out int y));
        Assert.Equal(1587, x);
        Assert.Equal(1302, y);

        Assert.False(AppComposerFocus.TryComputeClickPoint(100, 100, 3, 20, out _, out _));
        Assert.False(AppComposerFocus.TryComputeClickPoint(100, 100, 20, 3, out _, out _));
        Assert.False(AppComposerFocus.TryComputeClickPoint(double.NaN, 100, 100, 40, out _, out _));
        Assert.False(AppComposerFocus.TryComputeClickPoint(100, 100, double.PositiveInfinity, 40, out _, out _));
    }

    [Fact]
    public void AppIntegration_MatchesChatGptCodexComposerAndButtons()
    {
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "随心输入") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Ask Codex anything") > 0);
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Type here"));

        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["听写", "发送"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["Dictate", "Stop"]));
        Assert.False(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["发送"]));
        Assert.False(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["听写"]));

        Assert.Equal(-1, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: false, Width: 1000, Bottom: 200),
            new AppComposerFocus.ChatGptEditCandidate(1, HasComposerButtons: false, Width: 100, Bottom: 1400)
        ], windowTop: 0, windowHeight: 1516));

        Assert.Equal(1, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: false, Width: 1000, Bottom: 200),
            new AppComposerFocus.ChatGptEditCandidate(1, HasComposerButtons: false, Width: 1247, Bottom: 1413)
        ], windowTop: 0, windowHeight: 1516));

        Assert.Equal(0, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: true, Width: 1247, Bottom: 1300),
            new AppComposerFocus.ChatGptEditCandidate(1, HasComposerButtons: false, Width: 1247, Bottom: 1450)
        ], windowTop: 0, windowHeight: 1516));

        Assert.Equal(-1, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: false, Width: 1247, Bottom: 1413)
        ], windowTop: 0, windowHeight: 0));
    }

    [Fact]
    public void MainViewModel_InitialState_LoadsConfigAndDefaults()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.Equal("General", vm.ActivePageName);
            Assert.False(vm.IsConnected);
            Assert.Equal("未连接设备", vm.ConnectedDeviceName);
            Assert.False(vm.IsVoiceActive);
            Assert.Equal(0f, vm.CurrentAudioLevel);
            Assert.NotNull(vm.GeneralVm);
            Assert.NotNull(vm.EnvironmentVm);
            Assert.NotNull(vm.DevicesVm);
            Assert.NotNull(vm.IntegrationsVm);
            Assert.NotNull(vm.MappingVm);
            Assert.NotNull(vm.AppIntegrationVm);
            Assert.NotNull(vm.AboutVm);
            Assert.NotNull(vm.SettingsVm);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_Navigate_UpdatesActivePageName()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            vm.Navigate("General");
            Assert.Equal("General", vm.ActivePageName);

            vm.Navigate("Permissions");
            Assert.Equal("Permissions", vm.ActivePageName);

            vm.Navigate("Devices");
            Assert.Equal("Devices", vm.ActivePageName);

            vm.Navigate("Integrations");
            Assert.Equal("Integrations", vm.ActivePageName);

            vm.Navigate("Mapping");
            Assert.Equal("Mapping", vm.ActivePageName);

            vm.Navigate("AppIntegration");
            Assert.Equal("AppIntegration", vm.ActivePageName);

            vm.Navigate("About");
            Assert.Equal("About", vm.ActivePageName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_HandleDeviceRemoval_DoesNotThrow()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            const ulong addr = 0x4754514C6FCC;
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "Chromecast Remote",
                BluetoothAddress = addr,
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            bt.IsConnected = true;
            bt.IsReady = true;
            bt.ConnectedDeviceAddress = addr;
            bt.ReadyAddresses.Add(addr);
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            vm.HandleDeviceRemoval(new IntPtr(0x1234));
            Assert.Equal("General", vm.ActivePageName);
            Assert.Single(vm.MappingVm.Devices);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_Connection_SynchronizesVoiceButtonModeToBluetoothManager()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-vbm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
                VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var bt = new TestBluetoothManager
            {
                VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            bt.RaiseConnectionStatusChanged(true, "Chromecast Remote");

            Assert.Equal(G9N9NVoiceButtonMode.HoldToTalk, bt.VoiceButtonMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_VoiceButtonFromActiveRemote_TriggersVoiceSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-voice-active-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.SelectedDeviceId = g9n9n.Id;
            config.Current.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x4754514C6FCC
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            // Press voice button from active remote (ETW / direct stream)
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.Etw);

            Assert.Equal(1, bt.StartVoiceSessionCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainViewModel_MappingPress_IsolatedToSelectedDevice(bool hasObsoleteDisabledSetting)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-map-iso-{Guid.NewGuid():N}.json");
        try
        {
            if (hasObsoleteDisabledSetting)
                File.WriteAllText(path, """{"CustomMappingEnabled":false}""");

            var config = new ConfigService(path);
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            var xiaomi = new RemoteDevice
            {
                Id = "DEV_XIAOMI",
                Name = "Xiaomi Remote",
                BluetoothAddress = 0xA4C138123456,
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = g9n9n.Id;

            // Connect to G9N9N
            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x4754514C6FCC
            };

            var mappedActions = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => mappedActions.Add(action.Action))
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            vm.Navigate("Mapping");
            vm.MappingVm.SelectedDevice = xiaomi; // Viewing Xiaomi in UI

            RemoteButton? pressedButton = null;
            vm.MappingVm.HardwareButtonPressed += btn => pressedButton = btn;

            // Event from G9N9N (active Bluetooth address) arrives
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Home, true, MainViewModel.InputSource.Etw);
            Assert.Equal([ButtonAction.TaskView], mappedActions);

            // Since Xiaomi is selected in Mapping UI but event was from G9N9N, MappingVm should NOT receive press
            Assert.Null(pressedButton);

            // Now switch Mapping UI to view G9N9N
            vm.MappingVm.SelectedDevice = g9n9n;
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Back, true, MainViewModel.InputSource.Etw);

            // Now it matches, so MappingVm should receive press
            Assert.Equal(RemoteButton.Back, pressedButton);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteModelType.XiaomiRC003)]
    [InlineData(RemoteModelType.T1Remote)]
    public void MainViewModel_Onboarding_OnlyAcceptsButtonsFromSelectedRemote(RemoteModelType model)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-onb-iso-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            var xiaomi = new RemoteDevice
            {
                Id = "DEV_XIAOMI",
                Name = "Xiaomi Remote",
                BluetoothAddress = 0xA4C138123456,
                ModelType = model
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.Devices.Add(xiaomi);

            // System currently connected to G9N9N
            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x4754514C6FCC
            };
            bt.ReadyAddresses.Add(g9n9n.BluetoothAddress);
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            // Start onboarding for Xiaomi
            using var onboardingVm = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly);
            onboardingVm.SelectedDevice = xiaomi;
            onboardingVm.IsDeviceConnected = true;
            onboardingVm.CurrentStep = 2; // Step 2 is ButtonTest in DeviceOnly mode
            vm.ActiveOnboardingVm = onboardingVm;

            // Source-less keyboard input and a different remote cannot verify the selected device.
            vm.HandleRawButtonEvent(IntPtr.Zero, RemoteButton.Back, true);
            vm.HandleRawButtonEvent(new IntPtr(123), RemoteButton.Back, true);
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Back, true, MainViewModel.InputSource.Etw);

            // Xiaomi onboarding must NOT receive G9N9N's button press
            Assert.False(onboardingVm.HasButtonTested);
            Assert.NotEqual("已按下: 返回键", onboardingVm.LastPressedButtonName);

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Back, true, MainViewModel.InputSource.HidReader);
            Assert.True(onboardingVm.HasButtonTested);
            Assert.Equal("已按下: 返回键", onboardingVm.LastPressedButtonName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DeviceSwitching_UpdatesActiveRemoteAndSyncsMapping()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-switch-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "DEV_XIAOMI",
                Name = "Xiaomi Remote",
                BluetoothAddress = 0xA4C138123456,
            };
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.Devices.Add(g9n9n);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = xiaomi.BluetoothAddress,
                ConnectedDeviceName = xiaomi.Name
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            // Initially Xiaomi is selected
            Assert.Equal(xiaomi.Id, config.Current.SelectedDeviceId);
            Assert.Equal(xiaomi.Id, vm.MappingVm.SelectedDevice?.Id);

            // Now switch to G9N9N
            bt.ConnectedDeviceAddress = g9n9n.BluetoothAddress;
            bt.ConnectedDeviceName = g9n9n.Name;
            bt.RaiseConnectionStatusChanged(true, g9n9n.Name);

            // SelectedDeviceId should automatically update to G9N9N
            Assert.Equal(g9n9n.Id, config.Current.SelectedDeviceId);
            Assert.Equal(g9n9n.Id, vm.MappingVm.SelectedDevice?.Id);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
    [Fact]
    public void SameModelButtonsMapIndependentlyAndLosingVoiceKeyCannotStopTheOwner()
    {
        string path = Path.Combine(Path.GetTempPath(), $"multi-remote-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var actions = new List<string?>();
            foreach (ulong id in new ulong[] { 1, 2, 3 })
            {
                var device = new RemoteDevice
                {
                    Id = id.ToString(), BluetoothAddress = id, Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N,
                    VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk,
                    Mappings = [new ButtonMapping { Button = RemoteButton.Ok, SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = $"remote-{id}" } }]
                };
                config.Current.Devices.Add(device);
                bluetooth.ReadyAddresses.Add(id);
            }
            config.Current.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;
            using var vm = new MainViewModel(config, bluetooth, action => actions.Add(action.Text));

            vm.HandleDeviceButton(1, RemoteButton.Voice, true);
            vm.HandleDeviceButton(2, RemoteButton.Voice, true);
            vm.HandleDeviceButton(2, RemoteButton.Voice, false);
            Assert.Equal(1UL, bluetooth.VoiceDeviceAddress);
            foreach (ulong address in bluetooth.ReadyAddresses)
                vm.HandleDeviceButton(address, RemoteButton.Ok, true);
            foreach (ulong address in bluetooth.ReadyAddresses)
                vm.HandleDeviceButton(address, RemoteButton.Ok, false);
            Assert.Equal(new[] { "remote-1", "remote-2", "remote-3" }, actions);

            vm.HandleDeviceButton(1, RemoteButton.Voice, false);
            vm.HandleDeviceButton(3, RemoteButton.Voice, true);
            Assert.Equal(3UL, bluetooth.VoiceDeviceAddress);
            Assert.Equal(2, bluetooth.StartVoiceSessionCount);
            Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void XiaomiRC003_DirectionalKeyWithIdentityMapping_SkipsDuplicateInjection()
    {
        string path = Path.Combine(Path.GetTempPath(), $"xiaomi-identity-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var executedShortcuts = new List<string?>();

            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0x112233445566,
                Name = "Xiaomi Bluetooth Remote 2 Pro",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowLeft }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Right,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey }
                    }
                ]
            };
            config.Current.Devices.Add(xiaomi);
            bluetooth.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth, action => executedShortcuts.Add(action.Action.ToString()));

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Left, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Left, false);

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Right, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Right, false);

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, false);

            // Identity shortcuts must NOT be synthesized, preventing double movement in Task View
            Assert.Empty(executedShortcuts);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void XiaomiRC003_NativeKeyboardNavigationKeys_SkipOverlappingSyntheticActions()
    {
        string path = Path.Combine(Path.GetTempPath(), $"xiaomi-custom-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var executedActions = new List<ButtonAction>();

            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0x112233445566,
                Name = "Xiaomi Bluetooth Remote 2 Pro",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = "Ctrl+Left" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.CommandReturn }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TaskView }
                    }
                ]
            };
            config.Current.Devices.Add(xiaomi);
            bluetooth.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth, action => executedActions.Add(action.Action));

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Left, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Left, false);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, false);

            // Native keyboard keys (Left, Ok) must NOT emit overlapping synthetic actions
            Assert.Empty(executedActions);

            // Other Xiaomi buttons still execute mapped actions
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);
            Assert.Equal(new[] { ButtonAction.TaskView }, executedActions);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DirectDirections_ReleaseAcrossSourcesAndKeepOtherRemoteOwners()
    {
        string path = Path.Combine(Path.GetTempPath(), $"direction-owners-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager { IsConnected = true };
            foreach (ulong address in new ulong[] { 0x112233445566, 0x112233445577 })
            {
                bluetooth.ReadyAddresses.Add(address);
                config.Current.Devices.Add(new RemoteDevice
                {
                    Id = address.ToString("X12"), BluetoothAddress = address,
                    Name = "Chromecast Remote", ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings = [new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    }]
                });
            }

            const ulong first = 0x112233445566;
            const ulong second = 0x112233445577;
            var edges = new List<bool>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (_, up, _) => { edges.Add(up); return true; },
                DirectPassthroughRepeatTimingForTest = () => null,
                CaptureForegroundApplicationForTest = () => new ForegroundApplication(99999, @"C:\Apps\player.exe", null, (nint)1)
            };

            vm.HandleDeviceButton(first, RemoteButton.Left, true, MainViewModel.InputSource.Etw);
            vm.HandleDeviceButton(first, RemoteButton.Left, false, MainViewModel.InputSource.Etw);
            vm.HandleDeviceButton(first, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(second, RemoteButton.Left, true);
            vm.HandleDeviceButton(first, RemoteButton.Left, false, MainViewModel.InputSource.HidReader);
            Assert.Equal([false, true, false], edges);

            bluetooth.ReadyAddresses.Remove(first);
            bluetooth.RaiseConnectionStatusChanged(false, "", first);
            Assert.Equal([false, true, false], edges);

            vm.HandleDeviceButton(second, RemoteButton.Left, false);
            Assert.Equal([false, true, false, true], edges);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class ControlledClock
    {
        private readonly List<(long Deadline, long Id, Action Callback)> _timers = [];
        private long _nextId;
        public long Now { get; private set; }

        public Action Schedule(int delayMs, Action callback)
        {
            long id = ++_nextId;
            _timers.Add((Now + delayMs, id, callback));
            return () => _timers.RemoveAll(item => item.Id == id);
        }

        public void AdvanceTo(long targetMs)
        {
            while (true)
            {
                int nextIdx = -1;
                long earliest = long.MaxValue;
                for (int i = 0; i < _timers.Count; i++)
                {
                    if (_timers[i].Deadline <= targetMs && _timers[i].Deadline < earliest)
                    {
                        earliest = _timers[i].Deadline;
                        nextIdx = i;
                    }
                }
                if (nextIdx < 0) break;

                var item = _timers[nextIdx];
                _timers.RemoveAt(nextIdx);
                Now = item.Deadline;
                item.Callback();
            }
            Now = targetMs;
        }
    }

    [Theory]
    [InlineData(RemoteButton.Ok, NativeInputSender.VK_SPACE)]
    [InlineData(RemoteButton.Right, NativeInputSender.VK_RIGHT)]
    public void DirectPassthrough_EmitsAutorepeatKeyDownsWithoutIntermediateKeyUpsAndSingleKeyUpOnRelease(
        RemoteButton button,
        ushort expectedVk)
    {
        string path = Path.Combine(Path.GetTempPath(), $"direct-repeat-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager();
            const ulong address = 0x112233445566;
            bluetooth.ReadyAddresses.Add(address);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = address,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = [new ButtonMapping
                {
                    Button = button,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                }]
            });

            var clock = new ControlledClock();
            var events = new List<(ushort Vk, bool IsKeyUp, bool IsAutorepeat)>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (vk, up, repeat) => { events.Add((vk, up, repeat)); return true; },
                ScheduleDirectPassthroughTimerForTest = clock.Schedule,
                DirectPassthroughRepeatTimingForTest = () => new DirectPassthroughRepeatTiming(500, 100),
                CaptureForegroundApplicationForTest = () => new ForegroundApplication(99999, @"C:\Apps\browser.exe", null, (nint)1)
            };

            vm.HandleDeviceButton(address, button, true);
            Assert.Single(events);
            Assert.Equal((expectedVk, false, false), events[0]);

            clock.AdvanceTo(499);
            Assert.Single(events);

            clock.AdvanceTo(750);
            Assert.Equal(4, events.Count);
            Assert.All(events, e => Assert.Equal(expectedVk, e.Vk));
            Assert.All(events, e => Assert.False(e.IsKeyUp));
            Assert.All(events.Skip(1), e => Assert.True(e.IsAutorepeat));

            vm.HandleDeviceButton(address, button, false);
            Assert.Equal(5, events.Count);
            Assert.Equal((expectedVk, true, false), events[^1]);

            clock.AdvanceTo(1200);
            Assert.Equal(5, events.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteButton.Right, NativeInputSender.VK_RIGHT)]
    [InlineData(RemoteButton.Ok, NativeInputSender.VK_SPACE)]
    public void DirectPassthrough_SuppressesAutorepeatWhileRemoteBuddyIsFrontmost(
        RemoteButton button,
        ushort expectedVk)
    {
        string path = Path.Combine(Path.GetTempPath(), $"direct-self-front-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager();
            const ulong address = 0x112233445566;
            bluetooth.ReadyAddresses.Add(address);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = address,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = [new ButtonMapping
                {
                    Button = button,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                }]
            });

            var clock = new ControlledClock();
            var events = new List<(ushort Vk, bool IsKeyUp, bool IsAutorepeat)>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (vk, up, repeat) => { events.Add((vk, up, repeat)); return true; },
                ScheduleDirectPassthroughTimerForTest = clock.Schedule,
                DirectPassthroughRepeatTimingForTest = () => new DirectPassthroughRepeatTiming(500, 100),
                CaptureForegroundApplicationForTest = () => new ForegroundApplication((uint)Environment.ProcessId, @"C:\Apps\RemoteBuddy.App.exe", null, (nint)1)
            };

            vm.HandleDeviceButton(address, button, true);
            clock.AdvanceTo(1200);
            Assert.Single(events);
            Assert.Equal((expectedVk, false, false), events[0]);

            vm.HandleDeviceButton(address, button, false);
            Assert.Equal(2, events.Count);
            Assert.Equal((expectedVk, true, false), events[1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DirectPassthrough_ReleasesHeldKeyWhenLeavingAppOverrideDuringRepeat()
    {
        string path = Path.Combine(Path.GetTempPath(), $"direct-app-leave-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager();
            const ulong address = 0x112233445566;
            bluetooth.ReadyAddresses.Add(address);
            var browserProfile = new ApplicationButtonProfile
            {
                ExecutablePath = @"C:\Apps\browser.exe",
                Overrides = [new ButtonMapping
                {
                    Button = RemoteButton.Ok,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                }]
            };
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = address,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = [new ButtonMapping
                {
                    Button = RemoteButton.Ok,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey }
                }],
                ApplicationButtonProfiles = [browserProfile]
            });

            var clock = new ControlledClock();
            var foreground = new ForegroundApplication(1001, @"C:\Apps\browser.exe", null, (nint)10);
            var events = new List<(ushort Vk, bool IsKeyUp, bool IsAutorepeat)>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (vk, up, repeat) => { events.Add((vk, up, repeat)); return true; },
                ScheduleDirectPassthroughTimerForTest = clock.Schedule,
                DirectPassthroughRepeatTimingForTest = () => new DirectPassthroughRepeatTiming(500, 100),
                CaptureForegroundApplicationForTest = () => foreground
            };

            vm.HandleDeviceButton(address, RemoteButton.Ok, true);
            clock.AdvanceTo(550);
            Assert.Equal(2, events.Count);
            Assert.Equal((NativeInputSender.VK_SPACE, false, true), events[1]);

            foreground = new ForegroundApplication(2002, @"C:\Apps\notepad.exe", null, (nint)20);
            clock.AdvanceTo(800);
            Assert.Equal(3, events.Count);
            Assert.Equal((NativeInputSender.VK_SPACE, true, false), events[2]);

            vm.HandleDeviceButton(address, RemoteButton.Ok, false);
            Assert.Equal(3, events.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("watchdog")]
    [InlineData("dispose")]
    public void DirectPassthrough_ReleasesHeldKeyAndStopsRepeatOnInterrupt(string reason)
    {
        string path = Path.Combine(Path.GetTempPath(), $"direct-interrupt-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager();
            const ulong address = 0x112233445566;
            bluetooth.ReadyAddresses.Add(address);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = address,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = [new ButtonMapping
                {
                    Button = RemoteButton.Ok,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                }]
            });

            var clock = new ControlledClock();
            var events = new List<(ushort Vk, bool IsKeyUp, bool IsAutorepeat)>();
            var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (vk, up, repeat) => { events.Add((vk, up, repeat)); return true; },
                ScheduleDirectPassthroughTimerForTest = clock.Schedule,
                DirectPassthroughRepeatTimingForTest = () => new DirectPassthroughRepeatTiming(500, 100),
                CaptureForegroundApplicationForTest = () => new ForegroundApplication(99999, @"C:\Apps\browser.exe", null, (nint)1)
            };

            try
            {
                vm.HandleDeviceButton(address, RemoteButton.Ok, true);
                Assert.Single(events);

                if (reason == "disconnect")
                {
                    bluetooth.ReadyAddresses.Remove(address);
                    bluetooth.RaiseConnectionStatusChanged(false, "Chromecast Remote", address);
                }
                else if (reason == "watchdog")
                {
                    clock.AdvanceTo(60_000);
                }
                else
                {
                    vm.Dispose();
                }

                Assert.True(events[^1].IsKeyUp);
                Assert.Equal(NativeInputSender.VK_SPACE, events[^1].Vk);
                int countAtRelease = events.Count;
                clock.AdvanceTo(clock.Now + 1000);
                Assert.Equal(countAtRelease, events.Count);

                if (reason == "watchdog")
                {
                    // After watchdog timeout, a fresh press should still work without getting stuck in wasDown.
                    vm.HandleDeviceButton(address, RemoteButton.Ok, true);
                    Assert.Equal(countAtRelease + 1, events.Count);
                    Assert.Equal((NativeInputSender.VK_SPACE, false, false), events[^1]);
                }
            }
            finally
            {
                vm.Dispose();
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DirectPassthrough_TwoRemotesHoldingSameKeyKeepSingleRepeatStreamAndHandOverOnFirstRelease()
    {
        string path = Path.Combine(Path.GetTempPath(), $"direct-two-remotes-repeat-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager();
            const ulong first = 0x112233445566;
            const ulong second = 0x112233445577;
            foreach (ulong address in new[] { first, second })
            {
                bluetooth.ReadyAddresses.Add(address);
                config.Current.Devices.Add(new RemoteDevice
                {
                    Id = address.ToString("X12"),
                    BluetoothAddress = address,
                    Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings = [new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    }]
                });
            }

            var clock = new ControlledClock();
            var events = new List<(ushort Vk, bool IsKeyUp, bool IsAutorepeat)>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (vk, up, repeat) => { events.Add((vk, up, repeat)); return true; },
                ScheduleDirectPassthroughTimerForTest = clock.Schedule,
                DirectPassthroughRepeatTimingForTest = () => new DirectPassthroughRepeatTiming(500, 100),
                CaptureForegroundApplicationForTest = () => new ForegroundApplication(99999, @"C:\Apps\browser.exe", null, (nint)1)
            };

            vm.HandleDeviceButton(first, RemoteButton.Ok, true);
            vm.HandleDeviceButton(second, RemoteButton.Ok, true);
            clock.AdvanceTo(650);
            Assert.Equal(3, events.Count); // initial down + repeats at 500 and 600 only once

            // Releasing first remote must NOT send KeyUp and must hand over repeat to second remote.
            vm.HandleDeviceButton(first, RemoteButton.Ok, false);
            Assert.Equal(3, events.Count);

            clock.AdvanceTo(850);
            Assert.Equal(5, events.Count); // repeats continue at 750 and 850
            Assert.All(events.Skip(1), e => Assert.Equal((NativeInputSender.VK_SPACE, false, true), e));

            vm.HandleDeviceButton(second, RemoteButton.Ok, false);
            Assert.Equal(6, events.Count);
            Assert.Equal((NativeInputSender.VK_SPACE, true, false), events[^1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DirectPassthrough_WatchdogTimeoutStopsRepeatAndIgnoresLatePhysicalUp()
    {
        string path = Path.Combine(Path.GetTempPath(), $"direct-watchdog-late-up-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bluetooth = new TestBluetoothManager();
            const ulong address = 0x112233445566;
            bluetooth.ReadyAddresses.Add(address);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = address,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = [new ButtonMapping
                {
                    Button = RemoteButton.Ok,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                }]
            });

            var clock = new ControlledClock();
            var events = new List<(ushort Vk, bool IsKeyUp, bool IsAutorepeat)>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendDirectPassthroughKeyForTest = (vk, up, repeat) => { events.Add((vk, up, repeat)); return true; },
                ScheduleDirectPassthroughTimerForTest = clock.Schedule,
                DirectPassthroughRepeatTimingForTest = () => new DirectPassthroughRepeatTiming(500, 100),
                CaptureForegroundApplicationForTest = () => new ForegroundApplication(99999, @"C:\Apps\browser.exe", null, (nint)1)
            };

            vm.HandleDeviceButton(address, RemoteButton.Ok, true);
            Assert.Single(events);
            Assert.Equal((NativeInputSender.VK_SPACE, false, false), events[0]);

            clock.AdvanceTo(500);
            clock.AdvanceTo(600);
            Assert.Equal(3, events.Count);
            Assert.Equal((NativeInputSender.VK_SPACE, false, true), events[1]);
            Assert.Equal((NativeInputSender.VK_SPACE, false, true), events[2]);

            clock.AdvanceTo(60_000);
            Assert.Equal((NativeInputSender.VK_SPACE, true, false), events[^1]);
            Assert.Equal(1, events.Count(e => e.IsKeyUp));
            Assert.All(events.SkipLast(1), e => Assert.False(e.IsKeyUp));

            int countAtTimeout = events.Count;
            clock.AdvanceTo(61_000);
            Assert.Equal(countAtTimeout, events.Count);

            // Late physical release after watchdog timeout must not emit a duplicate KeyUp.
            vm.HandleDeviceButton(address, RemoteButton.Ok, false);
            Assert.Equal(countAtTimeout, events.Count);

            // A subsequent fresh press and release still works normally.
            vm.HandleDeviceButton(address, RemoteButton.Ok, true);
            Assert.Equal(countAtTimeout + 1, events.Count);
            Assert.Equal((NativeInputSender.VK_SPACE, false, false), events[^1]);

            vm.HandleDeviceButton(address, RemoteButton.Ok, false);
            Assert.Equal(countAtTimeout + 2, events.Count);
            Assert.Equal((NativeInputSender.VK_SPACE, true, false), events[^1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteModelType.XiaomiRC003, ButtonAction.ContextMenu)]
    [InlineData(RemoteModelType.XiaomiRC003, ButtonAction.TaskView)]
    [InlineData(RemoteModelType.T1Remote, ButtonAction.TaskView)]
    public void NativeMenuDoesNotAlsoExecuteAnAppMapping(RemoteModelType model, ButtonAction action)
    {
        string path = Path.Combine(Path.GetTempPath(), $"native-menu-{Guid.NewGuid():N}.json");
        var config = new ConfigService(path);
        const ulong address = 0x112233445566;
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "remote",
            BluetoothAddress = address,
            ModelType = model,
            Mappings = [new ButtonMapping
            {
                Button = RemoteButton.Menu,
                SingleClick = new ConfiguredButtonAction { Action = action }
            }]
        });
        using var bluetooth = new TestBluetoothManager();
        bluetooth.ReadyAddresses.Add(address);
        var executed = new List<ConfiguredButtonAction>();
        using var vm = new MainViewModel(config, bluetooth, executed.Add);

        vm.HandleDeviceButton(address, RemoteButton.Menu, true, MainViewModel.InputSource.Etw);
        vm.HandleDeviceButton(address, RemoteButton.Menu, true, MainViewModel.InputSource.RawInput);
        vm.HandleDeviceButton(address, RemoteButton.Menu, false, MainViewModel.InputSource.RawInput);
        vm.HandleDeviceButton(address, RemoteButton.Menu, false, MainViewModel.InputSource.Etw);

        Assert.Empty(executed);
    }

    [Fact]
    public void GoogleG9N9N_DirectionalKey_ExecutesShortcutNormally()
    {
        string path = Path.Combine(Path.GetTempPath(), $"g9n9n-dpad-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var executedActions = new List<ButtonAction>();

            var g9n9n = new RemoteDevice
            {
                Id = "g9n9n",
                BluetoothAddress = 0x4754514C6FCC,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowLeft }
                    }
                ]
            };
            config.Current.Devices.Add(g9n9n);
            bluetooth.ReadyAddresses.Add(g9n9n.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth, action => executedActions.Add(action.Action));

            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Left, true);
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Left, false);

            // G9N9N does not deliver native Windows keyboard arrow keys, so synthetic injection is required
            Assert.Equal(new[] { ButtonAction.ArrowLeft }, executedActions);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CrossDevice_StaleVoiceSessionEnded_DoesNotCancelActiveRemoteSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cross-voice-end-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong remoteA = 0x111111111111;
            const ulong remoteB = 0x222222222222;
            bt.ReadyAddresses.Add(remoteA);
            bt.ReadyAddresses.Add(remoteB);
            config.Current.Devices.Add(new RemoteDevice { Id = "A", BluetoothAddress = remoteA, Name = "Remote A" });
            config.Current.Devices.Add(new RemoteDevice { Id = "B", BluetoothAddress = remoteB, Name = "Remote B" });

            using var vm = new MainViewModel(config, bt)
            {
                SendVoiceShortcutDownForTest = _ => true,
                SendVoiceShortcutUpForTest = _ => true
            };

            bt.RaiseVoiceSessionStarted(remoteB);
            Assert.True(vm.IsVoiceActive);

            // Spurious or delayed end notification for Remote A must NOT cancel Remote B
            bt.RaiseVoiceSessionEnded(remoteA);
            Assert.True(vm.IsVoiceActive);

            // Matching end for Remote B terminates it cleanly
            bt.RaiseVoiceSessionEnded(remoteB);
            Assert.False(vm.IsVoiceActive);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SingleRemoteDisconnect_WhileAnotherRemainsConnected_PreservesOtherRemoteVoiceSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"single-disc-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x222222222222,
                ConnectedDeviceName = "Remote B"
            };
            const ulong remoteA = 0x111111111111;
            const ulong remoteB = 0x222222222222;
            bt.ReadyAddresses.Add(remoteA);
            bt.ReadyAddresses.Add(remoteB);
            config.Current.Devices.Add(new RemoteDevice { Id = "A", BluetoothAddress = remoteA, Name = "Remote A" });
            config.Current.Devices.Add(new RemoteDevice { Id = "B", BluetoothAddress = remoteB, Name = "Remote B" });

            using var vm = new MainViewModel(config, bt)
            {
                SendVoiceShortcutDownForTest = _ => true,
                SendVoiceShortcutUpForTest = _ => true
            };
            bt.RaiseVoiceSessionStarted(remoteB);
            Assert.True(vm.IsVoiceActive);

            bt.ReadyAddresses.Remove(remoteA);
            bt.RaiseConnectionStatusChanged(false, "Remote A", remoteA);

            Assert.True(vm.IsConnected);
            Assert.True(vm.IsVoiceActive);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void OrdinaryButtonCapture_TracksMissingCodesAndDecodedInputPerConnection()
    {
        string path = Path.Combine(Path.GetTempPath(), $"button-capture-{Guid.NewGuid():N}.json");
        var config = new ConfigService(path);
        var first = new RemoteDevice { Id = "A", BluetoothAddress = 0x111111111111 };
        var second = new RemoteDevice { Id = "B", BluetoothAddress = 0x222222222222 };
        config.Current.Devices.AddRange([first, second]);
        using var bluetooth = new TestBluetoothManager { IsConnected = true };
        bluetooth.ReadyAddresses.UnionWith([first.BluetoothAddress, second.BluetoothAddress]);
        using var vm = new MainViewModel(config, bluetooth, _ => { });

        vm.OnChromecastTruncatedPacketDetected(first.BluetoothAddress);
        Assert.Equal(OrdinaryButtonCaptureStatus.MissingKeyCode, first.OrdinaryButtonCapture);
        Assert.Contains("ETW 检测到按键活动", first.OrdinaryButtonCaptureSummary);
        Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, second.OrdinaryButtonCapture);

        vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Left, false, MainViewModel.InputSource.Etw);
        Assert.Equal(OrdinaryButtonCaptureStatus.MissingKeyCode, first.OrdinaryButtonCapture);
        vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
        vm.OnChromecastTruncatedPacketDetected(first.BluetoothAddress);
        Assert.Equal(OrdinaryButtonCaptureStatus.Decoded, first.OrdinaryButtonCapture);
        Assert.Contains("标准输入", first.OrdinaryButtonCaptureSummary);
        Assert.Contains("ETW 报告不完整", first.OrdinaryButtonCaptureSummary);
        Assert.True(first.OrdinaryEtwReportTruncated);

        vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Left, true, MainViewModel.InputSource.Etw);
        vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Ok, true, MainViewModel.InputSource.RawInput);
        Assert.Contains("标准输入和 ETW", first.OrdinaryButtonCaptureSummary);
        Assert.Equal(OrdinaryButtonCaptureSource.RawInput | OrdinaryButtonCaptureSource.DirectHid |
            OrdinaryButtonCaptureSource.Etw, first.OrdinaryButtonCaptureSources);
        Assert.False(first.OrdinaryEtwReportTruncated);

        vm.OnChromecastTruncatedPacketDetected(second.BluetoothAddress);
        bluetooth.ReadyAddresses.Remove(first.BluetoothAddress);
        bluetooth.RaiseConnectionStatusChanged(false, first.Name, first.BluetoothAddress);
        vm.OnChromecastTruncatedPacketDetected(first.BluetoothAddress);
        Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, first.OrdinaryButtonCapture);
        Assert.Equal(OrdinaryButtonCaptureSource.None, first.OrdinaryButtonCaptureSources);
        Assert.Equal(OrdinaryButtonCaptureStatus.MissingKeyCode, second.OrdinaryButtonCapture);
    }

    [Fact]
    public async Task ChromecastTruncatedPacket_OutsideOnboarding_RaisesActionableWarningBanner_AndDecodedClearsIt()
    {
        string path = Path.Combine(Path.GetTempPath(), $"truncated-banner-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice { Id = "A", BluetoothAddress = 0x111111111111, Name = "G9N9N" };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = dev.BluetoothAddress };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            bool configured = false;
            bool justConfigured = false;
            bool isAdmin = false;
            int adapterRestartCalls = 0;
            bool adminRestarted = false;

            using var vm = new MainViewModel(config, bluetooth, _ => { })
            {
                IsAdministratorForTest = () => isAdmin,
                IsBthPortConfiguredForTest = () => configured,
                BthPortRevisionForTest = () => 0,
                IsBthPortJustConfiguredForTest = () => justConfigured,
                RestartAsAdministratorForTest = () =>
                {
                    adminRestarted = true;
                    return false;
                },
                RestartBluetoothAdapterForTest = () =>
                {
                    adapterRestartCalls++;
                    return Task.FromResult((true, "蓝牙适配器已重启！"));
                }
            };

            // Non-admin + unconfigured prompts to restart as administrator.
            vm.OnChromecastTruncatedPacketDetected(dev.BluetoothAddress);
            Assert.True(vm.HasWarningBanner);
            Assert.Equal("以管理员身份重启", vm.WarningBannerActionText);
            vm.ExecuteWarningBannerAction();
            Assert.True(adminRestarted);

            // Configured / just-configured prompts to restart Bluetooth adapter and invokes adapter restart.
            justConfigured = true;
            configured = true;
            vm.OnChromecastTruncatedPacketDetected(dev.BluetoothAddress);
            Assert.True(vm.HasWarningBanner);
            Assert.Equal("重启蓝牙适配器", vm.WarningBannerActionText);
            vm.ExecuteWarningBannerAction();
            await Task.Delay(50);
            Assert.Equal(1, adapterRestartCalls);
            Assert.Equal("蓝牙适配器已重启！", vm.WarningBannerMessage);
            Assert.Equal(string.Empty, vm.WarningBannerActionText);

            // Re-triggering then decoding a real button clears the banner.
            vm.OnChromecastTruncatedPacketDetected(dev.BluetoothAddress);
            Assert.True(vm.HasWarningBanner);
            vm.HandleDeviceButton(dev.BluetoothAddress, RemoteButton.Ok, true, MainViewModel.InputSource.Etw);
            Assert.False(vm.HasWarningBanner);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void VoiceButtonPressed_WithDeviceAddress_ReachesOnboardingWithoutActiveVoiceStream()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-btn-onb-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, VoiceDeviceAddress = 0 };
            const ulong remoteB = 0x222222222222;
            var devB = new RemoteDevice { Id = "B", BluetoothAddress = remoteB, Name = "Remote B" };
            config.Current.Devices.Add(devB);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = devB,
                CurrentStep = 2
            };
            vm.ActiveOnboardingVm = onboarding;

            bt.RaiseVoiceButtonPressed(remoteB);

            Assert.False(onboarding.HasButtonTested);
            Assert.Contains("已识别语音键", onboarding.LastPressedButtonName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void OnboardingConnectionChanged_IgnoresUnrelatedRemoteStatus()
    {
        string path = Path.Combine(Path.GetTempPath(), $"onb-filter-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            var devB = new RemoteDevice { Id = "B", BluetoothAddress = 0x222222222222, Name = "Remote B" };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = devB
            };

            bt.RaiseConnectionStatusChanged(false, "Remote A", 0x111111111111);
            Assert.DoesNotContain("Remote A", onboarding.DeviceConnectionStatus);

            bt.ReadyAddresses.Add(devB.BluetoothAddress);
            bt.RaiseConnectionStatusChanged(true, "Remote B", devB.BluetoothAddress);
            Assert.True(onboarding.IsDeviceConnected);
            Assert.Contains("Remote B", onboarding.DeviceConnectionStatus);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MultiRemoteBluetoothManager_DisposeIsIdempotentAndRemoveDeviceSafe()
    {
        var manager = new RemoteBuddy.Platform.Windows.Bluetooth.MultiRemoteBluetoothManager();
        manager.RemoveDevice(0x112233445566);
        manager.Dispose();
        manager.Dispose();
        // SetDeviceVoiceSettings after Dispose must not re-populate state or throw
        manager.SetDeviceVoiceSettings(new RemoteDevice { Id = "X", BluetoothAddress = 0x112233445566 });
        Assert.Empty(manager.ConnectedDeviceAddresses);
    }

    [Fact]
    public async Task EtwStartupKeepsTheSameWorkerWhileTheRemoteListChanges()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-etw-start-{Guid.NewGuid():N}.json"));
        using var bluetooth = new TestBluetoothManager();
        int starts = 0;
        var workerReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sourcesApplied = new TaskCompletionSource<EtwButtonSource[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = new MainViewModel(config, bluetooth)
        {
            StartEtwCaptureForTest = sources =>
            {
                Assert.Empty(sources);
                starts++;
                return workerReady.Task;
            },
            UpdateEtwSourcesForTest = sources =>
            {
                sourcesApplied.TrySetResult(sources);
                return Task.FromResult(true);
            }
        };
        vm.RefreshInputSources();

        const ulong first = 0x112233445566;
        const ulong second = 0x223344556677;
        config.Current.Devices.Add(new RemoteDevice { BluetoothAddress = first, ModelType = RemoteModelType.GoogleG9N9N });
        vm.RefreshInputSources();
        config.Current.Devices.Add(new RemoteDevice { BluetoothAddress = second, ModelType = RemoteModelType.T1Remote });
        vm.RefreshInputSources();

        Assert.Equal(1, starts);
        Assert.False(sourcesApplied.Task.IsCompleted);
        workerReady.SetResult(true);

        var latest = await sourcesApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { first, second }, latest.Select(source => source.Address));
        Assert.Equal(1, starts);
    }

    [Fact]
    public void EtwSourceUpdateFailureCanBeRetriedFromPermissionsAfterDismissingWarning()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-etw-retry-{Guid.NewGuid():N}.json"));
        using var bluetooth = new TestBluetoothManager();
        int starts = 0;
        int updates = 0;
        using var vm = new MainViewModel(config, bluetooth)
        {
            StartEtwCaptureForTest = _ =>
            {
                starts++;
                return Task.FromResult(true);
            },
            UpdateEtwSourcesForTest = _ => Task.FromResult(++updates > 1)
        };

        vm.RefreshInputSources();
        Assert.Equal(EtwCaptureStatus.Failed, vm.EnvironmentVm.EtwStatus);
        Assert.True(vm.HasWarningBanner);
        vm.DismissWarningBanner();

        config.Current.Devices.Add(new RemoteDevice { BluetoothAddress = 0x112233445566 });
        vm.RefreshInputSources();
        Assert.Equal(1, starts);
        Assert.Equal(1, updates);

        vm.EnvironmentVm.RefreshStatusFromPageCommand.Execute(null);
        Assert.Equal(2, starts);
        Assert.Equal(2, updates);
    }

    [Fact]
    public void TryRunChromecastWorker_ParsesBothParentPidAndLegacyFormats()
    {
        var sources = new[]
        {
            new RemoteBuddy.Platform.Windows.Input.EtwButtonSource(
                0x112233445566,
                Guid.NewGuid(),
                RemoteBuddy.Platform.Windows.Input.EtwProtocolKind.GoogleG9N9N,
                HidHandleStart: 0x0020,
                HidHandleEnd: 0x004F,
                ExcludedAttributes: [0x0052, 0x0055])
        };
        string encoded = Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sources));

        string? capturedPipe = null;
        int capturedPid = -1;
        RemoteBuddy.Platform.Windows.Input.EtwButtonSource[]? capturedSources = null;

        string pipeA = "RemoteBuddy_ChromecastEtw_" + Guid.NewGuid().ToString("N");
        string pipeB = "RemoteBuddy_ChromecastEtw_" + Guid.NewGuid().ToString("N");

        bool handled4Arg = RemoteBuddy.App.App.TryRunChromecastWorker(
            ["--chromecast-worker", pipeA, "12345", encoded],
            (pipe, pid, s) => { capturedPipe = pipe; capturedPid = pid; capturedSources = s; });
        Assert.True(handled4Arg);
        Assert.Equal(pipeA, capturedPipe);
        Assert.Equal(12345, capturedPid);
        Assert.NotNull(capturedSources);
        Assert.Single(capturedSources);
        Assert.Equal((ushort)0x0020, capturedSources[0].HidHandleStart);
        Assert.Equal((ushort)0x004F, capturedSources[0].HidHandleEnd);
        Assert.Equal(new ushort[] { 0x0052, 0x0055 }, capturedSources[0].ExcludedAttributes);

        bool handled3Arg = RemoteBuddy.App.App.TryRunChromecastWorker(
            ["--chromecast-worker", pipeB, encoded],
            (pipe, pid, s) => { capturedPipe = pipe; capturedPid = pid; capturedSources = s; });
        Assert.True(handled3Arg);
        Assert.Equal(pipeB, capturedPipe);
        Assert.Equal(0, capturedPid);
        Assert.Single(capturedSources!);

        string empty = Convert.ToBase64String("[]"u8);
        Assert.True(RemoteBuddy.App.App.TryRunChromecastWorker(
            ["--chromecast-worker", pipeA, "12345", empty],
            (_, _, s) => capturedSources = s));
        Assert.Empty(capturedSources!);

        // Invalid pipe names must be rejected without invoking workerRunner
        bool invokedInvalid = false;
        Assert.True(RemoteBuddy.App.App.TryRunChromecastWorker(
            ["--chromecast-worker", "invalid-pipe", encoded],
            (_, _, _) => invokedInvalid = true));
        Assert.False(invokedInvalid);
    }

    [Fact]
    public void EtwUnexpectedDisconnect_ResetsHeldGestures()
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-disc-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<RemoteButton>();
            var g9n9n = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home" },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home-long" }
                    }
                ]
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.SelectedDeviceId = g9n9n.Id;

            using var vm = new MainViewModel(config, bt, _ => executed.Add(RemoteButton.Home));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true);
            vm.TriggerEtwUnexpectedDisconnectForTest();
            vm.HandleDeviceButton(addr, RemoteButton.Home, false);

            // Releasing after UnexpectedDisconnect must NOT fire Click because active gestures were reset
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_DualStreamShortClickInterleave_ExecutesOnlyOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-interleave-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.Etw);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.Etw);

            Assert.Equal(["home"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_CrossButtonInterleave_DedupsBothButtonsWithoutClobbering()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-crossbtn-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "back" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Back, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.Etw);

            Assert.Equal(["home", "back"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleDeviceButton_FastDoubleClickAcceptsReleaseFromEitherSource(bool releasesFromDifferentSources)
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-dbl-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home-single" },
                        DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home-double" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.Direct);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.Direct);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.Direct);
            var releaseSource = releasesFromDifferentSources ? MainViewModel.InputSource.RawInput : MainViewModel.InputSource.Direct;
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, releaseSource);

            Assert.Equal(["home-double"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_DelayedEtwEchoBeyond150ms_SuppressedAfterRealtimeHid_WhileEtwOnlyButtonsStillWork()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-etw-echo-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x704F08221449;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Mute,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Down,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowDown }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            long tick = 1000;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                GetTickCount64ForTest = () => tick
            };

            // Reproduce Issue #127 timeline: HidReader + RawInput deliver Mute Down/Up,
            // then ETW flushes 188ms after Down (64ms after Up), exceeding the 150ms window.
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.RawInput);
            tick += 124;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.HidReader);
            tick += 2;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.RawInput);
            tick += 62; // 188ms after Mute Down
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Etw);
            tick += 107;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Etw);

            // Directional key delivered by real-time HID + delayed ETW echo also executes once.
            tick += 500;
            vm.HandleDeviceButton(addr, RemoteButton.Down, true, MainViewModel.InputSource.HidReader);
            tick += 60;
            vm.HandleDeviceButton(addr, RemoteButton.Down, false, MainViewModel.InputSource.HidReader);
            tick += 140; // 200ms after Down
            vm.HandleDeviceButton(addr, RemoteButton.Down, true, MainViewModel.InputSource.Etw);
            tick += 60;
            vm.HandleDeviceButton(addr, RemoteButton.Down, false, MainViewModel.InputSource.Etw);

            // Buttons that only arrive over ETW (e.g. Ok) must keep working normally.
            tick += 500;
            vm.HandleDeviceButton(addr, RemoteButton.Ok, true, MainViewModel.InputSource.Etw);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Ok, false, MainViewModel.InputSource.Etw);

            Assert.Equal([ButtonAction.Space, ButtonAction.ArrowDown, ButtonAction.ReturnKey], executed);

            // After disconnect & reconnect, real-time HID ownership is cleared so ETW fallback works again.
            bt.ReadyAddresses.Remove(addr);
            bt.RaiseConnectionStatusChanged(false, device.Name, addr);
            bt.ReadyAddresses.Add(addr);
            bt.RaiseConnectionStatusChanged(true, device.Name, addr);

            tick += 500;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Etw);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Etw);

            Assert.Equal([ButtonAction.Space, ButtonAction.ArrowDown, ButtonAction.ReturnKey, ButtonAction.Space], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_DelayedEtwRelease_DoesNotPrematurelyEndSecondHidPress()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-etw-release-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x704F08221449;
            bt.ReadyAddresses.Add(addr);
            var edges = new List<bool>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            long tick = 1000;
            using var vm = new MainViewModel(config, bt)
            {
                GetTickCount64ForTest = () => tick,
                SendDirectPassthroughKeyForTest = (_, up, _) => { edges.Add(up); return true; },
                DirectPassthroughRepeatTimingForTest = () => null,
                CaptureForegroundApplicationForTest = () => new ForegroundApplication(99999, @"C:\Apps\player.exe", null, (nint)1)
            };

            // Press #1 via HidReader
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Left, false, MainViewModel.InputSource.HidReader);

            // Press #2 held via HidReader while delayed ETW echoes from Press #1 arrive
            tick += 60;
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
            tick += 40;
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.Etw);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Left, false, MainViewModel.InputSource.Etw);

            // Press #2 must still be held (no premature KeyUp)
            Assert.Equal([false, true, false], edges);

            // Actual release of Press #2 via HidReader emits KeyUp
            tick += 120;
            vm.HandleDeviceButton(addr, RemoteButton.Left, false, MainViewModel.InputSource.HidReader);
            Assert.Equal([false, true, false, true], edges);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_OneRealtimeSourceExitsWhileOtherStaysActive_KeepsSuppressingEtwUntilAllExit()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-etw-per-source-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x704F08221449;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Mute,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            long tick = 1000;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                GetTickCount64ForTest = () => tick
            };

            // Both HidReader and RawInput observe Mute Down (like Issue #127).
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.RawInput);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.RawInput);
            Assert.Equal([ButtonAction.Space], executed);

            // Non-disconnect gesture resets (ETW disconnect, UI navigation) must not drop real-time ownership.
            vm.TriggerEtwUnexpectedDisconnectForTest();
            vm.ActivePageName = "Devices";
            tick += 250;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Etw);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Etw);
            Assert.Equal([ButtonAction.Space], executed);

            // HidReader exits while RawInput remains active: ETW echo is still suppressed.
            vm.SimulateRealtimeHidSourceExitForTest(addr, MainViewModel.InputSource.HidReader);
            tick += 250;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Etw);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Etw);
            Assert.Equal([ButtonAction.Space], executed);

            // Once RawInput also exits, no real-time source owns Mute so ETW fallback resumes.
            vm.SimulateRealtimeHidSourceExitForTest(addr, MainViewModel.InputSource.RawInput);
            tick += 250;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Etw);
            tick += 80;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Etw);
            Assert.Equal([ButtonAction.Space, ButtonAction.Space], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void AudioOutputFailed_RaisesWarningBanner_AndVoiceSessionStartedClearsIt()
    {
        string path = Path.Combine(Path.GetTempPath(), $"banner-audio-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);
            using var vm = new MainViewModel(config, bt)
            {
                SendVoiceShortcutDownForTest = _ => true,
                SendVoiceShortcutUpForTest = _ => true
            };

            Assert.False(vm.HasWarningBanner);
            bt.RaiseAudioOutputFailed(bt.ConnectedDeviceAddress, "CABLE Input unavailable");

            Assert.True(vm.HasWarningBanner);
            Assert.Contains("CABLE Input unavailable", vm.WarningBannerMessage);
            Assert.Equal("查看驱动", vm.WarningBannerActionText);

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.False(vm.HasWarningBanner);
            Assert.Equal(string.Empty, vm.WarningBannerMessage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void EtwStatusChanges_UpdateSidebarEnvironmentAndWarningBanner_AndRunningClearsBanner()
    {
        string path = Path.Combine(Path.GetTempPath(), $"banner-etw-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.False(vm.HasWarningBanner);
            Assert.Equal(EtwCaptureStatus.Idle, vm.EtwCaptureStatus);

            vm.SimulateEtwStatusForTest(EtwCaptureStatus.ElevationDeclined);
            Assert.True(vm.HasWarningBanner);
            Assert.Equal("重新提权", vm.WarningBannerActionText);
            Assert.Equal(EtwCaptureStatus.ElevationDeclined, vm.EnvironmentVm.EtwStatus);
            Assert.False(vm.EnvironmentVm.IsEtwReady);

            vm.SimulateEtwStatusForTest(EtwCaptureStatus.Disconnected);
            Assert.True(vm.HasWarningBanner);
            Assert.Equal("重新启动", vm.WarningBannerActionText);

            vm.SimulateEtwStatusForTest(EtwCaptureStatus.Failed);
            Assert.True(vm.HasWarningBanner);
            Assert.Equal("重试启动", vm.WarningBannerActionText);

            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningElevatedWorker);
            Assert.False(vm.HasWarningBanner);
            Assert.Equal(EtwCaptureStatus.RunningElevatedWorker, vm.EtwCaptureStatus);
            Assert.True(vm.EnvironmentVm.IsEtwReady);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
        }
        Assert.True(condition(), "Timed out waiting for asynchronous condition.");
    }

    [Fact]
    public async Task EtwStreamSilence_DoesNotTriggerWithoutConfirmedBleTraffic()
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-no-traffic-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = 0x112233445566,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress,
                ProbeResult = false
            };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                IsBthPortConfiguredForTest = () => true,
                BthPortRevisionForTest = () => 0,
                IsEtwRunningForTest = true,
                ProbeRetryDelaysMsForTest = [1, 1, 1],
                StartEtwCaptureForTest = _ => Task.FromResult(true),
                UpdateEtwSourcesForTest = _ => Task.FromResult(true)
            };
            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningInProcess);

            vm.RefreshInputSources();
            await WaitUntilAsync(() => bluetooth.ProbeCallCount >= 4);
            await Task.Delay(40);

            Assert.False(vm.HasWarningBanner);
            Assert.False(vm.EnvironmentVm.IsEtwStreamSilent);
            Assert.True(vm.EnvironmentVm.IsEtwReady);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N, true)]
    [InlineData(RemoteModelType.XiaomiRC003, false)]
    public async Task EtwStreamSilence_ShowsRebootBannerAndUpdatesAllUiSurfaces(
        RemoteModelType modelType,
        bool expectsPrimaryWording)
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-reboot-banner-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "rem",
                BluetoothAddress = 0x112233445566,
                Name = modelType == RemoteModelType.GoogleG9N9N ? "Chromecast Remote" : "Xiaomi RC003",
                ModelType = modelType
            };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress,
                ProbeResult = true
            };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                IsBthPortConfiguredForTest = () => true,
                BthPortRevisionForTest = () => 0,
                IsEtwRunningForTest = true,
                ProbeRetryDelaysMsForTest = [1, 1, 1],
                StartEtwCaptureForTest = _ => Task.FromResult(true),
                UpdateEtwSourcesForTest = _ => Task.FromResult(true)
            };
            vm.GeneralVm.DriverStatus = RemoteBuddy.Platform.Windows.Audio.DriverReadinessStatus.Ready;
            vm.GeneralVm.CableOutputStatus = RemoteBuddy.Platform.Windows.Audio.CableOutputReadiness.Active;
            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningInProcess);

            vm.RefreshInputSources();
            await WaitUntilAsync(() => vm.HasWarningBanner);

            Assert.Equal(string.Empty, vm.WarningBannerActionText);
            Assert.Contains("请重启电脑", vm.WarningBannerMessage);
            if (expectsPrimaryWording)
                Assert.Contains("普通按键暂不可用（语音键不受影响）", vm.WarningBannerMessage);
            else
                Assert.Contains("补充按键暂不可用（语音键不受影响）", vm.WarningBannerMessage);

            Assert.Equal("ETW 按键捕获：未收到事件", vm.EtwIndicatorText);
            Assert.Equal("#FFB347", vm.EtwIndicatorColor);
            Assert.True(vm.EnvironmentVm.IsEtwStreamSilent);
            Assert.False(vm.EnvironmentVm.IsEtwReady);
            Assert.False(vm.EnvironmentVm.ShowRestartBluetooth);
            Assert.Equal("已启动 · 未收到事件", vm.EnvironmentVm.EtwStatusBadgeText);
            Assert.Contains("请重启电脑", vm.EnvironmentVm.EtwStatusDescription);
            Assert.Contains("BthPort ETW 未收到事件", vm.GeneralVm.PermissionsSummary);
            Assert.Equal(OrdinaryButtonCaptureStatus.EtwStreamSilent, dev.OrdinaryButtonCapture);

            string snapshotStatus = vm.BuildDiagnosticSnapshot().EtwCaptureStatus;
            Assert.Contains("silent", snapshotStatus);
            Assert.Contains("event402Seen=False", snapshotStatus);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task EtwStreamSilence_ReceivingEvent402ClearsBannerAndRestoresReadyState()
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-recover-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = 0x112233445566,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress,
                ProbeResult = true
            };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                IsBthPortConfiguredForTest = () => true,
                BthPortRevisionForTest = () => 0,
                IsEtwRunningForTest = true,
                ProbeRetryDelaysMsForTest = [1, 1, 1],
                StartEtwCaptureForTest = _ => Task.FromResult(true),
                UpdateEtwSourcesForTest = _ => Task.FromResult(true)
            };
            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningInProcess);

            vm.RefreshInputSources();
            await WaitUntilAsync(() => vm.HasWarningBanner && vm.EnvironmentVm.IsEtwStreamSilent);

            vm.SimulateEtwPacketEventSeenForTest();
            Assert.False(vm.HasWarningBanner);
            Assert.False(vm.EnvironmentVm.IsEtwStreamSilent);
            Assert.True(vm.EnvironmentVm.IsEtwReady);
            Assert.Equal("ETW 按键捕获：运行中", vm.EtwIndicatorText);
            Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, dev.OrdinaryButtonCapture);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task EtwStreamSilence_SystemResumeResetsEvent402HistoryAndDetectsPostSleepSilence()
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-resume-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = 0x112233445566,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress,
                ProbeResult = true
            };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            int sourceUpdates = 0;
            MainViewModel? vm = null;
            vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                IsBthPortConfiguredForTest = () => true,
                BthPortRevisionForTest = () => 0,
                IsEtwRunningForTest = true,
                ProbeRetryDelaysMsForTest = [1, 1, 1],
                StartEtwCaptureForTest = _ => Task.FromResult(true),
                UpdateEtwSourcesForTest = _ =>
                {
                    if (Interlocked.Increment(ref sourceUpdates) == 1)
                    {
                        vm!.SimulateEtwPacketEventSeenForTest();
                    }
                    return Task.FromResult(true);
                }
            };
            using var ownedVm = vm;
            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningInProcess);

            vm.RefreshInputSources();
            await WaitUntilAsync(() => bluetooth.ProbeCallCount >= 4);
            await Task.Delay(30);
            Assert.False(vm.HasWarningBanner);
            Assert.Contains("event402Seen=True", vm.BuildDiagnosticSnapshot().EtwCaptureStatus);

            // Simulate sleep/resume + remote reconnect without any Event 402 arriving.
            vm.HandleSystemResume();
            Assert.Contains("event402Seen=False", vm.BuildDiagnosticSnapshot().EtwCaptureStatus);
            bluetooth.ReadyAddresses.Clear();
            bluetooth.IsConnected = false;
            bluetooth.IsReady = false;
            bluetooth.RaiseConnectionStatusChanged(false, dev.Name, dev.BluetoothAddress);

            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);
            bluetooth.IsConnected = true;
            bluetooth.IsReady = true;
            bluetooth.RaiseConnectionStatusChanged(true, dev.Name, dev.BluetoothAddress);

            await WaitUntilAsync(() => vm.HasWarningBanner);
            Assert.True(vm.EnvironmentVm.IsEtwStreamSilent);
            Assert.Equal(string.Empty, vm.WarningBannerActionText);
            Assert.Contains("请重启电脑", vm.WarningBannerMessage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task AdapterUnplugAndReplug_RefreshesProviderAndRestartsSilentEtwSessionOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-replug-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = 0x62F06927410F,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress,
                ProbeResult = true
            };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            int sourceUpdates = 0;
            int refreshCount = 0;
            int restartCount = 0;
            MainViewModel? vm = null;
            vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                IsBthPortConfiguredForTest = () => true,
                BthPortRevisionForTest = () => 0,
                ProbeRetryDelaysMsForTest = [1, 1, 1],
                StartEtwCaptureForTest = _ =>
                {
                    vm!.IsEtwRunningForTest = true;
                    return Task.FromResult(true);
                },
                UpdateEtwSourcesForTest = _ =>
                {
                    if (Interlocked.Increment(ref sourceUpdates) == 1)
                    {
                        vm!.SimulateEtwPacketEventSeenForTest();
                    }
                    return Task.FromResult(true);
                },
                RefreshEtwProviderForTest = () =>
                {
                    Interlocked.Increment(ref refreshCount);
                    return Task.CompletedTask;
                },
                RestartEtwSessionForTest = () =>
                {
                    Interlocked.Increment(ref restartCount);
                    return Task.FromResult(true);
                }
            };
            using var ownedVm = vm;
            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningInProcess);

            vm.RefreshInputSources();
            await WaitUntilAsync(() => bluetooth.ProbeCallCount >= 4);
            await Task.Delay(30);
            Assert.False(vm.HasWarningBanner);
            Assert.Equal(0, refreshCount);
            Assert.Equal(0, restartCount);
            Assert.Contains("event402Seen=True", vm.BuildDiagnosticSnapshot().EtwCaptureStatus);

            // Simulate USB Bluetooth adapter unplug (all ready remotes drop).
            bluetooth.ReadyAddresses.Clear();
            bluetooth.IsConnected = false;
            bluetooth.IsReady = false;
            bluetooth.RaiseConnectionStatusChanged(false, dev.Name, dev.BluetoothAddress);
            Assert.Contains("event402Seen=False", vm.BuildDiagnosticSnapshot().EtwCaptureStatus);

            // Simulate adapter replug + remote reconnect while ETW remains silent.
            int probesBeforeReplug = bluetooth.ProbeCallCount;
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);
            bluetooth.IsConnected = true;
            bluetooth.IsReady = true;
            bluetooth.RaiseConnectionStatusChanged(true, dev.Name, dev.BluetoothAddress);

            await WaitUntilAsync(() => vm.HasWarningBanner && vm.EnvironmentVm.IsEtwStreamSilent);
            Assert.Equal(1, refreshCount);
            Assert.Equal(1, restartCount);
            Assert.True(bluetooth.ProbeCallCount > probesBeforeReplug);
            Assert.Contains("event402Seen=False", vm.BuildDiagnosticSnapshot().EtwCaptureStatus);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task EtwStreamSilence_VoiceSessionConfirmsTrafficAndDetectsSilenceAfterProbes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"etw-voice-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = 0x112233445566,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            using var bluetooth = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress,
                ProbeResult = false
            };
            bluetooth.ReadyAddresses.Add(dev.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                IsBthPortConfiguredForTest = () => true,
                BthPortRevisionForTest = () => 0,
                IsEtwRunningForTest = true,
                ProbeRetryDelaysMsForTest = [1, 1, 1],
                StartEtwCaptureForTest = _ => Task.FromResult(true),
                UpdateEtwSourcesForTest = _ => Task.FromResult(true),
                SendVoiceShortcutDownForTest = _ => true,
                SendVoiceShortcutUpForTest = _ => true
            };
            vm.SimulateEtwStatusForTest(EtwCaptureStatus.RunningInProcess);

            vm.RefreshInputSources();
            await WaitUntilAsync(() => bluetooth.ProbeCallCount >= 4);
            await Task.Delay(30);
            Assert.False(vm.HasWarningBanner);

            // Real voice session proves BLE link traffic is active while Event 402 stayed silent.
            bluetooth.RaiseVoiceSessionStarted(dev.BluetoothAddress);
            await WaitUntilAsync(() => vm.HasWarningBanner);
            Assert.True(vm.EnvironmentVm.IsEtwStreamSilent);
            Assert.Equal(string.Empty, vm.WarningBannerActionText);
            Assert.Contains("请重启电脑", vm.WarningBannerMessage);
            bluetooth.RaiseVoiceSessionEnded(dev.BluetoothAddress);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DevicesVmRemoveDevice_SynchronizesMappingViewModelViaDevicesChanged()
    {
        string path = Path.Combine(Path.GetTempPath(), $"sync-rm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev1 = new RemoteDevice { Id = "dev1", Name = "First", BluetoothAddress = 0x1111, ModelType = RemoteModelType.XiaomiRC003 };
            var dev2 = new RemoteDevice { Id = "dev2", Name = "Second", BluetoothAddress = 0x2222, ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.AddRange([dev1, dev2]);
            config.Current.SelectedDeviceId = dev1.Id;

            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            Assert.Equal(2, vm.MappingVm.Devices.Count);
            Assert.Equal("dev1", vm.MappingVm.SelectedDevice?.Id);

            vm.DevicesVm.RemoveDevice(dev1);

            Assert.Single(vm.MappingVm.Devices);
            Assert.Equal("dev2", vm.MappingVm.SelectedDevice?.Id);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingPageActiveForeground_XiaomiHomePress_ShowsFeedbackWithoutExecutingWinTab()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mapping-suppress-active-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = true;
            vm.Navigate("Mapping");

            var animatedButtons = new List<RemoteButton>();
            vm.MappingVm.HardwareButtonPressed += button => animatedButtons.Add(button);

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            Assert.Equal([RemoteButton.Home], animatedButtons);
            Assert.Equal(RemoteButton.Home, vm.MappingVm.SelectedMapping?.Button);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingPageWindowInactive_XiaomiHomePress_ExecutesMappedShortcut()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mapping-suppress-inactive-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = false;
            vm.Navigate("Mapping");

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            Assert.Equal([ButtonAction.TaskView], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void GeneralPageActiveForeground_XiaomiHomePress_ExecutesMappedShortcut()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mapping-suppress-general-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = true;
            vm.Navigate("General");

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            Assert.Equal([ButtonAction.TaskView], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_ClaimsButtonsAndVoiceKeyDismissesWithoutStartingVoice()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-overlay-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var g9 = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-back" }
                    }
                ]
            };
            config.Current.Devices.Add(g9);
            config.Current.SelectedDeviceId = g9.Id;

            var executed = new List<string?>();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text))
            {
                CommonPhraseInserterForTest = new FakeCommonPhraseInserter()
            };
            vm.RequestToggleCommonPhraseOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            vm.ToggleCommonPhraseOverlay(addr);
            Assert.Equal(1, overlayOpened);

            // Pressing Voice dismisses the overlay without starting a voice session (including its paired release)
            vm.HandleDeviceButton(addr, RemoteButton.Voice, true);
            vm.HandleDeviceButton(addr, RemoteButton.Voice, false);
            Assert.Equal(1, overlayClosed);
            Assert.Equal(0, bt.StartVoiceSessionCount);
            Assert.Equal(0, bt.StopVoiceSessionCount);

            // Re-open overlay and press Back: must close overlay without leaking Back's mapped action
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Back, true);
            vm.HandleDeviceButton(addr, RemoteButton.Back, false);
            Assert.Equal(2, overlayClosed);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_InsertingSameButtonTwice_DoesNotSwallowSecondPress()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-repeat-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Up,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-up" }
                    }
                ]
            });

            var inserter = new FakeCommonPhraseInserter();
            var leaked = new List<string?>();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt, a => leaked.Add(a.Text))
            {
                CommonPhraseInserterForTest = inserter
            };
            vm.RequestToggleCommonPhraseOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            // 1. Open overlay, press Up (closes immediately on keyDown & inserts), then release Up
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);
            Assert.Equal(1, overlayClosed);
            Assert.Empty(leaked);

            // 2. Re-open overlay and press Up again: first press must insert immediately
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);

            Assert.Equal(2, overlayOpened);
            Assert.Equal(2, overlayClosed);
            Assert.Equal(["解释清楚一点", "解释清楚一点"], inserter.InsertedTexts);
            Assert.Empty(leaked);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_MultiLinePhrase_InsertsFullTextWithoutSplittingEnter()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-multiline-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            });

            var inserter = new FakeCommonPhraseInserter();
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };

            string multiLineId = vm.CommonPhraseStore.SavePhrase(
                new CommonPhrase { Label = "两行", Text = "第一行\n第二行" },
                null);
            vm.CommonPhraseStore.Assign(RemoteButton.Up, multiLineId);

            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);

            Assert.Equal(["第一行\n第二行"], inserter.InsertedTexts);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_TargetWindowChanges_ClosesOverlayAndCancelsInsertion()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-target-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            });

            var inserter = new FakeCommonPhraseInserter();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };
            vm.RequestToggleCommonPhraseOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            // With no valid external target, opening overlay is skipped
            inserter.CapturedTarget = null;
            vm.ToggleCommonPhraseOverlay(addr);
            Assert.Equal(0, overlayOpened);

            // Open targeting editor window A, then switch foreground to chat window B before pressing phrase key
            inserter.CapturedTarget = new CommonPhraseTarget(new nint(0x1111), 101, new nint(0x2222), "1");
            inserter.TargetActive = true;
            vm.ToggleCommonPhraseOverlay(addr);
            Assert.Equal(1, overlayOpened);

            inserter.TargetActive = false;
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);

            Assert.Equal(1, overlayClosed);
            Assert.Empty(inserter.InsertedTexts);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_XiaomiRemote_DoesNotClaimNativeOkOrArrows()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-xiaomi-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0xC05D39F86E0C;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "mi",
                BluetoothAddress = addr,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003
            });

            var inserter = new FakeCommonPhraseInserter();
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            vm.ToggleCommonPhraseOverlay(addr);

            // OK emits native Windows Enter on Xiaomi; overlay must leave it alone
            vm.HandleDeviceButton(addr, RemoteButton.Ok, true);
            vm.HandleDeviceButton(addr, RemoteButton.Ok, false);
            Assert.Equal(0, overlayClosed);
            Assert.Empty(inserter.InsertedTexts);

            vm.HandleDeviceButton(addr, RemoteButton.Menu, true);
            vm.HandleDeviceButton(addr, RemoteButton.Menu, false);
            Assert.Equal(0, overlayClosed);
            Assert.Empty(inserter.InsertedTexts);

            vm.HandleDeviceButton(addr, RemoteButton.Home, true);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false);
            Assert.Equal(1, overlayClosed);
            Assert.Single(inserter.InsertedTexts);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void RefreshInputSources_PreservesG9N9NCachedFilterWhenG9N9NSleepsWithActiveXiaomiRemote()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dual-remote-etw-filter-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            var g9n9n = new RemoteDevice
            {
                Id = "g9n9n",
                BluetoothAddress = 0x4754514C6FCC,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.Devices.Add(g9n9n);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);
            bt.ReadyAddresses.Add(g9n9n.BluetoothAddress);
            ushort[] excluded = [0x0038, 0x0039, 0x003A, 0x003B, 0x003C, 0x003D, 0x003E, 0x003F, 0x0040];
            bt.EtwFilters[g9n9n.BluetoothAddress] = new EtwAttributeFilter(0x001F, 0x002B, excluded);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            vm.RefreshInputSources();
            var initialSources = vm.EtwSourcesForTest;
            var initialG9 = Assert.Single(initialSources, s => s.Address == g9n9n.BluetoothAddress);
            Assert.Equal((ushort)0x001F, initialG9.HidHandleStart);
            Assert.Equal((ushort)0x002B, initialG9.HidHandleEnd);
            Assert.NotNull(initialG9.ExcludedAttributes);
            Assert.Equal(excluded, initialG9.ExcludedAttributes);

            // G9N9N goes to sleep / disconnects while Xiaomi stays ready; live BT filter becomes default
            bt.ReadyAddresses.Remove(g9n9n.BluetoothAddress);
            bt.EtwFilters.Remove(g9n9n.BluetoothAddress);
            vm.RefreshInputSources();
            var afterSleepSources = vm.EtwSourcesForTest;

            Assert.True(MainViewModel.EtwSourcesMatch(initialSources, afterSleepSources));
            var preservedG9 = Assert.Single(afterSleepSources, s => s.Address == g9n9n.BluetoothAddress);
            Assert.Equal((ushort)0x001F, preservedG9.HidHandleStart);
            Assert.Equal((ushort)0x002B, preservedG9.HidHandleEnd);
            Assert.NotNull(preservedG9.ExcludedAttributes);
            Assert.Equal(excluded, preservedG9.ExcludedAttributes);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void GeneralAndSettingsViewModels_DoNotWriteConfigOnConstruction_AndStayInSync()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vm-sync-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.False(File.Exists(path));
            bool initialTray = vm.GeneralVm.MinimizeToTrayOnClose;
            Assert.Equal(initialTray, vm.SettingsVm.MinimizeToTrayOnClose);

            vm.GeneralVm.MinimizeToTrayOnClose = !initialTray;
            Assert.Equal(!initialTray, vm.SettingsVm.MinimizeToTrayOnClose);
            Assert.Equal(!initialTray, config.Current.MinimizeToTrayOnClose);

            vm.SettingsVm.MinimizeToTrayOnClose = initialTray;
            Assert.Equal(initialTray, vm.GeneralVm.MinimizeToTrayOnClose);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(@"USB\VID_8087&PID_0032\5&1A2B3C4D&0&14", true)]
    [InlineData(@"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086&REV_01\3&11583659&0&A3", true)]
    [InlineData(@"USB\VID_0A12&PID_0001\'; Restart-Computer #", false)]
    [InlineData(@"USB\VID_0A12&PID_0001\$(calc)", false)]
    [InlineData(@"USB\VID_0A12\", false)]
    [InlineData("", false)]
    public void BluetoothAdapterHelper_IsValidPnpInstanceId_FiltersMetacharacters(string instanceId, bool expected)
    {
        Assert.Equal(expected, RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.IsValidPnpInstanceId(instanceId));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Remote Buddy\\RemoteBuddy.App.exe\" --minimized", @"C:\Program Files\Remote Buddy\RemoteBuddy.App.exe")]
    [InlineData("C:\\Tools\\RemoteBuddy.App.exe --minimized", @"C:\Tools\RemoteBuddy.App.exe")]
    [InlineData("C:\\Program Files\\Remote Buddy\\RemoteBuddy.App.exe --minimized", @"C:\Program Files\Remote Buddy\RemoteBuddy.App.exe")]
    [InlineData("   ", null)]
    public void StartupService_ExtractExecutablePath_ParsesQuotedAndUnquotedPaths(string regValue, string? expectedPath)
    {
        Assert.Equal(expectedPath, RemoteBuddy.Platform.Windows.Services.StartupService.ExtractExecutablePath(regValue));
    }

    [Fact]
    public void OnboardingShortcutModeDoesNotChangeTheRemoteVoiceButton()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-onb-temp-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WeChatInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "Ctrl+F5";
                cfg.Devices.Add(new RemoteDevice { Id = "dev1", BluetoothAddress = 0x112233445566, Name = "Xiaomi Remote" });
                cfg.SelectedDeviceId = "dev1";
            });

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x112233445566
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            var dev = config.Current.Devices[0];
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Integration)
            {
                SelectedDevice = dev
            };
            onboarding.ApplyPreset("WindowsDictation"); // ClickToToggle + Win+H
            onboarding.NextStep();
            Assert.Equal(WizardStep.TranscriptionVerify, onboarding.CurrentWizardStep);

            vm.ActiveOnboardingVm = onboarding;

            // Xiaomi's physical release still ends capture when the input tool uses click-to-toggle.
            vm.HandleDeviceButton(dev.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(dev.BluetoothAddress, RemoteButton.Voice, false, MainViewModel.InputSource.RawInput);
            Assert.Equal(1, bt.StartVoiceSessionCount);
            Assert.Equal(1, bt.StopVoiceSessionCount);

            // Saved config remains untouched before completion
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
            Assert.Equal(VoiceTriggerMode.HoldToTalk, config.Current.InputTool.TriggerMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TargetInputTool.WeChatInput, VoiceTriggerMode.HoldToTalk, "Ctrl+F5")]
    [InlineData(TargetInputTool.DoubaoInput, VoiceTriggerMode.HoldToTalk, "RAlt")]
    [InlineData(TargetInputTool.DoubaoInput, VoiceTriggerMode.ClickToToggle, "RAlt")]
    [InlineData(TargetInputTool.Chatterfly, VoiceTriggerMode.HoldToTalk, "Ctrl+Shift+V")]
    [InlineData(TargetInputTool.Chatterfly, VoiceTriggerMode.ClickToToggle, "Ctrl+Shift+V")]
    [InlineData(TargetInputTool.Typeless, VoiceTriggerMode.HoldToTalk, "Ctrl+Alt+V")]
    [InlineData(TargetInputTool.Typeless, VoiceTriggerMode.ClickToToggle, "Ctrl+Alt+V")]
    [InlineData(TargetInputTool.WisprFlow, VoiceTriggerMode.HoldToTalk, "Ctrl+Win")]
    [InlineData(TargetInputTool.WindowsDictation, VoiceTriggerMode.ClickToToggle, "Win+H")]
    [InlineData(TargetInputTool.Custom, VoiceTriggerMode.HoldToTalk, "Ctrl+Alt+F9")]
    public void VoiceSession_UsesUsbIpForHardwareBackedToolsAndReleasesThroughTheSameSender(
        TargetInputTool tool,
        VoiceTriggerMode triggerMode,
        string shortcut)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-usbip-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = tool;
                cfg.InputTool.TriggerMode = triggerMode;
                cfg.InputTool.Shortcut = shortcut;
            });

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x112233445566
            };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            bool usbIp = tool is TargetInputTool.DoubaoInput or TargetInputTool.Chatterfly;
            var fakeUsb = new FakeUsbKeyboardSender();
            var nativeEvents = new List<(string Edge, string Shortcut)>();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null)
            {
                IsAdministratorForTest = () => usbIp,
                UsbKeyboardForTest = fakeUsb,
                SendVoiceShortcutDownForTest = key => { nativeEvents.Add(("down", key)); return true; },
                SendVoiceShortcutUpForTest = key => { nativeEvents.Add(("up", key)); return true; },
                SendVoiceShortcutClickForTest = key => { nativeEvents.Add(("click", key)); return true; }
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            config.Current.InputTool.Tool = usbIp ? TargetInputTool.WeChatInput : TargetInputTool.DoubaoInput;
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);

            bool hold = triggerMode == VoiceTriggerMode.HoldToTalk;
            if (usbIp)
            {
                Assert.Equal(hold ? [shortcut] : [], fakeUsb.DownCalls);
                Assert.Equal(hold ? 1 : 0, fakeUsb.ReleaseCalls);
                Assert.Equal(hold ? [] : [shortcut, shortcut], fakeUsb.ClickCalls);
                Assert.Empty(nativeEvents);
            }
            else
            {
                Assert.Empty(fakeUsb.DownCalls);
                Assert.Equal(0, fakeUsb.ReleaseCalls);
                Assert.Empty(fakeUsb.ClickCalls);
                Assert.Equal(hold ? [("down", shortcut), ("up", shortcut)] :
                    [("click", shortcut), ("click", shortcut)], nativeEvents);
            }
            Assert.False(vm.HasWarningBanner);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TargetInputTool.DoubaoInput, false, true)]
    [InlineData(TargetInputTool.DoubaoInput, true, false)]
    [InlineData(TargetInputTool.WeChatInput, false, false)]
    [InlineData(TargetInputTool.Chatterfly, false, true)]
    [InlineData(TargetInputTool.Chatterfly, true, false)]
    public void Startup_ShowsPermissionNoticeOnlyForUsbIpToolsAtStandardPrivilege(
        TargetInputTool tool, bool administrator, bool expectNotice)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-voice-startup-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = tool;
        var bluetooth = new TestBluetoothManager();
        var restarted = false;
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => null, isAdministrator: () => administrator)
        {
            RestartAsAdministratorForTest = () => { restarted = true; return false; }
        };

        vm.ShowVoiceShortcutStartupNotice();

        Assert.Equal(expectNotice, vm.HasWarningBanner);
        Assert.Null(vm.UsbKeyboardForTest);
        Assert.Equal(0, bluetooth.StartVoiceSessionCount);
        Assert.False(restarted);
        if (expectNotice)
        {
            Assert.Contains("普通用户权限", vm.WarningBannerMessage);
            Assert.Equal("以管理员身份重启", vm.WarningBannerActionText);
            vm.ExecuteWarningBannerActionCommand.Execute(null);
            Assert.True(restarted);
        }
    }

    [Theory]
    [InlineData(TargetInputTool.DoubaoInput, "RAlt")]
    [InlineData(TargetInputTool.Chatterfly, "Ctrl+Shift+V")]
    public async Task FailedVirtualKeyboardLoadStopsVoiceWithoutFallingBack(TargetInputTool tool, string shortcut)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-keyboard-load-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = tool;
        config.Current.InputTool.Shortcut = shortcut;
        var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 1 };
        var nativeEvents = new List<string>();
        int loadCalls = 0;
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => { loadCalls++; return null; }, isAdministrator: () => true)
        {
            SendVoiceShortcutDownForTest = key => { nativeEvents.Add(key); return true; },
            SendVoiceShortcutUpForTest = key => { nativeEvents.Add(key); return true; }
        };
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ActionFeedbackCenter.PresentationChanged += presentation =>
        {
            if (presentation?.Kind == ActionFeedbackKind.Failure) failure.TrySetResult();
        };

        var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
        await driver.PendingOperation;
        Assert.Equal(1, loadCalls);

        bluetooth.RaiseVoiceSessionStarted(1);
        await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(SpinWait.SpinUntil(() => bluetooth.StopVoiceSessionCount == 1, TimeSpan.FromSeconds(2)));
        bluetooth.RaiseVoiceSessionEnded(1);

        Assert.Equal(2, loadCalls);
        Assert.Empty(nativeEvents);
        Assert.Null(vm.UsbKeyboardForTest);
        Assert.Contains("未能自动激活", vm.WarningBannerMessage);
        Assert.True(driver.IsRequired);
    }

    [Fact]
    public void VoiceSession_WhenSendInputFails_StopsOnlyThatSession()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-voice-failure-{Guid.NewGuid():N}.json"));
        var bluetooth = new TestBluetoothManager();
        int releases = 0;
        using var vm = new MainViewModel(config, bluetooth)
        {
            SendVoiceShortcutDownForTest = _ => false,
            SendVoiceShortcutUpForTest = _ => { releases++; return true; }
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        Assert.False(bluetooth.IsStreaming);
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.Equal(0, releases);

        vm.SendVoiceShortcutDownForTest = _ => true;
        bluetooth.RaiseVoiceSessionStarted(2);
        Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        bluetooth.RaiseVoiceSessionEnded(2);
        Assert.Equal(1, releases);
    }

    [Fact]
    public void SettingsSaveFailureBannerRetriesAndLeavesOtherWarningsVisible()
    {
        string directory = Directory.CreateTempSubdirectory("rb-save-feedback-").FullName;
        try
        {
            string path = Path.Combine(directory, "config.json");
            var config = new ConfigService(path);
            using var vm = new MainViewModel(config, new TestBluetoothManager());
            var observed = new List<bool>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.HasSettingsSaveFailure))
                    observed.Add(vm.HasSettingsSaveFailure);
            };
            vm.WarningBannerMessage = "Existing runtime warning";

            Directory.CreateDirectory(path);
            vm.GeneralVm.VoiceAutoStopMinutes = 15;
            Assert.True(vm.HasSettingsSaveFailure);
            vm.RetrySettingsSaveCommand.Execute(null);
            Assert.True(vm.HasSettingsSaveFailure);

            Directory.Delete(path);
            vm.RetrySettingsSaveCommand.Execute(null);
            Assert.False(vm.HasSettingsSaveFailure);
            Assert.Equal([true, false], observed);
            Assert.Equal("Existing runtime warning", vm.WarningBannerMessage);
            Assert.Equal(15, new ConfigService(path).Current.VoiceAutoStopMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MappedTemporaryVoiceShortcutWaitsForReleaseAndNeverChangesSavedShortcut()
    {
        const ulong address = 0x112233445566;
        string directory = Directory.CreateTempSubdirectory("rb-temporary-shortcut-").FullName;
        try
        {
            string path = Path.Combine(directory, "config.json");
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Shortcut = "Ctrl+F9";
                cfg.Devices.Add(new RemoteDevice
                {
                    Id = "g9", BluetoothAddress = address, ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings = [new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TemporaryVoiceShortcut, Shortcut = "Ctrl+Win" }
                    }]
                });
            });
            var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = address };
            var down = new List<string>();
            var up = new List<string>();
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendVoiceShortcutDownForTest = key => { down.Add(key); return true; },
                SendVoiceShortcutUpForTest = key => { up.Add(key); return true; }
            };

            bluetooth.RaiseVoiceSessionStarted(address);
            PressMappedButton();
            Assert.Contains("录音结束后", vm.TemporaryVoiceShortcutStatus);
            Assert.Equal(["Ctrl+F9"], down);
            Assert.Empty(up);
            PressMappedButton();
            Assert.Null(vm.TemporaryVoiceShortcutStatus);
            PressMappedButton();
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Equal(["Ctrl+F9"], up);
            Assert.Equal("临时语音快捷键：Ctrl+Win", vm.TemporaryVoiceShortcutStatus);

            bluetooth.RaiseVoiceSessionStarted(address);
            PressMappedButton();
            Assert.Contains("恢复默认", vm.TemporaryVoiceShortcutStatus);
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Null(vm.TemporaryVoiceShortcutStatus);

            bluetooth.RaiseVoiceSessionStarted(address);
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Equal(["Ctrl+F9", "Ctrl+Win", "Ctrl+F9"], down);
            Assert.Equal(down, up);
            Assert.Equal("Ctrl+F9", new ConfigService(path).Current.InputTool.Shortcut);

            void PressMappedButton()
            {
                vm.HandleDeviceButton(address, RemoteButton.Home, true);
                vm.HandleDeviceButton(address, RemoteButton.Home, false);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SecondaryVoiceShortcut_SwitchesBetweenMultipleSecondariesAndResetsAcrossOnboardingLifecycle()
    {
        const ulong address = 0x112233445566;
        string directory = Directory.CreateTempSubdirectory("rb-voice-slot-").FullName;
        try
        {
            string path = Path.Combine(directory, "config.json");
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = address,
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TemporaryVoiceShortcut, Shortcut = "Ctrl+Win" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TemporaryVoiceShortcut, Shortcut = "Alt+F8" }
                    }
                ]
            };
            config.Update(cfg =>
            {
                cfg.InputTool.Shortcut = "Ctrl+F9";
                cfg.Devices.Add(dev);
            });
            var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = address };
            using var vm = new MainViewModel(config, bluetooth)
            {
                SendVoiceShortcutDownForTest = _ => true,
                SendVoiceShortcutUpForTest = _ => true
            };

            // Primary -> Secondary #1 -> Secondary #2 -> Primary
            PressButton(RemoteButton.Home);
            Assert.Equal(VoiceShortcutState.Secondary("Ctrl+Win"), vm.VoiceShortcutState);
            PressButton(RemoteButton.Back);
            Assert.Equal(VoiceShortcutState.Secondary("Alt+F8"), vm.VoiceShortcutState);
            Assert.Equal("Alt+F8", vm.BuildDiagnosticSnapshot().TemporaryVoiceShortcut);

            // DeviceOnly onboarding does not touch voice configuration or reset the active secondary slot.
            using (var deviceOnly = new OnboardingViewModel(config, bluetooth, WizardMode.DeviceOnly))
            {
                vm.ActiveOnboardingVm = deviceOnly;
                Assert.Equal(VoiceShortcutState.Secondary("Alt+F8"), vm.VoiceShortcutState);
                vm.ActiveOnboardingVm = null;
                Assert.Equal(VoiceShortcutState.Secondary("Alt+F8"), vm.VoiceShortcutState);
            }

            // Entering voice onboarding synchronously resets the active secondary slot to Primary,
            // even if onboarding is later dismissed without completion.
            using (var integration = new OnboardingViewModel(config, bluetooth, WizardMode.Integration))
            {
                vm.ActiveOnboardingVm = integration;
                Assert.Equal(VoiceShortcutState.Primary, vm.VoiceShortcutState);
                Assert.Null(vm.TemporaryVoiceShortcutStatus);
                vm.ActiveOnboardingVm = null;
                Assert.Equal(VoiceShortcutState.Primary, vm.VoiceShortcutState);
            }

            // Queue a pending switch during an active voice session, then enter and dismiss onboarding:
            // the stale pending switch must be cancelled and must not apply after onboarding closes.
            bluetooth.RaiseVoiceSessionStarted(address);
            PressButton(RemoteButton.Home);
            Assert.Contains("录音结束后", vm.TemporaryVoiceShortcutStatus);
            using (var fullOnboarding = new OnboardingViewModel(config, bluetooth, WizardMode.Full))
            {
                vm.ActiveOnboardingVm = fullOnboarding;
                Assert.Equal(VoiceShortcutState.Primary, vm.VoiceShortcutState);
                Assert.Null(vm.TemporaryVoiceShortcutStatus);
                bluetooth.RaiseVoiceSessionEnded(address);
                vm.ActiveOnboardingVm = null;
                Assert.Equal(VoiceShortcutState.Primary, vm.VoiceShortcutState);
                Assert.Null(vm.TemporaryVoiceShortcutStatus);
            }

            void PressButton(RemoteButton button)
            {
                vm.HandleDeviceButton(address, button, true);
                vm.HandleDeviceButton(address, button, false);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VoiceSession_WithoutAdministrator_ShowsUsbIpElevationBanner()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-usbip-noadmin-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.DoubaoInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "RAlt";
            });

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x112233445566
            };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null)
            {
                IsAdministratorForTest = () => false,
                UsbKeyboardForTest = fakeUsb
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);

            Assert.Empty(fakeUsb.DownCalls);
            Assert.Equal(0, fakeUsb.ReleaseCalls);
            Assert.True(vm.HasWarningBanner);
            Assert.Contains("管理员权限", vm.WarningBannerMessage);
            Assert.Equal("以管理员身份重启", vm.WarningBannerActionText);

            Assert.NotNull(vm.ActionFeedbackCenter.CurrentPresentation);
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation.Kind);
            Assert.Contains("语音输入", vm.ActionFeedbackCenter.CurrentPresentation.Title);
            Assert.Contains("管理员权限", vm.ActionFeedbackCenter.CurrentPresentation.Message);
            Assert.Equal("以管理员身份重启", vm.ActionFeedbackCenter.CurrentPresentation.RecoveryActionText);

            bool restarted = false;
            vm.RestartAsAdministratorForTest = () =>
            {
                restarted = true;
                return false;
            };
            vm.ActionFeedbackCenter.TriggerRecoveryAction();
            Assert.True(restarted);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void OnboardingVerification_WhenUsbIpShortcutFails_BlocksProgressionAndShowsError()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-onb-fail-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice { Id = "dev1", BluetoothAddress = 0x112233445566, Name = "Xiaomi Remote" };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress
            };
            bt.ReadyAddresses.Add(dev.BluetoothAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null)
            {
                IsAdministratorForTest = () => false,
                UsbKeyboardForTest = fakeUsb
            };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Integration)
            {
                SelectedDevice = dev
            };
            onboarding.ApplyPreset("DoubaoInput");
            onboarding.NextStep();
            Assert.Equal(WizardStep.TranscriptionVerify, onboarding.CurrentWizardStep);

            vm.ActiveOnboardingVm = onboarding;
            bt.RaiseVoiceSessionStarted(dev.BluetoothAddress);
            bt.RaiseVoiceSessionEnded(dev.BluetoothAddress);

            Assert.Contains("管理员权限", onboarding.ValidationError);

            onboarding.TranscriptionTestText = "手动输入";
            onboarding.IsTranscriptionVerified = true;
            onboarding.NextStep();

            Assert.Equal(WizardStep.TranscriptionVerify, onboarding.CurrentWizardStep);
            Assert.Contains("管理员权限", onboarding.ValidationError);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ActionFeedbackSettingsAndMappedExecution_ControlSuccessAndFailurePresentations()
    {
        string path = Path.Combine(Path.GetTempPath(), $"action-feedback-vm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => false,
                SendShortcutClickForTest = _ => true,
                SendMediaForTest = _ => true
            };

            // Default settings: HideAll=false, HideSuccess=true, GeneralVm/SettingsVm synchronized.
            Assert.False(vm.GeneralVm.HideAllActionFeedback);
            Assert.True(vm.GeneralVm.HideSuccessActionFeedback);
            Assert.True(vm.GeneralVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.False(vm.SettingsVm.HideAllActionFeedback);
            Assert.True(vm.SettingsVm.HideSuccessActionFeedback);

            // Discrete success is hidden by default.
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.Screenshot });
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            // Turning off HideSuccess shows discrete success HUD while skipping continuous controls.
            vm.GeneralVm.HideSuccessActionFeedback = false;
            Assert.False(vm.SettingsVm.HideSuccessActionFeedback);
            Assert.False(config.Current.HideSuccessActionFeedback);

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.Screenshot });
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("已执行「截屏」", vm.ActionFeedbackCenter.CurrentPresentation?.Title);

            vm.ActionFeedbackCenter.Dismiss();
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Left, new ConfiguredButtonAction { Action = ButtonAction.ArrowLeft });
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.VolumeUp, new ConfiguredButtonAction { Action = ButtonAction.VolumeUp });
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            // Non-admin mapped shortcut failure shows elevation hint and recovery action.
            vm.SendShortcutClickForTest = _ => false;
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Menu, new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = "Ctrl+K" });
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("「Ctrl+K」未执行", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            Assert.Contains("管理员身份", vm.ActionFeedbackCenter.CurrentPresentation?.Message);
            Assert.Equal("以管理员身份重启", vm.ActionFeedbackCenter.CurrentPresentation?.RecoveryActionText);

            // Toggling HideAllActionFeedback immediately dismisses active HUD and disables success toggle.
            vm.SettingsVm.HideAllActionFeedback = true;
            Assert.True(vm.GeneralVm.HideAllActionFeedback);
            Assert.False(vm.GeneralVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.False(vm.SettingsVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            // Even with HideAll=true, onboarding voice failure still sets ValidationError and WarningBannerMessage.
            var dev = new RemoteDevice { Id = "dev1", BluetoothAddress = bt.ConnectedDeviceAddress, Name = "G9N9N" };
            config.Current.Devices.Add(dev);
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Integration) { SelectedDevice = dev };
            onboarding.ApplyPreset("DoubaoInput");
            onboarding.NextStep();
            vm.ActiveOnboardingVm = onboarding;
            vm.UsbKeyboardForTest = new FakeUsbKeyboardSender();
            bt.RaiseVoiceSessionStarted(dev.BluetoothAddress);
            bt.RaiseVoiceSessionEnded(dev.BluetoothAddress);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
            Assert.Contains("管理员权限", onboarding.ValidationError);
            Assert.Contains("管理员权限", vm.WarningBannerMessage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task FocusInputAction_ReportsFeedbackOnlyAfterAsyncFocusCompletes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"focus-feedback-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg => cfg.HideSuccessActionFeedback = false);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            var focus = new FakeExplicitFocus
            {
                Target = new AppFocusTarget(123, 456, "wechat"),
                Completion = new TaskCompletionSource<AppFocusResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            using var vm = new MainViewModel(config, bt) { AppComposerFocusForTest = focus };

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.FocusInput });
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            var success = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.ActionFeedbackCenter.PresentationChanged += presentation =>
            {
                if (presentation?.Kind == ActionFeedbackKind.Success) success.TrySetResult();
                if (presentation?.Kind == ActionFeedbackKind.Failure) failure.TrySetResult();
            };
            focus.Completion.SetResult(AppFocusResult.ComposerFocused);
            await success.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("已执行「聚焦输入框」", vm.ActionFeedbackCenter.CurrentPresentation?.Title);

            vm.ActionFeedbackCenter.Dismiss();
            focus.Completion = new TaskCompletionSource<AppFocusResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.FocusInput });
            focus.Completion.SetResult(AppFocusResult.ComposerUnavailable);
            await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("「聚焦输入框」未执行", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, false, "需要管理员权限")]
    [InlineData(true, false, "未能自动激活")]
    [InlineData(true, true, "未能发送语音快捷键")]
    public async Task VirtualKeyboardFailureReportsTheSpecificReason(bool administrator, bool keyboardReady, string expected)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-keyboard-reason-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = TargetInputTool.Chatterfly;
        config.Current.InputTool.Shortcut = "Ctrl+Shift+V";
        var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 1 };
        var keyboard = new FakeUsbKeyboardSender { NextResult = false };
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => keyboardReady ? keyboard : null,
            isAdministrator: () => administrator);
        var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
        if (keyboardReady) driver.SetKeyboardForTest(keyboard);

        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ActionFeedbackCenter.PresentationChanged += presentation =>
        {
            if (presentation?.Kind == ActionFeedbackKind.Failure) failure.TrySetResult();
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(expected, vm.WarningBannerMessage);
        bluetooth.RaiseVoiceSessionEnded(1);
    }

    [Fact]
    public void RefreshInputSources_AssignsGoogleGY3LEProtocol_AndPreservesHidFilter()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-gy3le-etw-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var gy3le = new RemoteDevice
            {
                Id = "gy3le-1",
                BluetoothAddress = 0x18D194510001,
                Name = "Google TV Remote",
                ModelType = RemoteModelType.GoogleGY3LE,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleGY3LE)
            };
            config.Current.Devices.Add(gy3le);
            config.Current.SelectedDeviceId = gy3le.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(gy3le.BluetoothAddress);
            ushort[] excluded = [0x0015, 0x0028];
            bt.EtwFilters[gy3le.BluetoothAddress] = new EtwAttributeFilter(0x0025, 0x0050, excluded);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            vm.RefreshInputSources();

            var source = Assert.Single(vm.EtwSourcesForTest, s => s.Address == gy3le.BluetoothAddress);
            Assert.Equal(EtwProtocolKind.GoogleGY3LE, source.Protocol);
            Assert.Equal((ushort)0x0025, source.HidHandleStart);
            Assert.Equal((ushort)0x0050, source.HidHandleEnd);
            Assert.Equal(excluded, source.ExcludedAttributes);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ResetVoiceState_ClickToToggle_ClearsLocalStateWithoutSendingStopClick()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-reset-tap-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WindowsDictation;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;
                cfg.InputTool.Shortcut = "Win+H";
            });
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var clickCalls = new List<string>();
            using var vm = new MainViewModel(config, bt)
            {
                SendVoiceShortcutClickForTest = key => { clickCalls.Add(key); return true; }
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.True(vm.IsVoiceActive);
            Assert.True(vm.MappingVm.IsVoiceActive);
            Assert.Equal(["Win+H"], clickCalls);

            // Pure reset must NOT emit a second ClickToToggle tap.
            vm.ResetVoiceState();
            Assert.False(vm.IsVoiceActive);
            Assert.False(vm.MappingVm.IsVoiceActive);
            Assert.Equal(0f, vm.CurrentAudioLevel);
            Assert.Equal(1, bt.ResetVoiceStateCount);
            Assert.Equal(["Win+H"], clickCalls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ResetVoiceState_HoldToTalk_ReleasesHeldShortcutAndClearsLocalState()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-reset-hold-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WeChatInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "Ctrl+F5";
            });
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var downCalls = new List<string>();
            var upCalls = new List<string>();
            using var vm = new MainViewModel(config, bt)
            {
                SendVoiceShortcutDownForTest = key => { downCalls.Add(key); return true; },
                SendVoiceShortcutUpForTest = key => { upCalls.Add(key); return true; }
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.True(vm.IsVoiceActive);
            Assert.Equal(["Ctrl+F5"], downCalls);
            Assert.Empty(upCalls);

            // Resetting during HoldToTalk must still release the held shortcut.
            vm.ResetVoiceState();
            Assert.False(vm.IsVoiceActive);
            Assert.False(vm.MappingVm.IsVoiceActive);
            Assert.Equal(1, bt.ResetVoiceStateCount);
            Assert.Equal(["Ctrl+F5"], upCalls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void GattButtonEvent_RoutesVendorTvButtonsThroughMappingAndRecordsGattCaptureSource()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-gatt-tv-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.VolumeUp,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.VolumeUp }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Power,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.LockScreen }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action));
            bt.RaiseGattButtonEvent(addr, RemoteButton.VolumeUp, true);
            bt.RaiseGattButtonEvent(addr, RemoteButton.VolumeUp, false);
            bt.RaiseGattButtonEvent(addr, RemoteButton.Power, true);
            bt.RaiseGattButtonEvent(addr, RemoteButton.Power, false);

            Assert.Equal([ButtonAction.VolumeUp, ButtonAction.LockScreen], executed);
            Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, device.OrdinaryButtonCapture);
            Assert.True(device.OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.Gatt));
            Assert.Contains("GATT", device.OrdinaryButtonCaptureSummary);

            // GATT TV-control buttons must not mask a silent or truncated ETW ordinary-button state.
            device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.EtwStreamSilent;
            bt.RaiseGattButtonEvent(addr, RemoteButton.Mute, true);
            bt.RaiseGattButtonEvent(addr, RemoteButton.Mute, false);
            Assert.Equal(OrdinaryButtonCaptureStatus.EtwStreamSilent, device.OrdinaryButtonCapture);

            // Once ordinary buttons are decoded via ETW/HID, the summary reflects the combined sources.
            device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Decoded;
            device.OrdinaryButtonCaptureSources |= OrdinaryButtonCaptureSource.Etw;
            Assert.Contains("ETW", device.OrdinaryButtonCaptureSummary);
            Assert.Contains("GATT", device.OrdinaryButtonCaptureSummary);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WinRtBluetoothManager_HandleVendorTvControlPacketForTest_EmitsGattButtonEventForValidPayloads()
    {
        const ulong addr = 0x112233445566;
        using var manager = new RemoteBuddy.Platform.Windows.Bluetooth.WinRtBluetoothManager();
        var received = new List<(ulong Address, RemoteButton Button, bool IsDown)>();
        manager.GattButtonEvent += (a, b, down) => received.Add((a, b, down));

        Assert.True(manager.HandleVendorTvControlPacketForTest([0x00, 0x00, 0x1A], addr));
        Assert.True(manager.HandleVendorTvControlPacketForTest([0x01, 0x00, 0x1A], addr));
        Assert.True(manager.HandleVendorTvControlPacketForTest([0x00, 0x00, 0xB2], addr));
        Assert.False(manager.HandleVendorTvControlPacketForTest([0x00, 0x00, 0xFF], addr));
        Assert.False(manager.HandleVendorTvControlPacketForTest([0x00, 0x00], addr));

        (ulong Address, RemoteButton Button, bool IsDown)[] expected =
        [
            (addr, RemoteButton.Power, true),
            (addr, RemoteButton.Power, false),
            (addr, RemoteButton.Input, true)
        ];
        Assert.Equal(expected, received);
    }

    private sealed class FakeExplicitFocus : IAppComposerFocus
    {
        public AppFocusTarget? Target { get; set; }
        public TaskCompletionSource<AppFocusResult> Completion { get; set; } = new();
        public AppFocusTarget? Capture(IReadOnlyDictionary<string, bool>? enabledIntegrations) => null;
        public AppFocusTarget? CaptureForegroundForExplicitFocus() => Target;
        public bool IsForeground(AppFocusTarget target) => true;
        public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken) => Completion.Task;
    }
}
