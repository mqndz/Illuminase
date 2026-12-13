using System.Windows;
using System.Windows.Controls;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// A labelled settings row: title, optional description, and a control on the right.
///
/// Exists so that every row on every page has identical spacing, type scale and alignment
/// without each page re-deriving it. Consistent rhythm across pages is most of what makes a
/// settings surface feel designed rather than assembled.
/// </summary>
public class SettingRow : ContentControl
{
    static SettingRow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(SettingRow), new FrameworkPropertyMetadata(typeof(SettingRow)));
    }

    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingRow),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingRow),
            new PropertyMetadata(null));

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    /// <summary>Optional secondary line. Collapsed when null or empty.</summary>
    public string? Description
    {
        get => (string?)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }
}

/// <summary>
/// A settings row whose control is a slider with a live value readout.
///
/// Separate from <see cref="SettingRow"/> because a slider needs to stretch to fill the
/// available width, which conflicts with the right-aligned fixed-size control the plain row
/// is built for.
/// </summary>
public class SliderRow : Control
{
    static SliderRow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(SliderRow), new FrameworkPropertyMetadata(typeof(SliderRow)));
    }

    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SliderRow),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SliderRow),
            new PropertyMetadata(null));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(SliderRow),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnValueChanged));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(SliderRow),
            new PropertyMetadata(0d));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(SliderRow),
            new PropertyMetadata(1d));

    public static readonly DependencyProperty TickFrequencyProperty =
        DependencyProperty.Register(nameof(TickFrequency), typeof(double), typeof(SliderRow),
            new PropertyMetadata(0d));

    public static readonly DependencyProperty ValueTextProperty =
        DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(SliderRow),
            new PropertyMetadata(string.Empty));

    /// <summary>
    /// Format applied to the readout. "P" shows a percentage of the 0..1 range, anything
    /// else is a standard numeric format string.
    /// </summary>
    public static readonly DependencyProperty ValueFormatProperty =
        DependencyProperty.Register(nameof(ValueFormat), typeof(string), typeof(SliderRow),
            new PropertyMetadata("P", OnValueChanged));

    /// <summary>Captions shown under the two ends of the track, as the brief sketches.</summary>
    public static readonly DependencyProperty LowLabelProperty =
        DependencyProperty.Register(nameof(LowLabel), typeof(string), typeof(SliderRow),
            new PropertyMetadata(null));

    public static readonly DependencyProperty HighLabelProperty =
        DependencyProperty.Register(nameof(HighLabel), typeof(string), typeof(SliderRow),
            new PropertyMetadata(null));

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string? Description
    {
        get => (string?)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double TickFrequency
    {
        get => (double)GetValue(TickFrequencyProperty);
        set => SetValue(TickFrequencyProperty, value);
    }

    public string ValueText
    {
        get => (string)GetValue(ValueTextProperty);
        private set => SetValue(ValueTextProperty, value);
    }

    public string ValueFormat
    {
        get => (string)GetValue(ValueFormatProperty);
        set => SetValue(ValueFormatProperty, value);
    }

    public string? LowLabel
    {
        get => (string?)GetValue(LowLabelProperty);
        set => SetValue(LowLabelProperty, value);
    }

    public string? HighLabel
    {
        get => (string?)GetValue(HighLabelProperty);
        set => SetValue(HighLabelProperty, value);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (SliderRow)d;
        var value = row.Value;

        row.ValueText = row.ValueFormat == "P"
            ? $"{value * 100:0}%"
            : value.ToString(row.ValueFormat);
    }
}
