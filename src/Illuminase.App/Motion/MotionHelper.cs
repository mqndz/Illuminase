using System.Windows;
using System.Windows.Media.Animation;

namespace Illuminase.App.Motion;

/// <summary>
/// Code-behind-driven spring animation for the handful of call sites that need to sequence
/// several properties together (the album-art track-change transition, magnetic-button
/// release, the notch panel's WPF-content fade-in tail) rather than a single declarative
/// <c>Storyboard</c> in a <c>ControlTemplate.Triggers</c> block.
///
/// Every entry point routes through <see cref="MotionPreferences.ReducedMotion"/>: when it is
/// set, the spring duration/easing are swapped for the theme's existing plain
/// <c>Motion.Fast</c>/<c>Ease.Out</c> resources, so the motion collapses to a quick simple
/// fade instead of being skipped outright - the element still ends up in the right state, it
/// just doesn't spring to get there.
/// </summary>
public static class MotionHelper
{
    /// <summary>Animates one property, respecting <see cref="MotionPreferences.ReducedMotion"/>.</summary>
    public static void Animate(
        UIElement target, DependencyProperty property, double to,
        Duration springDuration, IEasingFunction springEasing,
        Action? onCompleted = null)
    {
        var (duration, easing) = ResolveTiming(springDuration, springEasing);

        var anim = new DoubleAnimation(to, duration) { EasingFunction = easing };
        if (onCompleted is not null)
        {
            void Handler(object? s, EventArgs e)
            {
                anim.Completed -= Handler;
                onCompleted();
            }
            anim.Completed += Handler;
        }

        target.BeginAnimation(property, anim);
    }

    /// <summary>
    /// Animates several (target, property, destination) triples together as one gesture, all
    /// starting at once and sharing one completion callback fired once every step has
    /// finished. Used for multi-property transitions like the album-art swap (scale + opacity
    /// together) where the properties must read as a single physical event, not several
    /// independently-timed ones.
    /// </summary>
    public static void AnimateGroup(
        IReadOnlyList<(UIElement Target, DependencyProperty Property, double To)> steps,
        Duration springDuration, IEasingFunction springEasing,
        Action? onCompleted = null)
    {
        if (steps.Count == 0)
        {
            onCompleted?.Invoke();
            return;
        }

        var (duration, easing) = ResolveTiming(springDuration, springEasing);
        var remaining = steps.Count;

        foreach (var (target, property, to) in steps)
        {
            var anim = new DoubleAnimation(to, duration) { EasingFunction = easing };

            if (onCompleted is not null)
            {
                void Handler(object? s, EventArgs e)
                {
                    anim.Completed -= Handler;
                    if (Interlocked.Decrement(ref remaining) == 0) onCompleted();
                }
                anim.Completed += Handler;
            }

            target.BeginAnimation(property, anim);
        }
    }

    private static (Duration Duration, IEasingFunction Easing) ResolveTiming(
        Duration springDuration, IEasingFunction springEasing)
    {
        if (!MotionPreferences.ReducedMotion) return (springDuration, springEasing);

        var fallbackDuration = Application.Current?.TryFindResource("Motion.Fast") as Duration? ?? new Duration(TimeSpan.FromMilliseconds(120));
        var fallbackEasing = Application.Current?.TryFindResource("Ease.Out") as IEasingFunction ?? new CubicEase { EasingMode = EasingMode.EaseOut };
        return (fallbackDuration, fallbackEasing);
    }
}
