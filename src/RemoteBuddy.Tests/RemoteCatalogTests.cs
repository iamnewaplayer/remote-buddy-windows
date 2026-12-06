// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using Xunit;

namespace RemoteBuddy.Tests;

public class RemoteCatalogTests
{
    [Fact]
    public void Catalog_CoversEveryRemoteModel_WithValidMetadataAndLayouts()
    {
        var concreteModels = Enum.GetValues<RemoteModelType>()
            .Where(model => model != RemoteModelType.Unknown)
            .ToArray();

        Assert.Equal(concreteModels.Length, RemoteCatalog.All.Count);

        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                foreach (var model in Enum.GetValues<RemoteModelType>())
                {
                    var def = RemoteCatalog.Get(model);
                    Assert.Equal(model, def.ModelType);
                    Assert.StartsWith("/Resources/", def.IllustrationResourcePath, StringComparison.Ordinal);
                    Assert.False(string.IsNullOrWhiteSpace(def.GetDisplayName()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetMappingDeviceNote()));

                    var guide = def.GetUsageGuide();
                    Assert.False(string.IsNullOrWhiteSpace(guide.Title));
                    Assert.NotEmpty(guide.Steps);
                    Assert.All(guide.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step)));

                    var canvas = def.MappingCanvas;
                    Assert.True(canvas.CanvasHeight > 0);
                    Assert.True(canvas.RemoteSize.Width > 0);
                    Assert.True(canvas.RemoteSize.Height > 0);
                    Assert.NotEmpty(canvas.ButtonPlacements);
                    Assert.Equal(canvas.ButtonPlacements.Count, canvas.ButtonPlacements.Select(p => p.Button).Distinct().Count());

