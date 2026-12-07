// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Pages;

namespace RemoteBuddy.App.Views;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const int WM_APPCOMMAND = 0x0319;

    private HwndSource? _hwndSource;
    private MainViewModel? _subscribedViewModel;

    public bool IsExplicitExit { get; set; } = false;
    internal bool ShouldExitOnClose { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Activated += OnWindowActivatedChanged;
        Deactivated += OnWindowActivatedChanged;
        IsVisibleChanged += OnWindowVisibilityChanged;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APPCOMMAND && DataContext is MainViewModel vmCommand)
        {
            vmCommand.ObserveAppCommand(lParam);
        }
        return IntPtr.Zero;
    }

    public void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        bool isSystemShutdown = (Application.Current as App)?.IsSystemShutdown == true;
        if (!IsExplicitExit && !isSystemShutdown && vm.GeneralVm.MinimizeToTrayOnClose)
        {
            // Close and destroy the WPF window instead of calling Hide() so its visual tree,
            // pages, bitmaps, and DirectX/MIL render surfaces are released while in the tray.
            ShouldExitOnClose = false;
            return;
        }

        ShouldExitOnClose = true;
        vm.CommonPhraseInserterForTest.RestorePendingClipboard();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Loaded -= OnLoaded;
        Activated -= OnWindowActivatedChanged;
        Deactivated -= OnWindowActivatedChanged;
        IsVisibleChanged -= OnWindowVisibilityChanged;
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;

        if (PageContentContainer.Content is FrameworkElement activePage)
        {
            activePage.DataContext = null;
        }
        PageContentContainer.Content = null;

        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.IsMainWindowActive = false;
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
        else if (DataContext is MainViewModel vm)
        {
            vm.IsMainWindowActive = false;
        }

        DataContext = null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            if (!ReferenceEquals(_subscribedViewModel, vm))
            {
                if (_subscribedViewModel != null)
                {
                    _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
                }
                _subscribedViewModel = vm;
                _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
            SwitchPage(vm.ActivePageName);
            UpdateWindowActiveState();
        }
    }

    private void OnWindowActivatedChanged(object? sender, EventArgs e)
    {
        UpdateWindowActiveState();
    }

    private void OnWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateWindowActiveState();
    }

    private void UpdateWindowActiveState()
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsMainWindowActive = IsVisible && IsActive;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActivePageName) && sender is MainViewModel vm)
        {
            SwitchPage(vm.ActivePageName);
        }
    }

    private void SwitchPage(string pageName)
    {
        if (DataContext is not MainViewModel vm) return;

        if (PageContentContainer.Content is FrameworkElement previousPage)
        {
            previousPage.DataContext = null;
        }
        PageContentContainer.Content = CreatePage(pageName, vm);
    }

    internal static UserControl CreatePage(string pageName, MainViewModel vm) => pageName switch
    {
        "General" => new GeneralPage { DataContext = vm.GeneralVm },
        "Permissions" or "Environment" => new EnvironmentPage { DataContext = vm.EnvironmentVm },
        "Devices" or "Connection" => new DevicesPage { DataContext = vm.DevicesVm },
        "Integrations" => new IntegrationsPage { DataContext = vm.IntegrationsVm },
        "Mapping" => new MappingPage { DataContext = vm.MappingVm },
        "CommonPhrases" => new CommonPhrasesPage { DataContext = vm.CommonPhrasesVm },
        "AppIntegration" => new AppIntegrationPage { DataContext = vm.AppIntegrationVm },
        "About" => new AboutPage { DataContext = vm.AboutVm },
        "Settings" => new SettingsPage { DataContext = vm.SettingsVm },
        _ => new GeneralPage { DataContext = vm.GeneralVm }
    };
}
