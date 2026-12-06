// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views;

public partial class OnboardingWindow : Window
{
    private HwndSource? _hwndSource;
    private readonly VoiceShortcutRecorder _voiceShortcutRecorder = new();

    public OnboardingWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
        if (Application.Current?.MainWindow?.DataContext is MainViewModel vm)
        {
            vm.RegisterRawInput(hwnd);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x00FF /* WM_INPUT */)
        {
            if (Application.Current?.MainWindow?.DataContext is MainViewModel vm)
            {
                vm.ProcessRawInput(lParam);
            }
        }
        else if (msg == 0x00FE /* WM_INPUT_DEVICE_CHANGE */)
        {
            if (Application.Current?.MainWindow?.DataContext is MainViewModel vm)
            {
                int change = wParam.ToInt32();
                if (change == 1 /* GIDC_ARRIVAL */)
                {
                    vm.HandleDeviceArrival(lParam);
                }
                else if (change == 2 /* GIDC_REMOVAL */)
                {
                    vm.HandleDeviceRemoval(lParam);
                }
            }
            handled = true;
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;

        if (Application.Current?.MainWindow is { } mw)
        {
            var hwnd = new WindowInteropHelper(mw).Handle;
            if (mw.DataContext is MainViewModel mainVm)
            {
                mainVm.RegisterRawInput(hwnd);
            }
        }
        if (DataContext is OnboardingViewModel vm)
        {
            vm.PropertyChanged -= OnVmPropertyChanged;
            vm.Dispose();
        }
    }

    private void OnOpenPermissionsClick(object sender, RoutedEventArgs e)
    {
        if (Application.Current?.MainWindow?.DataContext is not MainViewModel main) return;
        main.EnvironmentVm.RefreshStatus();
        var page = new Pages.EnvironmentPage { DataContext = main.EnvironmentVm, Margin = new Thickness(20) };
        var permissions = new Window
        {
            Title = AppLocalization.Get("Env_Title"),
            Owner = this,
            Content = page,
            Width = 760,
            Height = 680,
            MinWidth = 500,
            MinHeight = 400,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        permissions.SetResourceReference(BackgroundProperty, "PrimaryBackgroundBrush");
        permissions.ShowDialog();
    }

    private void OnOpenNewRemoteProbeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is OnboardingViewModel vm)
        {
            vm.StopScanIfNeeded();
        }
        if (Application.Current is App app)
        {
            app.ShowNewRemoteProbeWindow(this);
        }
    }

    private void OnVoiceShortcutRecordChecked(object sender, RoutedEventArgs e)
    {
        _voiceShortcutRecorder.Reset();
        if (sender is ToggleButton recorder)
        {
            recorder.Focus();
        }
    }

    private void OnVoiceShortcutRecordKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ToggleButton { IsChecked: true } recorder || DataContext is not OnboardingViewModel vm)
            return;

        e.Handled = true;
        if (_voiceShortcutRecorder.OnKeyDown(e.Key, e.SystemKey, Keyboard.Modifiers, out var captured, out bool cancelled))
        {
            if (cancelled)
            {
                recorder.IsChecked = false;
            }
            else if (!string.IsNullOrEmpty(captured))
            {
                vm.ShortcutText = captured;
                vm.ValidationError = string.Empty;
                recorder.IsChecked = false;
            }
        }
    }

    private void OnVoiceShortcutRecordKeyUp(object sender, KeyEventArgs e)
    {
        if (sender is not ToggleButton { IsChecked: true } recorder || DataContext is not OnboardingViewModel vm)
            return;

        e.Handled = true;
        if (_voiceShortcutRecorder.OnKeyUp(e.Key, e.SystemKey, out var captured) && !string.IsNullOrEmpty(captured))
        {
            vm.ShortcutText = captured;
            vm.ValidationError = string.Empty;
            recorder.IsChecked = false;
        }
    }

    private void OnVoiceShortcutRecordLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _voiceShortcutRecorder.Reset();
        if (sender is ToggleButton recorder)
        {
            recorder.IsChecked = false;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is OnboardingViewModel vm)
        {
            vm.PropertyChanged += OnVmPropertyChanged;
            UpdatePanels(vm.CurrentWizardStep);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OnboardingViewModel.CurrentStep) && sender is OnboardingViewModel vm)
        {
            UpdatePanels(vm.CurrentWizardStep);
        }
    }

    private void OnTranscriptionFocusChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        AppLogger.Info($"Transcription verification field focus: focused={e.NewValue}", "OnboardingWindow");

    private void UpdatePanels(WizardStep step)
    {
        Step1Panel.Visibility = step == WizardStep.Welcome ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = step == WizardStep.DriverCheck ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = step == WizardStep.DeviceConnect ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = step == WizardStep.ButtonTest ? Visibility.Visible : Visibility.Collapsed;
        Step5Panel.Visibility = step == WizardStep.AudioTest ? Visibility.Visible : Visibility.Collapsed;
        Step6Panel.Visibility = step == WizardStep.ImeConfig ? Visibility.Visible : Visibility.Collapsed;
        Step7Panel.Visibility = step == WizardStep.TranscriptionVerify ? Visibility.Visible : Visibility.Collapsed;
        Step8Panel.Visibility = step == WizardStep.Complete ? Visibility.Visible : Visibility.Collapsed;
    }
}
