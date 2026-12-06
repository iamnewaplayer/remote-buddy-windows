// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class ChatterflyInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.Chatterfly;
    public override string DisplayNameKey => "Integrations_Chatterfly_Title";
    public override string CardDescriptionKey => "Integrations_Chatterfly_Setup";
    public override string DefaultShortcut => "Ctrl+Shift+V";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.HoldToTalk;
    // Chatterfly filters injected SendInput keystrokes, so it requires the USB/IP virtual keyboard.
    public override VoiceShortcutTransport Transport => VoiceShortcutTransport.UsbIpKeyboard;

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get(triggerMode == VoiceTriggerMode.HoldToTalk
            ? "Onboarding_Setup_Chatterfly_1_Hold"
            : "Onboarding_Setup_Chatterfly_1_Tap"),
        AppLocalization.Get("Onboarding_Setup_Chatterfly_2"),
        AppLocalization.Get("Onboarding_Setup_Chatterfly_3"),
        AppLocalization.Get("Onboarding_Setup_Chatterfly_4"));
}
