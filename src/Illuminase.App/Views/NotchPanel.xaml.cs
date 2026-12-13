using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Illuminase.App.Interop;
using Illuminase.App.Motion;
using Illuminase.App.ViewModels;

namespace Illuminase.App.Views;

/// <summary>
/// The hover-reveal notch: a capsule flush with the top edge of the primary display, showing the
/// current track, that morphs open on hover and back when the cursor leaves.
///
/// Everything here runs on WPF's own animation clock. The previous implementation drew the
/// silhouette with a D3D11 signed-distance-field shader on <c>OverlayController</c>'s render
/// thread, paced by a free-running 15ms or 33ms wait, marshalled each frame through
/// <c>Dispatcher.BeginInvoke</c> into a <c>D3DImage</c> that WPF then presented on its own ~60Hz
/// tick, and faded the WPF content in after a fixed 260ms delay tuned by hand against the GPU
/// spring's constants. Three unsynchronised clocks beating against each other is what made it
/// jitter; the fixed delay is what made it feel slow; and the content never moving with the shape
/// is what made it look unlike the reference designs. One clock fixes all three at once.
///
/// See <see cref="SetExpanded"/> for the reversibility property that keeps a fast in-and-out
/// cursor sweep continuous, which is the other half of "not jittery".
/// </summary>
public partial class NotchPanel : Window
{
    /// <summary>
    /// The two states, in device-independent units, taken from
    /// <c>Top Notch Edits/macbook_notch_emergence_animation.html</c>: a 205x33 island with a
    /// <c>0 0 17 17</c> radius opening to 430x142 with <c>0 0 30 30</c>.
    ///
    /// The window itself is fixed at <see cref="WindowWidth"/> x <see cref="WindowHeight"/> and is
    /// never resized - resizing a window per frame moves the frame out of step with its own
    /// content, which is its own source of jitter. The extra room is margin for the shadow, and
    /// costs nothing because its alpha-0 pixels are not hit-tested (see the note in the XAML).
    /// </summary>
    private static class Metrics
    {
        public const double WindowWidth = 498;
        public const double WindowHeight = 176;

        public const double CollapsedWidth = 205;
        public const double CollapsedHeight = 33;
        public const double CollapsedRadius = 17;

        public const double ExpandedWidth = 430;
        public const double ExpandedHeight = 142;
        public const double ExpandedRadius = 30;

        /// <summary>Window-space X of the island's left edge in each state.</summary>
        public const double CollapsedLeft = (WindowWidth - CollapsedWidth) / 2;   // 146.5
        public const double ExpandedLeft = (WindowWidth - ExpandedWidth) / 2;     // 34

        /// <summary>
        /// The rounded top corners are pushed above the window's top edge - which is the
        /// display's top edge - so they are never drawn and the capsule reads as square where it
        /// meets the screen. This is why the rect is taller than the island by exactly its radius.
        /// </summary>
        public static Rect Shape(bool expanded)
        {
            var (left, width, height, radius) = expanded
                ? (ExpandedLeft, ExpandedWidth, ExpandedHeight, ExpandedRadius)
                : (CollapsedLeft, CollapsedWidth, CollapsedHeight, CollapsedRadius);

            return new Rect(left, -radius, width, height + radius);
        }

        public static double Radius(bool expanded) => expanded ? ExpandedRadius : CollapsedRadius;
    }

    /// <summary>
    /// The reference's 430ms <c>cubic-bezier(.16, 1.16, .28, 1)</c> - a spring with a small,
    /// deliberate overshoot. Resolved once from Theme/Motion.xaml rather than per animation.
    /// </summary>
    private Duration _springDuration;
    private IEasingFunction _spring = null!;
    private IEasingFunction _smooth = null!;

    private RectangleGeometry _shape = null!;
    private readonly List<(RectangleGeometry Geometry, double Inflate)> _shadows = [];

    private bool _expanded;
    private bool _waveRunning;

