// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace RemoteBuddy.App.Resources;

/// <summary>
/// Resolves a dark-mode hex color to the active theme and keeps it live.
/// Returns a Color when applied to e.g. SolidColorBrush.Color, otherwise a Brush.
/// </summary>
[MarkupExtensionReturnType(typeof(Brush))]
public sealed class ThemeColorExtension : MarkupExtension
{
    public ThemeColorExtension(string dark) => Dark = dark;

    public string Dark { get; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        string resourceKey =
            serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget target &&
            target.TargetProperty is DependencyProperty property &&
            property.PropertyType == typeof(Color)
                ? ThemePalette.ColorKey(Dark)
                : ThemePalette.BrushKey(Dark);

        return new DynamicResourceExtension(resourceKey).ProvideValue(serviceProvider);
    }
}
