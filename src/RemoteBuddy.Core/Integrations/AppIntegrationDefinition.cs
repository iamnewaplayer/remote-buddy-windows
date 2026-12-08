// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations;

public enum ComposerControlKind
{
    Edit,
    ComboBox,
    Document,
    Custom
}

public enum ComposerAdjacentButtonMode
{
    None,
    AnyComposerButton,
    VoiceAndSendButtons
}

public sealed record AppLaunchSpec(
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<string> ExecutableNames,
    IReadOnlyList<string> CandidatePaths,
    IReadOnlyList<string>? StartMenuKeywords = null);

public sealed record ComposerFocusProfile
{
    public IReadOnlyList<ComposerControlKind> ScanControlKinds { get; init; } =
    [
        ComposerControlKind.Edit,
        ComposerControlKind.ComboBox,
        ComposerControlKind.Custom,
        ComposerControlKind.Document
    ];

    public IReadOnlyList<string> AutomationIds { get; init; } = [];
    public IReadOnlyList<string> ExactLabels { get; init; } = [];
    public IReadOnlyList<string> LabelPrefixes { get; init; } = [];
    public ComposerAdjacentButtonMode AdjacentButtonMode { get; init; } = ComposerAdjacentButtonMode.None;
    public bool AllowLowerHalfWideFallback { get; init; }
    public IReadOnlyList<ComposerControlKind> FallbackControlKinds { get; init; } = [ComposerControlKind.Edit];
    public bool PreferStructuralEditRanking { get; init; }

    public static ComposerFocusProfile Generic { get; } = new();
}

/// <summary>
/// Self-contained descriptor for a supported application integration, uniting
/// UI metadata, process/launch definitions, and composer focus rules.
/// </summary>
public abstract class AppIntegrationDefinition
{
    public abstract string Id { get; }
    public abstract PresetApplication PresetApplication { get; }
    public virtual string? DisplayNameKey => null;
    public virtual string? LiteralDisplayName => null;
    public abstract string DetailKey { get; }
    public abstract AppLaunchSpec Launch { get; }
    public abstract ComposerFocusProfile Focus { get; }

    public string GetDisplayName() =>
        DisplayNameKey != null ? AppLocalization.Get(DisplayNameKey) : (LiteralDisplayName ?? Id);

    public string GetDetail() => AppLocalization.Get(DetailKey);

    public int ScoreComposer(string automationId, string name) =>
        AppIntegrationCatalog.ScoreComposer(Focus, automationId, name);

    public bool MatchesAdjacentButtons(IEnumerable<string> buttonNames) =>
        AppIntegrationCatalog.MatchesAdjacentButtons(Focus.AdjacentButtonMode, buttonNames);
}
