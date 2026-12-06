// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class TypelessInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.Typeless;
    public override string DisplayNameKey => "Integrations_Typeless_Title";
    public override string CardDescriptionKey => "Integrations_Typeless_Setup";
    public override string DefaultShortcut => "Ctrl+Alt+V";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.ClickToToggle;

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_Typeless_1"),
        AppLocalization.Get("Onboarding_Setup_Typeless_2"),
        AppLocalization.Get("Onboarding_Setup_Typeless_3"),
        AppLocalization.Get("Onboarding_Setup_Typeless_4Prefix") + WizardMicrophoneSetup);
}
