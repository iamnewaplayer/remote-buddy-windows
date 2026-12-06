// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.T1Remote;

public sealed class T1RemoteDefinition : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_T1_1",
        "Devices_Guide_T1_2",
        "Devices_Guide_T1_3"
    ];

    private static readonly RemoteCapabilities SharedCapabilities = new(
        SupportsSmartToggleVoiceMode: false,
        HasNativeKeyboardNavigation: true,
        SuppressesAcSearchKey: true,
        DropsMultiKeyReleaseFrames: false,
        UsesPreparsedConsumerHid: false,
        UsesGoogleEtwCapture: false,
        UsesLowNibbleFirstAdpcm: false,
        RequiresPnpVersionReadBeforeVoice: false,
        SupportsAtvvMicExtendKeepalive: true,
        SuppressesBrowserHomeKey: true);

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: false,
        ExtraButtonRows:
        [
            [RemoteButton.Mute, RemoteButton.Home]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 670,
        RemoteSize: new RemoteSizeSpec(156, 156.0 * 1443.0 / 480.0),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.689, 0.373), 0.57),
        ButtonPlacements:
        [
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.284, 0.374), 0.36),
            new(RemoteButton.Mute, RemoteMappingSide.Left, new NormalizedPoint(0.291, 0.494), 0.56),

            new(RemoteButton.Power, RemoteMappingSide.Right, new NormalizedPoint(0.763, 0.070), 0.08),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.985, 0.192), 0.22),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.985, 0.256), 0.37),
            new(RemoteButton.Home, RemoteMappingSide.Right, new NormalizedPoint(0.690, 0.495), 0.76),
            new(RemoteButton.Menu, RemoteMappingSide.Right, new NormalizedPoint(0.690, 0.604), 0.91)
        ]);

    public override RemoteModelType ModelType => RemoteModelType.T1Remote;
    public override string IllustrationResourcePath => "/Resources/T1RemoteIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_T1";
    public override string? MappingNoticeKey => "Mapping_T1Notice";
    public override IReadOnlyList<ushort> VendorIds { get; } = [T1RemoteProtocol.VendorId];
    public override IReadOnlyList<ushort> ProductIds { get; } = [T1RemoteProtocol.ProductId];
    public override IReadOnlyList<string> HidPathKeywords { get; } = ["T1-REMOTE"];
    public override RemoteEtwStrategy EtwStrategy => RemoteEtwStrategy.T1Remote;
    protected override string UsageGuideTitleKey => "Devices_Guide_T1_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override string GetDisplayName() => AppLocalization.Get("Device_Model_T1");

    public override bool MatchesBluetoothName(string? name) => T1RemoteProtocol.IsCandidate(name);

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        vendorId == T1RemoteProtocol.VendorId && productId == T1RemoteProtocol.ProductId;

    public override bool TryMapConsumerUsage(ushort usage, out RemoteButton button)
    {
        if (usage == T1RemoteProtocol.VoiceSearchConsumerUsage)
        {
            button = RemoteButton.None;
            return false;
        }
        return base.TryMapConsumerUsage(usage, out button);
    }

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        bool ok = T1RemoteProtocol.TryParseReport(report, out var buttons, out bool voiceHoldPressed);
        return new RemoteHidDecodeResult(ok, buttons, voiceHoldPressed);
    }

    public override bool ShouldLogRawDiagnosticReport(ReadOnlySpan<byte> report)
    {
        if (report.IsEmpty) return false;
        // T1's rear QWERTY report carries typing rather than remote-button diagnostics.
        if (report.Length == 8 ||
            (report.Length == 9 && report[0] == T1RemoteProtocol.KeyboardReportId) ||
            (report.Length >= 3 &&
             report[0] is not (T1RemoteProtocol.ConsumerReportId or T1RemoteProtocol.SystemControlReportId
                 or T1RemoteProtocol.MouseReportId or T1RemoteProtocol.VendorReportId)))
        {
            return false;
        }
        return true;
    }

    public override bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report) =>
        report.Length is 3 or 5 &&
        report[0] == T1RemoteProtocol.ConsumerReportId &&
        BinaryPrimitives.ReadUInt16LittleEndian(report[1..]) == T1RemoteProtocol.VoiceSearchConsumerUsage;

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        // T1 front-panel 6 customizable buttons (Menu/OK/arrows and rear keyboard stay native).
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Mute, ButtonAction.VolumeMute);
        return list;
    }
}
