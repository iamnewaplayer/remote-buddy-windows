// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public class OnboardingConnectionTests
{
    [Theory]
    [InlineData(false, WizardMode.Full, WizardMode.Full)]
    [InlineData(false, WizardMode.Integration, WizardMode.Integration)]
    [InlineData(false, null, null)]
    [InlineData(true, null, WizardMode.Full)]
    [InlineData(true, WizardMode.Full, WizardMode.Full)]
    public void StartupResumesTheDraftWizardEvenAfterInitialSetup(bool needsInitialSetup, WizardMode? mode, WizardMode? expected)
    {
        Assert.Equal(expected, RemoteBuddy.App.App.GetStartupWizardMode(needsInitialSetup, mode));
    }

    [Fact]
    public void ElevationRelaunchResumesTranscriptionWithTheUnsavedInputTool()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-elevation-{Guid.NewGuid():N}.json");
        Guid id = Guid.NewGuid();
        var draft = new OnboardingElevationDraft(WizardMode.Integration, WizardStep.TranscriptionVerify, TargetInputTool.Chatterfly,
            VoiceTriggerMode.HoldToTalk, "Ctrl+Shift+B", null);
        try
        {
            Assert.True(draft.TrySave(path, id));
            var restored = Assert.IsType<OnboardingElevationDraft>(OnboardingElevationDraft.Consume(path, id));
            Assert.Equal(draft, restored);
            Assert.Null(OnboardingElevationDraft.Consume(path, id));

            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var wizard = new OnboardingViewModel(config, manager, restored.Mode);
            wizard.ResumeAfterElevation(restored);

            Assert.Equal(WizardStep.TranscriptionVerify, wizard.CurrentWizardStep);
            Assert.Equal(TargetInputTool.Chatterfly, wizard.SelectedTool);
            Assert.Equal("Ctrl+Shift+B", wizard.ShortcutText);
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
        }
        finally
        {
            OnboardingElevationDraft.Delete(path, id);
        }
    }

    [Theory]
    [InlineData("DoubaoInput")]
    [InlineData("Chatterfly")]
    public void IntegrationChecksNewToolPermissionsBeforeTranscription(string preset)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-tool-permissions-{Guid.NewGuid():N}.json"));
        using var manager = new WinRtBluetoothManager();
        using var driver = new UsbKeyboardDriverViewModel(() => false, () => { });
        using var wizard = new OnboardingViewModel(config, manager, WizardMode.Integration)
        {
            UsbKeyboardDriver = driver
        };
        wizard.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(OnboardingViewModel.SelectedTool)) driver.IsRequired = wizard.UsesUsbKeyboard;
        };

        wizard.ApplyPreset(preset);
        wizard.NextStep();
        Assert.Equal(WizardStep.ImeConfig, wizard.CurrentWizardStep);
        Assert.Contains("权限与驱动", wizard.ValidationError);

        wizard.ApplyPreset("WeChatInput");
        wizard.NextStep();
        Assert.Equal(WizardStep.TranscriptionVerify, wizard.CurrentWizardStep);
    }

    [Fact]
    public void SkipSetupPersistsWithoutMarkingWizardVerified()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-skip-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var vm = new OnboardingViewModel(config, manager);
            bool closed = false;
            vm.RequestClose += () => closed = true;

            vm.SkipSetup();

            var saved = new ConfigService(path).Current;
            Assert.True(closed);
            Assert.True(saved.HasSkippedOnboarding);
            Assert.False(saved.NeedsInitialOnboarding);
            Assert.False(saved.HasCompletedOnboarding);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void IntegrationCompletion_WriteFailureKeepsDraftOpenAndCanRetry()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"vib-onboarding-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "config.json");
        File.WriteAllText(directory, "blocks creation of the config directory");
        try
        {
            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var vm = new OnboardingViewModel(config, manager, WizardMode.Integration);
            vm.ApplyPreset("Typeless");
            int closed = 0;
            vm.RequestClose += () => closed++;

            vm.Complete();

            Assert.False(vm.IsCompleted);
            Assert.Equal(0, closed);
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
            Assert.Equal(TargetInputTool.Typeless, vm.SelectedTool);
            Assert.Contains("无法保存", vm.ValidationError);

            File.Delete(directory);
            vm.Complete();

            Assert.True(vm.IsCompleted);
            Assert.Equal(1, closed);
            Assert.Equal(TargetInputTool.Typeless, new ConfigService(path).Current.InputTool.Tool);
        }
        finally
        {
            if (File.Exists(directory)) File.Delete(directory);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+Unknown")]
    public void ToolConfiguration_InvalidShortcut_DoesNotAdvanceOrOverwriteSavedShortcut(string shortcut)
    {
        using var manager = new WinRtBluetoothManager();
        var config = CreateConfig();
        using var vm = new OnboardingViewModel(config, manager)
        {
            CurrentStep = 6,
            ShortcutText = shortcut
        };

        vm.NextStep();

        Assert.Equal(6, vm.CurrentStep);
        Assert.Equal("Ctrl+F5", config.Current.InputTool.Shortcut);
        Assert.Contains("快捷键", vm.ValidationError);
        vm.ApplyPreset("WeChatInput");
        Assert.Equal("Ctrl+F5", vm.ShortcutText);
        vm.NextStep();
        Assert.Equal(7, vm.CurrentStep);
        Assert.Empty(vm.ValidationError);
    }

    [Fact]
    public void ReopeningWizard_WithReadyService_RestoresDeviceAndPassesConnectionStep()
    {
        using var manager = new WinRtBluetoothManager();
        typeof(WinRtBluetoothManager).GetProperty(nameof(WinRtBluetoothManager.IsReady))!
            .SetValue(manager, true);
        var config = CreateConfig();
        var vm = new OnboardingViewModel(config, manager) { CurrentStep = 3 };

        Assert.Same(config.Current.Devices[0], vm.SelectedDevice);
        Assert.Single(vm.DiscoveredDevices);
        Assert.True(vm.IsDeviceConnected);
        vm.NextStep();
        Assert.Equal(4, vm.CurrentStep);
        Assert.Empty(vm.ValidationError);
    }

    [Fact]
    public void SavedConnectedFlag_WithoutReadyService_DoesNotPassConnectionStep()
    {
        using var manager = new WinRtBluetoothManager();
        var vm = new OnboardingViewModel(CreateConfig(), manager) { CurrentStep = 3 };

        Assert.False(vm.IsDeviceConnected);
        vm.NextStep();
        Assert.Equal(3, vm.CurrentStep);
        Assert.Contains("语音服务", vm.ValidationError);
    }

    [Fact]
    public void Disconnect_ClearsServiceReadiness()
    {
        using var manager = new WinRtBluetoothManager();
        typeof(WinRtBluetoothManager).GetProperty(nameof(WinRtBluetoothManager.IsReady))!
            .SetValue(manager, true);
        manager.Disconnect();
        Assert.False(manager.IsReady);
    }

    [Fact]
    public void ChromecastButtonTest_DistinguishesVoiceFromOrdinaryButtonActivity()
    {
        using var manager = new WinRtBluetoothManager();
        var config = CreateConfig();
        config.Current.Devices[0].ModelType = RemoteModelType.GoogleG9N9N;
        using var vm = new OnboardingViewModel(config, manager) { CurrentStep = 4, IsDeviceConnected = true };

        vm.NotifyButtonPressed(RemoteButton.Voice, 0x1234);
        Assert.Contains("已识别语音键", vm.LastPressedButtonName);
        Assert.False(vm.HasButtonTested);
        vm.NextStep();
        Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);

        vm.NotifyTruncatedPacketDetected();
        Assert.False(vm.HasButtonTested);
        vm.NextStep();
        Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);
        Assert.Equal("检测到普通按键活动", vm.LastPressedButtonName);
        Assert.Contains("未提供键码", vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Voice, 0x1234);
        Assert.Contains("已识别语音键", vm.LastPressedButtonName);
        Assert.Contains("未提供键码", vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Left, 0);
        vm.NotifyButtonPressed(RemoteButton.Left, 0x5678);
        Assert.False(vm.HasButtonTested);
        Assert.Contains("未提供键码", vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Left, 0x1234);
        Assert.Contains("方向左键", vm.LastPressedButtonName);
        Assert.Empty(vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Voice, 0x1234);
        Assert.Contains("方向左键", vm.LastPressedButtonName);
        Assert.True(vm.HasButtonTested);
        Assert.False(vm.SkipOrdinaryButtonTestCommand.CanExecute(null));
        vm.NextStep();
        Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);

        vm.PreviousStep();
        Assert.False(vm.HasButtonTested);
        Assert.True(vm.SkipOrdinaryButtonTestCommand.CanExecute(null));
        vm.SkipOrdinaryButtonTestCommand.Execute(null);
        Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);
        Assert.False(vm.HasButtonTested);
    }

    private static ConfigService CreateConfig()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-test-{Guid.NewGuid():N}.json"));
        config.Current.SelectedDeviceId = "1234";
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "1234", BluetoothAddress = 0x1234, Name = "Test remote", IsConnected = true
        });
        return config;
    }

    [Fact]
    public void ButtonTest_RequiresFreshPressDuringStepFour()
    {
        using var manager = new WinRtBluetoothManager();
        using var vm = new OnboardingViewModel(CreateConfig(), manager) { IsDeviceConnected = true };
        vm.NotifyButtonPressed(RemoteButton.Up, 0x1234);
        Assert.False(vm.HasButtonTested);
        vm.CurrentStep = 4;
        vm.NextStep();
        Assert.Equal(4, vm.CurrentStep);
        vm.NotifyButtonPressed(RemoteButton.Ok, 0);
        vm.NotifyButtonPressed(RemoteButton.Ok, 0x5678);
        Assert.False(vm.HasButtonTested);
        vm.IsDeviceConnected = false;
        vm.NotifyButtonPressed(RemoteButton.Ok, 0x1234);
        Assert.False(vm.HasButtonTested);
        vm.IsDeviceConnected = true;
        vm.NotifyButtonPressed(RemoteButton.Ok, 0x1234);
        vm.NextStep();
        Assert.Equal(5, vm.CurrentStep);
        vm.PreviousStep();
        Assert.False(vm.HasButtonTested);
    }
    [Fact]
    public void VoiceArbiterAllowsOnlyOneContendingTransportAndReleasesForNextPress()
    {
        var arbiter = new VoiceSessionArbiter();
        using var first = new WinRtBluetoothManager(arbiter);
        using var second = new WinRtBluetoothManager(arbiter);
        bool a = false, b = false;
        Parallel.Invoke(() => a = arbiter.TryAcquire(first), () => b = arbiter.TryAcquire(second));

        Assert.NotEqual(a, b);
        var winner = a ? first : second;
        var loser = a ? second : first;
        Assert.Same(winner, arbiter.Owner);
        arbiter.Release(loser);
        Assert.Same(winner, arbiter.Owner);
        arbiter.Release(winner);
        Assert.True(arbiter.TryAcquire(loser));
        Assert.Same(loser, arbiter.Owner);
    }

    [Fact]
    public void Gy3leButtonTest_FormatsCustomStarButtonInBothLanguages()
    {
        using var manager = new WinRtBluetoothManager();
        var config = CreateConfig();
        config.Current.Devices[0].ModelType = RemoteModelType.GoogleGY3LE;
        using var vm = new OnboardingViewModel(config, manager) { CurrentStep = 4, IsDeviceConnected = true };

        try
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
            vm.NotifyButtonPressed(RemoteButton.Custom, 0x1234);
            Assert.True(vm.HasButtonTested);
            Assert.Contains("星号键 (★)", vm.LastPressedButtonName);

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.EnglishCode);
            vm.NotifyButtonPressed(RemoteButton.Custom, 0x1234);
            Assert.Contains("Star (★)", vm.LastPressedButtonName);
        }
        finally
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
        }
    }

}
