using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// A rotary dial, drawn as a physical object.
///
/// The reference product describes a glow *dial*, and this is the one control where
/// skeuomorphism earns its place: a knob communicates "continuous, bounded, tactile" at a
/// glance in a way a slider does not, and it gives the settings window a signature element.
/// It is used for Glow only — the other continuous settings stay sliders, because a knob is
/// harder to set precisely with a mouse and four of them would be a gimmick.
///
/// Construction, back to front: a recessed well, a machined bezel ring lit from the top
/// left, a brushed face, a progress arc in the accent gradient, and an indicator line. All
/// of it is gradients and geometry — no bitmaps, so it stays sharp at any DPI.
///
/// Input follows the conventions people expect from audio software: vertical drag is the
/// primary gesture (not rotation, which is fiddly), the wheel nudges, and arrow keys step
/// so the control remains keyboard-accessible.
/// </summary>
public sealed class RotaryKnob : FrameworkElement
{
    /// <summary>Total sweep. 270 degrees, leaving a gap at the bottom so the ends read clearly.</summary>
    private const double SweepDegrees = 270;
    private const double StartAngle = 135;   // measured clockwise from 3 o'clock, in screen space

    /// <summary>Pixels of vertical drag for a full range traverse.</summary>
    private const double DragRange = 220;

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(0.5,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault |
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnValueChanged));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty =
        DependencyProperty.Register(nameof(Accent), typeof(Color), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(Color.FromRgb(0x8B, 0x5C, 0xF6),
                FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentSecondaryProperty =
        DependencyProperty.Register(nameof(AccentSecondary), typeof(Color), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(Color.FromRgb(0x22, 0xD3, 0xEE),
                FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public Color Accent
    {
        get => (Color)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public Color AccentSecondary
    {
        get => (Color)GetValue(AccentSecondaryProperty);
        set => SetValue(AccentSecondaryProperty, value);
    }

    private bool _dragging;
    private Point _dragOrigin;
    private double _dragStartValue;
    private bool _hover;

    public RotaryKnob()
    {
        Focusable = true;
        Width = 128;
        Height = 128;
        Cursor = Cursors.Hand;

        MouseEnter += (_, _) => { _hover = true; InvalidateVisual(); };
        MouseLeave += (_, _) => { _hover = false; InvalidateVisual(); };
    }

    private double Normalised => Maximum > Minimum
        ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1)
        : 0;

    // ==================== Rendering ====================

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 12) return;

        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        var outer = size / 2 - 2;

        var bezelOuter = outer;
        var bezelInner = outer * 0.80;
        var faceRadius = outer * 0.72;

        DrawWell(dc, centre, bezelOuter);
        DrawArc(dc, centre, (bezelOuter + bezelInner) / 2, bezelOuter - bezelInner);
        DrawBezel(dc, centre, bezelInner);
        DrawFace(dc, centre, faceRadius);
        DrawIndicator(dc, centre, faceRadius);
    }

    /// <summary>The dark recess the knob sits in, so it reads as set into the panel.</summary>
    private static void DrawWell(DrawingContext dc, Point centre, double radius)
    {
        var well = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.35),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        well.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.72));
        well.GradientStops.Add(new GradientStop(Color.FromArgb(120, 0, 0, 0), 0.94));
        well.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
        well.Freeze();

        dc.DrawEllipse(well, null, centre, radius + 3, radius + 3);
    }

    /// <summary>The value arc, sweeping from the minimum position in the accent gradient.</summary>
    private void DrawArc(DrawingContext dc, Point centre, double radius, double thickness)
    {
        // Unlit track first.
        DrawArcSegment(dc, centre, radius, thickness,
            StartAngle, SweepDegrees, new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)));

        var swept = SweepDegrees * Normalised;
        if (swept < 0.5) return;

        var gradient = new LinearGradientBrush(Accent, AccentSecondary, 45);
        gradient.Freeze();

        DrawArcSegment(dc, centre, radius, thickness, StartAngle, swept, gradient);
    }

    private static void DrawArcSegment(
        DrawingContext dc, Point centre, double radius, double thickness,
        double startDegrees, double sweepDegrees, Brush brush)
    {
        if (sweepDegrees <= 0) return;

        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();

        var start = PointOnCircle(centre, radius, startDegrees);
        var end = PointOnCircle(centre, radius, startDegrees + sweepDegrees);

        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = sweepDegrees > 180,
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();

        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>Machined metal ring, lit from the top left.</summary>
    private void DrawBezel(DrawingContext dc, Point centre, double radius)
    {
        var bezel = new LinearGradientBrush
        {
            StartPoint = new Point(0.15, 0),
            EndPoint = new Point(0.85, 1),
        };
        bezel.GradientStops.Add(new GradientStop(Color.FromRgb(0x4A, 0x4A, 0x58), 0.0));
        bezel.GradientStops.Add(new GradientStop(Color.FromRgb(0x2C, 0x2C, 0x36), 0.45));
        bezel.GradientStops.Add(new GradientStop(Color.FromRgb(0x1A, 0x1A, 0x22), 0.75));
        bezel.GradientStops.Add(new GradientStop(Color.FromRgb(0x38, 0x38, 0x44), 1.0));
        bezel.Freeze();

        dc.DrawEllipse(bezel, null, centre, radius, radius);

        // Bright hairline along the top edge: the single cue that reads as "raised".
        var rim = new LinearGradientBrush
        {
            StartPoint = new Point(0.3, 0),
            EndPoint = new Point(0.7, 1),
        };
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(150, 255, 255, 255), 0.0));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(20, 255, 255, 255), 0.5));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
        rim.Freeze();

        var rimPen = new Pen(rim, 1.2);
        rimPen.Freeze();
        dc.DrawEllipse(null, rimPen, centre, radius - 0.6, radius - 0.6);
    }

    /// <summary>The dial face, darker than the bezel so the bezel reads as standing proud.</summary>
    private void DrawFace(DrawingContext dc, Point centre, double radius)
    {
        var face = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.35, 0.28),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.62,
            RadiusY = 0.62,
        };
        face.GradientStops.Add(new GradientStop(Color.FromRgb(0x2A, 0x2A, 0x34), 0.0));
        face.GradientStops.Add(new GradientStop(Color.FromRgb(0x1C, 0x1C, 0x24), 0.55));
        face.GradientStops.Add(new GradientStop(Color.FromRgb(0x12, 0x12, 0x18), 1.0));
        face.Freeze();

        dc.DrawEllipse(face, null, centre, radius, radius);

        // Specular sheen across the upper left, brighter on hover so the knob feels live.
        var sheen = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.32, 0.24),
            Center = new Point(0.32, 0.24),
            RadiusX = 0.6,
            RadiusY = 0.5,
        };
        var peak = (byte)(_hover ? 46 : 30);
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(peak, 255, 255, 255), 0.0));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
        sheen.Freeze();

        dc.DrawEllipse(sheen, null, centre, radius, radius);
    }

    /// <summary>The pointer, plus a matching glow so the dial looks lit rather than painted.</summary>
    private void DrawIndicator(DrawingContext dc, Point centre, double radius)
    {
        var angle = StartAngle + SweepDegrees * Normalised;

        var from = PointOnCircle(centre, radius * 0.34, angle);
        var to = PointOnCircle(centre, radius * 0.86, angle);

        var glow = new SolidColorBrush(Color.FromArgb(70, Accent.R, Accent.G, Accent.B));
        glow.Freeze();
        var glowPen = new Pen(glow, 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        glowPen.Freeze();
        dc.DrawLine(glowPen, from, to);

        var pen = new Pen(Brushes.White, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        dc.DrawLine(pen, from, to);

        // Centre pip.
        var pip = new SolidColorBrush(Color.FromArgb(200, Accent.R, Accent.G, Accent.B));
        pip.Freeze();
        dc.DrawEllipse(pip, null, centre, radius * 0.10, radius * 0.10);
    }

    private static Point PointOnCircle(Point centre, double radius, double degrees)
    {
        var rad = degrees * Math.PI / 180.0;
        return new Point(centre.X + Math.Cos(rad) * radius, centre.Y + Math.Sin(rad) * radius);
    }

    // ==================== Interaction ====================

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        _dragging = true;
        _dragOrigin = e.GetPosition(this);
        _dragStartValue = Value;

        CaptureMouse();
        Focus();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;

        var delta = _dragOrigin.Y - e.GetPosition(this).Y;

        // Fine adjustment while Shift is held, as in most audio software.
        var range = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? DragRange * 4 : DragRange;

        var fraction = delta / range;
        Value = Math.Clamp(_dragStartValue + fraction * (Maximum - Minimum), Minimum, Maximum);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragging = false;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);

        var step = (Maximum - Minimum) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.01 : 0.04);
        Value = Math.Clamp(Value + Math.Sign(e.Delta) * step, Minimum, Maximum);

        // Swallow it so the page does not scroll out from under the knob mid-adjustment.
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        var step = (Maximum - Minimum) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.01 : 0.05);

        var delta = e.Key switch
        {
            Key.Up or Key.Right => step,
            Key.Down or Key.Left => -step,
            Key.Home => Minimum - Value,
            Key.End => Maximum - Value,
            _ => 0.0,
        };

        if (delta == 0) return;

        Value = Math.Clamp(Value + delta, Minimum, Maximum);
        e.Handled = true;
    }

    /// <summary>
    /// Percentage text for the readout beneath the dial. A dependency property rather than
    /// a plain getter so a TemplateBinding actually updates as the knob turns.
    /// </summary>
    public static readonly DependencyProperty ValueTextProperty =
        DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(RotaryKnob),
            new PropertyMetadata("0%"));

    public string ValueText
    {
        get => (string)GetValue(ValueTextProperty);
        private set => SetValue(ValueTextProperty, value);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var knob = (RotaryKnob)d;
        knob.ValueText = (knob.Normalised * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
    }
}
