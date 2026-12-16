using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using FlowLing.Core.Engines;
using FlowLing.Core.Models;

namespace FlowLing.App.Localization;

public enum EngineSetupState
{
    Ready,
    Local,
    Incomplete
}

/// <summary>How complete a model configuration looks, for the model list's status dot and subtitle.</summary>
public static class EngineSetup
{
    public static EngineSetupState GetState(EngineConfig engine)
    {
        if (string.IsNullOrWhiteSpace(engine.Model))
            return EngineSetupState.Incomplete;
        if (ProviderPresets.IsSelfHostedEndpoint(engine.Endpoint))
            return EngineSetupState.Local;

        var requiresKey = ProviderPresets.Resolve(engine)?.RequiresApiKey ?? true;
        return requiresKey && string.IsNullOrWhiteSpace(engine.ApiKey)
            ? EngineSetupState.Incomplete
            : EngineSetupState.Ready;
    }

    /// <summary>Short monogram for the list avatar: "DeepSeek" → "DS", "GLM" → "GLM", "Ollama" → "OL".</summary>
    public static string GetInitials(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
            return "?";

        var capitals = trimmed.Where(char.IsUpper).ToArray();
        if (capitals.Length is >= 2 and <= 3 && trimmed.Length <= 4)
            return new string(capitals);
        if (capitals.Length >= 2)
            return new string(capitals.Take(2).ToArray());
        if (!char.IsAscii(trimmed[0]))
            return trimmed[..1];

        var letters = trimmed.Where(char.IsLetterOrDigit).Take(2).ToArray();
        return new string(letters).ToUpperInvariant();
    }
}

public sealed class EngineInitialsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is EngineConfig engine ? EngineSetup.GetInitials(engine.Name) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EngineStatusBrushConverter : IValueConverter
{
    private static readonly Brush Ready = Freeze(new SolidColorBrush(Color.FromRgb(0x5F, 0x75, 0x67)));
    private static readonly Brush Local = Freeze(new SolidColorBrush(Color.FromRgb(0x8B, 0x93, 0xA3)));
    private static readonly Brush Incomplete = Freeze(new SolidColorBrush(Color.FromRgb(0xC2, 0x9A, 0x55)));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not EngineConfig engine
            ? Local
            : EngineSetup.GetState(engine) switch
            {
                EngineSetupState.Ready => Ready,
                EngineSetupState.Local => Local,
                _ => Incomplete
            };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}

/// <summary>Subtitle under the model name: the model id, "Local · id", or what is missing.</summary>
public sealed class EngineStatusTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not EngineConfig engine)
            return "";

        string L(string key) => Application.Current?.TryFindResource(key) as string ?? key;
        return EngineSetup.GetState(engine) switch
        {
            EngineSetupState.Incomplete when string.IsNullOrWhiteSpace(engine.Model) => L("Settings.Models.Status.MissingModel"),
            EngineSetupState.Incomplete => L("Settings.Models.Status.MissingKey"),
            EngineSetupState.Local => $"{ShortModelName(engine.Model)} · {L("Settings.Models.Status.Local")}",
            _ => ShortModelName(engine.Model)
        };
    }

    /// <summary>Self-hosted servers often name a model by its file path; only the file name tells models apart.</summary>
    internal static string ShortModelName(string model)
    {
        var name = model.Trim().TrimEnd('\\', '/');
        var isPath = name.Contains('\\') || name.StartsWith('/');
        return isPath ? name[(name.LastIndexOfAny(['\\', '/']) + 1)..] : name;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Footer of a comparison card from its state and duration.</summary>
public sealed class ComparisonStatusConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        static string L(string key) => Application.Current?.TryFindResource(key) as string ?? key;
        var elapsed = values.Length > 1 && values[1] is long ms and > 0 ? $" · {ms / 1000.0:F1}s" : "";
        return values[0] switch
        {
            ComparisonSlotState.Translating => L("MainPanel.Status.Translating"),
            ComparisonSlotState.Completed => L("Compare.Status.Done") + elapsed,
            ComparisonSlotState.Error => L("Compare.Status.Error"),
            _ => ""
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Body of a comparison card: the translation, or why there is none.</summary>
public sealed class ComparisonTextConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] is string { Length: > 0 } translation)
            return translation;
        return values[1] is string { Length: > 0 } error
            ? Application.Current?.TryFindResource(error) as string ?? error
            : "";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
