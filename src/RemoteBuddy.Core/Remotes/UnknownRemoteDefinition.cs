// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes.Xiaomi;

namespace RemoteBuddy.Core.Remotes;

public sealed class UnknownRemoteDefinition : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new(
        HasNativeKeyboardNavigation: true,
        DropsMultiKeyReleaseFrames: true);

    public override RemoteModelType ModelType => RemoteModelType.Unknown;
    public override IReadOnlyList<ushort> VendorIds => [];
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_Unknown");

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        if (G9N9NProtocol.TryParseReport(report, out var g9Buttons))
        {
            return new RemoteHidDecodeResult(true, g9Buttons);
        }
        if (T1RemoteProtocol.TryParseReport(report, out var t1Buttons, out bool voiceHoldPressed))
        {
            return new RemoteHidDecodeResult(true, t1Buttons, voiceHoldPressed);
        }
        if (XiaomiProtocol.TryParseReport(report, out var xiaomiButtons))
        {
            return new RemoteHidDecodeResult(true, xiaomiButtons);
        }
        return new RemoteHidDecodeResult(false, []);
    }

    public override bool ShouldLogRawDiagnosticReport(ReadOnlySpan<byte> report) => false;
}
