// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Resources;
using RemoteBuddy.Core.Config;
using Xunit;

namespace RemoteBuddy.Tests;

public class ThemePaletteTests
{
    [Theory]
    [InlineData(null, "dark")]
    [InlineData("", "dark")]
    [InlineData("invalid", "dark")]
    [InlineData("DARK", "dark")]
    [InlineData("Light", "light")]
    [InlineData("SYSTEM", "system")]
    public void Normalize_MapsToSupportedColorModes(string? input, string expected)
    {
        Assert.Equal(expected, ThemePalette.Normalize(input));
    }

    [Theory]
    [InlineData("dark", false, false)]
    [InlineData("dark", true, false)]
    [InlineData("light", false, true)]
    [InlineData("light", true, true)]
    [InlineData("system", false, false)]
    [InlineData("system", true, true)]
    public void ResolveLight_UsesSystemPreferenceOnlyInSystemMode(string mode, bool systemUsesLight, bool expected)
    {
        Assert.Equal(expected, ThemePalette.ResolveLight(mode, systemUsesLight));
    }

    [Fact]
    public void EffectiveColor_KeepsDarkPaletteAndMapsTextToReadableLightColors()
    {
        Assert.Equal("#FFFFFF", ThemePalette.EffectiveColor("#FFFFFF", light: false));
        Assert.Equal("#172432", ThemePalette.EffectiveColor("#FFFFFF", light: true));
        Assert.Equal("#F4F6F9", ThemePalette.EffectiveColor("#1E1E1E", light: true));
    }

    [Fact]
    public void ResourceKeys_AreStableAcrossHexCasing()
    {
        Assert.Equal(ThemePalette.BrushKey("#FFF"), ThemePalette.BrushKey("#fff"));
        Assert.Equal(ThemePalette.ColorKey("#1E1E1E"), ThemePalette.ColorKey("#1e1e1e"));
        Assert.NotEqual(ThemePalette.BrushKey("#FFF"), ThemePalette.ColorKey("#FFF"));
    }

    [Fact]
    public void ColorMode_PersistsAcrossReload_AndDefaultsToDarkForLegacyConfig()
    {
        string dir = Path.Combine(Path.GetTempPath(), "VIB_ThemeTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "config.json");
            var service = new ConfigService(path);
            Assert.Equal("dark", service.Current.ColorMode);

            service.Update(cfg => cfg.ColorMode = "light");
            Assert.Equal("light", new ConfigService(path).Current.ColorMode);

            service.Update(cfg => cfg.ColorMode = "system");
            Assert.Equal("system", new ConfigService(path).Current.ColorMode);

            string legacyPath = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacyPath, """{"Version":1,"Language":"zh-CN"}""");
            Assert.Equal("dark", new ConfigService(legacyPath).Current.ColorMode);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
