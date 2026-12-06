// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Pages;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Audio;
using Xunit;

namespace RemoteBuddy.Tests;

[Collection("AppLogger")]
public class DiagnosticCopyTests : IDisposable
{
    private readonly string _tempLogDir;

    public DiagnosticCopyTests()
    {
        _tempLogDir = Path.Combine(Path.GetTempPath(), "VIB_DiagTests_" + Guid.NewGuid().ToString("N"));
        AppLogger.ResetForTesting();
        AppLogger.Initialize(_tempLogDir);
    }

    public void Dispose()
    {
        AppLogger.ResetForTesting();
        try
        {
            if (Directory.Exists(_tempLogDir))
            {
                Directory.Delete(_tempLogDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class StubBluetoothManager : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected { get; set; }
        public bool IsReady { get; set; }
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName { get; set; } = string.Empty;
        public ulong ConnectedDeviceAddress { get; set; }
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation { get; set; }
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public IReadOnlyCollection<ulong> ConnectedDeviceAddresses =>
            IsConnected && ConnectedDeviceAddress != 0 ? [ConnectedDeviceAddress] : [];

        public RemoteDeviceInformation? GetDeviceInformation(ulong address) =>
            ConnectedDeviceInformation?.BluetoothAddress == address ? ConnectedDeviceInformation : null;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged { add { } remove { } }
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(false);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }

    private sealed class RecordingBluetoothManager : IBluetoothManager
    {
        public HashSet<ulong> ConnectedAddresses { get; } = [];
        public HashSet<ulong> ReadyAddresses { get; } = [];
        public List<ulong[]> AutoReconnectTargetHistory { get; } = [];
        public List<ulong> ConnectCalls { get; } = [];
        public int DisconnectCalls { get; private set; }
        public int StopScanningCalls { get; private set; }

        public bool IsScanning => false;
        public bool IsConnected => ConnectedAddresses.Count > 0;
        public bool IsReady => ReadyAddresses.Count > 0;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => ConnectedDeviceAddress != 0 ? $"Remote-{ConnectedDeviceAddress:X}" : string.Empty;
        public ulong ConnectedDeviceAddress => ConnectedAddresses.FirstOrDefault();
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public IReadOnlyCollection<ulong> ConnectedDeviceAddresses => ConnectedAddresses.ToArray();
        public bool IsDeviceReady(ulong address) => ReadyAddresses.Contains(address);

        public void SeedConnected(ulong address)
        {
            ConnectedAddresses.Add(address);
            ReadyAddresses.Add(address);
        }

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void StartScanning() { }
        public void StopScanning() => StopScanningCalls++;
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }

        public void SetAutoReconnectTargets(IEnumerable<ulong> addresses) =>
            AutoReconnectTargetHistory.Add(addresses.ToArray());

        public Task<bool> ConnectAsync(ulong bluetoothAddress)
        {
            ConnectCalls.Add(bluetoothAddress);
            ConnectedAddresses.Add(bluetoothAddress);
            ReadyAddresses.Add(bluetoothAddress);
            ConnectionStatusChanged?.Invoke(bluetoothAddress, true, $"Remote-{bluetoothAddress:X}");
            return Task.FromResult(true);
        }

        public void Disconnect()
        {
            DisconnectCalls++;
            var previous = ConnectedAddresses.ToArray();
            ConnectedAddresses.Clear();
            ReadyAddresses.Clear();
            foreach (ulong addr in previous)
            {
                ConnectionStatusChanged?.Invoke(addr, false, $"Remote-{addr:X}");
            }
        }

        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }

    [Theory]
    [InlineData(@"App launch path='D:\Private Folder\Editor.exe', status=OK")]
    [InlineData(@"Worker failed at \\host\share\private.json")]
    [InlineData(@"HID\VID_18D1&PID_9450\AABBCCDDEEFF")]
    [InlineData("device=0xAABBCCDDEEFF (AA:BB:CC:DD:EE:FF)")]
    [InlineData("container=48727992-a52f-49fe-9b53-1ddc6197df2e")]
    [InlineData("Args: [--chromecast-worker random-pipe 100 eyJ0ZXN0IjoxfQ==]")]
    [InlineData("G9N9N ETW unrecognized notification: addr=0xAABBCCDDEEFF, len=4, hex=DEADBEEF")]
    public void ExportedLogLine_PreservesOriginalLineVerbatim(string line)
    {
        var snapshot = new WindowsDiagnosticSnapshot(
            "app", "Windows", "x64", false, false, 0, "", "", "", "", "", "", "", "", true, true, "", null);
        Assert.Contains(line, snapshot.BuildClipboardText([line]));
    }

    [Fact]
    public void ExportedSummary_IncludesFullLogPath()
    {
        var snapshot = new WindowsDiagnosticSnapshot(
            "app", "Windows", "x64", false, false, 0, "", "", "", "", "", "", "", "", true, true,
            @"D:\Private Logs\RemoteBuddy\app.log", null);

        string summary = snapshot.BuildSummary();
        Assert.Contains(@"Log File: D:\Private Logs\RemoteBuddy\app.log", summary);
    }

    [Fact]
    public void AppLogger_GetRecentLogLines_CapsAt300LinesInChronologicalOrder()
    {
        for (int i = 1; i <= 350; i++)
        {
            AppLogger.Info($"DiagEntry-{i:D3}", "TestComp");
        }

        var lines = AppLogger.GetRecentLogLines();
        Assert.Equal(AppLogger.DiagnosticLogLineLimit, lines.Count);
        Assert.Contains("DiagEntry-051", lines[0]);
        Assert.Contains("DiagEntry-350", lines[^1]);
    }

    [Fact]
    public void LocalAndCopiedLogsKeepRemoteControlBytesButExcludeTypingAndAudioSamples()
    {
        var input = RemoteBuddy.Platform.Windows.Input.HidDeviceReader.FormatDiagnosticReport(
            [2, 0x21, 2], RemoteModelType.T1Remote);
        var keyboard = RemoteBuddy.Platform.Windows.Input.HidDeviceReader.FormatDiagnosticReport(
            [1, 0, 0, 4, 5, 6, 0, 0, 0], RemoteModelType.T1Remote);
        var sync = RemoteBuddy.Platform.Windows.Bluetooth.WinRtBluetoothManager.FormatControlDiagnostic(
            [0x0A, 0, 0, 42, 0xDE, 0xAD, 6]);
        AppLogger.Info($"remote=0xAABBCCDDEEFF{input}");
        AppLogger.Info($"keyboard report length=9{keyboard}");
        AppLogger.Info(sync);

        var snapshot = new WindowsDiagnosticSnapshot(
            "app", "Windows", "x64", false, false, 0, "", "", "", "", "", "", "", "", true, true, "", null);
        foreach (string text in new[] { File.ReadAllText(AppLogger.CurrentLogFilePath), snapshot.BuildClipboardText() })
        {
            Assert.Contains("remote=0xAABBCCDDEEFF report=022102", text);
            Assert.Contains("frame=42", text);
            Assert.DoesNotContain("010000040506", text);
            Assert.DoesNotContain("DEAD", text);
        }
    }

    [Fact]
    public void MappingDiagnosticsKeepAppIdentityWithoutPersistingTheForegroundPath()
    {
        var config = new ConfigService(Path.Combine(_tempLogDir, "config.json"));
        using var vm = new MainViewModel(config, new StubBluetoothManager());
        var remote = new RemoteDevice { BluetoothAddress = 0xAABBCCDDEEFF };
        const string path = @"C:\Users\PrivateAccount\AppData\Editor.exe";
        var foreground = new ForegroundApplication(123, path, "Example.Editor", 0);
        vm.LogMappingResolution(remote, RemoteButton.Menu, MainViewModel.InputSource.RawInput, foreground, null, false);

        var snapshot = new WindowsDiagnosticSnapshot(
            "app", "Windows", "x64", false, false, 0, "", "", "", "", "", "", "", "", true, true, "", null);
        foreach (string text in new[] { File.ReadAllText(AppLogger.CurrentLogFilePath), snapshot.BuildClipboardText() })
        {
            Assert.Contains("foregroundExe=Editor.exe, foregroundPfn=Example.Editor", text);
            Assert.DoesNotContain("PrivateAccount", text);
        }
    }

    [Fact]
    public void DiagnosticCopy_PreservesPreviousProcessAndRotatedEvidenceAfterNewEntry()
    {
        AppLogger.Initialize(_tempLogDir, maxSizeBytes: 1200);
        const string evidence = "addr=0xAABBCCDDEEFF button=Menu report=022102";
        AppLogger.Info(evidence);
        AppLogger.Info(new string('x', 1200));
        AppLogger.Info("Before restart");
        Assert.Contains(evidence, File.ReadAllText(Path.Combine(_tempLogDir, "app.1.log")));
        AppLogger.ResetForTesting();
        AppLogger.Initialize(_tempLogDir);
        AppLogger.Info("After restart");

        var snapshot = new WindowsDiagnosticSnapshot(
            "app", "Windows", "x64", false, false, 0, "", "", "", "", "", "", "", "", true, true, "", null);
        var copied = snapshot.BuildClipboardText();
        Assert.Contains(evidence, copied);
        Assert.True(copied.IndexOf(evidence, StringComparison.Ordinal) <
                    copied.IndexOf("After restart", StringComparison.Ordinal));
    }

    [Fact]
    public void AboutViewModel_CopyDiagnosticSummary_WritesSummaryAndRecentLogsAndAuditLog()
    {
        AppLogger.Info(@"Initialized path C:\Users\tester\AppData\Roaming\RemoteBuddy\logs\app.log", "Startup");
        var snapshot = new WindowsDiagnosticSnapshot(
            AppVersion: "v26.11.25.100",
            OsVersion: "Microsoft Windows NT 10.0.26100.0",
            Architecture: "x64 (64位)",
            IsAdministrator: false,
            RemoteConnected: true,
            ConnectedRemoteCount: 1,
            RemoteModel: "XiaomiRC003/ARN9",
            VirtualMicrophoneStatus: "Ready",
            CableOutputStatus: "Ready",
            EtwCaptureStatus: "RunningInProcess",
            VoiceTool: "WeChatInput",
            VoiceTriggerMode: "HoldToTalk",
            VoiceShortcutName: "Ctrl+F5",
            PreferredAudioInput: "CABLE Output",
            RuntimeLogEnabled: true,
            RuntimeLogAvailable: true,
            RuntimeLogPath: @"C:\Users\tester\AppData\Roaming\RemoteBuddy\logs\app.log",
            RuntimeLogSizeBytes: 2048,
            GeneratedAt: new DateTimeOffset(2026, 11, 25, 0, 47, 0, TimeSpan.Zero));

        string? copiedPayload = null;
        var vm = new AboutViewModel(
            config: null,
            fetchRelease: _ => Task.FromCanceled<App.Services.WindowsRelease>(new CancellationToken(true)),
            diagnosticSnapshotProvider: () => snapshot,
            clipboardWriter: text => copiedPayload = text);

        vm.CopyDiagnosticSummaryCommand.Execute(null);

        Assert.NotNull(copiedPayload);
        Assert.Contains("### Remote Buddy 运行环境与诊断信息 / Runtime Diagnostics", copiedPayload);
        Assert.Contains("v26.11.25.100", copiedPayload);
        Assert.Contains("XiaomiRC003/ARN9", copiedPayload);
        Assert.Contains("2 KB", copiedPayload);
        Assert.Contains("### 最近运行日志 / Recent Runtime Log", copiedPayload);
        Assert.Contains("Initialized path", copiedPayload);
        Assert.True(vm.HasDiagnosticCopyStatus);
        Assert.Contains("已复制诊断信息", vm.DiagnosticCopyStatus);

        string logContent = File.ReadAllText(AppLogger.CurrentLogFilePath);
        Assert.Contains("ABOUT DIAGNOSTICS copied app_version=v26.11.25.100", logContent);
    }

    [Fact]
    public void AboutViewModel_CopyDiagnosticSummary_SurfacesClipboardErrorGracefully()
    {
        var vm = new AboutViewModel(
            config: null,
            fetchRelease: _ => Task.FromCanceled<App.Services.WindowsRelease>(new CancellationToken(true)),
            diagnosticSnapshotProvider: null,
            clipboardWriter: _ => throw new InvalidOperationException("clipboard busy"));

        vm.CopyDiagnosticSummaryCommand.Execute(null);

        Assert.True(vm.HasDiagnosticCopyStatus);
        Assert.Contains("复制诊断信息失败", vm.DiagnosticCopyStatus);
        Assert.Contains("clipboard busy", vm.DiagnosticCopyStatus);
    }

    [Fact]
    public void MainViewModel_BuildDiagnosticSnapshot_IncludesDeviceNameAndHardwareModel()
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"diag-mvm-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0xC05D39F86E0C;
            var config = new ConfigService(configPath);
            config.Current.SelectedDeviceId = "dev1";
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "dev1",
                BluetoothAddress = addr,
                Name = "Living Room Personal Secret Name",
                ModelType = RemoteModelType.XiaomiRC003
            });

