// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text.RegularExpressions;
using RemoteBuddy.App.Converters;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class LocalizationTests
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

#pragma warning disable CS0067
        public event Action<RemoteDevice>? DeviceDiscovered;
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged;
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

    [Theory]
    [InlineData(null, AppLocalization.SystemCode)]
    [InlineData("", AppLocalization.SystemCode)]
    [InlineData("system", AppLocalization.SystemCode)]
    [InlineData("SYSTEM", AppLocalization.SystemCode)]
    [InlineData("zh", AppLocalization.ChineseCode)]
    [InlineData("zh-CN", AppLocalization.ChineseCode)]
    [InlineData("zh-Hans", AppLocalization.ChineseCode)]
    [InlineData("en", AppLocalization.EnglishCode)]
    [InlineData("en-US", AppLocalization.EnglishCode)]
    [InlineData("en-GB", AppLocalization.EnglishCode)]
    [InlineData("fr-FR", AppLocalization.SystemCode)]
    public void NormalizeLanguageCode_MapsAliasesAndFallbacks(string? raw, string expected)
    {
        Assert.Equal(expected, AppLocalization.NormalizeLanguageCode(raw));
    }

    [Fact]
    public void ResolveEffectiveLanguage_FollowsSystemUiCultureWhenSetToSystem()
    {
        Assert.Equal(
            AppLocalization.ChineseCode,
            AppLocalization.ResolveEffectiveLanguage(AppLocalization.SystemCode, CultureInfo.GetCultureInfo("zh-CN")));
        Assert.Equal(
            AppLocalization.ChineseCode,
            AppLocalization.ResolveEffectiveLanguage(AppLocalization.SystemCode, CultureInfo.GetCultureInfo("zh-TW")));
        Assert.Equal(
            AppLocalization.EnglishCode,
            AppLocalization.ResolveEffectiveLanguage(AppLocalization.SystemCode, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(
            AppLocalization.EnglishCode,
            AppLocalization.ResolveEffectiveLanguage(AppLocalization.SystemCode, CultureInfo.GetCultureInfo("ja-JP")));
        Assert.Equal(
            AppLocalization.EnglishCode,
            AppLocalization.ResolveEffectiveLanguage(AppLocalization.EnglishCode, CultureInfo.GetCultureInfo("zh-CN")));
    }

    [Fact]
    public void EmbeddedTables_HaveMatchingKeysAndFormatPlaceholders()
    {
        var zh = AppLocalization.GetTable(AppLocalization.ChineseCode);
        var en = AppLocalization.GetTable(AppLocalization.EnglishCode);

        Assert.NotEmpty(zh);
        Assert.Equal(zh.Keys.OrderBy(k => k, StringComparer.Ordinal), en.Keys.OrderBy(k => k, StringComparer.Ordinal));

        var placeholderRegex = new Regex(@"\{\d+(?::[^}]+)?\}");
        foreach (string key in zh.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(zh[key]), $"Chinese value empty for key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"English value empty for key '{key}'");

            var zhPlaceholders = placeholderRegex.Matches(zh[key]).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal);
            var enPlaceholders = placeholderRegex.Matches(en[key]).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal);
            Assert.Equal(zhPlaceholders, enPlaceholders);
        }
    }

    [Fact]
    public void SetLanguage_UpdatesCoreModelsConvertersAppLinksAndFeedback()
    {
        try
        {
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);

            Assert.Equal("https://remote.zfdang.com/index.en.html", AppLinks.WebsiteUrl);
            Assert.Equal("https://remote.zfdang.com/faq_en.html#hardware", AppLinks.DevicesFaqUrl);
            Assert.Equal("Disabled", ButtonActionCatalog.GetDisplayName(ButtonAction.Disabled));
            Assert.Equal("Enter", ButtonActionCatalog.GetDisplayName(ButtonAction.ReturnKey));

            var device = new RemoteDevice { ModelType = RemoteModelType.T1Remote };
            Assert.Equal("T1 Air-Mouse Voice Remote", device.ModelDisplayName);
            Assert.Equal("Pending Match", device.HidCaptureStatus);
            device.HidCaptureStatus = "已就绪 (RawInput & Direct Stream)";
            Assert.Equal("Ready (RawInput & Direct Stream)", device.HidCaptureStatus);
            Assert.Null(device.DisplayHardwareInformation.ModelNumber);

            var scanConverter = new BoolToScanTextConverter();
            Assert.Equal("🔍 Scan Devices", scanConverter.Convert(false, typeof(string), null, CultureInfo.InvariantCulture));
            var notReadConverter = new NotReadFallbackConverter();
            Assert.Equal("Not read", notReadConverter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
            var connConverter = new BoolToConnectionTextConverter();
            Assert.Equal("Connected", connConverter.Convert(true, typeof(string), null, CultureInfo.InvariantCulture));

            var feedback = new ActionFeedbackCenter(hideSuccessFeedback: () => false);
            feedback.RecordSuccess("copy", "Copy");
            Assert.Equal("Executed \"Copy\"", feedback.CurrentPresentation?.Title);

            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            Assert.Equal("https://remote.zfdang.com", AppLinks.WebsiteUrl);
            Assert.Equal("https://remote.zfdang.com/faq.html#hardware", AppLinks.DevicesFaqUrl);
            Assert.Equal("禁用", ButtonActionCatalog.GetDisplayName(ButtonAction.Disabled));
            Assert.Equal("已就绪 (RawInput & Direct Stream)", device.HidCaptureStatus);
            Assert.Equal("已连接", connConverter.Convert(true, typeof(string), null, CultureInfo.InvariantCulture));
        }
        finally
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
        }
    }

    [Fact]
    public void ViewModels_SwitchLanguageLiveAndPreserveBuiltInPhrases()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"rb_loc_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            var config = new ConfigService(configPath);
            using var bt = new MinimalBluetoothManager();
            using var general = new GeneralViewModel(config, bt, () => { }, _ => { });
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Full);

            general.AppLanguage = AppLocalization.EnglishCode;
            general.RefreshLocalization();
            onboarding.RefreshLocalization();

            Assert.Equal(AppLocalization.EnglishCode, config.Current.Language);
            Assert.Equal(AppLocalization.EnglishCode, onboarding.AppLanguage);
            Assert.Equal("Setup Wizard - Remote Buddy", onboarding.WindowTitle);
            Assert.Equal("Next", onboarding.NextButtonText);
            Assert.Contains(general.VoiceAutoStopChoices, c => c.Label == "5 min");

            string phrasesPath = Path.Combine(tempDir, "common-phrases.json");
            var phraseStore = new CommonPhraseStore(phrasesPath);
            Assert.Equal("好的", phraseStore.Archive.Entries[0].Label);

            onboarding.AppLanguage = AppLocalization.SystemCode;
            AppLocalization.SetLanguage(AppLocalization.SystemCode, CultureInfo.GetCultureInfo("en-US"));
            Assert.Equal(AppLocalization.EnglishCode, AppLocalization.EffectiveLanguage);

            AppLocalization.RefreshSystemLanguage(CultureInfo.GetCultureInfo("zh-CN"));
            Assert.Equal(AppLocalization.ChineseCode, AppLocalization.EffectiveLanguage);
        }
        finally
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
