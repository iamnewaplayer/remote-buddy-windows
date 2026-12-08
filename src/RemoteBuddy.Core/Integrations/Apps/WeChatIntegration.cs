// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations.Apps;

public sealed class WeChatIntegration : AppIntegrationDefinition
{
    public override string Id => "wechat";
    public override PresetApplication PresetApplication => PresetApplication.WeChat;
    public override string? DisplayNameKey => "AppIntegration_WeChat_Name";
    public override string DetailKey => "AppIntegration_WeChat_Detail";

    public override AppLaunchSpec Launch { get; } = new(
        ProcessNames: ["WeChat", "Weixin"],
        ExecutableNames: ["WeChat.exe", "Weixin.exe"],
        CandidatePaths:
        [
            @"%ProgramFiles%\Tencent\WeChat\WeChat.exe",
            @"%ProgramFiles(x86)%\Tencent\WeChat\WeChat.exe",
            @"%ProgramFiles%\Tencent\Weixin\Weixin.exe"
        ],
        StartMenuKeywords: ["WeChat", "微信"]);

    public override ComposerFocusProfile Focus { get; } = new()
    {
        ExactLabels = ["编辑消息"]
    };
}
