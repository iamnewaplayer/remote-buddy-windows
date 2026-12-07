// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App;

public partial class App : Application
{
    private const string ShowWindowEventName = @"Local\RemoteBuddy.Windows.ShowWindow";

    private ConfigService? _configService;
    private MultiRemoteBluetoothManager? _bluetoothManager;
    private MainViewModel? _mainViewModel;
    private TrayMessageHost? _trayHost;
    private TrayMemoryManager? _memoryManager;
    private MainWindow? _mainWindow;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWait;
    private int _activeDialogCount;
    private bool _uiThemeApplied;
    private volatile bool _isExplicitExit;
    private volatile bool _isSystemShutdown;
    private volatile bool _isShuttingDown;

    internal MainViewModel? MainViewModel => _mainViewModel;
    internal nint BackgroundHostHwnd => _trayHost?.Handle ?? 0;
    internal bool IsSystemShutdown => _isSystemShutdown;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        if (e.Args is ["--release-smoke-test"])
        {
            // Keep this resource-only check from creating a real user profile
            // when OnExit logs the normal application shutdown.
            AppLogger.Initialize(isEnabled: false);
            RunReleaseSmokeTest();
            return;
        }

        bool isCaptureWorker = e.Args.FirstOrDefault() == "--chromecast-worker";
        bool noLogArg = e.Args.Any(a => string.Equals(a, "--no-log", StringComparison.OrdinalIgnoreCase));
        // Persist capture diagnostics only in the main process, which applies the live setting.
        bool loggingEnabled = !isCaptureWorker && !noLogArg && ConfigService.ReadDiagnosticLoggingEnabled();
        AppLogger.Initialize(isEnabled: loggingEnabled);
        AppLogger.Info($"=== Application Starting (PID: {Environment.ProcessId}, app_version={AboutViewModel.ResolveAppVersion()}) ===", "App");
        AppLogger.Info($"OS: {Environment.OSVersion}, SystemUptimeSeconds: {Environment.TickCount64 / 1000}, .NET Runtime: {Environment.Version}", "App");

        if (TryRunChromecastWorker(e.Args))
        {
            Shutdown();
            return;
        }

