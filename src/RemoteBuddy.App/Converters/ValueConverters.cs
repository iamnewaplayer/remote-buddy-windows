// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using RemoteBuddy.App.Resources;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Converters;

public sealed class BoolToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is true ? UiTheme.Brush("#00CC66") : UiTheme.Brush("#666666");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

public sealed class BoolToConfiguredBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is true ? UiTheme.Brush("#4DA6FF") : UiTheme.Brush("#888888");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
public sealed class BoolToScanTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return AppLocalization.Get(value is true ? "Common_ScanStop" : "Common_ScanStart");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool b = value is true;
        if (parameter is string s && s.Equals("Inverse", StringComparison.OrdinalIgnoreCase))
        {
            b = !b;
        }
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool notNull = value != null;
        if (parameter is string s && s.Equals("Inverse", StringComparison.OrdinalIgnoreCase))
        {
            notNull = !notNull;
        }
        return notNull ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
public sealed class EqualValueToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string? valStr = value?.ToString();
        string? paramStr = parameter?.ToString();
        bool match = string.Equals(valStr, paramStr, StringComparison.OrdinalIgnoreCase);
        return match ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
public sealed class EqualValueToBrushConverter : IValueConverter
{
    public string? ActiveColor { get; set; }
    public string? InactiveColor { get; set; }

    public Brush ActiveBrush { get; set; } = UiTheme.Brush("#1B3C5E");
    public Brush InactiveBrush { get; set; } = UiTheme.Brush("#3E3E42");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string? valStr = value?.ToString();
        string? paramStr = parameter?.ToString();
        bool active = string.Equals(valStr, paramStr, StringComparison.OrdinalIgnoreCase);
        string? color = active ? ActiveColor : InactiveColor;
        return color != null ? UiTheme.Brush(color) : active ? ActiveBrush : InactiveBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class EqualValueToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string? valStr = value?.ToString();
        string? paramStr = parameter?.ToString();
        return string.Equals(valStr, paramStr, StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is string paramStr)
        {
            var enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (enumType.IsEnum && Enum.TryParse(enumType, paramStr, true, out var result))
            {
                return result;
            }
        }
        return Binding.DoNothing;
    }
}

public sealed class BatteryLevelDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is int level && level >= 0
            ? $"{level.ToString(culture)}%"
            : AppLocalization.Get("Common_NotRead");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class NotReadFallbackConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is string s && !string.IsNullOrWhiteSpace(s) ? s : AppLocalization.Get("Common_NotRead");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class EnumToDisplayNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            MediaCommand.None => AppLocalization.Get("Media_None"),
            MediaCommand.PlayPause => AppLocalization.Get("Media_PlayPause"),
            MediaCommand.VolumeUp => AppLocalization.Get("Media_VolumeUp"),
            MediaCommand.VolumeDown => AppLocalization.Get("Media_VolumeDown"),
            MediaCommand.Mute => AppLocalization.Get("Media_Mute"),
            MediaCommand.NextTrack => AppLocalization.Get("Media_NextTrack"),
            MediaCommand.PreviousTrack => AppLocalization.Get("Media_PreviousTrack"),
            TargetInputTool.WeChatInput => AppLocalization.Get("Integrations_WeChat_Title"),
            TargetInputTool.DoubaoInput => AppLocalization.Get("Integrations_Doubao_Title"),
            TargetInputTool.Chatterfly => AppLocalization.Get("Integrations_Chatterfly_Title"),
            TargetInputTool.Typeless => AppLocalization.Get("Integrations_Typeless_Title"),
            TargetInputTool.WisprFlow => AppLocalization.Get("Integrations_WisprFlow_Title"),
            TargetInputTool.WindowsDictation => AppLocalization.Get("Integrations_WinDictation_ShortTitle"),
            TargetInputTool.Custom => AppLocalization.Get("Integrations_Custom_Title"),
            VoiceTriggerMode.HoldToTalk => AppLocalization.Get("Devices_VoiceMode_HoldToTalk"),
            VoiceTriggerMode.ClickToToggle => AppLocalization.Get("General_Integration_ModeTap"),
            _ => value?.ToString() ?? string.Empty
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class GainToDbTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is float gain && gain > 0.001f)
        {
            double db = Math.Round(20.0 * Math.Log10(gain));
            return db >= 0 ? $"+{db:0} dB" : $"{db:0} dB";
        }
        if (value is double dGain && dGain > 0.001)
        {
            double db = Math.Round(20.0 * Math.Log10(dGain));
            return db >= 0 ? $"+{db:0} dB" : $"{db:0} dB";
        }
        return "0 dB";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

public sealed class BoolToConnectionTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isConnected = value is bool b && b;
        return AppLocalization.Get(isConnected ? "Common_Connected" : "Common_Disconnected");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
