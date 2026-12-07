// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.GoogleGY3LE;

public sealed class GoogleGY3LERemote : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_GY3LE_1",
        "Devices_Guide_GY3LE_2",
        "Devices_Guide_GY3LE_3"
    ];

    private static readonly RemoteCapabilities SharedGoogleCapabilities = new(
        SupportsSmartToggleVoiceMode: true,
        HasNativeKeyboardNavigation: false,
        SuppressesAcSearchKey: false,
        DropsMultiKeyReleaseFrames: true,
        UsesPreparsedConsumerHid: true,
        UsesGoogleEtwCapture: true,
        UsesLowNibbleFirstAdpcm: false,
        RequiresPnpVersionReadBeforeVoice: true,
        SupportsAtvvMicExtendKeepalive: true,
        SuppressesBrowserHomeKey: true);

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: true,
        ExtraButtonRows:
        [
            [RemoteButton.Mute, RemoteButton.Home],
            [RemoteButton.YouTube, RemoteButton.Netflix],
            [RemoteButton.Power, RemoteButton.Custom]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 670,
        RemoteSize: new RemoteSizeSpec(156, 468),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Left, new NormalizedPoint(0.235, 0.425), 0.565),
        ButtonPlacements:
        [
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.455, 0.055), 0.065),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.175, 0.132), 0.190),
            new(RemoteButton.Ok, RemoteMappingSide.Left, new NormalizedPoint(0.455, 0.132), 0.315),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.235, 0.312), 0.440),
            new(RemoteButton.Mute, RemoteMappingSide.Left, new NormalizedPoint(0.235, 0.540), 0.690),
            new(RemoteButton.YouTube, RemoteMappingSide.Left, new NormalizedPoint(0.235, 0.652), 0.815),
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.235, 0.758), 0.940),

            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.735, 0.132), 0.070),
            new(RemoteButton.Down, RemoteMappingSide.Right, new NormalizedPoint(0.455, 0.215), 0.205),
            new(RemoteButton.Home, RemoteMappingSide.Right, new NormalizedPoint(0.660, 0.312), 0.340),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.660, 0.425), 0.475),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.660, 0.540), 0.610),
            new(RemoteButton.Netflix, RemoteMappingSide.Right, new NormalizedPoint(0.660, 0.652), 0.745),
            new(RemoteButton.Custom, RemoteMappingSide.Right, new NormalizedPoint(0.660, 0.758), 0.880)
        ]);

    public override RemoteModelType ModelType => RemoteModelType.GoogleGY3LE;
    public override string IllustrationResourcePath => "/Resources/GoogleStreamerGY3LEIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_GY3LE";
    public override string EtwSilentCaptureKey => "Device_Capture_SilentG9N9N";
    public override IReadOnlyList<ushort> VendorIds { get; } = [G9N9NProtocol.VendorId];
    public override IReadOnlyList<ushort> ProductIds { get; } = [G9N9NProtocol.GoogleStreamerProductId];
    public override RemoteEtwStrategy EtwStrategy => RemoteEtwStrategy.GoogleGY3LE;
    protected override string UsageGuideTitleKey => "Devices_Guide_GY3LE_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    public override RemoteCapabilities Capabilities => SharedGoogleCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override string GetDisplayName() => "Google TV Streamer Remote (GY3LE)";

    public override bool MatchesBluetoothName(string? name) =>
        G9N9NProtocol.IsGoogleStreamerCandidate(name);

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        G9N9NProtocol.IdentifyModelFromPnp(vendorId, productId) == ModelType;

    public override bool MatchesDisModelNumber(string? modelNumber) =>
        G9N9NProtocol.IdentifyModelFromDisModelNumber(modelNumber) == ModelType;

    public override bool CanRefineModelTypeFrom(RemoteModelType currentModel) =>
        currentModel != RemoteModelType.GoogleZTKAIR57;

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        bool ok = G9N9NProtocol.TryParseReport(report, out var buttons, ModelType);
        return new RemoteHidDecodeResult(ok, buttons);
    }

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Up, ButtonAction.ArrowUp);
        AddDefaultMapping(list, RemoteButton.Left, ButtonAction.ArrowLeft);
        AddDefaultMapping(list, RemoteButton.Ok, ButtonAction.ReturnKey, ButtonAction.CommandReturn);
        AddDefaultMapping(list, RemoteButton.Right, ButtonAction.ArrowRight);
        AddDefaultMapping(list, RemoteButton.Down, ButtonAction.ArrowDown);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Mute, ButtonAction.VolumeMute);
        AddDefaultMapping(list, RemoteButton.YouTube, ButtonAction.PreviousTrack);
        AddDefaultMapping(list, RemoteButton.Netflix, ButtonAction.NextTrack);
        AddDefaultMapping(list, RemoteButton.Custom, ButtonAction.PlayPause);
        return list;
    }

    public override bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings)
    {
        if (previousModel == RemoteModelType.GoogleG9N9N)
        {
            var inputMapping = existingMappings?.FirstOrDefault(m => m.Button == RemoteButton.Input);
            bool hasCustom = existingMappings?.Any(m => m.Button == RemoteButton.Custom) == true;
            if (inputMapping != null && !hasCustom)
            {
                inputMapping.Button = RemoteButton.Custom;
            }
            else if (!hasCustom && existingMappings is { Count: > 0 })
            {
                existingMappings.Add(new ButtonMapping
                {
                    Button = RemoteButton.Custom,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.PlayPause },
                    DoubleClick = ConfiguredButtonAction.Disabled,
                    LongPress = ConfiguredButtonAction.Disabled
                });
            }
            replacementMappings = null;
            return false;
        }

        if (previousModel == RemoteModelType.Unknown)
        {
            replacementMappings = CreateDefaultMappings();
            return true;
        }

        replacementMappings = null;
        return false;
    }
}
