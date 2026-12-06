// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class VoiceInputToolCatalogTests
{
    private sealed class StubBluetoothManager : IBluetoothManager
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

#pragma warning disable CS0067
        public event Action<RemoteDevice>? DeviceDiscovered;
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged;
        public event Action<ulong>? BatteryLevelChanged;
        public event Action<ulong, float>? AudioLevelChanged;
        public event Action<ulong>? VoiceButtonPressed;
        public event Action<ulong>? VoiceSessionStarted;
        public event Action<ulong>? VoiceSessionEnded;
#pragma warning restore CS0067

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
    public void Catalog_CoversEveryTargetInputTool_AndPreservesExpectedDefaults()
    {
        var allTools = Enum.GetValues<TargetInputTool>();
        Assert.Equal(allTools.Length, VoiceInputToolCatalog.All.Count);
        foreach (var tool in allTools)
        {
            Assert.True(VoiceInputToolCatalog.TryGet(tool, out var def));
            Assert.Equal(tool, def.Tool);
            Assert.True(NativeInputSender.TryParseShortcut(def.DefaultShortcut, out _, out _),
                $"DefaultShortcut '{def.DefaultShortcut}' for {tool} must be parseable.");
        }

        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.DoubaoInput));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.Chatterfly));
        Assert.False(InputToolConfig.UsesUsbIp(TargetInputTool.WeChatInput));
        Assert.False(InputToolConfig.UsesUsbIp(TargetInputTool.Typeless));
        Assert.False(InputToolConfig.UsesUsbIp(TargetInputTool.WisprFlow));
        Assert.False(InputToolConfig.UsesUsbIp(TargetInputTool.WindowsDictation));
        Assert.False(InputToolConfig.UsesUsbIp(TargetInputTool.Custom));

        Assert.Equal(VoiceTriggerMode.ClickToToggle, VoiceInputToolCatalog.Get(TargetInputTool.Typeless).DefaultTriggerMode);
        Assert.Equal(VoiceTriggerMode.ClickToToggle, VoiceInputToolCatalog.Get(TargetInputTool.WindowsDictation).DefaultTriggerMode);
        Assert.Equal(VoiceTriggerMode.HoldToTalk, VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput).DefaultTriggerMode);
        Assert.Equal(VoiceTriggerMode.HoldToTalk, VoiceInputToolCatalog.Get(TargetInputTool.WisprFlow).DefaultTriggerMode);
    }

    [Fact]
    public void Catalog_ProvidesNonEmptyLocalizedMetadataAndSetupInstructions_InBothLanguages()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                foreach (var def in VoiceInputToolCatalog.All)
                {
                    Assert.False(string.IsNullOrWhiteSpace(def.GetDisplayName()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetCardTitle()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetPresetButtonLabel()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetCardDescription()));
                    foreach (var mode in def.SupportedTriggerModes)
                    {
                        string instructions = def.FormatSetupInstructions(mode);
                        Assert.False(string.IsNullOrWhiteSpace(instructions));
                    }
                }
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void IntegrationsViewModel_And_OnboardingViewModel_BindDataDrivenTools()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-tool-catalog-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg => cfg.InputTool.Tool = TargetInputTool.DoubaoInput);

            var integrationsVm = new IntegrationsViewModel(config);
            Assert.Equal(VoiceInputToolCatalog.All.Count(d => !d.IsFullWidthCard), integrationsVm.StandardToolCards.Count);
            Assert.Equal(VoiceInputToolCatalog.All.Count(d => d.IsFullWidthCard), integrationsVm.FullWidthToolCards.Count);
            Assert.Single(integrationsVm.StandardToolCards.Concat(integrationsVm.FullWidthToolCards), c => c.IsSelected);
            Assert.Equal(TargetInputTool.DoubaoInput,
                integrationsVm.StandardToolCards.Single(c => c.IsSelected).Tool);

            using var wizard = new OnboardingViewModel(config, new StubBluetoothManager(), WizardMode.Integration);
            Assert.Equal(VoiceInputToolCatalog.All.Count, wizard.AvailableInputTools.Count);
            Assert.Equal(TargetInputTool.DoubaoInput, wizard.AvailableInputTools.Single(t => t.IsSelected).Tool);

            wizard.ApplyPreset(nameof(TargetInputTool.Typeless));
            Assert.Equal(TargetInputTool.Typeless, wizard.SelectedTool);
            Assert.Equal("Ctrl+Alt+V", wizard.ShortcutText);
            Assert.Equal(VoiceTriggerMode.ClickToToggle, wizard.TriggerMode);
            Assert.Equal(TargetInputTool.Typeless, wizard.AvailableInputTools.Single(t => t.IsSelected).Tool);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }
}
