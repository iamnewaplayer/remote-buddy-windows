// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using Microsoft.Win32;

namespace RemoteBuddy.App.Resources;

/// <summary>Color mode values and the dark-to-light palette used by every themed XAML brush.</summary>
public static class ThemePalette
{
    public const string Dark = "dark";
    public const string Light = "light";
    public const string System = "system";

    private static readonly Dictionary<string, string> LightColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#007ACC"] = "#005A9E",
        ["#0098FF"] = "#0078D4",
        ["#00CC66"] = "#087640",
        ["#00E676"] = "#087640",
        ["#111"] = "#EDF1F5",
        ["#15281C"] = "#F0FAF4",
        ["#17191D"] = "#F2F5F8",
        ["#1A1D20"] = "#F0F3F7",
        ["#1B1D22"] = "#F1F4F8",
        ["#1B2B3F"] = "#E8F1FC",
        ["#1B3C5E"] = "#D9EAFF",
        ["#1C3827"] = "#E3F6E9",
        ["#1D1F23"] = "#E7ECF2",
        ["#1D1F24"] = "#E9EEF4",
        ["#1D3E5E"] = "#DFEDFC",
        ["#1E1E1E"] = "#F4F6F9",
        ["#1E2836"] = "#E7EFF9",
        ["#1F2328"] = "#EDF3FA",
        ["#202226"] = "#E8EDF3",
        ["#222"] = "#E0E6ED",
        ["#22252A"] = "#F0F3F7",
        ["#23252A"] = "#F2F5F8",
        ["#24262B"] = "#EEF2F6",
        ["#24272D"] = "#E8EDF3",
        ["#252526"] = "#E9EDF2",
        ["#25272B"] = "#F1F4F8",
        ["#25272C"] = "#EDF1F5",
        ["#252A30"] = "#EEF2F6",
        ["#27292E"] = "#FFFFFF",
        ["#282B32"] = "#F2F5F8",
        ["#2A2D33"] = "#EBEFF4",
        ["#2B1D00"] = "#FFF2D7",
        ["#2D2D30"] = "#FFFFFF",
        ["#2D3036"] = "#E9EEF4",
        ["#2D6A42"] = "#5C9D73",
        ["#2F5987"] = "#81A8D3",
        ["#332200"] = "#FFF2D7",
        ["#333740"] = "#CED6E0",
        ["#333842"] = "#E8EDF4",
        ["#337AB7"] = "#2A6FA8",
        ["#3399FF"] = "#1A73C0",
        ["#34373D"] = "#DFE5EE",
        ["#382326"] = "#FCECEE",
        ["#383B42"] = "#DFE5EE",
        ["#385373"] = "#7A9FCB",
        ["#38FFFFFF"] = "#4D657E9A",
        ["#3B3F47"] = "#D5DDE7",
        ["#3C4048"] = "#CDD6E2",
        ["#3D1818"] = "#FCE6E6",
        ["#3D2E18"] = "#FFF1D9",
        ["#3D4149"] = "#CDD6E2",
        ["#3E3E42"] = "#CED6E0",
        ["#3E4249"] = "#CED6E0",
        ["#44FF88"] = "#087640",
        ["#454A54"] = "#BDC8D6",
        ["#494E59"] = "#B8C3D0",
        ["#4A5260"] = "#B8C3D0",
        ["#4DA6FF"] = "#005B9B",
        ["#555555"] = "#ABB8C7",
        ["#66000000"] = "#66000000",
        ["#663333"] = "#B66E72",
        ["#664400"] = "#B9812D",
        ["#7A818D"] = "#546478",
        ["#7BC3FF"] = "#075D99",
        ["#82C4FF"] = "#004B84",
        ["#83D8C4"] = "#09684F",
        ["#888888"] = "#546478",
        ["#88CCFF"] = "#075D99",
        ["#8A2D2D"] = "#B36267",
        ["#8A5A1A"] = "#AB7426",
        ["#A6ADB9"] = "#4E5E72",
        ["#A9D7FF"] = "#005B9B",
        ["#AAAAAA"] = "#526174",
        ["#AAB1BE"] = "#4E5E72",
        ["#B3FFFFFF"] = "#B323344A",
        ["#B87A28"] = "#986620",
        ["#BBBBBB"] = "#4E5E72",
        ["#CCC"] = "#405166",
        ["#D07578"] = "#BC6F73",
        ["#D0D5DF"] = "#41546A",
        ["#D9FFFFFF"] = "#DA24364D",
        ["#E67E22"] = "#995209",
        ["#E6FFFFFF"] = "#E623344A",
        ["#EE1B1D22"] = "#F7FAFCFF",
        ["#FF24272D"] = "#FFF2F5F8",
        ["#FF2E323B"] = "#FFCDD7E4",
        ["#FF4444"] = "#A3212A",
        ["#FF6666"] = "#A3212A",
        ["#FF9900"] = "#965708",
        ["#FFAA33"] = "#85520A",
        ["#FFB347"] = "#85520A",
        ["#FFCC66"] = "#85520A",
        ["#FFD0D0"] = "#942530",
        ["#FFD480"] = "#724607",
        ["#FFF"] = "#172432",
        ["#FFFFFF"] = "#172432",
    };

    public static IReadOnlyCollection<string> AllDarkColors => LightColors.Keys;

    public static string Normalize(string? mode) =>
        string.Equals(mode, Light, StringComparison.OrdinalIgnoreCase) ? Light :
        string.Equals(mode, System, StringComparison.OrdinalIgnoreCase) ? System : Dark;

    public static bool ResolveLight(string? mode, bool systemUsesLight) => Normalize(mode) switch
    {
        Light => true,
        System => systemUsesLight,
        _ => false
    };

    public static string EffectiveColor(string darkColor, bool light) =>
        light && LightColors.TryGetValue(darkColor, out string? mapped) ? mapped : darkColor;

    public static string BrushKey(string darkColor) => "ThemeBrush_" + darkColor.TrimStart('#').ToUpperInvariant();

    public static string ColorKey(string darkColor) => "ThemeColor_" + darkColor.TrimStart('#').ToUpperInvariant();

    public static bool ReadSystemUsesLightTheme()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try { return Registry.GetValue(key, "AppsUseLightTheme", 1) is not 0; }
        catch (System.Security.SecurityException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