    public NotchPanel(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        _shape = (RectangleGeometry)FindResource("NotchShape");
        _springDuration = (Duration)FindResource("Duration.Spring.Notch");
        _spring = (IEasingFunction)FindResource("Spring.Notch");
        _smooth = (IEasingFunction)FindResource("Ease.Out");

        BuildShadow();

        SourceInitialized += (_, _) => WindowEffects.ApplyNoActivate(this);

        // The bars are decoration; they must not animate forever behind a paused track or a
        // hidden window. Both conditions are re-checked whenever either could have changed.
        IsVisibleChanged += (_, _) => UpdateWave();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        ApplyImmediate(expanded: false);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.IsNowPlayingPlaying)) UpdateWave();
    }

    /// <summary>
    /// Three inflated copies of the silhouette at descending alpha, standing in for the
    /// reference's <c>box-shadow: 0 16px 38px rgba(0,0,0,.45)</c>.
    ///
    /// Not a <see cref="System.Windows.Media.Effects.DropShadowEffect"/>: this window is
    /// <c>AllowsTransparency</c> and therefore renders in software, where a per-frame Gaussian
    /// blur over ~87k pixels is the one thing in this design that would genuinely cost too much.
    /// Inflating a rounded rectangle is exact - inflate the bounds and the radius by the same
    /// amount - so these track the animated shape precisely for the price of three path fills.
    /// </summary>
    private void BuildShadow()
    {
        foreach (var (inflate, alpha) in new[] { (24.0, 0x0Eu), (13.0, 0x16u), (5.0, 0x24u) })
        {
            var geometry = new RectangleGeometry();
            var path = new Path
            {
                Data = geometry,
                Fill = new SolidColorBrush(Color.FromArgb((byte)alpha, 0, 0, 0)),
                // Mimics the reference's 16px downward offset without a second blurred copy.
                RenderTransform = new TranslateTransform(0, 6),
            };

            _shadows.Add((geometry, inflate));
            ShadowLayer.Children.Add(path);
        }
    }

    /// <summary>
    /// The single entry point for the whole animation - geometry, shadow and every piece of
    /// content, on one clock.
    ///
    /// No animation here sets <c>From</c>, and every one is handed off with
    /// <see cref="HandoffBehavior.SnapshotAndReplace"/>. That combination makes each animation
    /// start from wherever the previous one had actually reached, which is exactly what CSS
    /// transitions do and exactly what both reference designs rely on - their own comments call
    /// it out ("Because the CSS transition runs from the current computed state, rapidly
    /// reversing direction remains visually continuous"). It is why sweeping the cursor in and
    /// out quickly stays smooth instead of snapping back to a start value on every reversal.
    /// </summary>
    public void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;

        if (MotionPreferences.ReducedMotion)
        {
            ApplyImmediate(expanded);
            return;
        }

        // -- The silhouette, and the content clip that shares it ------------------------------
        Animate(_shape, RectangleGeometry.RectProperty, Metrics.Shape(expanded));
        Animate(_shape, RectangleGeometry.RadiusXProperty, Metrics.Radius(expanded));
        Animate(_shape, RectangleGeometry.RadiusYProperty, Metrics.Radius(expanded));

        foreach (var (geometry, inflate) in _shadows)
        {
            var rect = Metrics.Shape(expanded);
            rect.Inflate(inflate, inflate);
            Animate(geometry, RectangleGeometry.RectProperty, rect);
            Animate(geometry, RectangleGeometry.RadiusXProperty, Metrics.Radius(expanded) + inflate);
            Animate(geometry, RectangleGeometry.RadiusYProperty, Metrics.Radius(expanded) + inflate);
        }

        Fade(ShadowLayer, expanded ? 1 : 0, 0);

        // -- Content, staggered exactly as the reference stylesheet staggers it ---------------
        // Artwork: 72x72 in place when open, scaled down and tucked left when closed.
        Animate(ArtScale, ScaleTransform.ScaleXProperty, expanded ? 1 : CollapsedArtScale);
        Animate(ArtScale, ScaleTransform.ScaleYProperty, expanded ? 1 : CollapsedArtScale);
        Animate(ArtTranslate, TranslateTransform.XProperty, expanded ? 0 : CollapsedArtOffsetX);
        Animate(ArtTranslate, TranslateTransform.YProperty, expanded ? 0 : CollapsedArtOffsetY);
        // Visible in both states, unlike the reference, whose collapsed island is a bare notch
        // with nothing in it. Here the collapsed capsule is a resting state the user sees all the
        // time, so it carries the artwork on the left and the waveform on the right; both travel
        // rather than fading, which is what makes the two states read as one object.

        Animate(SongTranslate, TranslateTransform.XProperty, expanded ? 0 : -12);
        Animate(SongTranslate, TranslateTransform.YProperty, expanded ? 0 : -3);
        Fade(Song, expanded ? 1 : 0, 60);

        // The one thing on screen in both states, so it travels rather than fading.
        Animate(WaveTranslate, TranslateTransform.XProperty, expanded ? 0 : CollapsedWaveOffsetX);
        Animate(WaveTranslate, TranslateTransform.YProperty, expanded ? 0 : CollapsedWaveOffsetY);

        Animate(ControlsTranslate, TranslateTransform.YProperty, expanded ? 0 : 9, delayMs: expanded ? 65 : 0);
        Fade(Controls, expanded ? 1 : 0, 110);
    }

    // Collapsed content offsets, in window space, derived from the reference's collapsed island:
    // artwork 15x15 at (13, 9) and the waveform at right 14 / top 9 inside a 205-wide capsule.
    private const double CollapsedArtScale = 15.0 / 72.0;
    private const double CollapsedArtOffsetX = Metrics.CollapsedLeft + 13 - 54;   // +105.5
    private const double CollapsedArtOffsetY = 9 - 22;                            // -13
    private const double CollapsedWaveOffsetX = Metrics.CollapsedLeft + (Metrics.CollapsedWidth - 14 - 18) - 426;
    private const double CollapsedWaveOffsetY = 9 - 30;                           // -21

    private void Animate(IAnimatable target, DependencyProperty property, double to, int delayMs = 0)
        => target.BeginAnimation(property, new DoubleAnimation
        {
            To = to,
            Duration = _springDuration,
            EasingFunction = _spring,
            // TimeSpan.Zero, never null. Timeline.BeginTime is a TimeSpan? whose null means "this
            // timeline never begins" rather than "begin immediately" - an animation built with a
            // null BeginTime is silently inert, with no exception and no visible clue.
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            FillBehavior = FillBehavior.HoldEnd,
        }, HandoffBehavior.SnapshotAndReplace);

    private void Animate(IAnimatable target, DependencyProperty property, Rect to)
        => target.BeginAnimation(property, new RectAnimation
        {
            To = to,
            Duration = _springDuration,
            EasingFunction = _spring,
            FillBehavior = FillBehavior.HoldEnd,
        }, HandoffBehavior.SnapshotAndReplace);

    /// <summary>
    /// The reference fades content in on a delay but out with none - closing, everything should
    /// leave together with the geometry rather than lingering in a shrinking capsule.
    /// </summary>
    private void Fade(UIElement element, double to, int delayMs)
        => element.BeginAnimation(OpacityProperty, new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(to > 0 ? 180 : 130),
            EasingFunction = _smooth,
            // Content leads on the way in and leaves immediately on the way out; see above for
            // why this is TimeSpan.Zero rather than null.
            BeginTime = to > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero,
            FillBehavior = FillBehavior.HoldEnd,
        }, HandoffBehavior.SnapshotAndReplace);

    /// <summary>
    /// Jumps straight to a state with no animation: the reduced-motion path, and the initial
    /// state at construction. Clearing each animation first is what makes the value stick -
    /// a held animation otherwise keeps overriding the local value.
    /// </summary>
    private void ApplyImmediate(bool expanded)
    {
        _expanded = expanded;

        Set(_shape, RectangleGeometry.RectProperty, Metrics.Shape(expanded));
        Set(_shape, RectangleGeometry.RadiusXProperty, Metrics.Radius(expanded));
        Set(_shape, RectangleGeometry.RadiusYProperty, Metrics.Radius(expanded));

        foreach (var (geometry, inflate) in _shadows)
        {
            var rect = Metrics.Shape(expanded);
            rect.Inflate(inflate, inflate);
            Set(geometry, RectangleGeometry.RectProperty, rect);
            Set(geometry, RectangleGeometry.RadiusXProperty, Metrics.Radius(expanded) + inflate);
            Set(geometry, RectangleGeometry.RadiusYProperty, Metrics.Radius(expanded) + inflate);
        }

        SetOpacity(ShadowLayer, expanded ? 1 : 0);

        Set(ArtScale, ScaleTransform.ScaleXProperty, expanded ? 1 : CollapsedArtScale);
        Set(ArtScale, ScaleTransform.ScaleYProperty, expanded ? 1 : CollapsedArtScale);
        Set(ArtTranslate, TranslateTransform.XProperty, expanded ? 0 : CollapsedArtOffsetX);
        Set(ArtTranslate, TranslateTransform.YProperty, expanded ? 0 : CollapsedArtOffsetY);

        Set(SongTranslate, TranslateTransform.XProperty, expanded ? 0 : -12);
        Set(SongTranslate, TranslateTransform.YProperty, expanded ? 0 : -3);
        SetOpacity(Song, expanded ? 1 : 0);

        Set(WaveTranslate, TranslateTransform.XProperty, expanded ? 0 : CollapsedWaveOffsetX);
        Set(WaveTranslate, TranslateTransform.YProperty, expanded ? 0 : CollapsedWaveOffsetY);

        Set(ControlsTranslate, TranslateTransform.YProperty, expanded ? 0 : 9);
        SetOpacity(Controls, expanded ? 1 : 0);
    }

    // Typed overloads on purpose. A single object-taking version silently boxes an int - every
    // one of the call sites above is a ternary over int literals - and WPF then rejects it,
    // because a boxed int is not a valid value for a double dependency property.
    private static void Set(IAnimatable target, DependencyProperty property, double value)
    {
        target.BeginAnimation(property, null);
        ((DependencyObject)target).SetValue(property, value);
    }

    private static void Set(IAnimatable target, DependencyProperty property, Rect value)
    {
        target.BeginAnimation(property, null);
        ((DependencyObject)target).SetValue(property, value);
    }

    private static void SetOpacity(UIElement element, double value)
    {
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = value;
    }

    /// <summary>
    /// The waveform bars, which are the collapsed capsule's only content and therefore on screen
    /// for as long as a track is playing. They run only while that track is actually playing and
    /// this window is actually visible: a <c>RepeatBehavior.Forever</c> animation idling behind a
    /// paused track is exactly the permanent decorative frame cost docs/DESIGN_OVERHAUL.md
    /// rejected for the settings surfaces, and it would be worse here, on an always-on-top window.
    /// </summary>
    private void UpdateWave()
    {
        var vm = (SettingsViewModel)DataContext;
        var shouldRun = IsVisible && vm.IsNowPlayingPlaying;
        if (shouldRun == _waveRunning) return;
        _waveRunning = shouldRun;

        ScaleTransform[] bars = [Bar0Scale, Bar1Scale, Bar2Scale, Bar3Scale];
        double[] offsetsMs = [0, 250, 450, 150];

        for (var i = 0; i < bars.Length; i++)
        {
            if (!shouldRun)
            {
                bars[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                bars[i].ScaleY = 1;
                continue;
            }

            bars[i].BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation
            {
                From = 0.5,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(900),
                BeginTime = TimeSpan.FromMilliseconds(offsetsMs[i]),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }
    }

    /// <summary>
    /// Places the capsule at the top-centre of <paramref name="displayLeftDip"/>'s display. Called
    /// from AppHost after every display refresh and on DPI change, not just once at construction,
    /// since resolution and monitor arrangement can both change while the app is running.
    /// </summary>
    public void Reposition(double displayLeftDip, double displayTopDip, double displayWidthDip)
    {
        Width = Metrics.WindowWidth;
        Height = Metrics.WindowHeight;
        Left = displayLeftDip + (displayWidthDip - Metrics.WindowWidth) / 2.0;
        Top = displayTopDip;
    }

    /// <summary>
    /// The capsule's own rectangle on screen, in device-independent units relative to the window,
    /// for whichever state it is currently in. AppHost converts this to physical pixels and tests
    /// the cursor against it, so that the region that counts as "on the notch" is the region that
    /// is actually drawn - the previous build compared against a 420x32 strip unioned with the
    /// whole 340x96 window, an L-shape matching neither the visible shape nor the exit path.
    /// </summary>
    public Rect CapsuleBounds(bool expanded)
    {
        var shape = Metrics.Shape(expanded);
        // Undo the negative Y that hides the top corners: the on-screen island starts at y = 0.
        return new Rect(shape.X, 0, shape.Width, shape.Height + shape.Y);
    }
}
