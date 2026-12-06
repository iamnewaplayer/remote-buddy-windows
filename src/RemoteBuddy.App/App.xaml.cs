// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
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
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWait;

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

        // Prevent shutdown when modal onboarding dialog closes
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        RemoteBuddy.Platform.Windows.Audio.VirtualAudioAuditor.PrewarmEndpointCache();
        _configService = new ConfigService();
        AppLocalization.SetLanguage(_configService.Current.Language);
        RefreshColorMode();
        _bluetoothManager = new MultiRemoteBluetoothManager(() => _configService.Current.VoiceAutoStopMinutes);
        _mainViewModel = new MainViewModel(_configService, _bluetoothManager);
        _mainViewModel.GeneralVm.ColorModeChanged += RefreshColorMode;

        var mainWindow = new MainWindow { DataContext = _mainViewModel };
        MainWindow = mainWindow;

        // Ensure HWND is initialized so RawInputReceiver is active for onboarding
        new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle();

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
                            if (MainWindow is MainWindow mw && _configService?.Current.NeedsInitialOnboarding == false)
                            {
                                mw.RestoreWindow();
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
                mainWindow.IsExplicitExit = true;
                mainWindow.Close();
                Shutdown();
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

        if (!startMinimized || (showedInitialSetup && _configService.Current.HasSkippedOnboarding))
        {
            mainWindow.Show();
        }

        ShutdownMode = ShutdownMode.OnMainWindowClose;
        _mainViewModel.ShowVoiceShortcutStartupNotice();
        _ = _mainViewModel.AboutVm.CheckForUpdateReminderAsync();
        AppLogger.Info("Application startup sequence completed successfully", "App");
    }

    internal static WizardMode? GetStartupWizardMode(bool needsInitialSetup, WizardMode? draftMode) =>
        needsInitialSetup ? WizardMode.Full :
        draftMode is WizardMode.Full or WizardMode.Integration ? draftMode : null;

    private void ShowWizardWindow(WizardMode mode) => ShowWizardWindow(mode, null);

    private void ShowWizardWindow(WizardMode mode, OnboardingElevationDraft? draft)
    {
        if (_configService == null || _bluetoothManager == null || _mainViewModel == null) return;

        AppLogger.Info($"Showing wizard dialog window: Mode={mode}", "App");
        var onboardingVm = new OnboardingViewModel(_configService, _bluetoothManager, mode);
        if (draft != null) onboardingVm.ResumeAfterElevation(draft);
        _mainViewModel.ActiveOnboardingVm = onboardingVm;

        var onboardingWin = new OnboardingWindow { DataContext = onboardingVm };
        if (MainWindow is { IsVisible: true })
        {
            onboardingWin.Owner = MainWindow;
        }

        onboardingVm.RequestClose += () => onboardingWin.Close();
        try
        {
            onboardingWin.ShowDialog();
            AppLogger.Info($"Wizard dialog closed. Mode={mode}, HasCompletedOnboarding={_configService.Current.HasCompletedOnboarding}", "App");
        }
        finally
        {
            onboardingVm.Dispose();
            _mainViewModel.ActiveOnboardingVm = null;
            _bluetoothManager.SetAutoReconnectTargets(_configService.Current.Devices.Select(d => d.BluetoothAddress));
            _mainViewModel.DevicesVm.Reload();
            _mainViewModel.IntegrationsVm.Reload();
            _mainViewModel.MappingVm.LoadMappings();
            _mainViewModel.GeneralVm.RefreshState();
            _mainViewModel.UpdateVoiceKeyGuard();
        }
    }

    internal void ShowNewRemoteProbeWindow(Window? owner = null)
    {
        if (_mainViewModel == null) return;
        if (Windows.OfType<NewRemoteProbeWindow>().Any(w => w.IsVisible)) return;

        AppLogger.Info("Opening Detect New Remote probe wizard", "App");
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
                    var effectiveOwner = owner ?? (MainWindow is { IsVisible: true } ? MainWindow : null);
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
                if (owner is { IsLoaded: true })
                {
                    restoreHwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                }
                if (restoreHwnd == 0 && MainWindow != null)
                {
                    restoreHwnd = new System.Windows.Interop.WindowInteropHelper(MainWindow).Handle;
                }
                return restoreHwnd;
            });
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
            RefreshColorMode();
    }

    internal void OnSystemSettingsChanged()
    {
        OnSystemColorModeChanged();
        AppLocalization.RefreshSystemLanguage();
    }

    private void RefreshColorMode() => RemoteBuddy.App.Resources.UiTheme.Apply(this, _configService!.Current.ColorMode);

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
        _showWindowWait?.Unregister(null);
        _showWindowWait = null;
        _showWindowEvent?.Dispose();
        _showWindowEvent = null;
        if (_mainViewModel != null) _mainViewModel.GeneralVm.ColorModeChanged -= RefreshColorMode;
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
