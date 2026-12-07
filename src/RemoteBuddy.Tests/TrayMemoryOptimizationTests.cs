// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Controls;
using RemoteBuddy.App.Views.Pages;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class TrayMemoryOptimizationTests
{
    private sealed class AudioLevelStubBluetoothManager : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected => false;
        public bool IsReady => false;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = 1.0f;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => 0;
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.HoldToTalk;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged { add { } remove { } }
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged;
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void RaiseAudioLevel(float level, ulong address = 0) => AudioLevelChanged?.Invoke(address, level);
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

    private static string CreateTempConfigPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "RemoteBuddy_TrayMemTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "config.json");
    }

    [Fact]
    public void TrayMemoryManager_DebouncesMultipleSchedulesIntoSingleTrim()
    {
        int releaseCount = 0;
        int trimCount = 0;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => true,
            releaseUiCaches: () => Interlocked.Increment(ref releaseCount),
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            });

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(120));
        manager.ScheduleTrim(TimeSpan.FromMilliseconds(80));
        manager.ScheduleTrim(TimeSpan.FromMilliseconds(60));

        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)), "Expected debounced trim to execute.");
        Thread.Sleep(150);

        Assert.Equal(1, Volatile.Read(ref releaseCount));
        Assert.Equal(1, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_CancelPendingTrimPreventsExecution()
    {
        int trimCount = 0;
        using var manager = new TrayMemoryManager(
            canTrimNow: () => true,
            releaseUiCaches: () => { },
            compactAndTrim: () => Interlocked.Increment(ref trimCount));

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(80));
        manager.CancelPendingTrim();
        Thread.Sleep(200);

        Assert.Equal(0, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_SkipsTrimWhenNotIdle()
    {
        int releaseCount = 0;
        int trimCount = 0;
        bool isIdle = false;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => Volatile.Read(ref isIdle),
            releaseUiCaches: () => Interlocked.Increment(ref releaseCount),
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            });

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(40));
        Thread.Sleep(150);
        Assert.Equal(0, Volatile.Read(ref releaseCount));
        Assert.Equal(0, Volatile.Read(ref trimCount));

        Volatile.Write(ref isIdle, true);
        manager.ScheduleTrim(TimeSpan.FromMilliseconds(40));
        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)));
        Assert.Equal(1, Volatile.Read(ref releaseCount));
        Assert.Equal(1, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_WithDispatcher_ReleasesCachesOnUiThreadAndTrimsOffUiThread()
    {
        Exception? threadEx = null;
        int uiThreadId = 0;
        int releaseThreadId = 0;
        int trimThreadId = 0;
        using var trimmed = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            try
            {
                uiThreadId = Environment.CurrentManagedThreadId;
                var dispatcher = Dispatcher.CurrentDispatcher;
                using var manager = new TrayMemoryManager(
                    canTrimNow: () => true,
                    releaseUiCaches: () => Volatile.Write(ref releaseThreadId, Environment.CurrentManagedThreadId),
                    compactAndTrim: () =>
                    {
                        Volatile.Write(ref trimThreadId, Environment.CurrentManagedThreadId);
                        trimmed.Set();
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    },
                    dispatcher: dispatcher);

                manager.ScheduleTrim(TimeSpan.FromMilliseconds(30));

                // Safety shutdown timer so the test can never hang on failure.
                var watchdog = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) =>
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }, dispatcher);
                watchdog.Start();

                Dispatcher.Run();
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
        Assert.True(trimmed.IsSet, "Expected non-blocking Dispatcher trim to complete.");
        Assert.Equal(uiThreadId, Volatile.Read(ref releaseThreadId));
        Assert.NotEqual(0, Volatile.Read(ref trimThreadId));
        Assert.NotEqual(uiThreadId, Volatile.Read(ref trimThreadId));
    }

    [Fact]
    public void MainViewModel_GatesAudioLevelUpdatesWhenMainWindowClosed()
    {
        string configPath = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(configPath);
            var bt = new AudioLevelStubBluetoothManager();
            using var vm = new MainViewModel(config, bt);

            Assert.False(vm.IsMainWindowOpen);
            bt.RaiseAudioLevel(0.75f);
            Assert.Equal(0f, vm.CurrentAudioLevel);

            vm.IsMainWindowOpen = true;
            bt.RaiseAudioLevel(0.65f);
            Assert.Equal(0.65f, vm.CurrentAudioLevel, 3);

            vm.IsMainWindowOpen = false;
            Assert.Equal(0f, vm.CurrentAudioLevel);

            bt.RaiseAudioLevel(0.9f);
            Assert.Equal(0f, vm.CurrentAudioLevel);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(configPath);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MappingViewModel_ReleaseUiCachesClearsApplicationsAndAllowsReload()
    {
        string configPath = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(configPath);
            var mappingVm = new MappingViewModel(config);

            mappingVm.EnsureApplicationsLoaded();
            Assert.NotEmpty(mappingVm.AvailableApplications);
            Assert.True(InstalledApplicationCatalog.HasCachedEntries);

            mappingVm.ReleaseUiCaches();
            Assert.Empty(mappingVm.AvailableApplications);
            Assert.Null(mappingVm.SelectedInstalledApplication);
            Assert.Null(mappingVm.SelectedCustomApplicationCandidate);
            Assert.False(InstalledApplicationCatalog.HasCachedEntries);

            mappingVm.EnsureApplicationsLoaded();
            Assert.NotEmpty(mappingVm.AvailableApplications);
        }
        finally
        {
            InstalledApplicationCatalog.ClearCache();
            string? dir = Path.GetDirectoryName(configPath);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TrayMessageHost_CreatesLightweightHiddenWin32HandleAndDisposesCleanly()
    {
        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                var config = new ConfigService(configPath);
                var bt = new AudioLevelStubBluetoothManager();
                using var vm = new MainViewModel(config, bt);
                using var host = new TrayMessageHost(
                    vm,
                    Dispatcher.CurrentDispatcher,
                    onShowMainWindow: () => { },
                    onExitRequested: () => { },
                    onSystemSettingsChanged: () => { },
                    onSystemShutdownDetected: () => { },
                    onSystemShutdownConfirmed: () => { },
                    ensureUiThemeApplied: () => { },
                    onTransientWindowClosed: () => { },
                    createTrayIcon: false);

                Assert.NotEqual((nint)0, host.Handle);
                Assert.False(host.HasTransientWindowsOpen);
                host.Dispose();
                Assert.Equal((nint)0, host.Handle);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void RemoteMappingCanvasControl_UnloadedDetachesViewModelAndAllowsCollection()
    {
        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                var config = new ConfigService(configPath);
                config.Update(c => c.Devices.Add(new RemoteDevice
                {
                    Id = "g9n9n-1",
                    Name = "Chromecast Remote",
                    BluetoothAddress = 0x112233445566,
                    ModelType = RemoteModelType.GoogleG9N9N
                }));
                var mappingVm = new MappingViewModel(config);

                WeakReference CreateAndUnloadCanvas()
                {
                    var canvas = new RemoteMappingCanvasControl { DataContext = mappingVm };
                    var img = FindVisualChild<Image>(canvas);
                    Assert.NotNull(img);
                    var bitmap = Assert.IsType<BitmapImage>(img!.Source);
                    Assert.True(bitmap.DecodePixelWidth > 0 && bitmap.PixelWidth < 724,
                        $"Expected downsampled G9N9N illustration width < 724, got {bitmap.PixelWidth}");
                    canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, canvas));
                    return new WeakReference(canvas);
                }

                WeakReference weakCanvas = CreateAndUnloadCanvas();

                for (int i = 0; i < 5 && weakCanvas.IsAlive; i++)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                }

                Assert.False(weakCanvas.IsAlive, "RemoteMappingCanvasControl should not be retained by MappingViewModel after Unloaded.");
                GC.KeepAlive(mappingVm);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void AboutPage_DecodesAppIconAtDownsampledPixelWidth()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var resources = new ResourceDictionary
                {
                    ["PrimaryTextBrush"] = Brushes.White,
                    ["SecondaryTextBrush"] = Brushes.Gray,
                    ["CardBackgroundBrush"] = Brushes.Black,
                    ["BorderColorBrush"] = Brushes.DarkGray,
                    ["StringToVisibilityConverter"] = new App.Converters.StringToVisibilityConverter(),
                    ["BoolToVisibilityConverter"] = new App.Converters.BoolToVisibilityConverter()
                };

                var page = new AboutPage(resources);
                var image = FindVisualChild<Image>(page);
                Assert.NotNull(image);
                var bitmap = Assert.IsType<BitmapImage>(image!.Source);
                Assert.Equal(104, bitmap.DecodePixelWidth);
                Assert.True(bitmap.PixelWidth <= 104, $"Expected downsampled app icon width <= 104, got {bitmap.PixelWidth}");
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep && FindVisualChild<T>(dep) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
