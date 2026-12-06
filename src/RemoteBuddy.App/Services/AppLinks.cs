// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Services;

internal static class AppLinks
{
    private const string ChineseWebsiteUrl = "https://remote.zfdang.com";
    private const string EnglishWebsiteUrl = "https://remote.zfdang.com/index.en.html";
    internal const string GitHubUrl = "https://github.com/zfdang/remote-buddy-windows";

    internal static string WebsiteUrl => AppLocalization.IsChinese ? ChineseWebsiteUrl : EnglishWebsiteUrl;
    internal static string DevicesFaqUrl => FaqSection("hardware");
    internal static string InputMethodsFaqUrl => FaqSection("input-methods");
    internal static string ButtonMappingFaqUrl => FaqSection("button-mapping");
    internal static string ApplicationIntegrationFaqUrl => FaqSection("integrations");

    private static string FaqSection(string anchor)
    {
        string baseUrl = AppLocalization.IsChinese
            ? "https://remote.zfdang.com/faq.html"
            : "https://remote.zfdang.com/faq_en.html";
        return $"{baseUrl}#{anchor}";
    }

    internal static void OpenExternalUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) WindowsApplicationLauncher.OpenUrl(url);
    }
}
