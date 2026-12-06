// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Protocols;

public static class XiaomiProtocol
{
    public const ushort VendorId = 0x2717;
    public const ushort ProductId = 0x32B8;

    public static readonly Dictionary<ushort, RemoteButton> KeyboardUsages = new()
    {
        // Standard HID Keyboard usages (1-byte codes in boot keyboard reports)
        [0x0052] = RemoteButton.Up,
        [0x0051] = RemoteButton.Down,
        [0x0050] = RemoteButton.Left,
        [0x004F] = RemoteButton.Right,
        [0x0028] = RemoteButton.Ok,
        [0x00F1] = RemoteButton.Back,
        [0x004A] = RemoteButton.Home,
        [0x0065] = RemoteButton.Menu,
        [0x0080] = RemoteButton.VolumeUp,
        [0x0081] = RemoteButton.VolumeDown,
        [0x0035] = RemoteButton.LiveTv,
        [0x0066] = RemoteButton.Power
    };

    public static readonly Dictionary<ushort, RemoteButton> Usages = new()
    {
        // Standard HID Keyboard usages
        [0x0052] = RemoteButton.Up,
        [0x0051] = RemoteButton.Down,
        [0x0050] = RemoteButton.Left,
        [0x004F] = RemoteButton.Right,
        [0x0028] = RemoteButton.Ok,
        [0x00F1] = RemoteButton.Back,
        [0x004A] = RemoteButton.Home,
        [0x0065] = RemoteButton.Menu,
        [0x0080] = RemoteButton.VolumeUp,
        [0x0081] = RemoteButton.VolumeDown,
        [0x0035] = RemoteButton.LiveTv,
        [0x0066] = RemoteButton.Power,

        // Consumer Control usages
        [0x0042] = RemoteButton.Up,
        [0x0043] = RemoteButton.Down,
        [0x0044] = RemoteButton.Left,
        [0x0045] = RemoteButton.Right,
        [0x0041] = RemoteButton.Ok,
        [0x0224] = RemoteButton.Back,
        [0x0223] = RemoteButton.Home,
        [0x0221] = RemoteButton.Menu,
        [0x00E9] = RemoteButton.VolumeUp,
        [0x00EA] = RemoteButton.VolumeDown,
        [0x00E2] = RemoteButton.Mute,
        [0x019E] = RemoteButton.Power
    };

    public static readonly string[] AdoptedNames =
    [
        "mi rc",
        "xiaomi bluetooth remote 2",
        "xiaomi bluetooth remote 2 pro",
        "小米蓝牙语音遥控器",
        "小米蓝牙遥控器2",
        "小米蓝牙遥控器2 pro",
        "arn9"
    ];

    public static bool IsCandidate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().ToLowerInvariant();
        if (clean.Contains("xiaomi") || clean.Contains("rc001") || clean.Contains("rc003") ||
            clean == "mi" || clean.StartsWith("mi ", StringComparison.Ordinal) || clean.Contains(" mi "))
        {
            return true;
        }
        foreach (var adopted in AdoptedNames)
        {
            if (clean.Contains(adopted)) return true;
        }
        return false;
    }

    public static bool TryParseReport(ReadOnlySpan<byte> data, out List<RemoteButton> buttons)
    {
        buttons = new();
        if (data.IsEmpty) return false;

        // Discard mouse reports (Report ID 3) and ATVV packets (e.g. AudioSync 0x0A),
        // but allow 8-byte no-Report-ID boot keyboard reports where data[0] is modifier bits (e.g. 0x03 = Ctrl+Shift).
        if (data.Length >= 3 && data.Length != 8 && data[0] is 0x03 or 0x0A) return false;

        ReadOnlySpan<byte> slice = data;
        bool hasKeyboardReportId = false;
        // If odd length, first byte is report ID (1 for keyboard, 2 for consumer)
        if (slice.Length > 1 && slice.Length % 2 != 0)
        {
            byte reportId = slice[0];
            if (reportId is not (0x01 or 0x02)) return false;
            hasKeyboardReportId = reportId == 0x01;
            slice = slice[1..];
        }

        if (slice.Length % 2 != 0 || slice.Length == 0) return false;

        // Check for all-zero release report
        bool allZero = true;
        for (int i = 0; i < slice.Length; i++)
        {
            if (slice[i] != 0) { allZero = false; break; }
        }
        if (allZero)
        {
            return true;
        }

        // Standard 8-byte HID boot keyboard report ([Modifier, Reserved, Key1..Key6]): parse 1-byte usages individually
        if (slice.Length == 8 && (data.Length == 8 || hasKeyboardReportId))
        {
            for (int i = 2; i < slice.Length; i++)
            {
                ushort usage = slice[i];
                if (usage != 0 && KeyboardUsages.TryGetValue(usage, out var btn))
                {
                    buttons.Add(btn);
                }
            }
            return buttons.Count > 0;
        }

        for (int i = 0; i < slice.Length; i += 2)
        {
            ushort usage = (ushort)(slice[i] | (slice[i + 1] << 8));
            if (usage != 0 && Usages.TryGetValue(usage, out var btn))
            {
                buttons.Add(btn);
            }
        }

        return buttons.Count > 0;
    }
}
