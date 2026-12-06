// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

public sealed record RemoteButtonInfo(
    RemoteButton Button,
    string DisplayNameKey,
    string? OnboardingFriendlyNameKey,
    string? ShortGlyph,
    string? PhraseBindingKey,
    bool IsPhraseExtraButton = false);

/// <summary>
/// Single source of truth for RemoteButton UI labels, glyphs, and common-phrase persistence keys.
/// </summary>
public static class RemoteButtonMetadata
{
    public static readonly IReadOnlyList<RemoteButtonInfo> All =
    [
        new(RemoteButton.Up, "Button_Up", "Onboarding_Key_Up", "▲", "up"),
        new(RemoteButton.Down, "Button_Down", "Onboarding_Key_Down", "▼", "down"),
        new(RemoteButton.Left, "Button_Left", "Onboarding_Key_Left", "◀", "left"),
        new(RemoteButton.Right, "Button_Right", "Onboarding_Key_Right", "▶", "right"),
        new(RemoteButton.Ok, "Button_Ok", "Onboarding_Key_Ok", "OK", "ok"),
        new(RemoteButton.Back, "Button_Back", "Onboarding_Key_Back", null, null),
        new(RemoteButton.Home, "Button_Home", "Onboarding_Key_Home", "⌂", "home", IsPhraseExtraButton: true),
        new(RemoteButton.Menu, "Button_Menu", "Onboarding_Key_Menu", "≡", "menu", IsPhraseExtraButton: true),
        new(RemoteButton.Power, "Button_Power", "Onboarding_Key_Power", "⏻", "power", IsPhraseExtraButton: true),
        new(RemoteButton.VolumeUp, "Button_VolumeUp", "Onboarding_Key_VolumeUp", "🔊+", "volume_up", IsPhraseExtraButton: true),
        new(RemoteButton.VolumeDown, "Button_VolumeDown", "Onboarding_Key_VolumeDown", "🔉−", "volume_down", IsPhraseExtraButton: true),
        new(RemoteButton.Mute, "Button_Mute", "Onboarding_Key_Mute", "🔇", "mute", IsPhraseExtraButton: true),
        new(RemoteButton.Voice, "Button_Voice", "Onboarding_Key_Voice", null, null),
        new(RemoteButton.YouTube, "Button_YouTube", "Onboarding_Key_YouTube", "YT", "youtube", IsPhraseExtraButton: true),
        new(RemoteButton.Netflix, "Button_Netflix", "Onboarding_Key_Netflix", "NF", "netflix", IsPhraseExtraButton: true),
        new(RemoteButton.Input, "Button_Input", "Onboarding_Key_Input", "⏏", "input", IsPhraseExtraButton: true),
        new(RemoteButton.PlayPause, "Button_PlayPause", null, null, null),
        new(RemoteButton.LiveTv, "Button_LiveTv", "Onboarding_Key_LiveTv", "TV", "tv", IsPhraseExtraButton: true),
        new(RemoteButton.Custom, "Button_Custom", "Onboarding_Key_Custom", "★", "custom", IsPhraseExtraButton: true)
    ];

    private static readonly IReadOnlyDictionary<RemoteButton, RemoteButtonInfo> ByButton =
        All.ToDictionary(info => info.Button);

    private static readonly IReadOnlyDictionary<string, RemoteButton> PhraseKeyToButton =
        All.Where(info => !string.IsNullOrEmpty(info.PhraseBindingKey))
           .ToDictionary(info => info.PhraseBindingKey!, info => info.Button, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<RemoteButton> PhraseExtraButtons { get; } =
        All.Where(info => info.IsPhraseExtraButton).Select(info => info.Button).ToArray();

    public static IReadOnlyList<RemoteButton> AllPhraseButtons { get; } =
        All.Where(info => !string.IsNullOrEmpty(info.PhraseBindingKey)).Select(info => info.Button).ToArray();

    public static string GetDisplayName(RemoteButton button) =>
        ByButton.TryGetValue(button, out var info)
            ? AppLocalization.Get(info.DisplayNameKey)
            : button.ToString();

    public static string GetOnboardingFriendlyName(RemoteButton button) =>
        ByButton.TryGetValue(button, out var info) && !string.IsNullOrEmpty(info.OnboardingFriendlyNameKey)
            ? AppLocalization.Get(info.OnboardingFriendlyNameKey)
            : button.ToString();

    public static string GetShortGlyph(RemoteButton button) =>
        ByButton.TryGetValue(button, out var info) && !string.IsNullOrEmpty(info.ShortGlyph)
            ? info.ShortGlyph
            : button.ToString();

    public static string NormalizePhraseKey(string key)
    {
        string trimmed = key.Trim();
        return string.Equals(trimmed, "star", StringComparison.OrdinalIgnoreCase) ? "custom" : trimmed;
    }

    public static string? TryGetPhraseKey(RemoteButton button) =>
        ByButton.TryGetValue(button, out var info) ? info.PhraseBindingKey : null;

    public static bool TryFromPhraseKey(string? key, out RemoteButton button)
    {
        if (!string.IsNullOrWhiteSpace(key) &&
            PhraseKeyToButton.TryGetValue(NormalizePhraseKey(key), out button))
        {
            return true;
        }
        button = RemoteButton.None;
        return false;
    }

    public static bool IsKnownPhraseKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && PhraseKeyToButton.ContainsKey(NormalizePhraseKey(key));
}
