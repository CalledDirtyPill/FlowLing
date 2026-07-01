using System.Globalization;
using System.Windows;
using FlowLing.Core.Localization;

namespace FlowLing.App.Localization;

public sealed class LocalizationService : ILocalizationService
{
    private const string FallbackCultureName = UiCultureCatalog.FallbackCultureName;
    private readonly ResourceDictionary _applicationResources;
    private readonly Func<string, ResourceDictionary> _dictionaryLoader;
    private readonly ResourceDictionary _fallbackDictionary;
    private ResourceDictionary? _activeDictionary;

    public LocalizationService(ResourceDictionary applicationResources)
        : this(applicationResources, LoadDictionary)
    {
    }

    public LocalizationService(
        ResourceDictionary applicationResources,
        Func<string, ResourceDictionary> dictionaryLoader)
    {
        _applicationResources = applicationResources ?? throw new ArgumentNullException(nameof(applicationResources));
        _dictionaryLoader = dictionaryLoader ?? throw new ArgumentNullException(nameof(dictionaryLoader));
        _fallbackDictionary = _dictionaryLoader(FallbackCultureName);
        CurrentCulture = CultureInfo.GetCultureInfo(FallbackCultureName);
    }

    public CultureInfo CurrentCulture { get; private set; }

    public event EventHandler? CultureChanged;

    public string Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (TryGetString(_activeDictionary, key, out var localized))
            return localized;
        if (TryGetString(_fallbackDictionary, key, out var fallback))
            return fallback;
        return $"[${key}]";
    }

    public string Format(string key, params object?[] args) =>
        string.Format(CurrentCulture, Get(key), args);

    public void ChangeCulture(string cultureName)
    {
        if (!UiCultureCatalog.TryGetCanonicalName(cultureName, out var canonicalName))
            throw new ArgumentException($"Unsupported UI culture: {cultureName}", nameof(cultureName));

        var nextDictionary = _dictionaryLoader(canonicalName);
        var nextCulture = CultureInfo.GetCultureInfo(canonicalName);

        if (_activeDictionary is not null)
            _applicationResources.MergedDictionaries.Remove(_activeDictionary);
        _applicationResources.MergedDictionaries.Add(nextDictionary);
        _activeDictionary = nextDictionary;
        CurrentCulture = nextCulture;
        CultureInfo.CurrentUICulture = nextCulture;
        CultureInfo.CurrentCulture = nextCulture;
        CultureChanged?.Invoke(this, EventArgs.Empty);
    }

    private static ResourceDictionary LoadDictionary(string cultureName) =>
        new()
        {
            Source = new Uri(
                $"/FlowLing.App;component/Resources/Strings.{cultureName}.xaml",
                UriKind.Relative)
        };

    private static bool TryGetString(
        ResourceDictionary? dictionary,
        string key,
        out string value)
    {
        if (dictionary?[key] is string text)
        {
            value = text;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
