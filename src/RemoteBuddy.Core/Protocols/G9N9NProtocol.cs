// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Protocols;

public static class G9N9NProtocol
{
    public const ushort VendorId = 0x18D1;
    public const ushort ProductId = 0x9450;
    public const ushort GoogleStreamerProductId = 0x9451;

    /// <summary>
    /// Google vendor GATT service used by G9N9N remotes configured for TV CEC/IR control
    /// to report TV-control buttons (Power, VolumeUp, VolumeDown, Mute, Input) outside HID (0x1812).
    /// </summary>
    public static readonly Guid VendorTvControlServiceUuid = new("D343BFC0-5A21-4F05-BC7D-AF01F617B664");
    public static readonly Guid VendorTvControlNotifyUuid = new("D343BFC5-5A21-4F05-BC7D-AF01F617B664");

    public sealed record IndexedConsumerLayout(uint ReportId, ushort[] Usages, int ReportCount);

    /// <summary>
    /// Parses a 3-byte notification from Google vendor characteristic D343BFC5:
    /// [state (0x00=down, 0x01=up), 0x00, androidKeyCode].
    /// </summary>
    public static bool TryParseVendorTvKeyNotification(ReadOnlySpan<byte> data, out RemoteButton button, out bool isDown)
    {
        if (data.Length != 3 || data[1] != 0x00)
        {
            button = default;
            isDown = false;
            return false;
        }

        if (data[0] == 0x00)
        {
            isDown = true;
        }
        else if (data[0] == 0x01)
        {
            isDown = false;
        }
        else
        {
            button = default;
            isDown = false;
            return false;
        }

        switch (data[2])
        {
            case 0x18: // KEYCODE_VOLUME_UP
                button = RemoteButton.VolumeUp;
                return true;
            case 0x19: // KEYCODE_VOLUME_DOWN
                button = RemoteButton.VolumeDown;
                return true;
            case 0x1A: // KEYCODE_POWER
                button = RemoteButton.Power;
                return true;
            case 0xA4: // KEYCODE_VOLUME_MUTE
                button = RemoteButton.Mute;
                return true;
            case 0xB2: // KEYCODE_TV_INPUT
                button = RemoteButton.Input;
                return true;
            default:
                button = default;
                isDown = false;
                return false;
        }
    }

    public static bool IsGoogleProductId(ushort productId) =>
        productId is ProductId or GoogleStreamerProductId;

    public static RemoteModelType? IdentifyModelFromPnp(ushort vendorId, ushort productId) =>
        vendorId == VendorId
            ? productId switch
            {
                ProductId => RemoteModelType.GoogleG9N9N,
                GoogleStreamerProductId => RemoteModelType.GoogleGY3LE,
                _ => null
            }
            : null;

    public static RemoteModelType? IdentifyModelFromDisModelNumber(string? modelNumber)
    {
        if (string.IsNullOrWhiteSpace(modelNumber)) return null;
        string trimmed = modelNumber.Trim();
        if (trimmed.Equals("GY3LE", StringComparison.OrdinalIgnoreCase)) return RemoteModelType.GoogleGY3LE;
        if (ZTKAIR57Protocol.IsMatchingModelNumber(trimmed)) return RemoteModelType.GoogleZTKAIR57;
        if (trimmed.Equals("G9N9N", StringComparison.OrdinalIgnoreCase)) return RemoteModelType.GoogleG9N9N;
        return null;
    }

    public static readonly Dictionary<ushort, RemoteButton> ConsumerButtons = new()
    {
        [0x0042] = RemoteButton.Up,
        [0x0043] = RemoteButton.Down,
        [0x0044] = RemoteButton.Left,
        [0x0045] = RemoteButton.Right,
        [0x0041] = RemoteButton.Ok,
        [0x0224] = RemoteButton.Back,
        [0x0223] = RemoteButton.Home,
        [0x00E9] = RemoteButton.VolumeUp,
        [0x00EA] = RemoteButton.VolumeDown,
        [0x00E2] = RemoteButton.Mute,
        [0x00CD] = RemoteButton.PlayPause,
        [0x0077] = RemoteButton.YouTube,
        [0x0078] = RemoteButton.Netflix,
        [0x0079] = RemoteButton.Custom,
        [0x0189] = RemoteButton.Input,
        [0x0089] = RemoteButton.Input,
        [0x019E] = RemoteButton.Power,
        [0x0221] = RemoteButton.Menu
    };

