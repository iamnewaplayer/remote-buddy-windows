// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations.Apps;

public sealed class DeepSeekIntegration : AppIntegrationDefinition
{
    public override string Id => "deepseek";
    public override PresetApplication PresetApplication => PresetApplication.DeepSeek;
    public override string? LiteralDisplayName => "DeepSeek";
    public override string DetailKey => "AppIntegration_DeepSeek_Detail";

    public override AppLaunchSpec Launch { get; } = new(
        ProcessNames: ["DeepSeek", "DeepSeek Harness"],
        ExecutableNames: ["DeepSeek.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\Programs\DeepSeek\DeepSeek.exe"
        ]);

    public override ComposerFocusProfile Focus { get; } = new()
    {
        ExactLabels = ["messagedeepseek", "给deepseek发送消息"],
        LabelPrefixes = ["描述你想要构建的内容"]
    };
}
