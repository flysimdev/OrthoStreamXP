using System.Globalization;
using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace OrthoStreamXP.Gui;

/// <summary>
/// Visible when the value is true, a non-empty string or any other non-null object; "Invert" as the
/// parameter turns it around.
/// </summary>
internal sealed class VisibleWhen : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool shown = value switch
        {
            bool flag => flag,
            string text => text.Length > 0,
            int number => number > 0,
            null => false,
            BindingNotification => false,
            _ when value == AvaloniaProperty.UnsetValue => false,
            _ => true,
        };
        if (parameter is "Invert") shown = !shown;
        return shown;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True when the bound value equals the parameter (an enum name or a number), for radio buttons and triggers.</summary>
internal sealed class EqualsParameter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(AsString(value), AsString(parameter), StringComparison.Ordinal);

    private static string? AsString(object? value) =>
        value is BindingNotification || value == AvaloniaProperty.UnsetValue ? null : value?.ToString();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