            var bt = new StubBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = addr,
                ConnectedDeviceName = "Living Room Personal Secret Name",
                ConnectedDeviceInformation = new RemoteDeviceInformation(addr)
                {
                    ModelNumber = "ARN9",
                    FirmwareRevision = "1.2.3"
                }
            };

            using var mvm = new MainViewModel(config, bt);
            var snapshot = mvm.BuildDiagnosticSnapshot();
            string text = snapshot.BuildSummary();

            Assert.True(snapshot.RemoteConnected);
            Assert.Contains("XiaomiRC003/ARN9 fw=1.2.3", snapshot.RemoteModel);
            Assert.Contains("name='Living Room Personal Secret Name'", text);
            Assert.Contains("addr=0xC05D39F86E0C", text);
            Assert.Contains("manufacturer=", text);
            Assert.Contains("hid=", text);
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [Fact]
    public void MainViewModel_BuildDiagnosticSnapshot_IncludesExtendedTroubleshootingContextAndExcludesSnippets()
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"diag-ext-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514CA28D;
            var config = new ConfigService(configPath);
            config.Current.SelectedDeviceId = "g9";
            config.Current.Language = "en-US";
            config.Current.ColorMode = ColorMode.Dark;
            config.Current.HasCompletedOnboarding = false;
            config.Current.HasSkippedOnboarding = true;
            config.Current.VoiceAutoStopMinutes = 10;
            config.Current.AppIntegrations["antigravity"] = true;
            config.Current.AppIntegrations["chatgpt"] = false;
            config.Current.AppIntegrations["vscode"] = true;
            config.Current.InputTool = new InputToolConfig
            {
                Tool = TargetInputTool.DoubaoInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "RAlt"
            };

            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk,
                OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Decoded,
                OrdinaryButtonCaptureSources = OrdinaryButtonCaptureSource.Etw,
                ApplicationButtonProfiles =
                [
                    new ApplicationButtonProfile { ExecutablePath = @"C:\Apps\Editor.exe" }
                ],
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction
                        {
                            Action = ButtonAction.TextSnippet,
                            Text = "CONFIDENTIAL_USER_PHRASE_CONTENT"
                        }
                    }
                ]
            };
            config.Current.Devices.Add(device);

            var bt = new StubBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = addr,
                ConnectedDeviceName = "Chromecast Remote"
            };

            using var mvm = new MainViewModel(config, bt);
            var snapshot = mvm.BuildDiagnosticSnapshot();
            string summary = snapshot.BuildSummary();
            string audit = snapshot.BuildAuditLog();

            Assert.True(snapshot.SystemUptimeSeconds >= 0);
            Assert.Equal("en-US", snapshot.AppLanguage);
            Assert.Equal("Dark", snapshot.ColorMode);
            Assert.False(snapshot.OnboardingCompleted);
            Assert.True(snapshot.OnboardingSkipped);
            Assert.Equal(1, snapshot.SavedRemoteCount);
            Assert.Equal("g9", snapshot.SelectedRemoteId);
            Assert.True(snapshot.VoiceUsesUsbIp);
            Assert.Equal(10, snapshot.VoiceAutoStopMinutes);
            Assert.Equal(["antigravity", "vscode"], snapshot.EnabledAppIntegrations);
            Assert.Equal(1, snapshot.ApplicationButtonProfileCount);

            Assert.Contains("System Uptime:", summary);
            Assert.Contains("en-US / Dark", summary);
            Assert.Contains("已跳过 (Skipped)", summary);
            Assert.Contains("Saved Remotes: 1 (selected=g9)", summary);
            Assert.Contains("BthPort Registry:", summary);
            Assert.Contains("USB/IP Virtual Keyboard:", summary);
            Assert.Contains("Voice Key Hook: installed=False, t1SearchGuard=False", summary);
            Assert.Contains("Voice Key Hook: installed=False, t1SearchGuard=False, browserHomeGuard=False", summary);
            Assert.Contains("RAlt (temporary=none, usbIp=True)", summary);
            Assert.Contains("Voice Auto-Stop: 10 min", summary);
            Assert.Contains("App Integrations: antigravity, vscode", summary);
            Assert.Contains("Per-App Mapping Profiles: 1", summary);
            Assert.Contains("Settings Health: save_failed=False", summary);
            Assert.Contains("voiceMode=HoldToTalk", summary);
            Assert.Contains("buttonCapture=Decoded", summary);
            Assert.Contains("captureSources=Etw", summary);
            Assert.DoesNotContain("CONFIDENTIAL_USER_PHRASE_CONTENT", summary);

            Assert.Contains("voice_tool=DoubaoInput", audit);
            Assert.Contains("voice_key=RAlt", audit);
            Assert.Contains("bthport=", audit);
            Assert.Contains("usb_keyboard=", audit);
            Assert.Contains("save_failed=False", audit);
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [Fact]
    public void AppLogger_SetEnabledFalse_StopsExportingPriorInMemoryOrDiskLogs()
    {
        AppLogger.Info("Prior line before disable", "TestComp");
        Assert.NotEmpty(AppLogger.GetRecentLogLines());

        AppLogger.SetEnabled(false);
        Assert.Empty(AppLogger.GetRecentLogLines());

        string? copiedPayload = null;
        var vm = new AboutViewModel(
            config: null,
            fetchRelease: _ => Task.FromCanceled<App.Services.WindowsRelease>(new CancellationToken(true)),
            diagnosticSnapshotProvider: null,
            clipboardWriter: text => copiedPayload = text);

        vm.CopyDiagnosticSummaryCommand.Execute(null);

        Assert.NotNull(copiedPayload);
        Assert.DoesNotContain("Prior line before disable", copiedPayload);
        Assert.DoesNotContain("### 最近运行日志 / Recent Runtime Log", copiedPayload);
    }

    [Fact]
    public void AboutPage_AtMinimumWindowWidth_DoesNotClipDiagnosticButtons()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var resources = new System.Windows.ResourceDictionary
                {
                    ["PrimaryTextBrush"] = System.Windows.Media.Brushes.White,
                    ["SecondaryTextBrush"] = System.Windows.Media.Brushes.Gray,
                    ["CardBackgroundBrush"] = System.Windows.Media.Brushes.Black,
                    ["BorderColorBrush"] = System.Windows.Media.Brushes.DarkGray,
                    ["StringToVisibilityConverter"] = new App.Converters.StringToVisibilityConverter(),
                    ["BoolToVisibilityConverter"] = new App.Converters.BoolToVisibilityConverter()
                };

                var vm = new AboutViewModel(
                    config: null,
                    fetchRelease: _ => Task.FromCanceled<App.Services.WindowsRelease>(new CancellationToken(true)));
                var page = new AboutPage(resources) { DataContext = vm };

                // MainWindow MinWidth=880 minus 230px sidebar, 52px content margin, and window chrome ≈ 580px.
                const double minContentWidth = 580;
                page.Measure(new System.Windows.Size(minContentWidth, 720));
                page.Arrange(new System.Windows.Rect(0, 0, minContentWidth, 720));
                page.UpdateLayout();

                Assert.True(page.OpenLogFolderButton.RenderSize.Width >= 150,
                    $"Expected OpenLogFolderButton width >= 150, got {page.OpenLogFolderButton.RenderSize.Width}");
                Assert.True(page.CopyDiagnosticSummaryButton.RenderSize.Width >= 150,
                    $"Expected CopyDiagnosticSummaryButton width >= 150, got {page.CopyDiagnosticSummaryButton.RenderSize.Width}");
                Assert.True(page.CopyDiagnosticSummaryButton.RenderSize.Width + 0.5 >= page.CopyDiagnosticSummaryButton.DesiredSize.Width,
                    "CopyDiagnosticSummaryButton was clipped below its desired width.");
                Assert.True(page.OpenNewRemoteProbeButton.RenderSize.Width + 0.5 >= page.OpenNewRemoteProbeButton.DesiredSize.Width,
                    "OpenNewRemoteProbeButton was clipped below its desired width.");
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void AboutViewModel_OpenNewRemoteProbe_AndMainViewModel_SuspendResumeLifecycle()
    {
        bool probeRequested = false;
        var about = new AboutViewModel(
            config: null,
            fetchRelease: _ => Task.FromCanceled<App.Services.WindowsRelease>(new CancellationToken(true)),
            openNewRemoteProbe: () => probeRequested = true);

        about.OpenNewRemoteProbeCommand.Execute(null);
        Assert.True(probeRequested);

        string configPath = Path.Combine(Path.GetTempPath(), $"probe-suspend-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            config.Current.Devices.Add(new RemoteDevice { Name = "Chromecast Remote", BluetoothAddress = 0x112233445566 });
            var bt = new RecordingBluetoothManager();
            bt.SeedConnected(0x112233445566);

            using var mvm = new MainViewModel(config, bt);
            Assert.False(mvm.IsNewRemoteProbeActive);

            mvm.SuspendForNewRemoteProbe();
            Assert.True(mvm.IsNewRemoteProbeActive);
            Assert.Equal(1, bt.DisconnectCalls);
            Assert.Equal(1, bt.StopScanningCalls);
            Assert.False(bt.IsDeviceReady(0x112233445566));
            Assert.Empty(bt.AutoReconnectTargetHistory[^1]);

            mvm.ResumeAfterNewRemoteProbe(IntPtr.Zero);
            Assert.False(mvm.IsNewRemoteProbeActive);
            Assert.Equal([0x112233445566UL], bt.AutoReconnectTargetHistory[^1]);
            Assert.Equal([0x112233445566UL], bt.ConnectCalls);
            Assert.True(bt.IsDeviceReady(0x112233445566));
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [Fact]
    public void RunWithProbeSuspension_RestoresMainAppAndReconnectsWhenConstructionThrows()
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"probe-throw-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            config.Current.Devices.Add(new RemoteDevice { Name = "Chromecast Remote", BluetoothAddress = 0x112233445566 });
            var bt = new RecordingBluetoothManager();
            bt.SeedConnected(0x112233445566);

            using var mvm = new MainViewModel(config, bt);

            Assert.Throws<InvalidOperationException>(() =>
                RemoteBuddy.App.App.RunWithProbeSuspension(
                    mvm,
                    () => throw new InvalidOperationException("boom"),
                    () => IntPtr.Zero));

            Assert.False(mvm.IsNewRemoteProbeActive);
            Assert.Equal(1, bt.DisconnectCalls);
            Assert.Equal([0x112233445566UL], bt.AutoReconnectTargetHistory[^1]);
            Assert.Equal([0x112233445566UL], bt.ConnectCalls);
            Assert.True(bt.IsDeviceReady(0x112233445566));

            // Conditional recovery: if caller was already suspended, throwing inside runProbe
            // must not prematurely clear the outer suspension.
            mvm.SuspendForNewRemoteProbe();
            Assert.Throws<InvalidOperationException>(() =>
                RemoteBuddy.App.App.RunWithProbeSuspension(
                    mvm,
                    () => throw new InvalidOperationException("nested boom"),
                    () => IntPtr.Zero));
            Assert.True(mvm.IsNewRemoteProbeActive);

            mvm.ResumeAfterNewRemoteProbe(IntPtr.Zero);
            Assert.False(mvm.IsNewRemoteProbeActive);
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [Fact]
    public void ProbeLaunchedFromOnboarding_DefersSavedRemoteReconnectUntilOnboardingCloses_AndReconnectsSelectedDevice()
    {
        const ulong savedAddr = 0x112233445566;
        const ulong onboardingAddr = 0xAABBCCDDEEFF;
        string configPath = Path.Combine(Path.GetTempPath(), $"probe-onboarding-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            config.Current.Devices.Add(new RemoteDevice { Name = "Remote A", BluetoothAddress = savedAddr });
            var bt = new RecordingBluetoothManager();
            bt.SeedConnected(savedAddr);

            using var mvm = new MainViewModel(config, bt);
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly);
            mvm.ActiveOnboardingVm = onboarding;

            // Launch probe twice while onboarding has SelectedDevice == null
            mvm.SuspendForNewRemoteProbe();
            mvm.ResumeAfterNewRemoteProbe(IntPtr.Zero);
            Assert.False(mvm.IsNewRemoteProbeActive);
            Assert.Equal(1, bt.DisconnectCalls);
            Assert.Empty(bt.ConnectCalls);
            Assert.False(onboarding.IsDeviceConnected);

            mvm.SuspendForNewRemoteProbe();
            mvm.ResumeAfterNewRemoteProbe(IntPtr.Zero);
            Assert.Empty(bt.ConnectCalls);
            Assert.False(onboarding.IsDeviceConnected);

            // Closing onboarding must restore auto-reconnect targets and reconnect deferred Remote A
            onboarding.Dispose();
            mvm.ActiveOnboardingVm = null;
            Assert.Equal([savedAddr], bt.AutoReconnectTargetHistory[^1]);
            Assert.Equal([savedAddr], bt.ConnectCalls);
            Assert.True(bt.IsDeviceReady(savedAddr));

            // Sub-case: onboarding has an already-connected SelectedDevice alongside saved Remote A
            bt.ConnectCalls.Clear();
            bt.SeedConnected(onboardingAddr);
            using var onboardingWithSelection = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = new RemoteDevice { Name = "Remote B", BluetoothAddress = onboardingAddr }
            };
            mvm.ActiveOnboardingVm = onboardingWithSelection;

            mvm.SuspendForNewRemoteProbe();
            mvm.ResumeAfterNewRemoteProbe(IntPtr.Zero);
            Assert.Equal([onboardingAddr], bt.ConnectCalls);
            Assert.True(bt.IsDeviceReady(onboardingAddr));
            Assert.False(bt.IsDeviceReady(savedAddr));

            onboardingWithSelection.Dispose();
            mvm.ActiveOnboardingVm = null;
            Assert.Equal([onboardingAddr, savedAddr], bt.ConnectCalls);
            Assert.True(bt.IsDeviceReady(savedAddr));
            Assert.True(bt.IsDeviceReady(onboardingAddr));
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }
}

