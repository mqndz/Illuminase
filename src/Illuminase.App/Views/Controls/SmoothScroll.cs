using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// Kinetic, magnitude-aware mouse-wheel scrolling for a <see cref="ScrollViewer"/>.
///
/// WPF's built-in handling has a defect that is invisible with a wheel mouse and obvious with
/// a precision touchpad: <c>ScrollViewer.OnMouseWheel</c> looks only at the *sign* of
/// <c>e.Delta</c> and scrolls a fixed three lines per message. A wheel mouse sends one message
/// per detent, so that looks right. A touchpad sends a stream of messages with small deltas -
/// 8 or 16 rather than 120 - and each is treated as a whole detent, so a gentle two-finger
/// drag flings the page several screens.
///
/// This behaviour honours the delta and eases toward a target offset, so a touchpad scrolls in
/// proportion to finger movement and a wheel detent moves a predictable, comfortable amount.
///
/// Accessibility:
/// <list type="bullet">
/// <item>The per-detent distance follows the user's Windows setting
/// (<c>SystemParameters.WheelScrollLines</c>), including "one screen at a time".</item>
/// <item>When the user has turned off animations system-wide, scrolling jumps rather than
/// glides - honouring <c>SystemParameters.ClientAreaAnimation</c>.</item>
/// <item>Only the wheel is intercepted. Keyboard scrolling, scrollbar dragging and
/// screen-reader-driven scrolling are left entirely alone.</item>
/// </list>
///
/// Usage: <c>controls:SmoothScroll.Enabled="True"</c> on a ScrollViewer.
/// </summary>
public static class SmoothScroll
{
    /// <summary>
    /// Device-independent units per text line, used with the system's lines-per-detent
    /// setting. At the default three lines this gives 54 units per detent, which is close to
    /// what every other Windows application does.
    /// </summary>
    private const double UnitsPerLine = 18.0;

    /// <summary>
    /// Fallback when Windows reports "scroll one screen at a time" (-1), expressed as a
    /// fraction of the viewport so it scales with the window.
    /// </summary>
    private const double PageFraction = 0.9;

    /// <summary>
    /// Time constant of the glide, in seconds. Roughly 90 ms of travel: fast enough that the
    /// content feels attached to the finger, slow enough to read as motion rather than a cut.
    /// </summary>
    private const double GlideTau = 0.09;

    /// <summary>Stop animating once this close to the target, in device-independent units.</summary>
    private const double SettleEpsilon = 0.4;

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(SmoothScroll),
            new PropertyMetadata(false, OnEnabledChanged));

    public static void SetEnabled(DependencyObject element, bool value)
        => element.SetValue(EnabledProperty, value);

    public static bool GetEnabled(DependencyObject element)
        => (bool)element.GetValue(EnabledProperty);

    /// <summary>
    /// Per-ScrollViewer glide state.
    ///
    /// Held in a table keyed by the viewer rather than in attached properties so the
    /// rendering hook can be attached and detached cleanly, and so nothing survives the
    /// viewer being collected.
    /// </summary>
    private sealed class Glide
    {
        public double Target;
        public bool Running;
        public long LastTicks;
        public EventHandler? Tick;
    }

    private static readonly Dictionary<ScrollViewer, Glide> Glides = [];

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;

        if ((bool)e.NewValue)
        {
            viewer.PreviewMouseWheel += OnPreviewMouseWheel;
            viewer.Unloaded += OnUnloaded;
        }
        else
        {
            viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            viewer.Unloaded -= OnUnloaded;
            StopGlide(viewer);
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // A page being switched away from must not leave a rendering hook behind; that hook
        // keeps the whole WPF render loop spinning at frame rate.
        if (sender is ScrollViewer viewer) StopGlide(viewer);
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer) return;

        // Nothing to scroll: leave the event alone so it can bubble to an outer scroller.
        if (viewer.ScrollableHeight <= 0) return;

        e.Handled = true;

        var detents = e.Delta / 120.0;
        var step = DetentDistance(viewer);

        if (!Glides.TryGetValue(viewer, out var glide))
        {
            glide = new Glide { Target = viewer.VerticalOffset };
            Glides[viewer] = glide;
        }

        // Accumulate onto the pending target, not onto the current position. Spinning the
        // wheel three times quickly should travel three steps, even though the first glide
        // has not finished.
        if (!glide.Running) glide.Target = viewer.VerticalOffset;

        glide.Target = Math.Clamp(glide.Target - detents * step, 0, viewer.ScrollableHeight);

        // Respect the system "show animations" setting: with animation off, go straight there.
        if (!SystemParameters.ClientAreaAnimation)
        {
            viewer.ScrollToVerticalOffset(glide.Target);
            return;
        }

        StartGlide(viewer, glide);
    }

    /// <summary>
    /// How far one full wheel detent should move the content, following the user's Windows
    /// mouse settings rather than a hard-coded value.
    /// </summary>
    private static double DetentDistance(ScrollViewer viewer)
    {
        var lines = SystemParameters.WheelScrollLines;

        // -1 means the user asked for a screen at a time.
        if (lines < 0) return Math.Max(viewer.ViewportHeight * PageFraction, UnitsPerLine);

        return Math.Max(lines, 1) * UnitsPerLine;
    }

    private static void StartGlide(ScrollViewer viewer, Glide glide)
    {
        if (glide.Running) return;

        glide.Running = true;
        glide.LastTicks = Stopwatch.GetTimestamp();

        glide.Tick = (_, _) => Step(viewer, glide);
        CompositionTarget.Rendering += glide.Tick;
    }

    private static void StopGlide(ScrollViewer viewer)
    {
        if (!Glides.TryGetValue(viewer, out var glide)) return;

        if (glide.Tick is not null) CompositionTarget.Rendering -= glide.Tick;
        glide.Tick = null;
        glide.Running = false;

        Glides.Remove(viewer);
    }

    /// <summary>
    /// One frame of the glide.
    ///
    /// Exponential approach with a fixed time constant, evaluated against real elapsed time
    /// so the feel is identical whatever the display refresh rate. The hook is removed as
    /// soon as the content settles, so this costs nothing except while actually scrolling -
    /// a permanently attached rendering hook would keep WPF re-rendering the whole window at
    /// frame rate forever.
    /// </summary>
    private static void Step(ScrollViewer viewer, Glide glide)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = (now - glide.LastTicks) / (double)Stopwatch.Frequency;
        glide.LastTicks = now;

        // Survive a stall - a breakpoint, a hitch - without teleporting.
        dt = Math.Clamp(dt, 0.001, 0.1);

        var current = viewer.VerticalOffset;
        var remaining = glide.Target - current;

        if (Math.Abs(remaining) <= SettleEpsilon)
        {
            viewer.ScrollToVerticalOffset(glide.Target);
            StopGlide(viewer);
            return;
        }

        var k = 1.0 - Math.Exp(-dt / GlideTau);
        var next = current + remaining * k;

        viewer.ScrollToVerticalOffset(next);

        // If the panel refused to move - already at an end, or the content shrank - give up
        // rather than spinning the render loop forever.
        if (Math.Abs(viewer.VerticalOffset - current) < 0.01 && Math.Abs(remaining) > SettleEpsilon)
        {
            glide.Target = Math.Clamp(glide.Target, 0, viewer.ScrollableHeight);
            if (Math.Abs(glide.Target - viewer.VerticalOffset) <= SettleEpsilon) StopGlide(viewer);
        }
    }
}
