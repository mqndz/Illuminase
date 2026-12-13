using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Illuminase.Core.Colors;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// A hue/saturation colour wheel with a brightness track below it.
///
/// Hand-drawn rather than composed from WPF primitives: a radial gradient cannot express
/// hue-around-the-circumference, and stacking a conic approximation out of dozens of
/// gradient wedges banded visibly. Rasterising the wheel once into a bitmap is both cleaner
/// and cheaper - it happens on resize, not on every frame.
///
/// The wheel works in HSV rather than Oklab. That is deliberate and is the one place in the
/// application that does not use a perceptual space: the user is directly manipulating hue
/// and saturation here, and in a perceptual space the wheel would be an irregular blob whose
/// edges are unreachable. Everything downstream of the picked colour is still Oklab.
/// </summary>
public sealed class ColorWheel : FrameworkElement
{
    private const double TrackHeight = 14;
    private const double TrackGap = 14;

    /// <summary>
    /// Hard cap on the disc size, in device-independent units.
    ///
    /// The control sizes itself rather than stretching to whatever space it is given. Left
    /// to fill a column it grows to several hundred units and swamps the page - and a colour
    /// wheel gains nothing from being large, because the precision the user needs comes from
    /// the hex field next to it, not from a bigger target.
    /// </summary>
    private const double MaxDiameter = 168;

    public static readonly DependencyProperty SelectedColorProperty =
        DependencyProperty.Register(
            nameof(SelectedColor), typeof(Color), typeof(ColorWheel),
            new FrameworkPropertyMetadata(Colors.MediumPurple,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault |
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnSelectedColorChanged));

    public Color SelectedColor
    {
        get => (Color)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    private WriteableBitmap? _wheelBitmap;
    private int _wheelPixelSize;
    private float _hue;
    private float _saturation = 1f;
    private float _value = 1f;
    private bool _updatingFromProperty;
    private DragTarget _dragging = DragTarget.None;

    /// <summary>
    /// Raised only for changes the user made here, never for a value pushed in from
    /// outside. The page uses that distinction to avoid a binding loop with the hex box.
    /// </summary>
    public event Action<Color>? SelectedColorChangedHandler;

    private enum DragTarget { None, Wheel, Value }

    public ColorWheel()
    {
        Focusable = true;
        HorizontalAlignment = HorizontalAlignment.Left;
    }

    private static void OnSelectedColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var wheel = (ColorWheel)d;
        if (wheel._updatingFromProperty) return;

        var c = (Color)e.NewValue;
        var (h, s, v) = new RgbColor(c.R / 255f, c.G / 255f, c.B / 255f).ToHsv();

        wheel._hue = h;
        wheel._saturation = s;

        // A fully black or white colour has no meaningful hue; keep the previous one so the
        // marker does not jump to red when the user drags brightness to zero.
        if (v > 0.001f) wheel._value = v;

        wheel.InvalidateVisual();
    }

    // ==================== Layout ====================

    /// <summary>Diameter actually in use, clamped to whatever space was granted.</summary>
    private double Diameter => Math.Max(0, Math.Min(
        Math.Min(ActualWidth, MaxDiameter),
        ActualHeight - TrackHeight - TrackGap));

    private Rect WheelBounds => new(0, 0, Diameter, Diameter);

