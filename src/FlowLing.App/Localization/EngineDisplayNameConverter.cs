using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FlowLing.Core.Models;

namespace FlowLing.App.Localization;

public sealed class EngineDisplayNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not EngineConfig engine)
            return value?.ToString() ?? string.Empty;

        return EngineDisplayName.Get(
            engine,
            key => Application.Current?.TryFindResource(key) as string ?? key);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
