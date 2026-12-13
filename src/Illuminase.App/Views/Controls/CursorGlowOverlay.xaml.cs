using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Illuminase.App.Motion;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// Code-behind for CursorGlowOverlay.xaml - see that file's doc comment for the design intent.
///
/// Self-wires to its own <see cref="FrameworkElement.Parent"/> on <c>Loaded</c>: whatever
/// panel or border this is dropped into as the last child becomes the mouse-move source, so
/// there is nothing to configure beyond optionally setting <see cref="Tint"/>.
/// </summary>
public partial class CursorGlowOverlay : Border
{
    public static readonly DependencyProperty TintProperty = DependencyProperty.Register(
        nameof(Tint), typeof(Color), typeof(CursorGlowOverlay),
        new PropertyMetadata(Colors.White, OnTintChanged));

    public Color Tint
    {
        get => (Color)GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    private UIElement? _host;

    public CursorGlowOverlay()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _host = Parent as UIElement;
        if (_host is null) return;

        _host.MouseMove += OnHostMouseMove;
        _host.MouseLeave += OnHostMouseLeave;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_host is null) return;

        _host.MouseMove -= OnHostMouseMove;
        _host.MouseLeave -= OnHostMouseLeave;
        _host = null;
    }

    private void OnHostMouseMove(object sender, MouseEventArgs e)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        var pos = e.GetPosition(this);
        var target = new Point(pos.X / ActualWidth, pos.Y / ActualHeight);

        if (MotionPreferences.ReducedMotion)
        {
            Glow.BeginAnimation(RadialGradientBrush.GradientOriginProperty, null);
            Glow.BeginAnimation(RadialGradientBrush.CenterProperty, null);
            Glow.GradientOrigin = target;
            Glow.Center = target;
            Opacity = 1;
            return;
        }

        var springDuration = (Duration)FindResource("Duration.Spring.Gentle");
        var springEasing = (IEasingFunction)FindResource("Spring.Gentle");

        Glow.BeginAnimation(RadialGradientBrush.GradientOriginProperty,
            new PointAnimation(target, springDuration) { EasingFunction = springEasing });
        Glow.BeginAnimation(RadialGradientBrush.CenterProperty,
            new PointAnimation(target, springDuration) { EasingFunction = springEasing });

        BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, (Duration)FindResource("Motion.Fast")));
    }

    private void OnHostMouseLeave(object sender, MouseEventArgs e)
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, (Duration)FindResource("Motion.Fast")));
    }

    private static void OnTintChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var overlay = (CursorGlowOverlay)d;
        var c = (Color)e.NewValue;

        // A fixed low alpha regardless of the supplied tint's own alpha - this is meant to
        // read as a whisper of coloured light, never a solid coloured disc.
        overlay.InnerStop.Color = Color.FromArgb(0x22, c.R, c.G, c.B);
    }
}
