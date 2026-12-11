// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using Xunit;

namespace RemoteBuddy.Tests;

public class G9N9NProtocolTests
{
    [Fact]
    public void TryParseReport1_ParsesCustomButton_AtKnownIndex()
    {
        // Report ID 1, index 16 (0x10) = Custom button (0x0079)
        byte[] payload = [0x01, 0x10, 0x00];
        bool success = G9N9NProtocol.TryParseReport(payload, out var buttons);

        Assert.True(success);
        Assert.Single(buttons);
        Assert.Equal(RemoteButton.Custom, buttons[0]);
    }

    [Fact]
    public void TryParseReport1_ParsesDirectionKeys()
    {
        // Report ID 1, index 3 = Up (0x0042)
        byte[] payloadUp = [0x01, 0x03, 0x00];
        Assert.True(G9N9NProtocol.TryParseReport(payloadUp, out var upButtons));
        Assert.Single(upButtons);
        Assert.Equal(RemoteButton.Up, upButtons[0]);

        // Report ID 1, index 4 = Down (0x0043)
        byte[] payloadDown = [0x01, 0x04, 0x00];
        Assert.True(G9N9NProtocol.TryParseReport(payloadDown, out var downButtons));
        Assert.Single(downButtons);
        Assert.Equal(RemoteButton.Down, downButtons[0]);
    }

    [Fact]
    public void TryParseReport_ReturnsEmptyListOnReleaseReport_InsteadOfFailing()
    {
        // Key release with Report ID 1: [0x01, 0x00, 0x00]
        byte[] releaseReport1 = [0x01, 0x00, 0x00];
        Assert.True(G9N9NProtocol.TryParseReport(releaseReport1, out var buttons1));
        Assert.Empty(buttons1);

        // Key release with Report ID 2: [0x02, 0x00, 0x00]
        byte[] releaseReport2 = [0x02, 0x00, 0x00];
        Assert.True(G9N9NProtocol.TryParseReport(releaseReport2, out var buttons2));
        Assert.Empty(buttons2);

        // Key release without Report ID (2 bytes zero): [0x00, 0x00]
        byte[] releaseNoId = [0x00, 0x00];
        Assert.True(G9N9NProtocol.TryParseReport(releaseNoId, out var buttonsNoId));
        Assert.Empty(buttonsNoId);
    }

