using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Illuminase.App.Motion;

/// <summary>
/// Choreographs the "track changed" transition (spec §7-8) for one Now Playing surface: the
/// album art scales down, softens and swaps mid-transition rather than snapping to the new
/// image, and title/artist text gets a settle-in pulse timed with it. Shared by
/// NowPlayingWindow, NowPlayingCard and NotchPanel so a track change reads as one physical
/// event everywhere it's shown, not several independently-timed ones - each window owns its
/// own instance and feeds it from its own <c>SettingsViewModel.PropertyChanged</c> subscription.
///
/// Respects <see cref="MotionPreferences.ReducedMotion"/>: when set, artwork/text swap
/// immediately with no transition at all.
/// </summary>
public sealed class TrackChangeChoreographer
{
    private readonly FrameworkElement _artHost;
    private readonly Action<byte[]?> _applyArtwork;
    private readonly ScaleTransform _artScale = new(1, 1);
    private readonly BlurEffect _artBlur = new() { Radius = 0 };

    private byte[]? _lastArtwork;
    private bool _firstArtwork = true;

    /// <param name="artHost">The element whose visual transform/effect/opacity is animated - typically the Image or its containing Border.</param>
    /// <param name="applyArtwork">Sets the new artwork bytes onto the bound Image, called at the midpoint of the transition.</param>
    public TrackChangeChoreographer(FrameworkElement artHost, Action<byte[]?> applyArtwork)
    {
        _artHost = artHost;
        _applyArtwork = applyArtwork;

        _artHost.RenderTransformOrigin = new Point(0.5, 0.5);
        _artHost.RenderTransform = _artScale;
    }

    public void OnArtworkChanged(byte[]? newArtwork)
    {
        if (BytesEqual(newArtwork, _lastArtwork)) return;
        _lastArtwork = newArtwork;

        if (_firstArtwork || MotionPreferences.ReducedMotion)
        {
            _firstArtwork = false;
            _applyArtwork(newArtwork);
            return;
        }

        var app = Application.Current;
        var outDuration = (Duration)app.FindResource("Motion.Fast");
        var outEasing = (IEasingFunction)app.FindResource("Ease.Out");
        var inDuration = (Duration)app.FindResource("Duration.Spring.Gentle");
        var inEasing = (IEasingFunction)app.FindResource("Spring.Gentle");

        _artHost.Effect = _artBlur;

        var fadeOut = new DoubleAnimation(0.35, outDuration) { EasingFunction = outEasing };
        var scaleOut = new DoubleAnimation(0.96, outDuration) { EasingFunction = outEasing };
        var blurUp = new DoubleAnimation(10, outDuration) { EasingFunction = outEasing };

        fadeOut.Completed += (_, _) =>
        {
            _applyArtwork(newArtwork);

            var fadeIn = new DoubleAnimation(1.0, inDuration) { EasingFunction = inEasing };
            var scaleIn = new DoubleAnimation(1.0, inDuration) { EasingFunction = inEasing };
            var blurDown = new DoubleAnimation(0, inDuration) { EasingFunction = inEasing };
            blurDown.Completed += (_, _) => _artHost.Effect = null;

            _artHost.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            _artScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
            _artScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn);
            _artBlur.BeginAnimation(BlurEffect.RadiusProperty, blurDown);
        };

        _artHost.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        _artScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleOut);
        _artScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleOut);
        _artBlur.BeginAnimation(BlurEffect.RadiusProperty, blurUp);
    }

    /// <summary>
    /// A settle-in pulse for a text element whose bound content just changed - a quick dip in
    /// opacity with a small vertical offset, springing back. Called from the same
    /// PropertyChanged handler that updates the binding, so it is timed with the change even
    /// though (unlike the artwork above) the new text is typically already showing by the
    /// time this runs - WPF's own binding update and this handler both react to the same
    /// PropertyChanged event with no guaranteed ordering between them.
    /// </summary>
    public static void PulseTextChange(FrameworkElement textHost)
    {
        if (MotionPreferences.ReducedMotion) return;

        var app = Application.Current;
        var duration = (Duration)app.FindResource("Duration.Spring.Gentle");
        var easing = (IEasingFunction)app.FindResource("Spring.Gentle");

        if (textHost.RenderTransform is not TranslateTransform translate)
        {
            translate = new TranslateTransform();
            textHost.RenderTransformOrigin = new Point(0.5, 0.5);
            textHost.RenderTransform = translate;
        }

        textHost.BeginAnimation(UIElement.OpacityProperty, null);
        textHost.Opacity = 0.15;
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.Y = 6;

        textHost.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, duration) { EasingFunction = easing });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, duration) { EasingFunction = easing });
    }

    private static bool BytesEqual(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.AsSpan().SequenceEqual(b);
    }
}
