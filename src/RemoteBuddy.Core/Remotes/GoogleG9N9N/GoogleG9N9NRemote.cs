// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.GoogleG9N9N;

public sealed class GoogleG9N9NRemote : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_G9N9N_1",
        "Devices_Guide_G9N9N_2",
        "Devices_Guide_G9N9N_3"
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
            [RemoteButton.Home, RemoteButton.Mute],
            [RemoteButton.YouTube, RemoteButton.Netflix],
            [RemoteButton.Power, RemoteButton.Input]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 670,
        RemoteSize: new RemoteSizeSpec(156, 468),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.38), 0.065),
        ButtonPlacements:
        [
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.50, 0.072), 0.065),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.15, 0.185), 0.19),
            new(RemoteButton.Ok, RemoteMappingSide.Left, new NormalizedPoint(0.50, 0.185), 0.315),
            new(RemoteButton.Down, RemoteMappingSide.Left, new NormalizedPoint(0.50, 0.295), 0.44),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.38), 0.565),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.505), 0.69),
            new(RemoteButton.YouTube, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.625), 0.815),
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.74), 0.94),

            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.83, 0.185), 0.195),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.95, 0.25), 0.32),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.95, 0.35), 0.445),
            new(RemoteButton.Mute, RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.505), 0.57),
            new(RemoteButton.Netflix, RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.625), 0.695),
            new(RemoteButton.Input, RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.74), 0.82)
        ]);

    public override RemoteModelType ModelType => RemoteModelType.GoogleG9N9N;
    public override string IllustrationResourcePath => "/Resources/ChromecastG9N9NPhoto.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_G9N9N";
    public override string EtwSilentCaptureKey => "Device_Capture_SilentG9N9N";
    public override IReadOnlyList<ushort> VendorIds { get; } = [G9N9NProtocol.VendorId];
    public override IReadOnlyList<ushort> ProductIds { get; } = [G9N9NProtocol.ProductId];
    public override RemoteEtwStrategy EtwStrategy => RemoteEtwStrategy.GoogleG9N9N;
    protected override string UsageGuideTitleKey => "Devices_Guide_G9N9N_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    public override RemoteCapabilities Capabilities => SharedGoogleCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override string GetDisplayName() => "Chromecast Voice Remote (G9N9N)";

    public override bool MatchesBluetoothName(string? name) =>
        G9N9NProtocol.IsCandidate(name) && !G9N9NProtocol.IsGoogleStreamerCandidate(name);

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
        AddDefaultMapping(list, RemoteButton.Input, ButtonAction.PlayPause);
        return list;
    }

    public override bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings)
    {
        if (previousModel == RemoteModelType.GoogleGY3LE)
        {
            var customMapping = existingMappings?.FirstOrDefault(m => m.Button == RemoteButton.Custom);
            bool hasInput = existingMappings?.Any(m => m.Button == RemoteButton.Input) == true;
            if (customMapping != null && !hasInput)
            {
                customMapping.Button = RemoteButton.Input;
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