    [Fact]
    public void TryParseReport_RejectsXiaomiNineByteAndMousePackets()
    {
        byte[] xiaomiNineByte = [0x01, 0x00, 0x00, 0x52, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.False(G9N9NProtocol.TryParseReport(xiaomiNineByte, out _));

        byte[] xiaomiMouse = [0x03, 0x01, 0x00, 0x00];
        Assert.False(G9N9NProtocol.TryParseReport(xiaomiMouse, out _));

        byte[] t1Mouse = [0x04, 0x01, 0x00, 0x00, 0x00];
        Assert.False(G9N9NProtocol.TryParseReport(t1Mouse, out _));

        // T1 SystemControl Power [0x03, 0x01] is parsed cleanly when dispatched to T1RemoteProtocol
        byte[] t1SystemPower = [0x03, 0x01];
        Assert.True(T1RemoteProtocol.TryParseReport(t1SystemPower, out var t1Buttons, out _));
        Assert.Equal([RemoteButton.Power], t1Buttons);
    }

    [Fact]
    public void XiaomiTryParseReport_ParsesMultiKeyAndOddSlotBootKeyboardAndIgnoresModifiersAndF8ToF12()
    {
        // 8-byte boot keyboard: key in odd slot slice[3] = 0x52 (Up)
        byte[] oddSlot8 = [0x00, 0x00, 0x00, 0x52, 0x00, 0x00, 0x00, 0x00];
        Assert.True(XiaomiProtocol.TryParseReport(oddSlot8, out var oddButtons));
        Assert.Equal([RemoteButton.Up], oddButtons);

        // 9-byte boot keyboard with Report ID 1 + multi-key combo: 0x52 (Up) + 0x28 (Ok)
        byte[] combo9 = [0x01, 0x00, 0x00, 0x52, 0x28, 0x00, 0x00, 0x00, 0x00];
        Assert.True(XiaomiProtocol.TryParseReport(combo9, out var comboButtons));
        Assert.Equal([RemoteButton.Up, RemoteButton.Ok], comboButtons);

        // All-zero release (9-byte Report ID 1)
        byte[] release9 = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(XiaomiProtocol.TryParseReport(release9, out var releaseButtons));
        Assert.Empty(releaseButtons);

        // Modifier-only (slice[0] = LeftCtrl) does not falsely trigger buttons
        byte[] modifierOnly = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.False(XiaomiProtocol.TryParseReport(modifierOnly, out _));

        // Keyboard F8..F12 (0x41..0x45) in boot keyboard must NOT map to Consumer Ok/Up/Down/Left/Right
        for (byte fKey = 0x41; fKey <= 0x45; fKey++)
        {
            byte[] fReport = [0x01, 0x00, 0x00, fKey, 0x00, 0x00, 0x00, 0x00, 0x00];
            Assert.False(XiaomiProtocol.TryParseReport(fReport, out _));
        }

        // 8-byte boot keyboard with Ctrl+Shift (0x03) modifier + Up (0x52) must not be misrejected as mouse Report ID 3
        byte[] ctrlShiftUp8 = [0x03, 0x00, 0x52, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(XiaomiProtocol.TryParseReport(ctrlShiftUp8, out var ctrlShiftUpButtons));
        Assert.Equal([RemoteButton.Up], ctrlShiftUpButtons);
    }

    [Fact]
    public void TryParseReport_TwoByteNoIdPowerAndNameBoundaryRegression()
    {
        // 2-byte no-Report-ID Power [0x01, 0x00] must decode to Power, not be stripped as Report ID 1
        byte[] twoBytePower = [0x01, 0x00];
        Assert.True(G9N9NProtocol.TryParseReport(twoBytePower, out var powerButtons));
        Assert.Equal([RemoteButton.Power], powerButtons);

        // Even >=6 byte packet starting with 0x02 must not strip 0x02 as Report ID 2
        byte[] evenSix = [0x02, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.False(G9N9NProtocol.TryParseReport(evenSix, out _));

        // Word-boundary Xiaomi matching: "HDMI Audio" and "Origami" must not match "mi "
        Assert.False(XiaomiProtocol.IsCandidate("HDMI Audio"));
        Assert.False(XiaomiProtocol.IsCandidate("Origami BT"));
        Assert.True(XiaomiProtocol.IsCandidate("MI Remote"));
        Assert.True(XiaomiProtocol.IsCandidate("MI"));
    }

    [Fact]
    public void GoogleStreamer_StarButtonUsages_DecodeToCustomWithoutChangingG9N9NInput()
    {
        foreach (ushort usage in new ushort[] { 0x0089, 0x0189, 0x0079, 0x022A })
        {
            byte lo = (byte)(usage & 0xFF);
            byte hi = (byte)(usage >> 8);
            Assert.True(G9N9NProtocol.TryParseReport([0x02, lo, hi], out var gy3leButtons, RemoteModelType.GoogleGY3LE));
            Assert.Equal([RemoteButton.Custom], gy3leButtons);
        }

        Assert.True(G9N9NProtocol.TryParseReport([0x02, 0x89, 0x00], out var g9Input1, RemoteModelType.GoogleG9N9N));
        Assert.Equal([RemoteButton.Input], g9Input1);

        Assert.True(G9N9NProtocol.TryParseReport([0x02, 0x89, 0x01], out var g9Input2, RemoteModelType.GoogleG9N9N));
        Assert.Equal([RemoteButton.Input], g9Input2);
    }

    [Fact]
    public void ParseIndexedConsumerLayout_SupportsChromecastAndGY3LEVariants()
    {
        var g9n9nLayout = G9N9NProtocol.ParseIndexedConsumerLayout(G9N9NProtocol.IndexedConsumerDescriptor);
        Assert.NotNull(g9n9nLayout);
        Assert.Equal(1u, g9n9nLayout.ReportId);
        Assert.Equal(2, g9n9nLayout.ReportCount);
        Assert.Equal(17, g9n9nLayout.Usages.Length);

        byte[] gy3leDescriptor =
        [
            0x05, 0x0c, 0x09, 0x01, 0xa1, 0x01, 0x85, 0x01,
            0x0a, 0x9e, 0x01, 0x09, 0x42, 0x09, 0x43, 0x09, 0x44,
            0x09, 0x45, 0x09, 0x41, 0x09, 0xe2, 0x0a, 0x23, 0x02,
            0x0a, 0x24, 0x02, 0x09, 0xe9, 0x09, 0xea, 0x09, 0x77,
            0x09, 0x78, 0x0a, 0x2a, 0x02,
            0x15, 0x01, 0x25, 0x0e, 0x95, 0x02, 0x75, 0x08, 0x81, 0x00, 0xc0
        ];
        var gy3leLayout = G9N9NProtocol.ParseIndexedConsumerLayout(gy3leDescriptor);
        Assert.NotNull(gy3leLayout);
        Assert.Equal(1u, gy3leLayout.ReportId);
        Assert.Equal(2, gy3leLayout.ReportCount);
        Assert.Equal(0x022A, gy3leLayout.Usages[^1]);

        Assert.True(G9N9NProtocol.TryParseIndexedConsumerReport([1, 14, 0], gy3leLayout, out var starButtons, RemoteModelType.GoogleGY3LE));
        Assert.Equal([RemoteButton.Custom], starButtons);

        // Unclosed Consumer Control collection must be rejected
        Assert.Null(G9N9NProtocol.ParseIndexedConsumerLayout(gy3leDescriptor[..^1]));
    }

    [Fact]
    public void IdentifyModelFromPnp_AndDisModelNumber_DistinguishG9N9NAndGY3LE()
    {
        Assert.Equal(RemoteModelType.GoogleG9N9N, G9N9NProtocol.IdentifyModelFromPnp(0x18D1, 0x9450));
        Assert.Equal(RemoteModelType.GoogleGY3LE, G9N9NProtocol.IdentifyModelFromPnp(0x18D1, 0x9451));
        Assert.Null(G9N9NProtocol.IdentifyModelFromPnp(0x2717, 0x32B8));

        Assert.Equal(RemoteModelType.GoogleG9N9N, G9N9NProtocol.IdentifyModelFromDisModelNumber("G9N9N"));
        Assert.Equal(RemoteModelType.GoogleGY3LE, G9N9NProtocol.IdentifyModelFromDisModelNumber(" gy3le "));
        Assert.Null(G9N9NProtocol.IdentifyModelFromDisModelNumber("RC003"));
    }

    [Theory]
    [InlineData(0x00, 0x18, RemoteButton.VolumeUp, true)]
    [InlineData(0x01, 0x18, RemoteButton.VolumeUp, false)]
    [InlineData(0x00, 0x19, RemoteButton.VolumeDown, true)]
    [InlineData(0x01, 0x19, RemoteButton.VolumeDown, false)]
    [InlineData(0x00, 0x1A, RemoteButton.Power, true)]
    [InlineData(0x01, 0x1A, RemoteButton.Power, false)]
    [InlineData(0x00, 0xA4, RemoteButton.Mute, true)]
    [InlineData(0x01, 0xA4, RemoteButton.Mute, false)]
    [InlineData(0x00, 0xB2, RemoteButton.Input, true)]
    [InlineData(0x01, 0xB2, RemoteButton.Input, false)]
    public void TryParseVendorTvKeyNotification_ParsesAllFiveTvControlButtons(
        byte state,
        byte keyCode,
        RemoteButton expectedButton,
        bool expectedIsDown)
    {
        byte[] payload = [state, 0x00, keyCode];
        Assert.True(G9N9NProtocol.TryParseVendorTvKeyNotification(payload, out var button, out bool isDown));
        Assert.Equal(expectedButton, button);
        Assert.Equal(expectedIsDown, isDown);
    }

    [Fact]
    public void TryParseVendorTvKeyNotification_RejectsMalformedOrUnknownPayloads()
    {
        Assert.False(G9N9NProtocol.TryParseVendorTvKeyNotification([], out _, out _));
        Assert.False(G9N9NProtocol.TryParseVendorTvKeyNotification([0x00, 0x00], out _, out _));
        Assert.False(G9N9NProtocol.TryParseVendorTvKeyNotification([0x00, 0x00, 0x1A, 0x00], out _, out _));
        Assert.False(G9N9NProtocol.TryParseVendorTvKeyNotification([0x02, 0x00, 0x1A], out _, out _));
        Assert.False(G9N9NProtocol.TryParseVendorTvKeyNotification([0x00, 0x01, 0x1A], out _, out _));
        Assert.False(G9N9NProtocol.TryParseVendorTvKeyNotification([0x00, 0x00, 0xFF], out _, out _));
    }
}
