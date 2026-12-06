// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.Xiaomi;

public abstract class XiaomiRemoteDefinitionBase : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps = ["Devices_Guide_Xiaomi_1"];

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: false,
        ExtraButtonRows:
        [
            [null, RemoteButton.VolumeUp],
            [RemoteButton.Home, RemoteButton.VolumeDown],
            [null, RemoteButton.LiveTv]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 570,
        RemoteSize: new RemoteSizeSpec(218, 218.0 * 1030.0 / 508.0),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.630, 0.099), 0.07),
        ButtonPlacements:
        [
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.386, 0.099), 0.08),
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.502, 0.179), 0.23),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.362, 0.246), 0.38),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.406, 0.389), 0.53),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.406, 0.479), 0.68),
            new(RemoteButton.Menu, RemoteMappingSide.Left, new NormalizedPoint(0.406, 0.569), 0.83),

            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.638, 0.246), 0.215),
            new(RemoteButton.Ok, RemoteMappingSide.Right, new NormalizedPoint(0.502, 0.246), 0.36),
            new(RemoteButton.Down, RemoteMappingSide.Right, new NormalizedPoint(0.502, 0.317), 0.505),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.604, 0.390), 0.65),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.604, 0.480), 0.795),
            new(RemoteButton.LiveTv, RemoteMappingSide.Right, new NormalizedPoint(0.604, 0.569), 0.94)
        ]);

    public override string IllustrationResourcePath => "/Resources/BuddyRemoteIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_Xiaomi";
    public override string? MappingNoticeKey => "Mapping_XiaomiNotice";
    public override IReadOnlyList<ushort> VendorIds { get; } = [XiaomiProtocol.VendorId];
    public override RemoteEtwStrategy EtwStrategy => RemoteEtwStrategy.Xiaomi;
    protected override string UsageGuideTitleKey => "Devices_Guide_Xiaomi_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        bool ok = XiaomiProtocol.TryParseReport(report, out var buttons);
        return new RemoteHidDecodeResult(ok, buttons);
    }

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        // Arrow keys and OK emit native Windows HID keyboard Enter/arrows that Raw Input cannot suppress per-device;
        // keep them disabled here so native input passes cleanly without overlapping synthetic actions.
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Up, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Left, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Ok, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Right, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Down, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.LiveTv, ButtonAction.PlayPause);
        return list;
    }
}

public sealed class XiaomiRC001Remote : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new(
        HasNativeKeyboardNavigation: true);

    public override RemoteModelType ModelType => RemoteModelType.XiaomiRC001;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_XiaomiRC001");

    public override bool MatchesBluetoothName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().ToLowerInvariant();
        return clean.Contains("rc001") ||
               (clean.Contains("remote 2") && !clean.Contains("2 pro")) ||
               (clean.Contains("遥控器2") && !clean.Contains("2 pro"));
    }
}

public sealed class XiaomiRC003Remote : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new(
        HasNativeKeyboardNavigation: true);

    public override RemoteModelType ModelType => RemoteModelType.XiaomiRC003;
    public override IReadOnlyList<ushort> ProductIds { get; } = [XiaomiProtocol.ProductId];
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_XiaomiRC003");

    public override bool MatchesBluetoothName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().ToLowerInvariant();
        return clean.Contains("rc003") || clean.Contains("2 pro") || clean.Contains("语音遥控器");
    }

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        vendorId == XiaomiProtocol.VendorId && productId == XiaomiProtocol.ProductId;
}

public sealed class XiaomiARN9Remote : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new(
        HasNativeKeyboardNavigation: true,
        UsesLowNibbleFirstAdpcm: true);

    public override RemoteModelType ModelType => RemoteModelType.XiaomiARN9;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_XiaomiARN9");

    public override bool MatchesBluetoothName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Contains("arn9", StringComparison.OrdinalIgnoreCase);

    public override bool MatchesDisModelNumber(string? modelNumber) =>
        !string.IsNullOrWhiteSpace(modelNumber) && modelNumber.Contains("ARN9", StringComparison.OrdinalIgnoreCase);
}
