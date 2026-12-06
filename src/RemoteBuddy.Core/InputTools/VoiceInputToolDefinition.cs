// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools;

public enum VoiceShortcutTransport
{
    SendInput,
    UsbIpKeyboard
}

public enum VoiceTriggerBehavior
{
    StandardHoldOrToggle
}

public sealed record VoiceInputToolSetupSteps(
    string ModeInstruction,
    string ShortcutInstruction,
    string GlobalInstruction,
    string MicrophoneInstruction);

/// <summary>
/// Self-contained descriptor for a supported voice input tool / IME integration.
/// </summary>
public abstract class VoiceInputToolDefinition
{
    public abstract TargetInputTool Tool { get; }
    public abstract string DisplayNameKey { get; }
    public virtual string CardTitleKey => DisplayNameKey;
    public virtual string PresetButtonLabelKey => DisplayNameKey;
    public abstract string CardDescriptionKey { get; }
    public virtual bool IsFullWidthCard => false;

    public abstract string DefaultShortcut { get; }
    public abstract VoiceTriggerMode DefaultTriggerMode { get; }
    public virtual IReadOnlyList<VoiceTriggerMode> SupportedTriggerModes =>
        [VoiceTriggerMode.HoldToTalk, VoiceTriggerMode.ClickToToggle];

    public virtual VoiceShortcutTransport Transport => VoiceShortcutTransport.SendInput;
    public virtual VoiceTriggerBehavior TriggerBehavior => VoiceTriggerBehavior.StandardHoldOrToggle;

    public virtual bool AllowExternalTranscriptionConfirmation => false;
    public virtual bool AlwaysShowShortcutEditor => false;
    public virtual bool UsesCustomTranscriptionInstructions => false;

    public abstract VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode);

    public string GetDisplayName() => AppLocalization.Get(DisplayNameKey);
    public string GetCardTitle() => AppLocalization.Get(CardTitleKey);
    public string GetPresetButtonLabel() => AppLocalization.Get(PresetButtonLabelKey);
    public string GetCardDescription() => AppLocalization.Get(CardDescriptionKey);

    public string FormatSetupInstructions(VoiceTriggerMode triggerMode)
    {
        var steps = BuildSetupSteps(triggerMode);
        return AppLocalization.Format(
            "Onboarding_Setup_Format",
            steps.ModeInstruction,
            steps.ShortcutInstruction,
            steps.GlobalInstruction,
            steps.MicrophoneInstruction);
    }

    protected static string WizardMicrophoneSetup => AppLocalization.Get("Onboarding_Setup_WizardMic");
}
