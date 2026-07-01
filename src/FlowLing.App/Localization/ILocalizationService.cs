using System.Globalization;

namespace FlowLing.App.Localization;

public interface ILocalizationService
{
    CultureInfo CurrentCulture { get; }
    event EventHandler? CultureChanged;
    string Get(string key);
    string Format(string key, params object?[] args);
    void ChangeCulture(string cultureName);
}
