// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.GoogleZTKAIR57;

/// <summary>
/// ZTKA-IR57 is a G9N9N-shell compatible (18D1:9451) whose buttons use compact
/// 2-byte IDs and whose ATVV voice stream is 8 kHz / 134-byte in-band-header frames.
/// It uses the G9N9N shell and Input key layout, but is a distinct HID/voice protocol family.
/// </summary>
public sealed class GoogleZTKAIR57Remote : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_G9N9N_1",
        "Devices_Guide_G9N9N_2",
        "Devices_Guide_G9N9N_3"
    ];

    private static readonly RemoteCapabilities SharedCapabilities = new(
        SupportsSmartToggleVoiceMode: true,
        HasNativeKeyboardNavigation: false,
        SuppressesAcSearchKey: false,
        DropsMultiKeyReleaseFrames: true,
        UsesPreparsedConsumerHid: false,
        UsesGoogleEtwCapture: true,
        UsesLowNibbleFirstAdpcm: false,
        RequiresPnpVersionReadBeforeVoice: true,
        SupportsAtvvMicExtendKeepalive: false,
        SuppressesBrowserHomeKey: true);

    // Same G9N9N shell and button positions as macOS: the compact 0x0D key is
    // Input, not the GY3LE Custom key.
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

    public override RemoteModelType ModelType => RemoteModelType.GoogleZTKAIR57;
    public override string IllustrationResourcePath => "/Resources/ChromecastG9N9NPhoto.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_G9N9N";
    public override string EtwSilentCaptureKey => "Device_Capture_SilentG9N9N";
    public override IReadOnlyList<ushort> VendorIds { get; } = [G9N9NProtocol.VendorId];
    public override RemoteEtwStrategy EtwStrategy => RemoteEtwStrategy.GoogleZTKAIR57;
    protected override string UsageGuideTitleKey => "Devices_Guide_G9N9N_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override string GetDisplayName() => "Chromecast Voice Remote (ZTKA-IR57)";

    // ZTKA-IR57 shares VID/PID 18D1:9451 with GY3LE; it is only distinguishable by
    // DIS model number, so Bluetooth-name / PnP matches must stay with GY3LE.
    public override bool MatchesPnpId(ushort vendorId, ushort productId) => false;

    public override bool MatchesDisModelNumber(string? modelNumber) =>
        ZTKAIR57Protocol.IsMatchingModelNumber(modelNumber);

    public override bool CanRefineModelTypeFrom(RemoteModelType currentModel) =>
        currentModel is RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleG9N9N;

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        // HID reports are rarely present for this BLE-only model; decode compact IDs
        // when they are, and let GY3LE handle the consumer-usage fallback.
        var buttons = ZTKAIR57Protocol.TryDecodeReport(report);
        if (buttons is not null)
            return new RemoteHidDecodeResult(true, buttons);
        bool ok = G9N9NProtocol.TryParseReport(report, out var g9Buttons, ModelType);
        return new RemoteHidDecodeResult(ok, g9Buttons);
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
        // 18D1:9451 first resolves to GY3LE (Custom key), then DIS refines to
        // ZTKA-IR57 (Input key). Preserve the user's binding on that button.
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

        replacementMappings = null;
        return false;
    }
}
