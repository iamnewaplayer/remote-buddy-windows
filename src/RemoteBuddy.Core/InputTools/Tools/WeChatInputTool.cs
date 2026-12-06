// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class WeChatInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.WeChatInput;
    public override string DisplayNameKey => "Integrations_WeChat_Title";
    public override string CardDescriptionKey => "Integrations_WeChat_Setup";
    public override string DefaultShortcut => InputToolConfig.DefaultWeChatShortcut;
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.HoldToTalk;

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_WeChat_1"),
        AppLocalization.Get("Onboarding_Setup_WeChat_2"),
        AppLocalization.Get("Onboarding_Setup_WeChat_3"),
        WizardMicrophoneSetup);
}
