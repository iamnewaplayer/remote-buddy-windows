// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Services;

/// <summary>
/// Owns a lightweight hidden top-level Win32 window for system tray notifications,
/// Raw Input delivery, OS broadcast messages (power, settings, session end, TaskbarCreated),
/// clipboard ownership, and transient overlay windows.
/// Keeping this separate from WPF <see cref="MainWindow"/> allows the app to start minimized
/// without creating a WPF window and to destroy <see cref="MainWindow"/> when minimized to tray.
/// </summary>
internal sealed class TrayMessageHost : IDisposable
{
    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint WM_NULL = 0x0000;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint WM_INPUT_DEVICE_CHANGE = 0x00FE;
    private const uint WM_INPUT = 0x00FF;
    private const uint WM_POWERBROADCAST = 0x0218;
    private const uint WM_APPCOMMAND = 0x0319;
    private const uint WM_USER = 0x0400;
    private const uint WM_TRAYICON = WM_USER + 101;

    private const int PBT_APMSUSPEND = 0x0004;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int GIDC_ARRIVAL = 1;
    private const int GIDC_REMOVAL = 2;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;

    private static int _classSequence;

    private readonly MainViewModel _viewModel;
    private readonly Dispatcher _dispatcher;
    private readonly Action _onShowMainWindow;
    private readonly Action _onExitRequested;
    private readonly Action _onSystemSettingsChanged;
    private readonly Action _onSystemShutdownDetected;
    private readonly Action _onSystemShutdownConfirmed;
    private readonly Action _ensureUiThemeApplied;
    private readonly Action _onTransientWindowClosed;
    private readonly WndProcDelegate _wndProcDelegate;
    private readonly IntPtr _moduleHandle;
    private readonly string _className;
    private readonly bool _classRegistered;
    private readonly uint _wmTaskbarCreated;

    private IntPtr _hwnd;
    private NOTIFYICONDATA _trayData;
    private System.Drawing.Icon? _trayIcon;
    private System.Drawing.Icon? _recordingTrayIcon;
    private bool _trayIconCreated;
    private CommonPhraseOverlayWindow? _commonPhraseOverlayWindow;
    private ActionFeedbackWindow? _actionFeedbackWindow;
    private long _commonPhraseOverlayRequest;
    private bool _disposed;

    public nint Handle => _hwnd;
    public bool HasTransientWindowsOpen => _actionFeedbackWindow != null || _commonPhraseOverlayWindow != null;

    public TrayMessageHost(
        MainViewModel viewModel,
        Dispatcher dispatcher,
        Action onShowMainWindow,
        Action onExitRequested,
        Action onSystemSettingsChanged,
        Action onSystemShutdownDetected,
        Action onSystemShutdownConfirmed,
        Action ensureUiThemeApplied,
        Action onTransientWindowClosed,
        bool createTrayIcon = true)
    {
        _viewModel = viewModel;
        _dispatcher = dispatcher;
        _onShowMainWindow = onShowMainWindow;
        _onExitRequested = onExitRequested;
        _onSystemSettingsChanged = onSystemSettingsChanged;
        _onSystemShutdownDetected = onSystemShutdownDetected;
        _onSystemShutdownConfirmed = onSystemShutdownConfirmed;
        _ensureUiThemeApplied = ensureUiThemeApplied;
        _onTransientWindowClosed = onTransientWindowClosed;

        _wndProcDelegate = WndProc;
        _moduleHandle = GetModuleHandleW(null);
        _className = $"RemoteBuddyTrayHost_{Environment.ProcessId}_{Interlocked.Increment(ref _classSequence)}";

        var wndClass = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = _moduleHandle,
            lpszClassName = _className
        };