                    var mappings = def.CreateDefaultMappings();
                    Assert.NotEmpty(mappings);
                    Assert.NotEmpty(def.CommonPhraseLayout.ExtraButtonRows);
                }
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void RemoteButtonMetadata_CoversEveryNonNoneButton_AndPhraseKeysRoundTrip()
    {
        foreach (var button in Enum.GetValues<RemoteButton>().Where(b => b != RemoteButton.None))
        {
            Assert.False(string.IsNullOrWhiteSpace(RemoteButtonMetadata.GetDisplayName(button)));
            Assert.False(string.IsNullOrWhiteSpace(RemoteButtonMetadata.GetOnboardingFriendlyName(button)));
            Assert.False(string.IsNullOrWhiteSpace(RemoteButtonMetadata.GetShortGlyph(button)));
        }

        foreach (var button in RemoteButtonMetadata.AllPhraseButtons)
        {
            string? key = CommonPhraseStore.ToKey(button);
            Assert.False(string.IsNullOrWhiteSpace(key));
            Assert.True(CommonPhraseStore.TryFromKey(key, out var roundTripped));
            Assert.Equal(button, roundTripped);
        }
    }

    [Theory]
    [InlineData("T1-Remote", RemoteModelType.T1Remote)]
    [InlineData("Xiaomi Remote ARN9", RemoteModelType.XiaomiARN9)]
    [InlineData("Xiaomi Bluetooth Remote 2 Pro", RemoteModelType.XiaomiRC003)]
    [InlineData("小米蓝牙遥控器2", RemoteModelType.XiaomiRC001)]
    [InlineData("Mi RC", RemoteModelType.XiaomiRC003)]
    [InlineData("Google TV Streamer Remote", RemoteModelType.GoogleGY3LE)]
    [InlineData("Chromecast Voice Remote", RemoteModelType.GoogleG9N9N)]
    [InlineData("Some Random Keyboard", RemoteModelType.Unknown)]
    public void RemoteCatalog_DetectsBluetoothCandidateNames(string name, RemoteModelType expected)
    {
        Assert.Equal(expected, RemoteCatalog.DetectModelTypeByName(name));
        Assert.Equal(expected != RemoteModelType.Unknown, RemoteCatalog.IsCandidateBluetoothName(name));
    }

    [Theory]
    [InlineData(0x18D1U, 0x9450U, "", RemoteModelType.GoogleG9N9N, true)]
    [InlineData(0x18D1U, 0x9451U, "", RemoteModelType.GoogleGY3LE, true)]
    [InlineData(0x620AU, 0x0407U, "", RemoteModelType.T1Remote, true)]
    [InlineData(0x2717U, 0x32B8U, "", RemoteModelType.XiaomiRC003, true)]
    [InlineData(0x046DU, 0xC52BU, "", RemoteModelType.Unknown, false)]
    [InlineData(0U, 0U, @"\\?\HID#VID_18D1&PID_9451#abc", RemoteModelType.GoogleGY3LE, true)]
    [InlineData(0U, 0U, @"\\?\HID#VID_18D1&PID_9450#abc", RemoteModelType.GoogleG9N9N, true)]
    [InlineData(0U, 0U, @"\\?\HID#T1-REMOTE#abc", RemoteModelType.T1Remote, true)]
    [InlineData(0U, 0U, @"\\?\ACPI#PNP0303#0", RemoteModelType.Unknown, false)]
    public void RemoteCatalog_InfersAndFiltersHidDevices(
        uint vid,
        uint pid,
        string path,
        RemoteModelType expectedModel,
        bool expectedKnown)
    {
        Assert.Equal(expectedModel, RemoteCatalog.InferModelTypeFromHid(vid, pid, path));
        Assert.Equal(expectedKnown, RemoteCatalog.IsKnownHidRemote(vid, pid, path));
    }

    [Fact]
    public void RemoteCatalog_CapabilitiesAndDecoding_EnforcePerDeviceBehavior()
    {
        Assert.True(RemoteCatalog.Get(RemoteModelType.T1Remote).Capabilities.SuppressesAcSearchKey);
        Assert.False(RemoteCatalog.Get(RemoteModelType.GoogleG9N9N).Capabilities.SuppressesAcSearchKey);

        Assert.True(RemoteCatalog.Get(RemoteModelType.GoogleG9N9N).Capabilities.SupportsSmartToggleVoiceMode);
        Assert.True(RemoteCatalog.Get(RemoteModelType.GoogleGY3LE).Capabilities.SupportsSmartToggleVoiceMode);
        Assert.False(RemoteCatalog.Get(RemoteModelType.XiaomiRC003).Capabilities.SupportsSmartToggleVoiceMode);

        Assert.True(RemoteCatalog.Get(RemoteModelType.GoogleG9N9N).Capabilities.SupportsAtvvMicExtendKeepalive);
        Assert.True(RemoteCatalog.Get(RemoteModelType.GoogleGY3LE).Capabilities.SupportsAtvvMicExtendKeepalive);
        Assert.True(RemoteCatalog.Get(RemoteModelType.T1Remote).Capabilities.SupportsAtvvMicExtendKeepalive);
        Assert.False(RemoteCatalog.Get(RemoteModelType.XiaomiRC003).Capabilities.SupportsAtvvMicExtendKeepalive);
        Assert.False(RemoteCatalog.Get(RemoteModelType.Unknown).Capabilities.SupportsAtvvMicExtendKeepalive);

        Assert.True(RemoteCatalog.RequiresLowNibbleFirstForDisModel("ARN9"));
        Assert.False(RemoteCatalog.RequiresLowNibbleFirstForDisModel("GY3LE"));

        // T1 rear QWERTY typing report must never be logged as raw diagnostic bytes.
        var t1Def = RemoteCatalog.Get(RemoteModelType.T1Remote);
        Assert.False(t1Def.ShouldLogRawDiagnosticReport([0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00]));
        Assert.True(t1Def.ShouldLogRawDiagnosticReport([0x02, 0x24, 0x02]));

        // GY3LE maps 0x0089 to Custom whereas G9N9N maps 0x0089 to Input.
        var gy3leDecoded = RemoteCatalog.DecodeHidReport(RemoteModelType.GoogleGY3LE, [0x02, 0x89, 0x00]);
        Assert.True(gy3leDecoded.Recognized);
        Assert.Equal([RemoteButton.Custom], gy3leDecoded.Buttons);

        var g9n9nDecoded = RemoteCatalog.DecodeHidReport(RemoteModelType.GoogleG9N9N, [0x02, 0x89, 0x00]);
        Assert.True(g9n9nDecoded.Recognized);
        Assert.Equal([RemoteButton.Input], g9n9nDecoded.Buttons);
    }
}
