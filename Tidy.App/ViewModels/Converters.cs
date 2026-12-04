using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Tidy.App.ViewModels;

public static class Converters
{
    public static readonly IValueConverter NullToCollapsed = new FuncConverter(
        v => v is null ? Visibility.Collapsed : Visibility.Visible);

    /// <summary>ItemsControl.AlternationIndex (0-based) → "01", "02", ... for numbered plan steps.</summary>
    public static readonly IValueConverter StepNumber = new FuncConverter(
        v => v is int i ? (i + 1).ToString("00") : "");

    private sealed class FuncConverter(Func<object?, object?> convert) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => convert(value);
        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