[Collection("VirtualAudioAuditor")]
public class DiagnosticAudioSnapshotTests
{
    private sealed class MinimalBluetoothManager : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected => false;
        public bool IsReady => false;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => 0;
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged { add { } remove { } }
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(false);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }

    [Fact]
    public void BuildDiagnosticSnapshot_RefreshesLiveAudioAuditInsteadOfReadingStaleEnvironmentVm()
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"diag-audio-{Guid.NewGuid():N}.json");
        var prevDriver = VirtualAudioAuditor.StatusOverride;
        var prevCable = VirtualAudioAuditor.CableOutputOverride;
        try
        {
            var config = new ConfigService(configPath);
            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.Ready;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Active;

            using var mvm = new MainViewModel(config, new MinimalBluetoothManager());
            mvm.EnvironmentVm.DriverStatus = DriverReadinessStatus.Ready;
            mvm.EnvironmentVm.CableOutputStatus = CableOutputReadiness.Active;

            // Simulate user disabling CABLE Output in Windows Sound Settings without visiting Environment page.
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Disabled;

            var snapshot = mvm.BuildDiagnosticSnapshot();
            Assert.Equal("Ready", snapshot.VirtualMicrophoneStatus);
            Assert.Equal("Disabled", snapshot.CableOutputStatus);
            Assert.Equal(CableOutputReadiness.Disabled, mvm.EnvironmentVm.CableOutputStatus);
        }
        finally
        {
            VirtualAudioAuditor.StatusOverride = prevDriver;
            VirtualAudioAuditor.CableOutputOverride = prevCable;
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }
}
