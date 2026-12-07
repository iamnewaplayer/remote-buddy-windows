// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

/// <summary>
/// Coordinates debounced UI cache cleanup, compacting GC, and Windows working-set trimming
/// when Remote Buddy is sitting idle in the system tray with no main window open.
/// </summary>
internal sealed class TrayMemoryManager : IDisposable
{
    internal static readonly TimeSpan MinimizedStartupTrimDelay = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan WindowClosedTrimDelay = TimeSpan.FromMilliseconds(1500);
    internal static readonly TimeSpan TransientWindowClosedTrimDelay = TimeSpan.FromSeconds(4);

    private readonly object _lock = new();
    private readonly Func<bool> _canTrimNow;
    private readonly Action _releaseUiCaches;
    private readonly Action _compactAndTrim;
    private readonly Dispatcher? _dispatcher;
    private readonly Timer _timer;

    private long _generation;
    private long _pendingGeneration;
    private int _isTrimming;
    private bool _disposed;

    public TrayMemoryManager(
        Func<bool> canTrimNow,
        Action releaseUiCaches,
        Action? compactAndTrim = null,
        Dispatcher? dispatcher = null)
    {
        _canTrimNow = canTrimNow ?? throw new ArgumentNullException(nameof(canTrimNow));
        _releaseUiCaches = releaseUiCaches ?? throw new ArgumentNullException(nameof(releaseUiCaches));
        _compactAndTrim = compactAndTrim ?? CompactHeapAndTrimWorkingSet;
        _dispatcher = dispatcher;
        _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void ScheduleTrim(TimeSpan delay)
    {
        lock (_lock)
        {
            if (_disposed) return;
            long gen = Interlocked.Increment(ref _generation);
            Volatile.Write(ref _pendingGeneration, gen);
            int dueMs = delay <= TimeSpan.Zero ? 0 : (int)Math.Min(delay.TotalMilliseconds, int.MaxValue);
            _timer.Change(dueMs, Timeout.Infinite);
        }
    }

    public void CancelPendingTrim()
    {
        lock (_lock)
        {
            if (_disposed) return;
            Interlocked.Increment(ref _generation);
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void OnTimerTick(object? state)
    {
        long gen = Volatile.Read(ref _pendingGeneration);
        if (_disposed || gen != Volatile.Read(ref _generation)) return;
        if (Interlocked.CompareExchange(ref _isTrimming, 1, 0) != 0) return;

        int slotReleased = 0;
        void ReleaseTrimSlot()
        {
            if (Interlocked.Exchange(ref slotReleased, 1) == 0)
            {
                Interlocked.Exchange(ref _isTrimming, 0);
            }
        }

        bool handoffStarted = false;
        try
        {
            if (_disposed || gen != Volatile.Read(ref _generation) || !_canTrimNow()) return;

            if (_dispatcher != null && !_dispatcher.CheckAccess())
            {
                if (_dispatcher.HasShutdownStarted) return;

                var operation = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    bool compactQueued = false;
                    try
                    {
                        if (_disposed || gen != Volatile.Read(ref _generation) || !_canTrimNow()) return;
                        _releaseUiCaches();

                        if (_disposed || gen != Volatile.Read(ref _generation) || !_canTrimNow()) return;
                        _ = Task.Run(() => RunCompactAndTrim(gen, ReleaseTrimSlot));
                        compactQueued = true;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Debug($"Tray idle cache release skipped: {ex.Message}", nameof(TrayMemoryManager));
                    }
                    finally
                    {
                        if (!compactQueued)
                        {
                            ReleaseTrimSlot();
                        }
                    }
                });

                operation.Aborted += (_, _) => ReleaseTrimSlot();
                if (operation.Status == DispatcherOperationStatus.Aborted)
                {
                    return;
                }

                handoffStarted = true;
                return;
            }

            _releaseUiCaches();
            if (_disposed || gen != Volatile.Read(ref _generation) || !_canTrimNow()) return;

            _compactAndTrim();
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Tray idle memory trim skipped: {ex.Message}", nameof(TrayMemoryManager));
        }
        finally
        {
            if (!handoffStarted)
            {
                ReleaseTrimSlot();
            }
        }
    }

    private void RunCompactAndTrim(long gen, Action releaseTrimSlot)
    {
        try
        {
            if (_disposed || gen != Volatile.Read(ref _generation) || !_canTrimNow()) return;
            _compactAndTrim();
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Tray idle memory trim skipped: {ex.Message}", nameof(TrayMemoryManager));
        }
        finally
        {
            releaseTrimSlot();
        }
    }

    internal static void CompactHeapAndTrimWorkingSet()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        bool trimmed = SetProcessWorkingSetSize(GetCurrentProcess(), (nint)(-1), (nint)(-1));
        if (AppLogger.IsEnabled)
        {
            try
            {
                using var proc = Process.GetCurrentProcess();
                double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
                AppLogger.Debug(
                    $"Tray idle memory trim complete: workingSetTrimmed={trimmed}, workingSetMB={wsMb:F1}, privateMB={privMb:F1}",
                    nameof(TrayMemoryManager));
            }
            catch
            {
                // Ignore diagnostic read failure.
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _generation);
            _timer.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
}
