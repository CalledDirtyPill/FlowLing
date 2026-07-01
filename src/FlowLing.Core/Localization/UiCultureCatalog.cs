namespace FlowLing.Core.Localization;

public static class UiCultureCatalog
{
    public const string FallbackCultureName = "en-US";

    public static IReadOnlyList<SupportedUiCulture> All { get; } =
    [
        new("zh-CN", "简体中文"),
        new("zh-TW", "繁體中文"),
        new("en-US", "English"),
        new("es-ES", "Español"),
        new("pt-BR", "Português (Brasil)"),
        new("ru-RU", "Русский"),
        new("fr-FR", "Français"),
        new("de-DE", "Deutsch"),
        new("ja-JP", "日本語"),
        new("ko-KR", "한국어"),
        new("it-IT", "Italiano")
    ];

    public static IReadOnlyList<string> CultureNames { get; } =
        All.Select(culture => culture.Name).ToArray();

    public static bool IsSupported(string? cultureName) =>
        TryGetCanonicalName(cultureName, out _);

    public static bool TryGetCanonicalName(string? cultureName, out string canonicalName)
    {
        var match = All.FirstOrDefault(culture =>
            string.Equals(culture.Name, cultureName, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            canonicalName = string.Empty;
            return false;
        }

        canonicalName = match.Name;
        return true;
    }
}
