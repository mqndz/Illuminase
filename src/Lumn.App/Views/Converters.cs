using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Lumn.App.Views;

/// <summary>
/// Binds a radio button or segment to one value of an enum property.
///
/// Two-way: converting back returns the parameter when the button becomes checked, and
/// <see cref="Binding.DoNothing"/> when it becomes unchecked - without that, the group would
/// briefly write a meaningless value while the selection moved between buttons.
/// </summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value?.ToString()?.Equals(parameter?.ToString(), StringComparison.Ordinal) ?? false;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not bool isChecked || !isChecked || parameter is null) return Binding.DoNothing;

        try
        {
            return Enum.Parse(Nullable.GetUnderlyingType(targetType) ?? targetType, parameter.ToString()!);
        }
        catch
        {
            return Binding.DoNothing;
        }
    }
}

/// <summary>Formats a 0..1 value as a whole percentage.</summary>
public sealed class PercentConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is double d ? $"{d * 100:0}%" : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>Bool to Visibility. The parameter "invert" flips the sense.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (string.Equals(parameter?.ToString(), "invert", StringComparison.OrdinalIgnoreCase)) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>Collapses an element when a string is null or empty. Used for inline error text.</summary>
public sealed class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>Inverts a boolean, for IsEnabled bindings that read better in the positive.</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not bool b || !b;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not bool b || !b;
}

/// <summary>Scales a 0..1 value to a pixel width, for the audio level meters.</summary>
public sealed class LevelToWidthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double level) return 0d;

        var max = 100d;
        if (parameter is string s && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var p))
            max = p;

        return Math.Clamp(level, 0, 1) * max;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>
/// Turns a tick frequency into IsSnapToTickEnabled: a frequency of zero means continuous.
/// Lets SliderRow expose one property instead of two that must be kept consistent.
/// </summary>
public sealed class TickToSnapConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is double d && d > 0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
