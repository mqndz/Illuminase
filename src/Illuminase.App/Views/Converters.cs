using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Illuminase.App.Views;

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

/// <summary>Picks the Segoe Fluent Icons play or pause glyph for the transport button.</summary>
public sealed class PlayPauseGlyphConverter : IValueConverter
{
    // Segoe Fluent Icons: E769 Pause, E768 Play.
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? "" : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>
/// Decodes an in-memory byte array - album artwork from the current media session - into a
/// WPF image source. Null or empty input converts to null, so the bound Image simply shows
/// nothing rather than a broken-image glyph.
/// </summary>
public sealed class ByteArrayToImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes) return null;

        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>
/// Builds a rounded-rectangle <see cref="RectangleGeometry"/> from an element's own
/// ActualWidth/ActualHeight, for use as its <c>Clip</c>.
///
/// <c>UIElement.ClipToBounds</c> only clips to an element's rectangular layout bounds, never
/// to its <c>CornerRadius</c> - a plain rectangular child (an inner-glow layer, an ambient
/// tint) inside a rounded <c>Border</c> shows its square corners past the border's rounded
/// shape regardless of that setting. An explicit rounded <c>Clip</c> is the actual fix; most
/// buttons in this app have a fixed size and can just declare that <c>Clip</c> directly in
/// XAML, but a few (the auto-width Settings pill) size to their content, so their clip has to
/// track ActualWidth/ActualHeight via this converter instead of a hard-coded Rect.
/// </summary>
public sealed class SizeToRoundedClipConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [double width, double height] || width <= 0 || height <= 0) return null;

        var radius = parameter is string s && double.TryParse(s, CultureInfo.InvariantCulture, out var r) ? r : 0;
        var geometry = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        geometry.Freeze();
        return geometry;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
