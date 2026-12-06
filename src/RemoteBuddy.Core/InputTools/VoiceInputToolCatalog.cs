// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.InputTools.Tools;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools;

/// <summary>
/// Central registry of all supported voice input tools / IME presets.
/// </summary>
public static class VoiceInputToolCatalog
{
    private static readonly CustomInputTool FallbackTool = new();

    public static IReadOnlyList<VoiceInputToolDefinition> All { get; } =
    [
        new WeChatInputTool(),
        new DoubaoInputTool(),
        new ChatterflyInputTool(),
        new TypelessInputTool(),
        new WisprFlowInputTool(),
        new WindowsDictationTool(),
        FallbackTool
    ];

    private static readonly IReadOnlyDictionary<TargetInputTool, VoiceInputToolDefinition> ByTool =
        All.ToDictionary(definition => definition.Tool);

    public static VoiceInputToolDefinition Get(TargetInputTool tool) =>
        ByTool.TryGetValue(tool, out var definition) ? definition : FallbackTool;

    public static bool TryGet(TargetInputTool tool, out VoiceInputToolDefinition definition) =>
        ByTool.TryGetValue(tool, out definition!);
}
