// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Core.Models;

public enum ButtonActionCategory
{
    DirectPassthrough = 0,
    BasicKeys = 1,
    SystemAndMedia = 2,
    Applications = 3,
    CommonPhrases = 4,
    Custom = 5
}

public enum ButtonAction
{
    Disabled = 0,
    DirectPassthrough = 1,
    RepeatSingleClick = 2,

    // Basic keys
    ReturnKey = 10,
    ShiftReturn = 11,
    CommandReturn = 12,
    Escape = 13,
    Space = 14,
    Tab = 15,
    DeleteBackward = 16,
    DeleteLine = 17,
    Copy = 18,
    Paste = 19,
    Cut = 20,
    SelectAll = 21,
    Undo = 22,
    Redo = 23,
    Find = 24,
    Save = 25,
    Refresh = 26,
    CloseWindow = 27,
    QuitApp = 28,
    ArrowUp = 29,
    ArrowDown = 30,
    ArrowLeft = 31,
    ArrowRight = 32,
    ScrollUp = 33,
    ScrollDown = 34,
    MinimizeWindow = 35,

    // System & Media
    AppSwitcher = 50,
    TaskView = 51,
    ShowDesktop = 52,
    NotificationCenter = 53,
    SystemSearch = 54,
    DesktopLeft = 55,
    DesktopRight = 56,
    LockScreen = 57,
    Screenshot = 58,
    FocusInput = 59,
    ContextMenu = 60,
    ToggleVoice = 61,
    PlayPause = 62,
    PreviousTrack = 63,
    NextTrack = 64,
    VolumeUp = 65,
    VolumeDown = 66,
    VolumeMute = 67,

    // Common phrases
    OpenCommonPhrases = 80,
    TextSnippet = 81,

    // Applications
    OpenRemoteBuddy = 100,
    OpenWeChat = 101,
    OpenWeCom = 102,
    OpenFeishu = 103,
    OpenDingTalk = 104,
    OpenSlack = 105,
    OpenChatGPT = 106,
    OpenClaude = 107,
    OpenDeepSeek = 108,
    OpenWorkBuddy = 109,
    OpenAntigravity = 110,
    OpenCursor = 111,
    OpenVSCode = 112,
    OpenWindowsTerminal = 113,
    OpenChrome = 114,
    OpenEdge = 115,
    OpenNeteaseMusic = 116,
    OpenSpotify = 117,
    OpenExplorer = 118,
    OpenCustomApplication = 119,

    // Custom
    CustomShortcut = 140,
    OpenUrl = 141,
    TemporaryVoiceShortcut = 142
}

public enum PresetApplication
{
    RemoteBuddy = 0,
    WeChat = 1,
    WeCom = 2,
    Feishu = 3,
    DingTalk = 4,
    Slack = 5,
    ChatGPT = 6,
    Claude = 7,
    DeepSeek = 8,
    WorkBuddy = 9,
    Antigravity = 10,
    Cursor = 11,
    VSCode = 12,
    WindowsTerminal = 13,
    Chrome = 14,
    Edge = 15,
    NeteaseMusic = 16,
    Spotify = 17,
    Explorer = 18
}

public sealed class ConfiguredButtonAction : IEquatable<ConfiguredButtonAction>
{
    public ButtonAction Action { get; set; } = ButtonAction.Disabled;
    public string? Shortcut { get; set; }
    public string? Text { get; set; }
    public string? Url { get; set; }
    public string? ApplicationProfileId { get; set; }

    public static ConfiguredButtonAction Disabled => new() { Action = ButtonAction.Disabled };

    public ConfiguredButtonAction Clone() => new()
    {
        Action = Action,
        Shortcut = Shortcut,
        Text = Text,
        Url = Url,
        ApplicationProfileId = ApplicationProfileId
    };

    public bool Equals(ConfiguredButtonAction? other) =>
        other is not null &&
        Action == other.Action &&
        Shortcut == other.Shortcut &&
        Text == other.Text &&
        Url == other.Url &&
        ApplicationProfileId == other.ApplicationProfileId;

    public override bool Equals(object? obj) => Equals(obj as ConfiguredButtonAction);

    public override int GetHashCode() =>
        HashCode.Combine(Action, Shortcut, Text, Url, ApplicationProfileId);
}

