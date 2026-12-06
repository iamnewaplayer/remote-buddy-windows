// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class CustomInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.Custom;
    public override string DisplayNameKey => "Integrations_Custom_Title";
    public override string CardDescriptionKey => "Integrations_Custom_Desc";
    public override bool IsFullWidthCard => true;
    public override string DefaultShortcut => "Ctrl+Shift+V";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.HoldToTalk;
    public override bool AllowExternalTranscriptionConfirmation => true;
    public override bool AlwaysShowShortcutEditor => true;
    public override bool UsesCustomTranscriptionInstructions => true;

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_Custom_1"),
        AppLocalization.Get("Onboarding_Setup_Custom_2"),
        AppLocalization.Get("Onboarding_Setup_Custom_3"),
        WizardMicrophoneSetup);
}
