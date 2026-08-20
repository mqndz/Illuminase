using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace Lumn.App.Views.Controls;

/// <summary>
/// Magnitude-aware, eased mouse-wheel scrolling for a <see cref="ScrollViewer"/>.
///
/// WPF's built-in handling has a defect that is invisible with a wheel mouse and obvious
/// with a precision touchpad: <c>ScrollViewer.OnMouseWheel</c> looks only at the *sign* of
/// <c>e.Delta</c> and scrolls a fixed three lines per message. A wheel mouse sends exactly
/// one message per detent, so that looks correct. A precision touchpad sends a stream of
/// messages with small deltas - 8, 16, 24 rather than 120 - and each one is treated as a
/// whole detent, so a gentle two-finger drag flings the page several screens.
///
/// This behaviour honours the delta, so a touchpad scrolls in proportion to the finger
/// movement, and animates toward the target offset instead of jumping, which also removes
/// the stepped feel of the default.
///
/// Usage: <c>controls:SmoothScroll.Enabled="True"</c> on a ScrollViewer.
/// </summary>
public static class SmoothScroll
{
    /// <summary>
    /// Device-independent units per full wheel detent. Windows' own default is three text
    /// lines, which works out near this; 52 feels right against the row rhythm of the
    /// settings pages, where a detent should advance about one setting.
    /// </summary>
    private const double UnitsPerDetent = 52.0;

    private static readonly Duration Ease = new(TimeSpan.FromMilliseconds(220));

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(SmoothScroll),
            new PropertyMetadata(false, OnEnabledChanged));

    public static void SetEnabled(DependencyObject element, bool value)
        => element.SetValue(EnabledProperty, value);

    public static bool GetEnabled(DependencyObject element)
        => (bool)element.GetValue(EnabledProperty);

    /// <summary>
    /// The offset the animation is heading for. Tracked separately from
    /// <see cref="ScrollViewer.VerticalOffset"/> so that a second wheel event mid-animation
    /// adds to the destination rather than restarting from wherever the animation happens
    /// to have reached - which is what makes fast repeated scrolling feel responsive.
    /// </summary>
    private static readonly DependencyProperty TargetOffsetProperty =
        DependencyProperty.RegisterAttached(
            "TargetOffset", typeof(double), typeof(SmoothScroll), new PropertyMetadata(double.NaN));

    /// <summary>
    /// Animatable proxy for <see cref="ScrollViewer.ScrollToVerticalOffset"/>, which is a
    /// method rather than a dependency property and so cannot be animated directly.
    /// </summary>
    private static readonly DependencyProperty AnimatedOffsetProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedOffset", typeof(double), typeof(SmoothScroll),
            new PropertyMetadata(0.0, OnAnimatedOffsetChanged));

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;

        if ((bool)e.NewValue) viewer.PreviewMouseWheel += OnPreviewMouseWheel;
        else viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer) return;
        if (viewer.ScrollableHeight <= 0) return;

        e.Handled = true;

        var detents = e.Delta / 120.0;

        var current = (double)viewer.GetValue(TargetOffsetProperty);
        if (double.IsNaN(current)) current = viewer.VerticalOffset;

        var target = Math.Clamp(current - detents * UnitsPerDetent, 0, viewer.ScrollableHeight);
        viewer.SetValue(TargetOffsetProperty, target);

        var animation = new DoubleAnimation
        {
            From = viewer.VerticalOffset,
            To = target,
            Duration = Ease,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };

        animation.Completed += (_, _) => viewer.SetValue(TargetOffsetProperty, double.NaN);

        viewer.BeginAnimation(AnimatedOffsetProperty, null);
        viewer.SetValue(AnimatedOffsetProperty, viewer.VerticalOffset);
        viewer.BeginAnimation(AnimatedOffsetProperty, animation);
    }

    private static void OnAnimatedOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer viewer && e.NewValue is double offset)
            viewer.ScrollToVerticalOffset(offset);
    }
}