    private Rect TrackBounds =>
        new(0, Diameter + TrackGap, Math.Min(ActualWidth, MaxDiameter), TrackHeight);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MaxDiameter : availableSize.Width;
        var d = Math.Min(width, MaxDiameter);
        return new Size(d, d + TrackHeight + TrackGap);
    }

    // ==================== Rendering ====================

    protected override void OnRender(DrawingContext dc)
    {
        var wheel = WheelBounds;
        if (wheel.Width < 4) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var pixelSize = (int)Math.Round(wheel.Width * dpi.DpiScaleX);

        if (_wheelBitmap is null || pixelSize != _wheelPixelSize)
        {
            _wheelPixelSize = pixelSize;
            _wheelBitmap = RenderWheel(pixelSize, dpi.PixelsPerInchX, dpi.PixelsPerInchY);
        }

        dc.DrawImage(_wheelBitmap, wheel);

        // -- Selection marker on the wheel --
        var angle = _hue * Math.PI / 180.0;
        var radius = wheel.Width / 2;
        var markerRadius = _saturation * (radius - 2);
        var mx = wheel.Left + radius + Math.Cos(angle) * markerRadius;
        var my = wheel.Top + radius + Math.Sin(angle) * markerRadius;

        var selected = SelectedColor;

        // White ring with a dark inner stroke so the marker stays visible against every
        // colour on the wheel, light or dark.
        dc.DrawEllipse(new SolidColorBrush(selected), new Pen(Brushes.White, 2.5), new Point(mx, my), 8, 8);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), 1),
                       new Point(mx, my), 9.6, 9.6);

        // -- Brightness track --
        var track = TrackBounds;
        var full = RgbColor.FromHsv(_hue, _saturation, 1f);
        var gradient = new LinearGradientBrush(
            Colors.Black,
            Color.FromRgb(full.R8, full.G8, full.B8),
            new Point(0, 0), new Point(1, 0));

        dc.DrawRoundedRectangle(gradient, null, track, TrackHeight / 2, TrackHeight / 2);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1),
                                track, TrackHeight / 2, TrackHeight / 2);

        var handleX = track.Left + _value * track.Width;
        handleX = Math.Clamp(handleX, track.Left + 7, track.Right - 7);
        dc.DrawEllipse(new SolidColorBrush(selected), new Pen(Brushes.White, 2.5),
                       new Point(handleX, track.Top + TrackHeight / 2), 8, 8);
    }

    /// <summary>
    /// Rasterises the hue/saturation disc. Alpha falls off over the outermost pixel so the
    /// circumference is antialiased rather than stair-stepped.
    /// </summary>
    private static WriteableBitmap RenderWheel(int size, double dpiX, double dpiY)
    {
        var bmp = new WriteableBitmap(size, size, dpiX, dpiY, PixelFormats.Pbgra32, null);
        var pixels = new byte[size * size * 4];

        var radius = size / 2.0;

        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var dx = x + 0.5 - radius;
            var dy = y + 0.5 - radius;
            var dist = Math.Sqrt(dx * dx + dy * dy);

            var i = (y * size + x) * 4;

            if (dist > radius)
            {
                pixels[i + 3] = 0;
                continue;
            }

            var hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            if (hue < 0) hue += 360;

            var sat = Math.Min(1.0, dist / (radius - 1));
            var c = RgbColor.FromHsv((float)hue, (float)sat, 1f);

            // One pixel of feathering at the rim.
            var alpha = Math.Clamp(radius - dist, 0, 1);
            var a = (byte)(alpha * 255);

            // Pbgra32 is premultiplied.
            pixels[i + 0] = (byte)(c.B8 * alpha);
            pixels[i + 1] = (byte)(c.G8 * alpha);
            pixels[i + 2] = (byte)(c.R8 * alpha);
            pixels[i + 3] = a;
        }

        bmp.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        bmp.Freeze();
        return bmp;
    }

    // ==================== Interaction ====================

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        var p = e.GetPosition(this);
        _dragging = TrackBounds.Contains(p) ? DragTarget.Value : DragTarget.Wheel;

        CaptureMouse();
        Focus();
        Apply(p);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging == DragTarget.None) return;

        Apply(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragging = DragTarget.None;
        ReleaseMouseCapture();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Keyboard access: the wheel is otherwise a mouse-only control, which would make the
        // colour settings unreachable without a pointer.
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10f : 2f;

        switch (e.Key)
        {
            case Key.Left: _hue = (_hue - step + 360) % 360; break;
            case Key.Right: _hue = (_hue + step) % 360; break;
            case Key.Up: _saturation = Math.Clamp(_saturation + step / 100f, 0f, 1f); break;
            case Key.Down: _saturation = Math.Clamp(_saturation - step / 100f, 0f, 1f); break;
            case Key.OemPlus or Key.Add: _value = Math.Clamp(_value + step / 100f, 0f, 1f); break;
            case Key.OemMinus or Key.Subtract: _value = Math.Clamp(_value - step / 100f, 0f, 1f); break;
            default: return;
        }

        Commit();
        e.Handled = true;
    }

    private void Apply(Point p)
    {
        if (_dragging == DragTarget.Value)
        {
            var track = TrackBounds;
            _value = (float)Math.Clamp((p.X - track.Left) / Math.Max(track.Width, 1), 0, 1);
        }
        else
        {
            var wheel = WheelBounds;
            var radius = wheel.Width / 2;
            var dx = p.X - (wheel.Left + radius);
            var dy = p.Y - (wheel.Top + radius);

            var hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            if (hue < 0) hue += 360;

            _hue = (float)hue;

            // Clamped rather than ignored past the rim, so dragging outside the circle keeps
            // tracking the hue at full saturation instead of the marker sticking.
            _saturation = (float)Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / Math.Max(radius - 1, 1), 0, 1);
        }

        Commit();
    }

    private void Commit()
    {
        var c = RgbColor.FromHsv(_hue, _saturation, _value);

        _updatingFromProperty = true;
        SelectedColor = Color.FromRgb(c.R8, c.G8, c.B8);
        _updatingFromProperty = false;

        SelectedColorChangedHandler?.Invoke(SelectedColor);

        InvalidateVisual();
    }
}
