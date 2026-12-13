using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Illuminase.App.Motion;

/// <summary>
/// The reusable hover-reveal component from spec §29: an icon-only control that grows to show
/// a text label on hover, growing out of the glass rather than snapping to a new size.
///
/// Attach <see cref="IsEnabledProperty"/> to a template's root <c>Border</c> - the same
/// element whose <c>Width</c> defines the templated control's own measured width, so animating
/// it also reflows any siblings in a horizontal <c>StackPanel</c> (see the icon dock in
/// <c>NowPlayingWindow.xaml</c>). The template must also name a <c>TextBlock</c>
/// <c>PART_Label</c> for the revealed text.
///
/// WPF cannot animate a dependency property to "Auto", so the expanded width is measured once
/// from the label's natural size (and re-measured if the label's content changes) rather than
/// computed by the animation itself.
/// </summary>
public static class HoverRevealBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(HoverRevealBehavior), new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    /// <summary>Extra room beyond the label's measured width, for the gap between icon and text.</summary>
    public static readonly DependencyProperty ExpandedPaddingProperty = DependencyProperty.RegisterAttached(
        "ExpandedPadding", typeof(double), typeof(HoverRevealBehavior), new PropertyMetadata(6.0));

    public static void SetExpandedPadding(DependencyObject element, double value) => element.SetValue(ExpandedPaddingProperty, value);
    public static double GetExpandedPadding(DependencyObject element) => (double)element.GetValue(ExpandedPaddingProperty);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement host) return;
        if ((bool)e.NewValue) host.Loaded += OnHostLoaded;
    }

    private static void OnHostLoaded(object sender, RoutedEventArgs e)
    {
        var host = (FrameworkElement)sender;
        host.Loaded -= OnHostLoaded;

        if (host.FindName("PART_Label") is not TextBlock label) return;
        if (host.TemplatedParent is not ButtonBase button) return;

        var collapsedWidth = host.Width;
        var expandedWidth = collapsedWidth;
        var padding = GetExpandedPadding(host);

        void RemeasureExpandedWidth()
        {
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            expandedWidth = collapsedWidth + label.DesiredSize.Width + padding;
        }

        RemeasureExpandedWidth();
        label.SizeChanged += (_, _) => RemeasureExpandedWidth();

        var springDuration = (Duration)button.FindResource("Duration.Spring.Snappy");
        var springEasing = (System.Windows.Media.Animation.IEasingFunction)button.FindResource("Spring.Snappy");
        var fadeDuration = (Duration)button.FindResource("Motion.Fast");
        var fadeEasing = (System.Windows.Media.Animation.IEasingFunction)button.FindResource("Ease.Out");

        button.MouseEnter += (_, _) =>
        {
            MotionHelper.Animate(host, FrameworkElement.WidthProperty, expandedWidth, springDuration, springEasing);
            MotionHelper.Animate(label, UIElement.OpacityProperty, 1.0, fadeDuration, fadeEasing);
        };

        button.MouseLeave += (_, _) =>
        {
            MotionHelper.Animate(host, FrameworkElement.WidthProperty, collapsedWidth, springDuration, springEasing);
            MotionHelper.Animate(label, UIElement.OpacityProperty, 0.0, fadeDuration, fadeEasing);
        };
    }
}
