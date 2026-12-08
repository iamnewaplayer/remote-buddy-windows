// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations.Apps;

public sealed class WorkBuddyIntegration : AppIntegrationDefinition
{
    public override string Id => "workbuddy";
    public override PresetApplication PresetApplication => PresetApplication.WorkBuddy;
    public override string? LiteralDisplayName => "WorkBuddy";
    public override string DetailKey => "AppIntegration_WorkBuddy_Detail";

    // WorkBuddy.exe in the install root is only a launcher; the window that
    // actually takes foreground belongs to versions\<version>\WorkBuddy-app.exe.
    public override AppLaunchSpec Launch { get; } = new(
        ProcessNames: ["WorkBuddy-app", "WorkBuddy"],
        ExecutableNames: ["WorkBuddy-app.exe", "WorkBuddy.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\Programs\WorkBuddy\WorkBuddy.exe",
            @"%ProgramFiles%\WorkBuddy\WorkBuddy.exe"
        ]);

    public override ComposerFocusProfile Focus { get; } = new()
    {
        ScanControlKinds = [ComposerControlKind.Edit],
        ExactLabels = ["messageworkbuddy", "给workbuddy发送消息"],
        AdjacentButtonMode = ComposerAdjacentButtonMode.AnyComposerButton,
        AllowLowerHalfWideFallback = true,
        FallbackControlKinds = [ComposerControlKind.Edit],
        PreferStructuralEditRanking = true
    };
}
