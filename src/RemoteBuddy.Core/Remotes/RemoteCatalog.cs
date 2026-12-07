// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes.GoogleG9N9N;
using RemoteBuddy.Core.Remotes.GoogleGY3LE;
using RemoteBuddy.Core.Remotes.GoogleZTKAIR57;
using RemoteBuddy.Core.Remotes.T1Remote;
using RemoteBuddy.Core.Remotes.Xiaomi;

namespace RemoteBuddy.Core.Remotes;

/// <summary>
/// Central registry of all supported remote control definitions, discovery rules, and decoders.
/// </summary>
public static class RemoteCatalog
{
    private static readonly UnknownRemoteDefinition UnknownDefinition = new();

    // Registration order defines first-match precedence for DetectModelTypeByName and HID PID/keyword inference:
    // specific models (T1, XiaomiARN9, XiaomiRC003, GoogleGY3LE) must precede broader siblings (XiaomiRC001, GoogleG9N9N).
    // ZTKA-IR57 shares 18D1:9451 with GY3LE and is BLE/DIS-only, so it follows GY3LE and declares no ProductIds.
    public static IReadOnlyList<IRemoteDefinition> All { get; } =
    [
        new T1RemoteDefinition(),
        new XiaomiARN9Remote(),
        new XiaomiRC003Remote(),
        new XiaomiRC001Remote(),
        new GoogleGY3LERemote(),
        new GoogleZTKAIR57Remote(),
        new GoogleG9N9NRemote()
    ];

    private static readonly IReadOnlyDictionary<RemoteModelType, IRemoteDefinition> ByModel =
        All.ToDictionary(definition => definition.ModelType);

    private static readonly IReadOnlyList<IRemoteDefinition> HidVendorFallbackOrder =
    [
        ByModel[RemoteModelType.GoogleG9N9N],
        ByModel[RemoteModelType.T1Remote],
        ByModel[RemoteModelType.XiaomiRC003]
    ];

    public static IRemoteDefinition Get(RemoteModelType modelType) =>
        ByModel.TryGetValue(modelType, out var definition) ? definition : UnknownDefinition;

    public static IRemoteDefinition GetOrDefault(RemoteModelType? modelType) =>
        Get(modelType ?? RemoteModelType.Unknown);

    public static bool IsCandidateBluetoothName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (All.Any(definition => definition.MatchesBluetoothName(name)) || XiaomiProtocol.IsCandidate(name));

    public static RemoteModelType DetectModelTypeByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return RemoteModelType.Unknown;

        foreach (var definition in All)
        {
            if (definition.MatchesBluetoothName(name))
            {
                return definition.ModelType;
            }
        }

        if (XiaomiProtocol.IsCandidate(name))
        {
            return RemoteModelType.XiaomiRC003;
        }

        return RemoteModelType.Unknown;
    }

    public static RemoteModelType? RefineModelTypeFromHardware(RemoteModelType currentModel, RemoteDeviceInformation? info)
    {
        // DIS ModelNumber (2A24) is more specific than PnP ID. For 18D1:9451 it
        // distinguishes ZTKA-IR57 from GY3LE, which share the same VID/PID.
        if (!string.IsNullOrWhiteSpace(info?.ModelNumber))
        {
            foreach (var definition in All)
            {
                if (definition.CanRefineModelTypeFrom(currentModel) &&
                    definition.MatchesDisModelNumber(info.ModelNumber) &&
                    definition.ModelType != currentModel)
                {
                    return definition.ModelType;
                }
            }
        }

        if (info?.PnpId is { } pnp)
        {
            foreach (var definition in All)
            {
                if (definition.CanRefineModelTypeFrom(currentModel) &&
                    definition.MatchesPnpId(pnp.VendorId, pnp.ProductId) &&
                    definition.ModelType != currentModel)
                {
                    return definition.ModelType;
                }
            }
        }

        return null;
    }

    public static bool RequiresLowNibbleFirstForDisModel(string? modelNumber) =>
        !string.IsNullOrWhiteSpace(modelNumber) &&
        All.Any(definition => definition.Capabilities.UsesLowNibbleFirstAdpcm &&
                              definition.MatchesDisModelNumber(modelNumber));

    public static bool RequiresPnpVersionReadForHidIdentity(ushort vendorId, ushort productId)
    {
        foreach (var definition in All)
        {
            if (definition.MatchesPnpId(vendorId, productId))
            {
                return definition.Capabilities.RequiresPnpVersionReadBeforeVoice;
            }
        }
        return false;
    }

    public static RemoteModelType InferModelTypeFromHid(uint vendorId, uint productId, string? devicePath)
    {
        if (vendorId != 0)
        {
            ushort vid = unchecked((ushort)vendorId);
            ushort pid = unchecked((ushort)productId);
            foreach (var definition in All)
            {
                if (definition.MatchesPnpId(vid, pid))
                {
                    return definition.ModelType;
                }
            }

            foreach (var definition in HidVendorFallbackOrder)
            {
                if (definition.VendorIds.Contains(vid))
                {
                    return definition.ModelType;
                }
            }
        }

        if (!string.IsNullOrEmpty(devicePath))
        {
            string upper = devicePath.ToUpperInvariant();
            foreach (var definition in All)
            {
                if (definition.MatchesHidPathByPidOrKeyword(upper))
                {
                    return definition.ModelType;
                }
            }

            foreach (var definition in HidVendorFallbackOrder)
            {
                if (definition.MatchesHidPathByVendor(upper))
                {
                    return definition.ModelType;
                }
            }
        }

        return RemoteModelType.Unknown;
    }

    public static bool IsKnownHidRemote(uint vendorId, uint productId, string? devicePath)
    {
        if (vendorId != 0)
        {
            ushort vid = unchecked((ushort)vendorId);
            return All.Any(definition => definition.VendorIds.Contains(vid));
        }

        if (!string.IsNullOrEmpty(devicePath))
        {
            string upper = devicePath.ToUpperInvariant();
            return All.Any(definition => definition.MatchesHidDevicePath(upper));
        }

        return false;
    }

    public static RemoteHidDecodeResult DecodeHidReport(RemoteModelType modelType, ReadOnlySpan<byte> report) =>
        Get(modelType).DecodeHidReport(report);
}