        if (RegisterClassExW(ref wndClass) == 0)
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"Failed to register TrayMessageHost window class (error {err}).");
        }
        _classRegistered = true;

        // Use a hidden top-level window (hWndParent = 0, never shown) rather than HWND_MESSAGE
        // so Windows delivers broadcast messages (WM_POWERBROADCAST, WM_SETTINGCHANGE,
        // WM_QUERYENDSESSION, WM_ENDSESSION, TaskbarCreated) reliably.
        _hwnd = CreateWindowExW(
            dwExStyle: 0,
            lpClassName: _className,
            lpWindowName: string.Empty,
            dwStyle: 0,
            x: 0,
            y: 0,
            nWidth: 0,
            nHeight: 0,
            hWndParent: IntPtr.Zero,
            hMenu: IntPtr.Zero,
            hInstance: _moduleHandle,
            lpParam: IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            UnregisterClassW(_className, _moduleHandle);
            _classRegistered = false;
            throw new Win32Exception(err, $"Failed to create TrayMessageHost window (error {err}).");
        }

        _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        _viewModel.RequestToggleCommonPhraseOverlay += OnRequestToggleCommonPhraseOverlay;
        _viewModel.RequestCloseCommonPhraseOverlay += OnRequestCloseCommonPhraseOverlay;
        _viewModel.RequestActivateMainWindow += _onShowMainWindow;
        _viewModel.PropertyChanged += OnTrayStateChanged;
        _viewModel.ActionFeedbackCenter.PresentationChanged += OnActionFeedbackPresentationChanged;
        AppLocalization.LanguageChanged += OnLanguageChanged;
        ActionFeedback.Reported += OnStaticActionFeedbackReported;

        _viewModel.RegisterRawInput(_hwnd);
        if (createTrayIcon)
        {
            InitializeTrayIcon(_hwnd);
        }
    }

    private void InitializeTrayIcon(IntPtr hwnd)
    {
        if (_trayIconCreated || hwnd == IntPtr.Zero) return;
        try
        {
            if (_trayIcon == null)
            {
                var resource = Application.GetResourceStream(new Uri("/Resources/app.ico", UriKind.Relative));
                if (resource == null) return;
                using (resource.Stream)
                {
                    _trayIcon = new System.Drawing.Icon(resource.Stream, 32, 32);
                }
            }
            _trayData = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = hwnd,
                uID = 1001,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON
            };
            SetTrayVoiceState();
            _trayIconCreated = Shell_NotifyIcon(NIM_ADD, ref _trayData);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not initialize system tray icon: {ex.Message}", nameof(TrayMessageHost));
        }
    }

    private void OnTrayStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsVoiceActive) || !_trayIconCreated || _disposed) return;
        SetTrayVoiceState();
        Shell_NotifyIcon(NIM_MODIFY, ref _trayData);
    }

    private void SetTrayVoiceState()
    {
        if (_trayIcon == null) return;
        bool recording = _viewModel.IsVoiceActive;
        if (recording && _recordingTrayIcon == null)
        {
            try
            {
                using var bitmap = _trayIcon.ToBitmap();
                using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                {
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    graphics.FillEllipse(System.Drawing.Brushes.White, bitmap.Width - 13, bitmap.Height - 13, 13, 13);
                    graphics.FillEllipse(System.Drawing.Brushes.Crimson, bitmap.Width - 11, bitmap.Height - 11, 9, 9);
                }
                nint icon = bitmap.GetHicon();
                try
                {
                    using var wrapper = System.Drawing.Icon.FromHandle(icon);
                    _recordingTrayIcon = (System.Drawing.Icon)wrapper.Clone();
                }
                finally { DestroyIcon(icon); }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Could not draw the tray recording indicator: {ex.Message}", nameof(TrayMessageHost));
            }
        }
        var visibleIcon = recording ? _recordingTrayIcon ?? _trayIcon : _trayIcon;
        _trayData.hIcon = visibleIcon.Handle;
        _trayData.szTip = AppLocalization.Get(recording ? "Tray_Tip_Recording" : "Tray_Tip_Default");
    }

    private void OnLanguageChanged()
    {
        void Apply()
        {
            if (!_trayIconCreated || _disposed) return;
            SetTrayVoiceState();
            Shell_NotifyIcon(NIM_MODIFY, ref _trayData);
        }

        if (_dispatcher.CheckAccess()) Apply();
        else if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(Apply);
    }

    private void OnStaticActionFeedbackReported(ActionFeedbackEvent evt)
    {
        if (_disposed) return;
        _viewModel.ActionFeedbackCenter.Record(evt);
    }

    private void OnActionFeedbackPresentationChanged(ActionFeedbackPresentation? presentation)
    {
        if (!_dispatcher.CheckAccess())
        {
            if (!_dispatcher.HasShutdownStarted)
            {
                _dispatcher.BeginInvoke(() => OnActionFeedbackPresentationChanged(presentation));
            }
            return;
        }
        if (_disposed || _hwnd == IntPtr.Zero || _dispatcher.HasShutdownStarted) return;

        try
        {
            if (presentation == null)
            {
                _actionFeedbackWindow?.Close();
                _actionFeedbackWindow = null;
                return;
            }

            if (_actionFeedbackWindow == null)
            {
                _ensureUiThemeApplied();
                var center = _viewModel.ActionFeedbackCenter;
                var window = new ActionFeedbackWindow(
                    onDismiss: () => center.Dismiss(),
                    onRecoveryAction: () => center.TriggerRecoveryAction(),
                    onHoverChanged: hovering => center.SetHovering(hovering));
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_actionFeedbackWindow, window))
                    {
                        _actionFeedbackWindow = null;
                    }
                    if (!_disposed) _onTransientWindowClosed();
                };
                _actionFeedbackWindow = window;
            }
            _actionFeedbackWindow.ShowPresentation(presentation);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not update action feedback window: {ex.Message}", nameof(TrayMessageHost));
        }
    }

    private void OnRequestToggleCommonPhraseOverlay(RemoteModelType? model, CommonPhraseStore store)
    {
        if (_disposed) return;
        long request = Interlocked.Increment(ref _commonPhraseOverlayRequest);
        void ShowOverlay()
        {
            if (_disposed || request != Volatile.Read(ref _commonPhraseOverlayRequest)) return;
            nint targetHwnd = _viewModel.CommonPhraseTargetWindowHandle;
            if (targetHwnd == 0) return;
            if (_commonPhraseOverlayWindow == null)
            {
                _ensureUiThemeApplied();
                var overlay = new CommonPhraseOverlayWindow(
                    model,
                    store,
                    targetHwnd,
                    button => _viewModel.InsertCommonPhrase(button),
                    () => _viewModel.CloseCommonPhraseOverlay());
                overlay.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_commonPhraseOverlayWindow, overlay))
                    {
                        _commonPhraseOverlayWindow = null;
                    }
                    if (!_disposed) _onTransientWindowClosed();
                };
                _commonPhraseOverlayWindow = overlay;
            }
            else
            {
                _commonPhraseOverlayWindow.BindContent(model, store, targetHwnd);
            }
            _commonPhraseOverlayWindow.Show();
        }

        if (_dispatcher.CheckAccess()) ShowOverlay();
        else if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(ShowOverlay);
    }

    private void OnRequestCloseCommonPhraseOverlay()
    {
        long request = Interlocked.Increment(ref _commonPhraseOverlayRequest);
        void CloseOverlay()
        {
            if (request != Volatile.Read(ref _commonPhraseOverlayRequest)) return;
            var window = _commonPhraseOverlayWindow;
            _commonPhraseOverlayWindow = null;
            window?.Close();
        }

        if (_dispatcher.CheckAccess()) CloseOverlay();
        else if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(CloseOverlay);
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed)
        {
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        if (msg == WM_SETTINGCHANGE)
        {
            _onSystemSettingsChanged();
        }
        else if (msg == WM_QUERYENDSESSION)
        {
            _onSystemShutdownDetected();
            return (IntPtr)1;
        }
        else if (msg == WM_ENDSESSION)
        {
            if (wParam != IntPtr.Zero)
            {
                _onSystemShutdownConfirmed();
            }
            return IntPtr.Zero;
        }
        else if (_wmTaskbarCreated != 0 && msg == _wmTaskbarCreated)
        {
            _trayIconCreated = false;
            InitializeTrayIcon(hwnd);
            return IntPtr.Zero;
        }
        else if (msg == WM_INPUT)
        {
            _viewModel.ProcessRawInput(lParam);
        }
        else if (msg == WM_APPCOMMAND)
        {
            _viewModel.ObserveAppCommand(lParam);
        }
        else if (msg == WM_INPUT_DEVICE_CHANGE)
        {
            int change = wParam.ToInt32();
            if (change == GIDC_ARRIVAL)
            {
                _viewModel.HandleDeviceArrival(lParam);
            }
            else if (change == GIDC_REMOVAL)
            {
                _viewModel.HandleDeviceRemoval(lParam);
            }
            return IntPtr.Zero;
        }
        else if (msg == WM_POWERBROADCAST)
        {
            int powerEvent = wParam.ToInt32();
            if (powerEvent == PBT_APMSUSPEND)
            {
                _viewModel.CancelPendingAppFocus();
            }
            if (powerEvent == PBT_APMRESUMEAUTOMATIC || powerEvent == PBT_APMRESUMESUSPEND)
            {
                _viewModel.HandleSystemResume();
            }
        }
        else if (msg == WM_TRAYICON)
        {
            int eventId = lParam.ToInt32();
            if (eventId == WM_LBUTTONUP || eventId == WM_LBUTTONDBLCLK)
            {
                _onShowMainWindow();
                return IntPtr.Zero;
            }
            if (eventId == WM_RBUTTONUP)
            {
                ShowTrayContextMenu();
                return IntPtr.Zero;
            }
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowTrayContextMenu()
    {
        if (_hwnd == IntPtr.Zero || !GetCursorPos(out var pt)) return;

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            const uint cmdShow = 1;
            const uint cmdResetVoice = 2;
            const uint cmdExit = 3;
            AppendMenuW(menu, MF_STRING, (UIntPtr)cmdShow, AppLocalization.Get("Tray_Menu_Show"));
            AppendMenuW(menu, MF_STRING, (UIntPtr)cmdResetVoice, AppLocalization.Get("Tray_Menu_ResetVoiceState"));
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(menu, MF_STRING, (UIntPtr)cmdExit, AppLocalization.Get("Tray_Menu_Exit"));

            SetForegroundWindow(_hwnd);
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (cmd == (int)cmdShow)
            {
                _onShowMainWindow();
            }
            else if (cmd == (int)cmdResetVoice)
            {
                _viewModel.ResetVoiceState();
            }
            else if (cmd == (int)cmdExit)
            {
                _onExitRequested();
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        AppLocalization.LanguageChanged -= OnLanguageChanged;
        ActionFeedback.Reported -= OnStaticActionFeedbackReported;
        _viewModel.ActionFeedbackCenter.PresentationChanged -= OnActionFeedbackPresentationChanged;
        _viewModel.PropertyChanged -= OnTrayStateChanged;
        _viewModel.RequestToggleCommonPhraseOverlay -= OnRequestToggleCommonPhraseOverlay;
        _viewModel.RequestCloseCommonPhraseOverlay -= OnRequestCloseCommonPhraseOverlay;
        _viewModel.RequestActivateMainWindow -= _onShowMainWindow;

        try { _actionFeedbackWindow?.Close(); } catch { }
        _actionFeedbackWindow = null;

        try { _commonPhraseOverlayWindow?.Close(); } catch { }
        _commonPhraseOverlayWindow = null;

        if (_trayIconCreated)
        {
            Shell_NotifyIcon(NIM_DELETE, ref _trayData);
            _trayIconCreated = false;
        }
        _trayIcon?.Dispose();
        _trayIcon = null;
        _recordingTrayIcon?.Dispose();
        _recordingTrayIcon = null;

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_classRegistered)
        {
            UnregisterClassW(_className, _moduleHandle);
        }
    }
}
