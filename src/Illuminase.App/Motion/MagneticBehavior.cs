using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Illuminase.App.Motion;

/// <summary>
/// Spec §10's magnetic button: the element shifts a few pixels toward the cursor while the
/// pointer is over it, and springs back to centre on leave. Deliberately small (see
/// <see cref="MaxOffsetProperty"/>'s default) and applied to exactly two controls in this app -
/// the Play/Pause hero button and the Settings pill - never the small dock icons, per the
/// spec's own "do not make every tiny control magnetic".
/// </summary>
public static class MagneticBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(MagneticBehavior), new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static readonly DependencyProperty MaxOffsetProperty = DependencyProperty.RegisterAttached(
        "MaxOffset", typeof(double), typeof(MagneticBehavior), new PropertyMetadata(4.0));

    public static void SetMaxOffset(DependencyObject element, double value) => element.SetValue(MaxOffsetProperty, value);
    public static double GetMaxOffset(DependencyObject element) => (double)element.GetValue(MaxOffsetProperty);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;

        if ((bool)e.NewValue)
        {
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            if (el.RenderTransform is not TranslateTransform) el.RenderTransform = new TranslateTransform();
            el.PreviewMouseMove += OnMouseMove;
            el.MouseLeave += OnMouseLeave;
        }
        else
        {
            el.PreviewMouseMove -= OnMouseMove;
            el.MouseLeave -= OnMouseLeave;
        }
    }

    private static void OnMouseMove(object sender, MouseEventArgs e)
    {
        var el = (FrameworkElement)sender;
        if (el.RenderTransform is not TranslateTransform transform) return;
        if (el.ActualWidth <= 0 || el.ActualHeight <= 0) return;

        if (MotionPreferences.ReducedMotion) return;

        var pos = e.GetPosition(el);
        var maxOffset = GetMaxOffset(el);
        var cx = el.ActualWidth / 2.0;
        var cy = el.ActualHeight / 2.0;

        var dx = Math.Clamp((pos.X - cx) / cx * maxOffset, -maxOffset, maxOffset);
        var dy = Math.Clamp((pos.Y - cy) / cy * maxOffset, -maxOffset, maxOffset);

        // A direct set, not an animation: the element should track the cursor continuously
        // (spec §10's "reacts to the cursor continuously"), and re-animating every mouse-move
        // event would fight itself. Only the release (OnMouseLeave) springs.
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.X = dx;
        transform.Y = dy;
    }

    private static void OnMouseLeave(object sender, MouseEventArgs e)
    {
        var el = (FrameworkElement)sender;
        if (el.RenderTransform is not TranslateTransform transform) return;

        var reduced = MotionPreferences.ReducedMotion;
        var duration = reduced
            ? (Duration)(el.TryFindResource("Motion.Fast") ?? new Duration(TimeSpan.FromMilliseconds(120)))
            : (Duration)(el.TryFindResource("Duration.Spring.Bouncy") ?? new Duration(TimeSpan.FromMilliseconds(320)));
        var easing = reduced
            ? (IEasingFunction)(el.TryFindResource("Ease.Out") ?? new CubicEase { EasingMode = EasingMode.EaseOut })
            : (IEasingFunction)(el.TryFindResource("Spring.Bouncy") ?? new CubicEase { EasingMode = EasingMode.EaseOut });

        transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, duration) { EasingFunction = easing });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, duration) { EasingFunction = easing });
    }
}