    public static readonly ushort[] IndexedConsumerUsages =
    [
        0x019E, // 1: Power
        0x00CD, // 2: Play/Pause
        0x0042, // 3: Up
        0x0043, // 4: Down
        0x0044, // 5: Left
        0x0045, // 6: Right
        0x0041, // 7: Ok
        0x00E2, // 8: Mute
        0x0221, // 9: App
        0x0223, // 10: Home
        0x0224, // 11: Back
        0x00E9, // 12: VolUp
        0x00EA, // 13: VolDown
        0x0077, // 14: YouTube
        0x0078, // 15: Netflix
        0x0079, // 16: Custom
        0x0089  // 17: Input
    ];

    public static readonly byte[] IndexedConsumerDescriptor =
    [
        0x05, 0x0c, 0x09, 0x01, 0xa1, 0x01, 0x85, 0x01,
        0x0a, 0x9e, 0x01, 0x09, 0xcd, 0x09, 0x42, 0x09,
        0x43, 0x09, 0x44, 0x09, 0x45, 0x09, 0x41, 0x09,
        0xe2, 0x0a, 0x21, 0x02, 0x0a, 0x23, 0x02, 0x0a,
        0x24, 0x02, 0x09, 0xe9, 0x09, 0xea, 0x09, 0x77,
        0x09, 0x78, 0x09, 0x79, 0x09, 0x89, 0x15, 0x01,
        0x25, 0x11, 0x95, 0x02, 0x75, 0x08, 0x81, 0x00,
        0xc0
    ];

    private static readonly ushort[] RequiredDPadAndOkUsages = [0x0041, 0x0042, 0x0043, 0x0044, 0x0045];

    public static bool TryMapConsumerUsage(ushort usage, RemoteModelType modelType, out RemoteButton button)
    {
        if (modelType == RemoteModelType.GoogleGY3LE && usage is 0x0089 or 0x0189 or 0x0079 or 0x022A)
        {
            button = RemoteButton.Custom;
            return true;
        }
        return ConsumerButtons.TryGetValue(usage, out button);
    }

