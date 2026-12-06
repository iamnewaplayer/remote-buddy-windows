// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes;

/// <summary>
/// Self-contained specification for a remote control model (identity, discovery, decoding, capabilities, layout, defaults, and phrase grid).
/// </summary>
public interface IRemoteDefinition
{
    RemoteModelType ModelType { get; }
    string IllustrationResourcePath { get; }
    string MappingDeviceNoteKey { get; }
    string? MappingNoticeKey { get; }
    string EtwSilentCaptureKey { get; }

    IReadOnlyList<ushort> VendorIds { get; }
    IReadOnlyList<ushort> ProductIds { get; }
    IReadOnlyList<string> HidPathKeywords { get; }
    RemoteEtwStrategy EtwStrategy { get; }

    RemoteCapabilities Capabilities { get; }
    RemoteMappingCanvasSpec MappingCanvas { get; }
    RemoteCommonPhraseLayout CommonPhraseLayout { get; }

    string GetDisplayName();
    RemoteUsageGuide GetUsageGuide();
    string GetMappingDeviceNote();
    string? GetMappingNotice();

    bool MatchesBluetoothName(string? name);
    bool MatchesPnpId(ushort vendorId, ushort productId);
    bool MatchesDisModelNumber(string? modelNumber);
    bool CanRefineModelTypeFrom(RemoteModelType currentModel);
    bool MatchesHidPathByPidOrKeyword(string upperDevicePath);
    bool MatchesHidPathByVendor(string upperDevicePath);
    bool MatchesHidDevicePath(string upperDevicePath);

    bool TryMapConsumerUsage(ushort usage, out RemoteButton button);
    RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report);
    bool ShouldLogRawDiagnosticReport(ReadOnlySpan<byte> report);
    bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report);

    List<ButtonMapping> CreateDefaultMappings();

    bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings);
}

public abstract class RemoteDefinitionBase : IRemoteDefinition
{
    public abstract RemoteModelType ModelType { get; }
    public abstract string IllustrationResourcePath { get; }
    public abstract string MappingDeviceNoteKey { get; }
    public virtual string? MappingNoticeKey => null;
    public virtual string EtwSilentCaptureKey => "Device_Capture_SilentOther";

    public virtual IReadOnlyList<ushort> VendorIds => [];
    public virtual IReadOnlyList<ushort> ProductIds => [];
    public virtual IReadOnlyList<string> HidPathKeywords => [];
    public abstract RemoteEtwStrategy EtwStrategy { get; }

    protected abstract string UsageGuideTitleKey { get; }
    protected abstract IReadOnlyList<string> UsageGuideStepKeys { get; }

    public abstract RemoteCapabilities Capabilities { get; }
    public abstract RemoteMappingCanvasSpec MappingCanvas { get; }
    public abstract RemoteCommonPhraseLayout CommonPhraseLayout { get; }

    public abstract string GetDisplayName();

    public RemoteUsageGuide GetUsageGuide() => new(
        AppLocalization.Get(UsageGuideTitleKey),
        UsageGuideStepKeys.Select(AppLocalization.Get).ToArray());

    public string GetMappingDeviceNote() => AppLocalization.Get(MappingDeviceNoteKey);

    public string? GetMappingNotice() =>
        string.IsNullOrEmpty(MappingNoticeKey) ? null : AppLocalization.Get(MappingNoticeKey);

    public virtual bool MatchesBluetoothName(string? name) => false;
    public virtual bool MatchesPnpId(ushort vendorId, ushort productId) => false;
    public virtual bool MatchesDisModelNumber(string? modelNumber) => false;
    public virtual bool CanRefineModelTypeFrom(RemoteModelType currentModel) => false;

    public bool MatchesHidPathByPidOrKeyword(string upperDevicePath)
    {
        if (string.IsNullOrEmpty(upperDevicePath)) return false;

        foreach (ushort pid in ProductIds)
        {
            string pidHex = pid.ToString("X4");
            if (upperDevicePath.Contains($"PID_{pidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"PID&{pidHex}", StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (string keyword in HidPathKeywords)
        {
            if (upperDevicePath.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool MatchesHidPathByVendor(string upperDevicePath)
    {
        if (string.IsNullOrEmpty(upperDevicePath)) return false;

        foreach (ushort vid in VendorIds)
        {
            string vidHex = vid.ToString("X4");
            if (upperDevicePath.Contains($"VID_{vidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"VID&0002{vidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"VID&01{vidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"VID&02{vidHex}", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public bool MatchesHidDevicePath(string upperDevicePath) =>
        MatchesHidPathByPidOrKeyword(upperDevicePath) || MatchesHidPathByVendor(upperDevicePath);

    public virtual bool TryMapConsumerUsage(ushort usage, out RemoteButton button) =>
        G9N9NProtocol.TryMapConsumerUsage(usage, ModelType, out button);

    public abstract RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report);

    public virtual bool ShouldLogRawDiagnosticReport(ReadOnlySpan<byte> report) => !report.IsEmpty;

    public virtual bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report) => false;

    public abstract List<ButtonMapping> CreateDefaultMappings();

    public virtual bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings)
    {
        replacementMappings = null;
        return false;
    }

    protected static void AddDefaultMapping(
        List<ButtonMapping> list,
        RemoteButton button,
        ButtonAction singleAction,
        ButtonAction? longPressOverride = null)
    {
        bool repeats = singleAction != ButtonAction.Disabled &&
            button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right or
                RemoteButton.Power or RemoteButton.VolumeUp or RemoteButton.VolumeDown;
        var longPress = longPressOverride ?? (repeats ? ButtonAction.RepeatSingleClick : ButtonAction.Disabled);
        list.Add(new ButtonMapping
        {
            Button = button,
            SingleClick = new ConfiguredButtonAction { Action = singleAction },
            DoubleClick = ConfiguredButtonAction.Disabled,
            LongPress = new ConfiguredButtonAction { Action = longPress }
        });
    }
}
