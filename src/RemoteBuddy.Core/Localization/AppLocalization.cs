// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace RemoteBuddy.Core.Localization;

public static class AppLocalization
{
    public const string SystemCode = "system";
    public const string ChineseCode = "zh-CN";
    public const string EnglishCode = "en-US";

    private static readonly object Sync = new();
    private static readonly IReadOnlyDictionary<string, string> ChineseStrings = LoadTable("Strings.zh-CN.json");
    private static readonly IReadOnlyDictionary<string, string> EnglishStrings = LoadTable("Strings.en-US.json");

    private static string _languageSetting = SystemCode;
    private static string _effectiveLanguage = ResolveEffectiveLanguage(SystemCode);

    public static string LanguageSetting
    {
        get
        {
            lock (Sync)
            {
                return _languageSetting;
            }
        }
    }

    public static string EffectiveLanguage
    {
        get
        {
            lock (Sync)
            {
                return _effectiveLanguage;
            }
        }
    }

    public static bool IsChinese => string.Equals(EffectiveLanguage, ChineseCode, StringComparison.Ordinal);

    public static CultureInfo EffectiveCulture => CultureInfo.GetCultureInfo(EffectiveLanguage);

    public static event Action? LanguageChanged;

    public static string NormalizeLanguageCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return SystemCode;

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, SystemCode, StringComparison.OrdinalIgnoreCase))
            return SystemCode;
        if (trimmed.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return ChineseCode;
        if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return EnglishCode;
        return SystemCode;
    }

    public static string ResolveEffectiveLanguage(string? setting, CultureInfo? systemUiCulture = null)
    {
        string normalized = NormalizeLanguageCode(setting);
        if (normalized is ChineseCode or EnglishCode)
            return normalized;

        var culture = systemUiCulture ?? CultureInfo.CurrentUICulture;
        if (culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
            culture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            return ChineseCode;
        }
        return EnglishCode;
    }

    public static void SetLanguage(string? languageSetting, CultureInfo? systemUiCulture = null)
    {
        string normalized = NormalizeLanguageCode(languageSetting);
        string resolved = ResolveEffectiveLanguage(normalized, systemUiCulture);

        bool changed;
        lock (Sync)
        {
            changed = !string.Equals(_languageSetting, normalized, StringComparison.Ordinal) ||
                      !string.Equals(_effectiveLanguage, resolved, StringComparison.Ordinal);
            _languageSetting = normalized;
            _effectiveLanguage = resolved;
        }

        if (changed)
            LanguageChanged?.Invoke();
    }

    public static void RefreshSystemLanguage(CultureInfo? systemUiCulture = null)
    {
        bool changed = false;
        lock (Sync)
        {
            if (!string.Equals(_languageSetting, SystemCode, StringComparison.Ordinal))
                return;

            string resolved = ResolveEffectiveLanguage(SystemCode, systemUiCulture);
            if (!string.Equals(_effectiveLanguage, resolved, StringComparison.Ordinal))
            {
                _effectiveLanguage = resolved;
                changed = true;
            }
        }

        if (changed)
            LanguageChanged?.Invoke();
    }

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        return GetForLanguage(EffectiveLanguage, key);
    }

    public static string Format(string key, params object?[] args)
    {
        string template = Get(key);
        if (args.Length == 0) return template;
        return string.Format(EffectiveCulture, template, args);
    }

    public static string GetForLanguage(string effectiveLanguage, string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;

        var primary = string.Equals(effectiveLanguage, ChineseCode, StringComparison.OrdinalIgnoreCase)
            ? ChineseStrings
            : EnglishStrings;

        if (primary.TryGetValue(key, out string? value))
            return value;
        if (!ReferenceEquals(primary, EnglishStrings) && EnglishStrings.TryGetValue(key, out value))
            return value;
        if (!ReferenceEquals(primary, ChineseStrings) && ChineseStrings.TryGetValue(key, out value))
            return value;
        return key;
    }

    internal static IReadOnlyDictionary<string, string> GetTable(string effectiveLanguage) =>
        string.Equals(effectiveLanguage, ChineseCode, StringComparison.OrdinalIgnoreCase)
            ? ChineseStrings
            : EnglishStrings;

    private static IReadOnlyDictionary<string, string> LoadTable(string fileName)
    {
        Assembly assembly = typeof(AppLocalization).Assembly;
        string resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Missing embedded localization resource '{fileName}'.");

        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Cannot open localization resource '{resourceName}'.");

        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Invalid JSON in localization resource '{resourceName}'.");

        return new Dictionary<string, string>(parsed, StringComparer.Ordinal);
    }
}