    public static bool IsGoogleStreamerCandidate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().ToLowerInvariant().Replace("_", " ").Replace("-", " ");
        return clean is "google tv remote"
            or "google tv streamer remote"
            or "google tv streamer voice remote"
            or "gy3le"
            or "google tv 遥控器";
    }

    public static bool IsCandidate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (IsGoogleStreamerCandidate(name)) return true;
        string clean = name.Trim().ToLowerInvariant().Replace("_", " ").Replace("-", " ");
        return clean.Contains("chromecast") || clean.Contains("g9n9n");
    }

    public static IndexedConsumerLayout? ParseIndexedConsumerLayout(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.IsEmpty) return null;
        if (descriptor.StartsWith(IndexedConsumerDescriptor))
        {
            return new IndexedConsumerLayout(1, IndexedConsumerUsages, 2);
        }

        int index = 0;
        uint usagePage = 0;
        uint reportId = 0;
        int reportSize = 0;
        int reportCount = 0;
        int? logicalMinimum = null;
        int? logicalMaximum = null;
        var localUsages = new List<ushort>();
        int collectionDepth = 0;
        bool inConsumerControlAppCollection = false;
        bool seenConsumerControlAppCollection = false;
        IndexedConsumerLayout? matchedLayout = null;

        static uint UnsignedValue(ReadOnlySpan<byte> bytes, int offset, int size)
        {
            uint value = 0;
            for (int i = 0; i < size; i++)
            {
                value |= (uint)bytes[offset + i] << (8 * i);
            }
            return value;
        }

        static int SignedValue(ReadOnlySpan<byte> bytes, int offset, int size) => size switch
        {
            1 => (sbyte)bytes[offset],
            2 => unchecked((short)(bytes[offset] | (bytes[offset + 1] << 8))),
            4 => unchecked((int)UnsignedValue(bytes, offset, 4)),
            _ => 0
        };

        while (index < descriptor.Length)
        {
            byte header = descriptor[index];
            if (header == 0xFE) return null;
            int sizeCode = header & 0x03;
            int size = sizeCode == 3 ? 4 : sizeCode;
            int payloadOffset = index + 1;
            if (payloadOffset + size > descriptor.Length) return null;
            byte itemTagAndType = (byte)(header & 0xFC);
            index = payloadOffset + size;

            switch (itemTagAndType)
            {
                case 0x04: // Usage Page (Global)
                    usagePage = UnsignedValue(descriptor, payloadOffset, size);
                    break;
                case 0x84: // Report ID (Global)
                    reportId = UnsignedValue(descriptor, payloadOffset, size);
                    break;
                case 0x14: // Logical Minimum (Global)
                    logicalMinimum = SignedValue(descriptor, payloadOffset, size);
                    break;
                case 0x24: // Logical Maximum (Global)
                    logicalMaximum = SignedValue(descriptor, payloadOffset, size);
                    break;
                case 0x74: // Report Size (Global)
                    reportSize = (int)UnsignedValue(descriptor, payloadOffset, size);
                    break;
                case 0x94: // Report Count (Global)
                    reportCount = (int)UnsignedValue(descriptor, payloadOffset, size);
                    break;
                case 0x08: // Usage (Local)
                    ushort usage = unchecked((ushort)UnsignedValue(descriptor, payloadOffset, size));
                    if (inConsumerControlAppCollection && usagePage == 0x0C)
                    {
                        localUsages.Add(usage);
                    }
                    else if (!inConsumerControlAppCollection)
                    {
                        localUsages = [usage];
                    }
                    break;
                case 0xA0: // Collection (Main)
                    uint collectionType = UnsignedValue(descriptor, payloadOffset, size);
                    if (collectionDepth == 0 && !seenConsumerControlAppCollection &&
                        usagePage == 0x0C && collectionType == 0x01 &&
                        localUsages.Count > 0 && localUsages[^1] == 0x0001)
                    {
                        inConsumerControlAppCollection = true;
                        seenConsumerControlAppCollection = true;
                        localUsages.Clear();
                    }
                    collectionDepth++;
                    break;
                case 0xC0: // End Collection (Main)
                    collectionDepth--;
                    if (collectionDepth <= 0)
                    {
                        if (inConsumerControlAppCollection)
                        {
                            return matchedLayout;
                        }
                        collectionDepth = 0;
                    }
                    localUsages.Clear();
                    break;
                case 0x80: // Input (Main)
                    uint flags = UnsignedValue(descriptor, payloadOffset, size);
                    if (inConsumerControlAppCollection &&
                        matchedLayout == null &&
                        (flags & 0x03) == 0 &&
                        reportSize == 8 &&
                        logicalMinimum == 1 &&
                        logicalMaximum == localUsages.Count &&
                        reportCount is >= 1 and <= 4 &&
                        reportId > 0 &&
                        RequiredDPadAndOkUsages.All(localUsages.Contains))
                    {
                        matchedLayout = new IndexedConsumerLayout(reportId, [.. localUsages], reportCount);
                    }
                    localUsages.Clear();
                    break;
                case 0x90: // Output (Main)
                case 0xB0: // Feature (Main)
                    localUsages.Clear();
                    break;
            }
        }

        return null;
    }

    public static bool TryParseIndexedConsumerReport(
        ReadOnlySpan<byte> data,
        IndexedConsumerLayout layout,
        out List<RemoteButton> buttons,
        RemoteModelType modelType = RemoteModelType.GoogleG9N9N,
        bool payloadOnly = false)
    {
        buttons = new();
        if (data.IsEmpty || layout.ReportId == 0 || layout.ReportId > byte.MaxValue) return false;

        ReadOnlySpan<byte> slice;
        if (payloadOnly)
        {
            if (data.Length < 1 || data.Length > layout.ReportCount) return false;
            slice = data;
        }
        else
        {
            if (data.Length == 1 && data[0] == 0)
            {
                return true;
            }
            if (data.Length == layout.ReportCount + 1 && data[0] == (byte)layout.ReportId)
            {
                slice = data[1..];
            }
            else if (data.Length == layout.ReportCount)
            {
                slice = data;
            }
            else
            {
                return false;
            }
        }

        foreach (byte index in slice)
        {
            if (index > layout.Usages.Length) return false;
        }

        foreach (byte index in slice)
        {
            if (index == 0) continue;
            ushort usage = layout.Usages[index - 1];
            if (TryMapConsumerUsage(usage, modelType, out var btn))
            {
                buttons.Add(btn);
            }
        }
        return true;
    }

    public static bool TryParseReport1(ReadOnlySpan<byte> data, out List<RemoteButton> buttons,
        RemoteModelType modelType = RemoteModelType.GoogleG9N9N)
    {
        buttons = new();
        if (data.IsEmpty) return false;

        ReadOnlySpan<byte> slice = data;
        if (slice.Length >= 3 && slice[0] == 1)
        {
            slice = slice[1..];
        }

        if (slice.IsEmpty) return false;

        bool hasValidIndex = false;
        for (int i = 0; i < slice.Length && i < 2; i++)
        {
            byte index = slice[i];
            if (index == 0) continue;
            if (index <= IndexedConsumerUsages.Length)
            {
                hasValidIndex = true;
                ushort usage = IndexedConsumerUsages[index - 1];
                if (TryMapConsumerUsage(usage, modelType, out var btn))
                {
                    buttons.Add(btn);
                }
            }
            else
            {
                return false;
            }
        }

        return buttons.Count > 0 || hasValidIndex || (slice.Length >= 1 && slice[0] == 0);
    }

    public static bool TryParseReport2(ReadOnlySpan<byte> data, out List<RemoteButton> buttons,
        RemoteModelType modelType = RemoteModelType.GoogleG9N9N)
    {
        buttons = new();
        if (data.IsEmpty) return false;

        ReadOnlySpan<byte> slice = data;
        if (slice.Length >= 3 && slice[0] == 2 && (slice.Length % 2 != 0 || (slice.Length == 4 && slice[3] == 0)))
        {
            slice = slice[1..];
        }

        if (slice.Length < 2) return false;

        int usableLength = slice.Length - (slice.Length % 2);
        bool hasNonZero = false;
        for (int i = 0; i < usableLength; i += 2)
        {
            ushort usage = (ushort)(slice[i] | (slice[i + 1] << 8));
            if (usage != 0)
            {
                hasNonZero = true;
                if (TryMapConsumerUsage(usage, modelType, out var btn))
                {
                    buttons.Add(btn);
                }
            }
        }

        return buttons.Count > 0 || !hasNonZero;
    }

    public static bool TryParseReport(ReadOnlySpan<byte> data, out List<RemoteButton> buttons,
        RemoteModelType modelType = RemoteModelType.GoogleG9N9N)
    {
        buttons = new();
        if (data.IsEmpty) return false;

        // Case: 1 byte (short report payload or release)
        if (data.Length == 1)
        {
            byte val = data[0];
            if (val == 0)
            {
                return true; // release
            }
            if (val <= IndexedConsumerUsages.Length)
            {
                ushort usage = IndexedConsumerUsages[val - 1];
                if (TryMapConsumerUsage(usage, modelType, out var btn))
                {
                    buttons.Add(btn);
                    return true;
                }
            }
            return false;
        }

        // With Report ID 1 (Report 1 is 1 byte ID + 2 bytes indexed slots)
        if (data.Length == 3 && data[0] == 1)
        {
            return TryParseReport1(data, out buttons, modelType);
        }

        // With Report ID 2 (odd length = 1 byte ID + 16-bit usages, or padded 4-byte [0x02, lo, hi, 0x00])
        if (data.Length >= 3 && data[0] == 2 && (data.Length % 2 != 0 || (data.Length == 4 && data[3] == 0)))
        {
            return TryParseReport2(data, out buttons, modelType);
        }

        // Without Report ID:
        // Case A: 2 bytes
        if (data.Length == 2)
        {
            // All-zero is the universal release report for 2-byte reports
            if (data[0] == 0 && data[1] == 0)
            {
                buttons = new();
                return true;
            }

            // Check Report 1 (indices <= 17)
            if (TryParseReport1(data, out buttons, modelType) && buttons.Count > 0)
            {
                return true;
            }

            // Check Report 2 (16-bit usage)
            if (TryParseReport2(data, out buttons, modelType) && buttons.Count > 0)
            {
                return true;
            }

            return false;
        }

        // Case B: Even length >= 4 without Report ID
        if (data.Length >= 4 && data.Length % 2 == 0)
        {
            bool allZero = true;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != 0) { allZero = false; break; }
            }
            if (allZero)
            {
                buttons = new();
                return true;
            }

            if (TryParseReport2(data, out buttons, modelType) && buttons.Count > 0)
            {
                return true;
            }
        }

        return false;
    }
}
