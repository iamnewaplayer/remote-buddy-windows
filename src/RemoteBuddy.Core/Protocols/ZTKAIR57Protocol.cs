// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Protocols;

/// <summary>
/// Compact BLE HID report protocol observed on ZTKA-IR57 G9N9N-shell compatibles
/// (18D1:9451, Telink firmware). Ordinary keys use 2-byte codes (0x01-0x0D) on
/// Report ID 2 and 6-byte volume reports (0x01/0x02) on Report ID 1. This is
/// distinct from the indexed/consumer-usage layout used by G9N9N and GY3LE.
/// </summary>
public static class ZTKAIR57Protocol
{
    public const string DisModelNumber = "ZTKA-IR57";

    public static readonly IReadOnlyDictionary<ushort, RemoteButton> Report2Buttons =
        new Dictionary<ushort, RemoteButton>
        {
            [0x0001] = RemoteButton.Up,
            [0x0002] = RemoteButton.Down,
            [0x0003] = RemoteButton.Left,
            [0x0004] = RemoteButton.Right,
            [0x0005] = RemoteButton.Ok,
            [0x0006] = RemoteButton.Back,
            [0x0007] = RemoteButton.Home,
            [0x0009] = RemoteButton.Mute,
            [0x000A] = RemoteButton.YouTube,
            [0x000B] = RemoteButton.Netflix,
            [0x000C] = RemoteButton.Power,
            [0x000D] = RemoteButton.Input,
        };

    public static readonly IReadOnlyDictionary<byte, RemoteButton> Report1VolumeButtons =
        new Dictionary<byte, RemoteButton>
        {
            [0x01] = RemoteButton.VolumeUp,
            [0x02] = RemoteButton.VolumeDown,
        };

    public static bool IsMatchingModelNumber(string? raw)
    {
        if (raw is null) return false;
        string normalized = raw.Replace("\0", string.Empty).Trim();
        return normalized.Equals(DisModelNumber, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decodes a ZTKA-IR57 Report ID 1 (6-byte volume) or Report ID 2 (2-byte key)
    /// payload. Returns null when the shape or key code does not match ZTKA-IR57 so
    /// callers can fall back to standard G9N9N/GY3LE decoding.
    /// </summary>
    public static List<RemoteButton>? TryDecodeReport(ReadOnlySpan<byte> data, bool payloadOnly = false)
    {
        if (data.IsEmpty) return null;

        byte reportId;
        ReadOnlySpan<byte> bytes;
        if (payloadOnly)
        {
            reportId = data.Length == 6 ? (byte)1 : (byte)2;
            bytes = data;
        }
        else if (data.Length == 7 && data[0] == 1)
        {
            // Report ID 1 + 6-byte volume payload (as captured in BTLEServer reports).
            reportId = 1;
            bytes = data[1..];
        }
        else if (data.Length == 3 && data[0] == 2)
        {
            reportId = 2;
            bytes = data[1..];
        }
        else
        {
            // Payload without a Report ID: volume is 6 bytes, key codes are 2 bytes.
            reportId = data.Length == 6 ? (byte)1 : (byte)2;
            bytes = data;
        }

        if (reportId == 1)
        {
            if (bytes.Length != 6) return null;
            var volumeButtons = new List<RemoteButton>();
            foreach (byte b in bytes)
            {
                if (b == 0) continue;
                if (!Report1VolumeButtons.TryGetValue(b, out var button)) return null;
                if (!volumeButtons.Contains(button)) volumeButtons.Add(button);
            }
            return volumeButtons;
        }

        if (reportId == 2)
        {
            if (bytes.Length != 2) return null;
            ushort code = (ushort)(bytes[0] | (bytes[1] << 8));
            if (code == 0) return []; // universal release
            return Report2Buttons.TryGetValue(code, out var button) ? [button] : null;
        }

        return null;
    }

    /// <summary>
    /// Windows ETW payloads may be 2-byte key codes, 3-byte ([0x02, lo, hi])
    /// key codes, or Report ID 1 volume reports. Decode only known shapes.
    /// </summary>
    public static bool TryDecodeEtwPayload(
        ReadOnlySpan<byte> report,
        out RemoteButton button,
        out bool isDown)
    {
        button = RemoteButton.None;
        isDown = false;
        if (report.Length is 6 or 7)
        {
            var buttons = TryDecodeReport(report);
            if (buttons is null) return false;
            if (buttons.Count == 0) return true; // release
            button = buttons[0];
            isDown = true;
            return true;
        }

        if (report.Length == 2 || (report.Length == 3 && report[0] == 0x02))
        {
            ReadOnlySpan<byte> codeBytes = report.Length == 3 ? report[1..] : report;
            ushort code = (ushort)(codeBytes[0] | (codeBytes[1] << 8));
            if (code == 0) return true; // universal release
            if (!Report2Buttons.TryGetValue(code, out button)) return false;
            isDown = true;
            return true;
        }

        return false;
    }
}
