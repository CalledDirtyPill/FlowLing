namespace FlowLing.Core.Localization;

public static class UiCultureResolver
{
    private static readonly IReadOnlyDictionary<string, string> LanguageFallbacks =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = "en-US",
            ["es"] = "es-ES",
            ["pt"] = "pt-BR",
            ["ru"] = "ru-RU",
            ["fr"] = "fr-FR",
            ["de"] = "de-DE",
            ["ja"] = "ja-JP",
            ["ko"] = "ko-KR",
            ["it"] = "it-IT"
        };

    public static string Resolve(string? configuredCulture, string? systemCulture)
    {
        if (UiCultureCatalog.TryGetCanonicalName(configuredCulture, out var configured))
            return configured;

        if (UiCultureCatalog.TryGetCanonicalName(systemCulture, out var exactSystem))
            return exactSystem;

        if (string.IsNullOrWhiteSpace(systemCulture))
            return UiCultureCatalog.FallbackCultureName;

        var normalized = systemCulture.Trim();
        if (normalized.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-MO", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-TW", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-TW";
        }

        if (normalized.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-SG", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-CN";
        }

        var separatorIndex = normalized.IndexOf('-');
        var language = separatorIndex >= 0 ? normalized[..separatorIndex] : normalized;
        return LanguageFallbacks.TryGetValue(language, out var fallback)
            ? fallback
            : UiCultureCatalog.FallbackCultureName;
    }
}
