// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using RemoteBuddy.Core.InputTools;

namespace RemoteBuddy.Core.Models;

public enum TargetInputTool
{
    WeChatInput,
    DoubaoInput,
    Chatterfly,
    Typeless,
    WindowsDictation,
    Custom,
    WisprFlow
}

public enum VoiceTriggerMode
{
    HoldToTalk,
    ClickToToggle
}

public class InputToolConfig
{
    public const string DefaultWeChatShortcut = "Ctrl+F5";
    public TargetInputTool Tool { get; set; } = TargetInputTool.WeChatInput;
    public VoiceTriggerMode TriggerMode { get; set; } = VoiceTriggerMode.HoldToTalk;
    public string Shortcut { get; set; } = DefaultWeChatShortcut;
    public string PreferredAudioInputDevice { get; set; } = "CABLE Output";

    [JsonIgnore]
    public bool UsesUsbIpShortcut => UsesUsbIp(Tool);

    public static bool UsesUsbIp(TargetInputTool tool) =>
        VoiceInputToolCatalog.Get(tool).Transport == VoiceShortcutTransport.UsbIpKeyboard;
}
