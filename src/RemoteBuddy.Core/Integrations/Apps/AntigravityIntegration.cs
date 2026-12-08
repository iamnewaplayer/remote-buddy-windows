// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations.Apps;

public sealed class AntigravityIntegration : AppIntegrationDefinition
{
    public override string Id => "antigravity";
    public override PresetApplication PresetApplication => PresetApplication.Antigravity;
    public override string? LiteralDisplayName => "Antigravity";
    public override string DetailKey => "AppIntegration_Antigravity_Detail";

    public override AppLaunchSpec Launch { get; } = new(
        ProcessNames: ["Antigravity", "Antigravity Agent"],
        ExecutableNames: ["Antigravity.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\Programs\Antigravity\Antigravity.exe",
            @"%ProgramFiles%\Antigravity\Antigravity.exe"
        ]);

    public override ComposerFocusProfile Focus { get; } = new()
    {
        ExactLabels = ["askagent", "messageagent", "agentinput", "向agent提问"],
        AllowLowerHalfWideFallback = true,
        FallbackControlKinds = [ComposerControlKind.ComboBox, ComposerControlKind.Edit]
    };
}
