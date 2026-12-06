// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

public enum RemoteMappingSide
{
    Left,
    Right
}

public readonly record struct NormalizedPoint(double X, double Y);

public readonly record struct RemoteSizeSpec(double Width, double Height);

public sealed record RemoteButtonPlacementSpec(
    RemoteButton Button,
    RemoteMappingSide Side,
    NormalizedPoint Anchor,
    double TargetY);

public sealed record RemoteVoicePlacementSpec(
    RemoteMappingSide Side,
    NormalizedPoint Anchor,
    double TargetY);

public sealed record RemoteMappingCanvasSpec(
    double CanvasHeight,
    RemoteSizeSpec RemoteSize,
    RemoteVoicePlacementSpec VoicePlacement,
    IReadOnlyList<RemoteButtonPlacementSpec> ButtonPlacements);

public sealed record RemoteCommonPhraseLayout(
    bool SupportsBaseButtons,
    IReadOnlyList<RemoteButton?[]> ExtraButtonRows);

public sealed record RemoteUsageGuide(
    string Title,
    IReadOnlyList<string> Steps);

public sealed record RemoteCapabilities(
    bool SupportsSmartToggleVoiceMode = false,
    bool HasNativeKeyboardNavigation = false,
    bool SuppressesAcSearchKey = false,
    bool DropsMultiKeyReleaseFrames = false,
    bool UsesPreparsedConsumerHid = false,
    bool UsesGoogleEtwCapture = false,
    bool UsesLowNibbleFirstAdpcm = false,
    bool RequiresPnpVersionReadBeforeVoice = false,
    bool SupportsAtvvMicExtendKeepalive = false,
    bool SuppressesBrowserHomeKey = false);
