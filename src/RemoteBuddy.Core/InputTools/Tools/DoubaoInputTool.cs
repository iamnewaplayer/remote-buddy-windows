// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class DoubaoInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.DoubaoInput;
    public override string DisplayNameKey => "Integrations_Doubao_Title";
    public override string PresetButtonLabelKey => "Integrations_Doubao_Short";
    public override string CardDescriptionKey => "Integrations_Doubao_Setup";
    public override string DefaultShortcut => "RAlt";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.HoldToTalk;
    // Doubao filters injected SendInput keystrokes, so it requires the USB/IP virtual keyboard.
    public override VoiceShortcutTransport Transport => VoiceShortcutTransport.UsbIpKeyboard;

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_Doubao_1"),
        AppLocalization.Get("Onboarding_Setup_Doubao_2"),
        AppLocalization.Get("Onboarding_Setup_Doubao_3"),
        WizardMicrophoneSetup);
}
