// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations.Apps;

public sealed class ClaudeIntegration : AppIntegrationDefinition
{
    public override string Id => "claude";
    public override PresetApplication PresetApplication => PresetApplication.Claude;
    public override string? LiteralDisplayName => "Claude";
    public override string DetailKey => "AppIntegration_Claude_Detail";

    public override AppLaunchSpec Launch { get; } = new(
        ProcessNames: ["Claude"],
        ExecutableNames: ["Claude.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\AnthropicClaude\Claude.exe",
            @"%LocalAppData%\Programs\Claude\Claude.exe"
        ]);

    public override ComposerFocusProfile Focus { get; } = new()
    {
        ExactLabels = ["replytoclaude", "messageclaude", "回复claude"]
    };
}