public static class CustomActionUrlPolicy
{
    private static readonly HashSet<string> BlockedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "javascript", "data", "vbscript"
    };

    public static string? NormalizedInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim();
    }

    public static bool TryValidateUrl(string? raw, out Uri? uri)
    {
        uri = null;
        string? trimmed = NormalizedInput(raw);
        if (trimmed == null) return false;

        int colonIdx = trimmed.IndexOf(':');
        if (colonIdx <= 0) return false;

        string scheme = trimmed[..colonIdx];
        if (!IsValidScheme(scheme) || BlockedSchemes.Contains(scheme))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            string.IsNullOrWhiteSpace(parsed.Scheme) ||
            !IsValidScheme(parsed.Scheme) ||
            BlockedSchemes.Contains(parsed.Scheme))
        {
            return false;
        }

        if (parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(parsed.Host)) return false;
        }

        uri = parsed;
        return true;
    }

    public static string? SummaryLabel(string? raw)
    {
        if (!TryValidateUrl(raw, out var uri) || uri == null)
        {
            return NormalizedInput(raw);
        }

        if ((uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        return uri.OriginalString;
    }

    private static bool IsValidScheme(string scheme)
    {
        if (string.IsNullOrEmpty(scheme) || !char.IsAsciiLetter(scheme[0])) return false;
        for (int i = 1; i < scheme.Length; i++)
        {
            char c = scheme[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                return false;
            }
        }
        return true;
    }
}

public sealed record DirectPassthroughRepeatTiming(int InitialDelayMilliseconds, int RepeatIntervalMilliseconds)
{
    /// <summary>
    /// Validates and bounds raw millisecond timings; returns null when repeat is disabled or out of range.
    /// </summary>
    public static DirectPassthroughRepeatTiming? FromMilliseconds(int delayMs, int intervalMs)
    {
        if (delayMs <= 0 || intervalMs <= 0 || delayMs > 5000 || intervalMs > 2000)
        {
            return null;
        }

        return new DirectPassthroughRepeatTiming(
            Math.Clamp(delayMs, 100, 5000),
            Math.Clamp(intervalMs, 15, 2000));
    }

    /// <summary>
    /// Converts Windows SPI_GETKEYBOARDDELAY (0..3 -> 250..1000ms) and SPI_GETKEYBOARDSPEED (0..31 -> ~2.5..30 Hz) to milliseconds.
    /// Windows typematic repeat speed follows a non-linear curve, so geometric interpolation is used as an approximation
    /// (while Windows FilterKeys supplies exact millisecond timings when enabled).
    /// </summary>
    public static DirectPassthroughRepeatTiming FromWindowsKeyboardSettings(int keyboardDelay, int keyboardSpeed)
    {
        int delay = Math.Clamp(keyboardDelay, 0, 3);
        int initialDelayMs = (delay + 1) * 250;
        int speed = Math.Clamp(keyboardSpeed, 0, 31);
        double repeatsPerSecond = 2.5 * Math.Pow(12.0, speed / 31.0);
        int intervalMs = Math.Clamp((int)Math.Round(1000.0 / repeatsPerSecond), 15, 2000);
        return new DirectPassthroughRepeatTiming(initialDelayMs, intervalMs);
    }
}

public static class ButtonActionCatalog
{
    public static bool UsesShortcut(ButtonAction action) =>
        action is ButtonAction.CustomShortcut or ButtonAction.TemporaryVoiceShortcut;

    public static bool CanRepeatOnHold(ButtonAction action) =>
        action is not (ButtonAction.Disabled or ButtonAction.OpenUrl or ButtonAction.DirectPassthrough or ButtonAction.TemporaryVoiceShortcut);

    public static bool ShowsSuccessFeedback(ButtonAction action) => action is not (
        ButtonAction.Disabled or
        ButtonAction.DirectPassthrough or
        ButtonAction.RepeatSingleClick or
        ButtonAction.AppSwitcher or
        ButtonAction.OpenCommonPhrases or
        ButtonAction.ToggleVoice or
        ButtonAction.ArrowUp or
        ButtonAction.ArrowDown or
        ButtonAction.ArrowLeft or
        ButtonAction.ArrowRight or
        ButtonAction.ScrollUp or
        ButtonAction.ScrollDown or
        ButtonAction.VolumeUp or
        ButtonAction.VolumeDown or
        ButtonAction.DeleteBackward);

    public static string FormatFeedbackActionName(
        ConfiguredButtonAction configured,
        Func<string?, string?>? resolveCustomAppName = null)
    {
        ArgumentNullException.ThrowIfNull(configured);
        return configured.Action switch
        {
            ButtonAction.CustomShortcut when !string.IsNullOrWhiteSpace(configured.Shortcut) =>
                configured.Shortcut.Trim(),
            ButtonAction.OpenCustomApplication =>
                resolveCustomAppName?.Invoke(configured.ApplicationProfileId) is { } customName &&
                !string.IsNullOrWhiteSpace(customName)
                    ? customName.Trim()
                    : GetDisplayName(configured.Action),
            ButtonAction.OpenUrl =>
                CustomActionUrlPolicy.SummaryLabel(configured.Url) is { } urlLabel &&
                !string.IsNullOrWhiteSpace(urlLabel)
                    ? urlLabel
                    : GetDisplayName(configured.Action),
            _ => GetDisplayName(configured.Action)
        };
    }

    public static bool IsDirectional(RemoteButton button) =>
        button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right;

    public static bool SupportsDirectPassthrough(RemoteButton button) =>
        IsDirectional(button) || button == RemoteButton.Ok;

    public static bool TryGetDirectPassthroughVirtualKey(RemoteButton button, out ushort virtualKey)
    {
        virtualKey = button switch
        {
            RemoteButton.Up => 0x26,
            RemoteButton.Down => 0x28,
            RemoteButton.Left => 0x25,
            RemoteButton.Right => 0x27,
            RemoteButton.Ok => 0x20,
            _ => 0
        };
        return virtualKey != 0;
    }

    public static string? GetDirectPassthroughKeySymbol(RemoteButton button) => button switch
    {
        RemoteButton.Up => "↑",
        RemoteButton.Down => "↓",
        RemoteButton.Left => "←",
        RemoteButton.Right => "→",
        RemoteButton.Ok => AppLocalization.Get("Key_Space"),
        _ => null
    };

    public static string? GetDirectPassthroughTargetLabel(RemoteButton button) => button switch
    {
        RemoteButton.Up => AppLocalization.Get("Key_ArrowUp"),
        RemoteButton.Down => AppLocalization.Get("Key_ArrowDown"),
        RemoteButton.Left => AppLocalization.Get("Key_ArrowLeft"),
        RemoteButton.Right => AppLocalization.Get("Key_ArrowRight"),
        RemoteButton.Ok => AppLocalization.Get("Key_Space"),
        _ => null
    };

    public static string? GetDirectPassthroughBadgeLabel(RemoteButton button, RemoteModelType? modelType = null)
    {
        if (modelType is { } mt && RemoteDevice.IsNativeKeyboardPassthroughButton(mt, button))
        {
            return null;
        }

        if (GetDirectPassthroughKeySymbol(button) is not { } symbol ||
            !TryGetDirectPassthroughVirtualKey(button, out ushort vk))
        {
            return null;
        }
        return $"{symbol} · VK 0x{vk:X2}";
    }

    public static string GetDirectPassthroughHelpText(RemoteButton? button, RemoteModelType? modelType = null)
    {
        if (button is { } btn && modelType is { } mt && RemoteDevice.IsNativeKeyboardPassthroughButton(mt, btn))
        {
            return AppLocalization.Get("Passthrough_Help_Native");
        }

        if (button is { } passthroughBtn && TryGetDirectPassthroughVirtualKey(passthroughBtn, out ushort vk))
        {
            if (passthroughBtn == RemoteButton.Ok)
            {
                return AppLocalization.Format("Passthrough_Help_Ok", vk);
            }

            if (GetDirectPassthroughTargetLabel(passthroughBtn) is { } targetLabel)
            {
                return AppLocalization.Format("Passthrough_Help_Directional", targetLabel, vk);
            }
        }

        return AppLocalization.Get("Passthrough_Help_Generic");
    }

    public static string GetDirectPassthroughActiveNote(RemoteButton? button, RemoteModelType? modelType = null)
    {
        if (button is { } btn && modelType is { } mt && RemoteDevice.IsNativeKeyboardPassthroughButton(mt, btn))
        {
            return AppLocalization.Get("Passthrough_Note_Native");
        }

        if (button is { } passthroughBtn &&
            GetDirectPassthroughTargetLabel(passthroughBtn) is { } targetLabel &&
            TryGetDirectPassthroughVirtualKey(passthroughBtn, out ushort vk))
        {
            return AppLocalization.Format("Passthrough_Note_Active", targetLabel, vk);
        }

        return AppLocalization.Get("Passthrough_Note_Generic");
    }

    public static PresetApplication? GetPresetApplication(ButtonAction action) => action switch
    {
        ButtonAction.OpenRemoteBuddy => PresetApplication.RemoteBuddy,
        ButtonAction.OpenWeChat => PresetApplication.WeChat,
        ButtonAction.OpenWeCom => PresetApplication.WeCom,
        ButtonAction.OpenFeishu => PresetApplication.Feishu,
        ButtonAction.OpenDingTalk => PresetApplication.DingTalk,
        ButtonAction.OpenSlack => PresetApplication.Slack,
        ButtonAction.OpenChatGPT => PresetApplication.ChatGPT,
        ButtonAction.OpenClaude => PresetApplication.Claude,
        ButtonAction.OpenDeepSeek => PresetApplication.DeepSeek,
        ButtonAction.OpenWorkBuddy => PresetApplication.WorkBuddy,
        ButtonAction.OpenAntigravity => PresetApplication.Antigravity,
        ButtonAction.OpenCursor => PresetApplication.Cursor,
        ButtonAction.OpenVSCode => PresetApplication.VSCode,
        ButtonAction.OpenWindowsTerminal => PresetApplication.WindowsTerminal,
        ButtonAction.OpenChrome => PresetApplication.Chrome,
        ButtonAction.OpenEdge => PresetApplication.Edge,
        ButtonAction.OpenNeteaseMusic => PresetApplication.NeteaseMusic,
        ButtonAction.OpenSpotify => PresetApplication.Spotify,
        ButtonAction.OpenExplorer => PresetApplication.Explorer,
        _ => null
    };

    public static ButtonActionCategory GetCategory(ButtonAction action)
    {
        if (GetPresetApplication(action) != null || action == ButtonAction.OpenCustomApplication)
        {
            return ButtonActionCategory.Applications;
        }

        return action switch
        {
            ButtonAction.DirectPassthrough => ButtonActionCategory.DirectPassthrough,
            ButtonAction.Disabled or ButtonAction.ReturnKey or ButtonAction.ShiftReturn or ButtonAction.CommandReturn or
                ButtonAction.Escape or ButtonAction.Space or ButtonAction.Tab or ButtonAction.DeleteBackward or
                ButtonAction.DeleteLine or ButtonAction.Copy or ButtonAction.Paste or ButtonAction.Cut or
                ButtonAction.SelectAll or ButtonAction.Undo or ButtonAction.Redo or ButtonAction.Find or
                ButtonAction.Save or ButtonAction.Refresh or ButtonAction.CloseWindow or ButtonAction.QuitApp or
                ButtonAction.ArrowUp or ButtonAction.ArrowDown or ButtonAction.ArrowLeft or ButtonAction.ArrowRight or
                ButtonAction.ScrollUp or ButtonAction.ScrollDown or ButtonAction.MinimizeWindow => ButtonActionCategory.BasicKeys,
            ButtonAction.AppSwitcher or ButtonAction.TaskView or ButtonAction.ShowDesktop or
                ButtonAction.NotificationCenter or ButtonAction.SystemSearch or ButtonAction.DesktopLeft or
                ButtonAction.DesktopRight or ButtonAction.LockScreen or ButtonAction.Screenshot or
                ButtonAction.FocusInput or ButtonAction.ContextMenu or ButtonAction.ToggleVoice or
                ButtonAction.PlayPause or ButtonAction.PreviousTrack or ButtonAction.NextTrack or
                ButtonAction.VolumeUp or ButtonAction.VolumeDown or ButtonAction.VolumeMute => ButtonActionCategory.SystemAndMedia,
            ButtonAction.OpenCommonPhrases or ButtonAction.TextSnippet => ButtonActionCategory.CommonPhrases,
            ButtonAction.CustomShortcut or ButtonAction.TemporaryVoiceShortcut or ButtonAction.OpenUrl or ButtonAction.RepeatSingleClick => ButtonActionCategory.Custom,
            _ => ButtonActionCategory.BasicKeys
        };
    }

    public static string GetCategoryDisplayName(ButtonActionCategory category) => category switch
    {
        ButtonActionCategory.DirectPassthrough => AppLocalization.Get("Category_DirectPassthrough"),
        ButtonActionCategory.BasicKeys => AppLocalization.Get("Category_BasicKeys"),
        ButtonActionCategory.SystemAndMedia => AppLocalization.Get("Category_SystemAndMedia"),
        ButtonActionCategory.Applications => AppLocalization.Get("Category_Applications"),
        ButtonActionCategory.CommonPhrases => AppLocalization.Get("Category_CommonPhrases"),
        ButtonActionCategory.Custom => AppLocalization.Get("Category_Custom"),
        _ => category.ToString()
    };

    public static string GetDisplayName(ButtonAction action) => action switch
    {
        ButtonAction.Disabled => AppLocalization.Get("Action_Disabled"),
        ButtonAction.DirectPassthrough => AppLocalization.Get("Action_DirectPassthrough"),
        ButtonAction.RepeatSingleClick => AppLocalization.Get("Action_RepeatSingleClick"),
        ButtonAction.ReturnKey => AppLocalization.Get("Action_ReturnKey"),
        ButtonAction.ShiftReturn => AppLocalization.Get("Action_ShiftReturn"),
        ButtonAction.CommandReturn => AppLocalization.Get("Action_CommandReturn"),
        ButtonAction.Escape => AppLocalization.Get("Action_Escape"),
        ButtonAction.Space => AppLocalization.Get("Action_Space"),
        ButtonAction.Tab => AppLocalization.Get("Action_Tab"),
        ButtonAction.DeleteBackward => AppLocalization.Get("Action_DeleteBackward"),
        ButtonAction.DeleteLine => AppLocalization.Get("Action_DeleteLine"),
        ButtonAction.Copy => AppLocalization.Get("Action_Copy"),
        ButtonAction.Paste => AppLocalization.Get("Action_Paste"),
        ButtonAction.Cut => AppLocalization.Get("Action_Cut"),
        ButtonAction.SelectAll => AppLocalization.Get("Action_SelectAll"),
        ButtonAction.Undo => AppLocalization.Get("Action_Undo"),
        ButtonAction.Redo => AppLocalization.Get("Action_Redo"),
        ButtonAction.Find => AppLocalization.Get("Action_Find"),
        ButtonAction.Save => AppLocalization.Get("Action_Save"),
        ButtonAction.Refresh => AppLocalization.Get("Action_Refresh"),
        ButtonAction.CloseWindow => AppLocalization.Get("Action_CloseWindow"),
        ButtonAction.MinimizeWindow => AppLocalization.Get("Action_MinimizeWindow"),
        ButtonAction.QuitApp => AppLocalization.Get("Action_QuitApp"),
        ButtonAction.ArrowUp => AppLocalization.Get("Action_ArrowUp"),
        ButtonAction.ArrowDown => AppLocalization.Get("Action_ArrowDown"),
        ButtonAction.ArrowLeft => AppLocalization.Get("Action_ArrowLeft"),
        ButtonAction.ArrowRight => AppLocalization.Get("Action_ArrowRight"),
        ButtonAction.ScrollUp => AppLocalization.Get("Action_ScrollUp"),
        ButtonAction.ScrollDown => AppLocalization.Get("Action_ScrollDown"),
        ButtonAction.AppSwitcher => AppLocalization.Get("Action_AppSwitcher"),
        ButtonAction.TaskView => AppLocalization.Get("Action_TaskView"),
        ButtonAction.ShowDesktop => AppLocalization.Get("Action_ShowDesktop"),
        ButtonAction.NotificationCenter => AppLocalization.Get("Action_NotificationCenter"),
        ButtonAction.SystemSearch => AppLocalization.Get("Action_SystemSearch"),
        ButtonAction.DesktopLeft => AppLocalization.Get("Action_DesktopLeft"),
        ButtonAction.DesktopRight => AppLocalization.Get("Action_DesktopRight"),
        ButtonAction.LockScreen => AppLocalization.Get("Action_LockScreen"),
        ButtonAction.Screenshot => AppLocalization.Get("Action_Screenshot"),
        ButtonAction.FocusInput => AppLocalization.Get("Action_FocusInput"),
        ButtonAction.ContextMenu => AppLocalization.Get("Action_ContextMenu"),
        ButtonAction.ToggleVoice => AppLocalization.Get("Action_ToggleVoice"),
        ButtonAction.PlayPause => AppLocalization.Get("Action_PlayPause"),
        ButtonAction.PreviousTrack => AppLocalization.Get("Action_PreviousTrack"),
        ButtonAction.NextTrack => AppLocalization.Get("Action_NextTrack"),
        ButtonAction.VolumeUp => AppLocalization.Get("Action_VolumeUp"),
        ButtonAction.VolumeDown => AppLocalization.Get("Action_VolumeDown"),
        ButtonAction.VolumeMute => AppLocalization.Get("Action_VolumeMute"),
        ButtonAction.OpenCommonPhrases => AppLocalization.Get("Action_OpenCommonPhrases"),
        ButtonAction.TextSnippet => AppLocalization.Get("Action_TextSnippet"),
        ButtonAction.OpenRemoteBuddy => AppLocalization.Get("Action_OpenRemoteBuddy"),
        ButtonAction.OpenWeChat => AppLocalization.Get("Action_OpenWeChat"),
        ButtonAction.OpenWeCom => AppLocalization.Get("Action_OpenWeCom"),
        ButtonAction.OpenFeishu => AppLocalization.Get("Action_OpenFeishu"),
        ButtonAction.OpenDingTalk => AppLocalization.Get("Action_OpenDingTalk"),
        ButtonAction.OpenSlack => "Slack",
        ButtonAction.OpenChatGPT => "ChatGPT",
        ButtonAction.OpenClaude => "Claude",
        ButtonAction.OpenDeepSeek => "DeepSeek",
        ButtonAction.OpenWorkBuddy => "WorkBuddy",
        ButtonAction.OpenAntigravity => "Antigravity",
        ButtonAction.OpenCursor => "Cursor",
        ButtonAction.OpenVSCode => "VS Code",
        ButtonAction.OpenWindowsTerminal => AppLocalization.Get("Action_OpenWindowsTerminal"),
        ButtonAction.OpenChrome => "Chrome",
        ButtonAction.OpenEdge => "Microsoft Edge",
        ButtonAction.OpenNeteaseMusic => AppLocalization.Get("Action_OpenNeteaseMusic"),
        ButtonAction.OpenSpotify => "Spotify",
        ButtonAction.OpenExplorer => AppLocalization.Get("Action_OpenExplorer"),
        ButtonAction.OpenCustomApplication => AppLocalization.Get("Action_OpenCustomApplication"),
        ButtonAction.CustomShortcut => AppLocalization.Get("Action_CustomShortcut"),
        ButtonAction.TemporaryVoiceShortcut => AppLocalization.Get("Action_TemporaryVoiceShortcut"),
        ButtonAction.OpenUrl => AppLocalization.Get("Action_OpenUrl"),
        _ => action.ToString()
    };

    public static string? GetShortcutBadge(ButtonAction action) => action switch
    {
        ButtonAction.ReturnKey => "Enter",
        ButtonAction.ShiftReturn => "Shift+Enter",
        ButtonAction.CommandReturn => "Ctrl+Enter",
        ButtonAction.Escape => "Esc",
        ButtonAction.Space => "Space",
        ButtonAction.Tab => "Tab",
        ButtonAction.DeleteBackward => "Backspace",
        ButtonAction.Copy => "Ctrl+C",
        ButtonAction.Paste => "Ctrl+V",
        ButtonAction.Cut => "Ctrl+X",
        ButtonAction.SelectAll => "Ctrl+A",
        ButtonAction.Undo => "Ctrl+Z",
        ButtonAction.Redo => "Ctrl+Y",
        ButtonAction.Find => "Ctrl+F",
        ButtonAction.Save => "Ctrl+S",
        ButtonAction.Refresh => "Ctrl+R",
        ButtonAction.CloseWindow => "Ctrl+W",
        ButtonAction.QuitApp => "Alt+F4",
        ButtonAction.ArrowUp => "↑",
        ButtonAction.ArrowDown => "↓",
        ButtonAction.ArrowLeft => "←",
        ButtonAction.ArrowRight => "→",
        ButtonAction.AppSwitcher => "Alt+Tab",
        ButtonAction.TaskView => "Win+Tab",
        ButtonAction.ShowDesktop => "Win+D",
        ButtonAction.NotificationCenter => "Win+N",
        ButtonAction.SystemSearch => "Win+S",
        ButtonAction.DesktopLeft => "Ctrl+Win+←",
        ButtonAction.DesktopRight => "Ctrl+Win+→",
        ButtonAction.Screenshot => "Win+Shift+S",
        ButtonAction.ContextMenu => "Apps",
        _ => null
    };

    public static string? GetExecutionShortcut(ButtonAction action) => action switch
    {
        ButtonAction.ReturnKey => "Enter",
        ButtonAction.ShiftReturn => "Shift+Enter",
        ButtonAction.CommandReturn => "Ctrl+Enter",
        ButtonAction.Escape => "Escape",
        ButtonAction.Space => "Space",
        ButtonAction.Tab => "Tab",
        ButtonAction.DeleteBackward => "Backspace",
        ButtonAction.Copy => "Ctrl+C",
        ButtonAction.Paste => "Ctrl+V",
        ButtonAction.Cut => "Ctrl+X",
        ButtonAction.SelectAll => "Ctrl+A",
        ButtonAction.Undo => "Ctrl+Z",
        ButtonAction.Redo => "Ctrl+Y",
        ButtonAction.Find => "Ctrl+F",
        ButtonAction.Save => "Ctrl+S",
        ButtonAction.Refresh => "Ctrl+R",
        ButtonAction.CloseWindow => "Ctrl+W",
        ButtonAction.QuitApp => "Alt+F4",
        ButtonAction.ArrowUp => "Up",
        ButtonAction.ArrowDown => "Down",
        ButtonAction.ArrowLeft => "Left",
        ButtonAction.ArrowRight => "Right",
        ButtonAction.AppSwitcher => "Alt+Tab",
        ButtonAction.TaskView => "Win+Tab",
        ButtonAction.ShowDesktop => "Win+D",
        ButtonAction.NotificationCenter => "Win+N",
        ButtonAction.SystemSearch => "Win+S",
        ButtonAction.DesktopLeft => "Ctrl+Win+Left",
        ButtonAction.DesktopRight => "Ctrl+Win+Right",
        ButtonAction.Screenshot => "Win+Shift+S",
        ButtonAction.ContextMenu => "Apps",
        _ => null
    };

    public static MediaCommand GetMediaCommand(ButtonAction action) => action switch
    {
        ButtonAction.PlayPause => MediaCommand.PlayPause,
        ButtonAction.PreviousTrack => MediaCommand.PreviousTrack,
        ButtonAction.NextTrack => MediaCommand.NextTrack,
        ButtonAction.VolumeUp => MediaCommand.VolumeUp,
        ButtonAction.VolumeDown => MediaCommand.VolumeDown,
        ButtonAction.VolumeMute => MediaCommand.Mute,
        _ => MediaCommand.None
    };

    public static IReadOnlyList<ButtonActionCategory> GetVisibleCategories(
        RemoteButton? button = null,
        ButtonTrigger? trigger = null,
        RemoteModelType? modelType = null)
    {
        if (button is { } btn &&
            SupportsDirectPassthrough(btn) &&
            (trigger == null || trigger == ButtonTrigger.SingleClick) &&
            !(modelType is { } mt && RemoteDevice.IsNativeKeyboardPassthroughButton(mt, btn)))
        {
            return
            [
                ButtonActionCategory.DirectPassthrough,
                ButtonActionCategory.BasicKeys,
                ButtonActionCategory.SystemAndMedia,
                ButtonActionCategory.Applications,
                ButtonActionCategory.CommonPhrases,
                ButtonActionCategory.Custom
            ];
        }

        return
        [
            ButtonActionCategory.BasicKeys,
            ButtonActionCategory.SystemAndMedia,
            ButtonActionCategory.Applications,
            ButtonActionCategory.CommonPhrases,
            ButtonActionCategory.Custom
        ];
    }

    public static IReadOnlyList<ButtonAction> GetPickerActions(
        IReadOnlySet<PresetApplication> installedApplications,
        ButtonAction currentAction,
        RemoteButton? button = null,
        ButtonTrigger? trigger = null,
        RemoteModelType? modelType = null)
    {
        var result = new List<ButtonAction>();
        bool allowPassthrough = button is { } btn &&
            SupportsDirectPassthrough(btn) &&
            (trigger == null || trigger == ButtonTrigger.SingleClick) &&
            !(modelType is { } mt && RemoteDevice.IsNativeKeyboardPassthroughButton(mt, btn));

        foreach (var action in Enum.GetValues<ButtonAction>())
        {
            if (action is ButtonAction.Disabled or ButtonAction.RepeatSingleClick or ButtonAction.OpenCustomApplication)
            {
                continue;
            }

            if (action == ButtonAction.DirectPassthrough)
            {
                if (allowPassthrough || action == currentAction)
                {
                    result.Add(action);
                }
                continue;
            }

            if (GetPresetApplication(action) is { } preset)
            {
                if (installedApplications.Contains(preset) || action == currentAction)
                {
                    result.Add(action);
                }
                continue;
            }

            result.Add(action);
        }

        result.Add(ButtonAction.OpenCustomApplication);
        return result;
    }

    public static string FormatActionSummary(
        RemoteButton button,
        ButtonTrigger trigger,
        ConfiguredButtonAction configured,
        ConfiguredButtonAction singleClick,
        Func<string?, string?>? resolveCustomAppName = null,
        bool detailed = false,
        RemoteModelType? modelType = null)
    {
        if (modelType is { } mt && RemoteDevice.IsNativeKeyboardPassthroughButton(mt, button))
        {
            if (trigger != ButtonTrigger.SingleClick)
            {
                return detailed ? AppLocalization.Get("Native_Passthrough_UnsupportedDetailed") : "-";
            }

            if (detailed)
            {
                return AppLocalization.Get("Native_Passthrough_Detailed");
            }

            return button switch
            {
                RemoteButton.Up => AppLocalization.Get("Native_Passthrough_Up"),
                RemoteButton.Down => AppLocalization.Get("Native_Passthrough_Down"),
                RemoteButton.Left => AppLocalization.Get("Native_Passthrough_Left"),
                RemoteButton.Right => AppLocalization.Get("Native_Passthrough_Right"),
                RemoteButton.Ok => AppLocalization.Get("Native_Passthrough_Ok"),
                RemoteButton.Menu => AppLocalization.Get("Native_Passthrough_Menu"),
                _ => AppLocalization.Get("Native_Passthrough_Other")
            };
        }

        if (trigger != ButtonTrigger.SingleClick && singleClick.Action == ButtonAction.DirectPassthrough)
        {
            return detailed ? AppLocalization.Get("Passthrough_LockedDetailed") : "-";
        }

        if (configured.Action == ButtonAction.Disabled)
        {
            return AppLocalization.Get("Action_NotSet");
        }

        if (configured.Action == ButtonAction.DirectPassthrough)
        {
            if (detailed && GetDirectPassthroughBadgeLabel(button) is { } badge)
            {
                return AppLocalization.Format("Action_Passthrough_Detailed", badge);
            }
            if (GetDirectPassthroughKeySymbol(button) is { } symbol)
            {
                return AppLocalization.Format("Action_Passthrough_Short", symbol);
            }
            return AppLocalization.Get("Action_DirectPassthrough");
        }

        if (configured.Action == ButtonAction.CustomShortcut)
        {
            return string.IsNullOrWhiteSpace(configured.Shortcut)
                ? AppLocalization.Get("Action_Shortcut_Unset")
                : configured.Shortcut.Trim();
        }

        if (configured.Action == ButtonAction.TemporaryVoiceShortcut)
        {
            return string.IsNullOrWhiteSpace(configured.Shortcut)
                ? AppLocalization.Get("Action_TempVoice_Unset")
                : AppLocalization.Format("Action_TempVoice_Set", configured.Shortcut.Trim());
        }

        if (configured.Action == ButtonAction.OpenCustomApplication)
        {
            string? resolved = resolveCustomAppName?.Invoke(configured.ApplicationProfileId);
            return string.IsNullOrWhiteSpace(resolved) ? AppLocalization.Get("Action_CustomApp_Unset") : resolved;
        }

        if (configured.Action == ButtonAction.OpenUrl)
        {
            return CustomActionUrlPolicy.SummaryLabel(configured.Url) ?? AppLocalization.Get("Action_Url_Unset");
        }

        if (configured.Action == ButtonAction.TextSnippet)
        {
            if (string.IsNullOrWhiteSpace(configured.Text)) return AppLocalization.Get("Action_Snippet_Unset");
            string trimmed = configured.Text.Trim();
            return trimmed.Length > 8 ? $"\"{trimmed[..8]}…\"" : $"\"{trimmed}\"";
        }

        if (detailed)
        {
            string name = GetDisplayName(configured.Action);
            string? badge = GetShortcutBadge(configured.Action);
            return badge == null ? name : $"{name} ({badge})";
        }

        return configured.Action switch
        {
            ButtonAction.ArrowUp => "↑",
            ButtonAction.ArrowDown => "↓",
            ButtonAction.ArrowLeft => "←",
            ButtonAction.ArrowRight => "→",
            ButtonAction.DeleteBackward => "⌫",
            ButtonAction.VolumeUp => "Vol+",
            ButtonAction.VolumeDown => "Vol-",
            ButtonAction.VolumeMute => AppLocalization.Get("Action_VolumeMute_Short"),
            _ => GetDisplayName(configured.Action)
        };
    }

    public static ButtonAction? TryMatchPresetFromLegacyShortcut(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return null;
        return shortcut.Trim().ToUpperInvariant() switch
        {
            "ENTER" or "RETURN" => ButtonAction.ReturnKey,
            "SHIFT+ENTER" or "SHIFT+RETURN" => ButtonAction.ShiftReturn,
            "CTRL+ENTER" or "CTRL+RETURN" => ButtonAction.CommandReturn,
            "ESC" or "ESCAPE" => ButtonAction.Escape,
            "SPACE" => ButtonAction.Space,
            "TAB" => ButtonAction.Tab,
            "BACK" or "BACKSPACE" => ButtonAction.DeleteBackward,
            "CTRL+C" => ButtonAction.Copy,
            "CTRL+V" => ButtonAction.Paste,
            "CTRL+X" => ButtonAction.Cut,
            "CTRL+A" => ButtonAction.SelectAll,
            "CTRL+Z" => ButtonAction.Undo,
            "CTRL+Y" => ButtonAction.Redo,
            "CTRL+F" => ButtonAction.Find,
            "CTRL+S" => ButtonAction.Save,
            "CTRL+R" => ButtonAction.Refresh,
            "CTRL+W" => ButtonAction.CloseWindow,
            "ALT+F4" => ButtonAction.QuitApp,
            "UP" => ButtonAction.ArrowUp,
            "DOWN" => ButtonAction.ArrowDown,
            "LEFT" => ButtonAction.ArrowLeft,
            "RIGHT" => ButtonAction.ArrowRight,
            "ALT+TAB" => ButtonAction.AppSwitcher,
            "WIN+TAB" => ButtonAction.TaskView,
            "WIN+D" => ButtonAction.ShowDesktop,
            "WIN+N" => ButtonAction.NotificationCenter,
            "WIN+S" => ButtonAction.SystemSearch,
            "CTRL+WIN+LEFT" => ButtonAction.DesktopLeft,
            "CTRL+WIN+RIGHT" => ButtonAction.DesktopRight,
            "WIN+SHIFT+S" => ButtonAction.Screenshot,
            "APPS" => ButtonAction.ContextMenu,
            _ => null
        };
    }

    public static ButtonAction FromLegacyMedia(MediaCommand media) => media switch
    {
        MediaCommand.PlayPause => ButtonAction.PlayPause,
        MediaCommand.VolumeUp => ButtonAction.VolumeUp,
        MediaCommand.VolumeDown => ButtonAction.VolumeDown,
        MediaCommand.Mute => ButtonAction.VolumeMute,
        MediaCommand.NextTrack => ButtonAction.NextTrack,
        MediaCommand.PreviousTrack => ButtonAction.PreviousTrack,
        _ => ButtonAction.Disabled
    };
}
