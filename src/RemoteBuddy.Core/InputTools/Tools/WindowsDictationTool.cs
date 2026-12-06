// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class WindowsDictationTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.WindowsDictation;
    public override string DisplayNameKey => "Integrations_WinDictation_ShortTitle";
    public override string CardTitleKey => "Integrations_WinDictation_Title";
    public override string CardDescriptionKey => "Integrations_WinDictation_Desc";
    public override string DefaultShortcut => "Win+H";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.ClickToToggle;

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_WinDict_1"),
        AppLocalization.Get("Onboarding_Setup_WinDict_2"),
        AppLocalization.Get("Onboarding_Setup_WinDict_3"),
        string.Concat(
            AppLocalization.Get("Onboarding_Setup_WinDictationMic"),
            AppLocalization.IsChinese ? string.Empty : " ",
            AppLocalization.Get("Onboarding_Setup_WinDictationMicExtra")));
}
