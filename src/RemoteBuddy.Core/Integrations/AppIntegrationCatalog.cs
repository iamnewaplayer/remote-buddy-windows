// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Integrations.Apps;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations;

/// <summary>
/// Central registry of all supported application integrations and shared
/// composer-matching helpers.
/// </summary>
public static class AppIntegrationCatalog
{
    private static readonly HashSet<string> CommonComposerAutomationIds = new(StringComparer.Ordinal)
    {
        "composer",
        "chatinput",
        "chatinputfield",
        "messageinput",
        "prompteditor"
    };

    private static readonly HashSet<string> CommonComposerLabels = new(StringComparer.Ordinal)
    {
        "messageinput",
        "chatinput",
        "promptinput",
        "输入消息",
        "消息输入",
        "对话输入框"
    };

    public static IReadOnlyList<AppIntegrationDefinition> All { get; } =
    [
        new WeChatIntegration(),
        new AntigravityIntegration(),
        new ChatGptIntegration(),
        new ClaudeIntegration(),
        new DeepSeekIntegration(),
        new WorkBuddyIntegration()
    ];

    private static readonly IReadOnlyDictionary<string, AppIntegrationDefinition> ById =
        All.ToDictionary(definition => definition.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<PresetApplication, AppIntegrationDefinition> ByPresetApplication =
        All.ToDictionary(definition => definition.PresetApplication);

    private static readonly IReadOnlyDictionary<string, AppIntegrationDefinition> ByProcessName =
        BuildProcessNameMap();

    private static Dictionary<string, AppIntegrationDefinition> BuildProcessNameMap()
    {
        var map = new Dictionary<string, AppIntegrationDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in All)
        {
            foreach (string processName in definition.Launch.ProcessNames)
            {
                if (!map.TryAdd(processName, definition))
                {
                    throw new InvalidOperationException(
                        $"Duplicate process name '{processName}' in app integration catalog.");
                }
            }
        }
        return map;
    }

    public static bool TryGetById(string id, out AppIntegrationDefinition definition) =>
        ById.TryGetValue(id, out definition!);

    public static bool TryGetByProcessName(string processName, out AppIntegrationDefinition definition) =>
        ByProcessName.TryGetValue(processName, out definition!);

    public static bool TryGetByPresetApplication(PresetApplication presetApplication, out AppIntegrationDefinition definition) =>
        ByPresetApplication.TryGetValue(presetApplication, out definition!);

    public static string Normalize(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    public static bool IsExcluded(string normalizedText) =>
        normalizedText.Contains("search", StringComparison.Ordinal) ||
        normalizedText.Contains("password", StringComparison.Ordinal) ||
        normalizedText.Contains("terminal", StringComparison.Ordinal) ||
        normalizedText.Contains("codeeditor", StringComparison.Ordinal) ||
        normalizedText.Contains("搜索", StringComparison.Ordinal) ||
        normalizedText.Contains("密码", StringComparison.Ordinal) ||
        normalizedText.Contains("终端", StringComparison.Ordinal);

    public static int ScoreComposer(string integrationId, string automationId, string name)
    {
        var profile = TryGetById(integrationId, out var definition)
            ? definition.Focus
            : ComposerFocusProfile.Generic;
        return ScoreComposer(profile, automationId, name);
    }

    public static int ScoreComposer(ComposerFocusProfile profile, string automationId, string name)
    {
        string key = Normalize(automationId);
        string label = Normalize(name);
        if (IsExcluded(key) || IsExcluded(label)) return 0;

        if (CommonComposerAutomationIds.Contains(key) ||
            profile.AutomationIds.Contains(key, StringComparer.Ordinal))
        {
            return 2;
        }

        if (CommonComposerLabels.Contains(label) ||
            profile.ExactLabels.Contains(label, StringComparer.Ordinal) ||
            profile.LabelPrefixes.Any(prefix => label.StartsWith(prefix, StringComparison.Ordinal)))
        {
            return 1;
        }

        return 0;
    }

    public static bool MatchesAdjacentButtons(ComposerAdjacentButtonMode mode, IEnumerable<string> buttonNames)
    {
        if (mode == ComposerAdjacentButtonMode.None)
            return false;

        bool hasVoice = false;
        bool hasSendOrStop = false;
        foreach (string name in buttonNames)
        {
            string label = Normalize(name);
            bool isVoice = IsVoiceOrDictateButtonLabel(label);
            bool isSendOrStop = IsSendOrStopButtonLabel(label);
            if (mode == ComposerAdjacentButtonMode.AnyComposerButton && (isVoice || isSendOrStop))
                return true;

            hasVoice |= isVoice;
            hasSendOrStop |= isSendOrStop;
            if (mode == ComposerAdjacentButtonMode.VoiceAndSendButtons && hasVoice && hasSendOrStop)
                return true;
        }
        return false;
    }

    private static bool IsVoiceOrDictateButtonLabel(string label) =>
        label is "听写" or "dictate" ||
        label.StartsWith("语音输入", StringComparison.Ordinal) ||
        label.StartsWith("voiceinput", StringComparison.Ordinal);

    private static bool IsSendOrStopButtonLabel(string label) =>
        label is "发送" or "发送消息" or "send" or "sendmessage" or
        "停止" or "停止生成" or "stop" or "stopgenerating";
}
