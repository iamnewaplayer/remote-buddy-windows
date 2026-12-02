// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Resources;

/// <summary>Applies the selected color mode to application resources and follows Windows when requested.</summary>
public static class ThemeManager
{
    private static bool? _lastSystemUsesLight;
    private static Application? _watchedApplication;
    private static Func<string?>? _getMode;

    public static void Apply(Application? application, string? colorMode)
    {
        if (application == null) return;

        string mode = ThemePalette.Normalize(colorMode);
        bool systemUsesLight = ThemePalette.ReadSystemUsesLightTheme();
        _lastSystemUsesLight = systemUsesLight;
        ApplyResolved(application, ThemePalette.ResolveLight(mode, systemUsesLight));
        AppLogger.Info($"Color mode applied: mode={mode}, systemUsesLight={systemUsesLight}", "Theme");
    }

    /// <summary>Registers a listener that re-applies the theme when Windows switches between light and dark.</summary>
    public static void WatchSystemTheme(Application application, Func<string?> getMode)
    {
        _watchedApplication = application;
        _getMode = getMode;
        application.Activated -= OnApplicationActivated;
        application.Activated += OnApplicationActivated;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    private static void OnApplicationActivated(object? sender, EventArgs e) => RefreshSystemTheme();

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color)) return;
        RefreshSystemTheme();
    }

    private static void RefreshSystemTheme()
    {
        if (_watchedApplication == null || _getMode == null) return;
        if (ThemePalette.Normalize(_getMode()) != ThemePalette.System) return;

        bool systemUsesLight = ThemePalette.ReadSystemUsesLightTheme();
        if (_lastSystemUsesLight == systemUsesLight) return;

        _lastSystemUsesLight = systemUsesLight;
        _watchedApplication.Dispatcher.BeginInvoke(new Action(() =>
            ApplyResolved(_watchedApplication, systemUsesLight)));
        AppLogger.Info($"System color preference changed: systemUsesLight={systemUsesLight}", "Theme");
    }

    private static void ApplyResolved(Application application, bool light)
    {
#pragma warning disable WPF0001 // Fluent theme mode follows the selected color mode.
        application.ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001

        foreach (string darkColor in ThemePalette.AllDarkColors)
        {
            string effective = ThemePalette.EffectiveColor(darkColor, light);
            var color = (Color)ColorConverter.ConvertFromString(effective);
            application.Resources[ThemePalette.BrushKey(darkColor)] = new SolidColorBrush(color);
            application.Resources[ThemePalette.ColorKey(darkColor)] = color;
        }
    }
}
