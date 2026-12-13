using System.Windows;
using System.Windows.Media.Animation;

namespace Illuminase.App.Motion;

/// <summary>
/// A damped-harmonic-oscillator easing function, so a spring-feeling animation is just another
/// <see cref="System.Windows.Media.Animation.DoubleAnimation.EasingFunction"/> - it drops
/// straight into the same <c>Storyboard</c>/<c>Trigger.EnterActions</c> idiom
/// <c>Theme/Controls.xaml</c> already uses everywhere, no new animation system required.
///
/// <see cref="AngularFrequency"/> is unitless, not radians per second: it shapes the curve over
/// the normalised 0..1 time WPF hands every easing function, with the real duration supplied
/// separately by the animation's own <c>Duration</c>. Tuned so the curve has settled to within
/// a fraction of a percent of 1.0 by normalised time 1 - see the presets in Motion.xaml for
/// values that hold that property.
/// </summary>
public sealed class SpringEasing : EasingFunctionBase
{
    /// <summary>0 = no damping (never settles), 1 = critically damped (no overshoot), &gt;1 = overdamped.</summary>
    public double DampingRatio
    {
        get => (double)GetValue(DampingRatioProperty);
        set => SetValue(DampingRatioProperty, value);
    }

    public static readonly DependencyProperty DampingRatioProperty = DependencyProperty.Register(
        nameof(DampingRatio), typeof(double), typeof(SpringEasing), new PropertyMetadata(0.8));

    /// <summary>Higher settles faster and, for an underdamped ratio, oscillates faster too.</summary>
    public double AngularFrequency
    {
        get => (double)GetValue(AngularFrequencyProperty);
        set => SetValue(AngularFrequencyProperty, value);
    }

    public static readonly DependencyProperty AngularFrequencyProperty = DependencyProperty.Register(
        nameof(AngularFrequency), typeof(double), typeof(SpringEasing), new PropertyMetadata(9.0));

    protected override double EaseInCore(double normalizedTime)
    {
        var zeta = Math.Max(DampingRatio, 0.0);
        var omega = Math.Max(AngularFrequency, 0.01);
        var t = Math.Clamp(normalizedTime, 0.0, 1.0);

        if (zeta < 1.0)
        {
            var omegaD = omega * Math.Sqrt(1.0 - zeta * zeta);
            return 1.0 - Math.Exp(-zeta * omega * t) *
                (Math.Cos(omegaD * t) + (zeta * omega / omegaD) * Math.Sin(omegaD * t));
        }

        // Critically damped or overdamped: the oscillation term vanishes, only the decay
        // envelope remains, so the curve rises smoothly with no overshoot at all.
        return 1.0 - Math.Exp(-omega * t) * (1.0 + omega * t);
    }

    protected override Freezable CreateInstanceCore() => new SpringEasing
    {
        DampingRatio = DampingRatio,
        AngularFrequency = AngularFrequency,
    };
}