        var mutex = new Mutex(false, @"Local\RemoteBuddy.Windows.Main");
        bool elevationRelaunch = Array.Exists(e.Args, arg =>
            string.Equals(arg, BluetoothAdapterHelper.ElevationRelaunchArgument, StringComparison.OrdinalIgnoreCase));
        try
        {
            if (!mutex.WaitOne(elevationRelaunch ? TimeSpan.FromSeconds(15) : TimeSpan.Zero))
            {
                mutex.Dispose();
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var showEvent))
                    {
                        using (showEvent) showEvent.Set();
                    }
                }
                catch { }
                AppLogger.Info("Remote Buddy is already running in this Windows session; signaled window restore.", "App");
                Shutdown(0);
                return;
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous instance stopped without releasing ownership.
        }
        _instanceMutex = mutex;

        // Global unhandled exception handlers for diagnostic logging
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                AppLogger.Error("AppDomain UnhandledException", ex, "App");
            }
            else
            {
                AppLogger.Error($"AppDomain UnhandledException object: {args.ExceptionObject}", component: "App");
            }
            ReleaseKeysOnCrash();
            AppLogger.Flush();
        };

        DispatcherUnhandledException += (s, args) =>
        {
            AppLogger.Error("DispatcherUnhandledException encountered", args.Exception, "App");
            ReleaseKeysOnCrash();
            AppLogger.Flush();
        };

        TaskScheduler.UnobservedTaskException += (s, args) =>
        {
            AppLogger.Error("TaskScheduler UnobservedTaskException", args.Exception, "App");
            args.SetObserved();
        };

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        // Keep the background host alive when MainWindow is destroyed on minimize-to-tray
        // or when modal dialogs close.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SessionEnding += OnSessionEnding;

        RemoteBuddy.Platform.Windows.Audio.VirtualAudioAuditor.PrewarmEndpointCache();
        _configService = new ConfigService();
        AppLocalization.SetLanguage(_configService.Current.Language);
        _bluetoothManager = new MultiRemoteBluetoothManager(() => _configService.Current.VoiceAutoStopMinutes);
        _mainViewModel = new MainViewModel(_configService, _bluetoothManager);
        _mainViewModel.GeneralVm.ColorModeChanged += RefreshColorModeIfApplied;

        _memoryManager = new TrayMemoryManager(
            canTrimNow: CanTrimBackgroundMemory,
            releaseUiCaches: ReleaseBackgroundUiCaches,
            dispatcher: Dispatcher);

        // Create a lightweight hidden Win32 window for tray notifications, RawInput,
        // clipboard ownership, and OS broadcasts without instantiating WPF MainWindow.
        _trayHost = new TrayMessageHost(
            _mainViewModel,
            Dispatcher,
            onShowMainWindow: ShowOrRestoreMainWindow,
            onExitRequested: ExitApplication,
            onSystemSettingsChanged: OnSystemSettingsChanged,
            onSystemShutdownDetected: () => _isSystemShutdown = true,
            onSystemShutdownConfirmed: () =>
            {
                _isSystemShutdown = true;
                ExitApplication();
            },
            ensureUiThemeApplied: EnsureUiThemeApplied,
            onTransientWindowClosed: ScheduleTransientMemoryTrimIfIdle);

        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            _showWindowWait = ThreadPool.RegisterWaitForSingleObject(
                _showWindowEvent,
                (_, timedOut) =>
                {
                    if (timedOut) return;
                    try
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (Windows.OfType<OnboardingWindow>().FirstOrDefault(w => w.IsVisible) is { } wizard)
                            {
                                if (wizard.WindowState == WindowState.Minimized) wizard.WindowState = WindowState.Normal;
                                wizard.Activate();
                                return;
                            }
                            if (_configService?.Current.NeedsInitialOnboarding == false)
                            {
                                ShowOrRestoreMainWindow();
                            }
                        });
                    }
                    catch { }
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to register single-instance activation wait handle: {ex.Message}", "App");
        }

        _mainViewModel.RequestOpenWizard += ShowWizardWindow;
        _mainViewModel.RequestOpenNewRemoteProbe += owner => ShowNewRemoteProbeWindow(owner as Window);
        _mainViewModel.RefreshInputSources();

        OnboardingElevationDraft? draft = null;
        if (elevationRelaunch && BluetoothAdapterHelper.IsAdministrator())
        {
            string prefix = BluetoothAdapterHelper.OnboardingResumeArgumentPrefix;
            string? resume = e.Args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal));
            if (resume != null && Guid.TryParseExact(resume[prefix.Length..], "N", out Guid resumeId))
                draft = OnboardingElevationDraft.Consume(_configService.ConfigFilePath, resumeId);
        }

        bool showedInitialSetup = _configService.Current.NeedsInitialOnboarding;
        var startupWizardMode = GetStartupWizardMode(showedInitialSetup, draft?.Mode);
        if (showedInitialSetup)
        {
            AppLogger.Info("First-time setup detected: opening Onboarding wizard", "App");
            ShowWizardWindow(WizardMode.Full, draft is { Mode: WizardMode.Full } ? draft : null);
            if (_configService.Current.NeedsInitialOnboarding)
            {
                AppLogger.Info("First-time setup was not completed, shutting down application.", "App");
                ExitApplication();
                return;
            }
        }

        var savedDevices = _configService.Current.Devices
            .Where(d => d.BluetoothAddress != 0)
            .DistinctBy(d => d.BluetoothAddress)
            .ToArray();
        _bluetoothManager.SetAutoReconnectTargets(savedDevices.Select(d => d.BluetoothAddress));
        foreach (var device in savedDevices)
        {
            _bluetoothManager.SetDeviceVoiceSettings(device);
            if (!_bluetoothManager.IsDeviceReady(device.BluetoothAddress))
            {
                _ = _bluetoothManager.ConnectAsync(device.BluetoothAddress);
            }
        }

        if (!showedInitialSetup && startupWizardMode is { } resumedMode)
            ShowWizardWindow(resumedMode, draft);

        bool shouldShowMainWindow = !startMinimized || (showedInitialSetup && _configService.Current.HasSkippedOnboarding);
        if (shouldShowMainWindow)
        {
            ShowOrRestoreMainWindow();
        }
        else
        {
            _memoryManager.ScheduleTrim(TrayMemoryManager.MinimizedStartupTrimDelay);
        }

        _mainViewModel.ShowVoiceShortcutStartupNotice();
        _ = _mainViewModel.AboutVm.CheckForUpdateReminderAsync();
        AppLogger.Info("Application startup sequence completed successfully", "App");
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _isSystemShutdown = true;
    }

    internal void ShowOrRestoreMainWindow()
    {
        if (_isShuttingDown || _mainViewModel == null) return;

        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                Dispatcher.BeginInvoke(ShowOrRestoreMainWindow);
            }
            return;
        }

        if (_configService?.Current.NeedsInitialOnboarding == true)
        {
            if (Windows.OfType<OnboardingWindow>().FirstOrDefault(w => w.IsVisible) is { } wizard)
            {
                if (wizard.WindowState == WindowState.Minimized) wizard.WindowState = WindowState.Normal;
                wizard.Activate();
            }
            return;
        }

        _memoryManager?.CancelPendingTrim();
        EnsureUiThemeApplied();

        if (_mainWindow == null)
        {
            var window = new MainWindow { DataContext = _mainViewModel };
            Volatile.Write(ref _mainWindow, window);
            MainWindow = window;
            _mainViewModel.IsMainWindowOpen = true;
            window.Closed += OnMainWindowClosed;
        }

        _mainWindow.RestoreWindow();
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not MainWindow window) return;
        window.Closed -= OnMainWindowClosed;

        if (ReferenceEquals(_mainWindow, window))
        {
            Volatile.Write(ref _mainWindow, null);
            if (ReferenceEquals(MainWindow, window))
            {
                MainWindow = null;
            }
            if (_mainViewModel != null)
            {
                _mainViewModel.IsMainWindowOpen = false;
            }
        }

        if (window.ShouldExitOnClose || _isExplicitExit || _isSystemShutdown)
        {
            ExitApplication();
        }
        else
        {
            _memoryManager?.ScheduleTrim(TrayMemoryManager.WindowClosedTrimDelay);
        }
    }

    internal void ExitApplication()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        _isExplicitExit = true;
        _memoryManager?.CancelPendingTrim();

        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                Dispatcher.BeginInvoke(CompleteShutdownOnUi);
            }
            return;
        }

        CompleteShutdownOnUi();
    }

    private void CompleteShutdownOnUi()
    {
        _mainViewModel?.CommonPhraseInserterForTest.RestorePendingClipboard();

        if (_mainWindow is { } mw)
        {
            mw.IsExplicitExit = true;
            try { mw.Close(); } catch { }
        }

        if (!Dispatcher.HasShutdownStarted)
        {
            Shutdown();
        }
    }

    private bool CanTrimBackgroundMemory() =>
        !_isExplicitExit &&
        !_isShuttingDown &&
        !_isSystemShutdown &&
        Volatile.Read(ref _mainWindow) == null &&
        Volatile.Read(ref _activeDialogCount) == 0 &&
        _trayHost is { HasTransientWindowsOpen: false } &&
        _mainViewModel is { IsVoiceActive: false };

    private void ReleaseBackgroundUiCaches()
    {
        _mainViewModel?.MappingVm.ReleaseUiCaches();
    }

    private void ScheduleTransientMemoryTrimIfIdle()
    {
        if (!_isShuttingDown && Volatile.Read(ref _mainWindow) == null && Volatile.Read(ref _activeDialogCount) == 0)
        {
            _memoryManager?.ScheduleTrim(TrayMemoryManager.TransientWindowClosedTrimDelay);
        }
    }

    internal void EnsureUiThemeApplied()
    {
        if (_uiThemeApplied || _configService == null) return;
        _uiThemeApplied = true;
        RemoteBuddy.App.Resources.UiTheme.Apply(this, _configService.Current.ColorMode);
    }

    internal static WizardMode? GetStartupWizardMode(bool needsInitialSetup, WizardMode? draftMode) =>
        needsInitialSetup ? WizardMode.Full :
        draftMode is WizardMode.Full or WizardMode.Integration ? draftMode : null;

    private void ShowWizardWindow(WizardMode mode) => ShowWizardWindow(mode, null);

    private void ShowWizardWindow(WizardMode mode, OnboardingElevationDraft? draft)
    {
        if (_configService == null || _bluetoothManager == null || _mainViewModel == null) return;

        AppLogger.Info($"Showing wizard dialog window: Mode={mode}", "App");
        _memoryManager?.CancelPendingTrim();
        EnsureUiThemeApplied();
        Interlocked.Increment(ref _activeDialogCount);

        var onboardingVm = new OnboardingViewModel(_configService, _bluetoothManager, mode);
        if (draft != null) onboardingVm.ResumeAfterElevation(draft);
        _mainViewModel.ActiveOnboardingVm = onboardingVm;

        var onboardingWin = new OnboardingWindow { DataContext = onboardingVm };
        if (_mainWindow is { IsVisible: true } activeMain)
        {
            onboardingWin.Owner = activeMain;
        }

        onboardingVm.RequestClose += () => onboardingWin.Close();
        try
        {
            onboardingWin.ShowDialog();
            AppLogger.Info($"Wizard dialog closed. Mode={mode}, HasCompletedOnboarding={_configService.Current.HasCompletedOnboarding}", "App");
        }
        finally
        {
            Interlocked.Decrement(ref _activeDialogCount);
            onboardingVm.Dispose();
            _mainViewModel.ActiveOnboardingVm = null;
            _bluetoothManager.SetAutoReconnectTargets(_configService.Current.Devices.Select(d => d.BluetoothAddress));
            _mainViewModel.DevicesVm.Reload();
            _mainViewModel.IntegrationsVm.Reload();
            _mainViewModel.MappingVm.LoadMappings();
            _mainViewModel.GeneralVm.RefreshState();
            _mainViewModel.UpdateVoiceKeyGuard();
            ScheduleTransientMemoryTrimIfIdle();
        }
    }

    internal void ShowNewRemoteProbeWindow(Window? owner = null)
    {
        if (_mainViewModel == null) return;
        if (Windows.OfType<NewRemoteProbeWindow>().Any(w => w.IsVisible)) return;

        AppLogger.Info("Opening Detect New Remote probe wizard", "App");
        _memoryManager?.CancelPendingTrim();
        EnsureUiThemeApplied();
        Interlocked.Increment(ref _activeDialogCount);
        try
        {
            RunWithProbeSuspension(
                _mainViewModel,
                runProbe: () =>
                {
                    WindowsNewRemoteProbeBackend? backend = null;
                    NewRemoteProbeViewModel? probeVm = null;
                    try
                    {
                        backend = new WindowsNewRemoteProbeBackend();
                        probeVm = new NewRemoteProbeViewModel(
                            backend,
                            AboutViewModel.ResolveAppVersion(),
                            Environment.Is64BitProcess ? "x64" : "x86");
                        backend = null;

                        var probeWin = new NewRemoteProbeWindow { DataContext = probeVm };
                        var effectiveOwner = owner ?? (_mainWindow is { IsVisible: true } ? _mainWindow : null);
                        if (effectiveOwner != null)
                        {
                            probeWin.Owner = effectiveOwner;
                        }

                        probeVm.RequestClose += () => probeWin.Close();
                        probeWin.ShowDialog();
                    }
                    finally
                    {
                        probeVm?.StopAll();
                        probeVm?.Dispose();
                        backend?.Dispose();
                    }
                },
                resolveRestoreHwnd: () =>
                {
                    nint restoreHwnd = 0;
                    if (owner is OnboardingWindow { IsLoaded: true })
                    {
                        restoreHwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                    }
                    if (restoreHwnd == 0)
                    {
                        restoreHwnd = BackgroundHostHwnd;
                    }
                    return restoreHwnd;
                });
        }
        finally
        {
            Interlocked.Decrement(ref _activeDialogCount);
            ScheduleTransientMemoryTrimIfIdle();
        }
    }

    internal static void RunWithProbeSuspension(
        MainViewModel mainViewModel,
        Action runProbe,
        Func<nint> resolveRestoreHwnd)
    {
        bool alreadySuspended = mainViewModel.IsNewRemoteProbeActive;
        bool didSuspend = false;
        try
        {
            if (!alreadySuspended)
            {
                didSuspend = true;
                mainViewModel.SuspendForNewRemoteProbe();
            }

            runProbe();
        }
        finally
        {
            if (didSuspend && mainViewModel.IsNewRemoteProbeActive)
            {
                nint restoreHwnd = 0;
                try { restoreHwnd = resolveRestoreHwnd(); } catch { }
                mainViewModel.ResumeAfterNewRemoteProbe(restoreHwnd);
            }
        }
    }

    private void ReleaseKeysOnCrash()
    {
        try { NativeInputSender.ReleaseAllHeldSyntheticKeys(); } catch { }
        try { _mainViewModel?.ReleaseVoiceKeysOnCrash(); } catch { }
    }

    internal void OnSystemColorModeChanged()
    {
        if (_configService?.Current.ColorMode == RemoteBuddy.Core.Models.ColorMode.System)
            RefreshColorModeIfApplied();
    }

    internal void OnSystemSettingsChanged()
    {
        OnSystemColorModeChanged();
        AppLocalization.RefreshSystemLanguage();
    }

    private void RefreshColorModeIfApplied()
    {
        if (_uiThemeApplied && _configService != null)
        {
            RemoteBuddy.App.Resources.UiTheme.Apply(this, _configService.Current.ColorMode);
        }
    }

    private void RunReleaseSmokeTest()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AppLocalization.SetLanguage(AppLocalization.SystemCode);
        RemoteBuddy.App.Resources.UiTheme.Apply(this, RemoteBuddy.Core.Models.ColorMode.System);
        // Load the packaged WPF resources and lay out the main window without starting
        // the tray, Bluetooth, or the user's singleton instance.
        var window = new MainWindow();
        window.ApplyTemplate();
        var size = new Size(1200, 800);
        window.Measure(size);
        window.Arrange(new Rect(size));
        window.Close();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.Info($"=== Application Exiting (ExitCode: {e.ApplicationExitCode}) ===", "App");
        SessionEnding -= OnSessionEnding;
        _memoryManager?.Dispose();
        _memoryManager = null;
        _showWindowWait?.Unregister(null);
        _showWindowWait = null;
        _showWindowEvent?.Dispose();
        _showWindowEvent = null;
        if (_mainViewModel != null) _mainViewModel.GeneralVm.ColorModeChanged -= RefreshColorModeIfApplied;
        _trayHost?.Dispose();
        _trayHost = null;
        _mainViewModel?.Dispose();
        _bluetoothManager?.Dispose();
        RemoteBuddy.Platform.Windows.Audio.VirtualAudioAuditor.Shutdown();
        AppLogger.Flush();
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    internal static bool IsValidWorkerPipeName(string? pipeName)
    {
        const string prefix = "RemoteBuddy_ChromecastEtw_";
        if (string.IsNullOrWhiteSpace(pipeName) || !pipeName.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        string suffix = pipeName[prefix.Length..];
        return suffix.Length == 32 && Guid.TryParseExact(suffix, "N", out _);
    }

    internal static bool TryRunChromecastWorker(string[] args, Action<string, int, EtwButtonSource[]>? workerRunner = null)
    {
        if (args.Length < 3 || args[0] != "--chromecast-worker") return false;

        string pipeName = args[1];
        if (!IsValidWorkerPipeName(pipeName))
        {
            AppLogger.Warn("Rejected ETW worker startup with invalid pipe name.", "App");
            return true;
        }
        int parentPid = 0;
        string encodedSources;
        if (args.Length >= 4 && int.TryParse(args[2], out int parsedPid))
        {
            parentPid = parsedPid;
            encodedSources = args[3];
        }
        else
        {
            encodedSources = args[2];
        }

        try
        {
            var sources = System.Text.Json.JsonSerializer.Deserialize<EtwButtonSource[]>(
                Convert.FromBase64String(encodedSources));
            if (sources != null)
            {
                if (workerRunner != null)
                    workerRunner(pipeName, parentPid, sources);
                else
                    ChromecastWorkerHost.RunWorker(pipeName, parentPid, sources);
            }
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            AppLogger.Warn("Invalid ETW worker arguments", "App");
        }
        return true;
    }
}
