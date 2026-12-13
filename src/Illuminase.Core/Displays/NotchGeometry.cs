namespace Illuminase.Core.Displays;

/// <summary>
/// Where the hover-reveal notch listens for the cursor, in <b>physical</b> pixels.
///
/// This used to be implicit in an actual always-on-top window (<c>NotchHotZoneWindow</c>) whose
/// own hit-testing did the detecting. That window is gone - see docs/DESIGN_CORRECTION.md
/// section 8 - and AppHost polls the cursor against these rectangles instead, so the maths is
/// pure and lives here where <c>Illuminase.Tests</c> can reach it (the test project deliberately does
/// not reference the WPF app project).
///
/// The rectangles are the capsule itself, not a separate activation strip. An earlier build
/// compared the cursor against a 420x32 strip unioned with the notch window's whole 340x96
/// rectangle - an L-shape that matched neither the shape actually drawn nor the path a cursor
/// takes leaving it diagonally. Now that the capsule is always on screen, "on the notch" can just
/// mean "on the notch", plus a small forgiveness margin so the boundary is not pixel-exact.
/// </summary>
public static class NotchGeometry
{
    /// <summary>Collapsed capsule, in device-independent units. Matches NotchPanel's Metrics.</summary>
    public const double CollapsedWidthDip = 205;
    public const double CollapsedHeightDip = 33;

    /// <summary>Expanded panel, in device-independent units. Matches NotchPanel's Metrics.</summary>
    public const double ExpandedWidthDip = 430;
    public const double ExpandedHeightDip = 142;

    /// <summary>
    /// Slack around the capsule, in device-independent units. Small: the capsule is visible now,
    /// so the user aims at something real rather than hunting for an invisible strip, and a
    /// generous margin on an always-on-top window would expand it into a region that steals
    /// hover from whatever is underneath.
    /// </summary>
    public const double ForgivenessDip = 6;

    /// <summary>The hover region for <paramref name="display"/> in the given state.</summary>
    public static PixelRect HotZone(DisplayInfo display, bool expanded)
        => HotZone(
            display,
            expanded ? ExpandedWidthDip : CollapsedWidthDip,
            expanded ? ExpandedHeightDip : CollapsedHeightDip);

    /// <summary>Overload taking explicit DIP dimensions, for tests and future tuning.</summary>
    public static PixelRect HotZone(DisplayInfo display, double widthDip, double heightDip)
    {
        ArgumentNullException.ThrowIfNull(display);

        var scale = display.DpiScale <= 0 ? 1.0 : display.DpiScale;
        var width = (int)Math.Round((widthDip + ForgivenessDip * 2) * scale);
        var height = (int)Math.Round((heightDip + ForgivenessDip) * scale);

        // A region wider than the display would put its left edge off-screen; clamp instead, so
        // a small or heavily scaled monitor still gets a centred region rather than a broken one.
        width = Math.Min(width, display.Bounds.Width);

        var left = display.Bounds.X + (display.Bounds.Width - width) / 2;
        return new PixelRect(left, display.Bounds.Y, width, height);
    }

    /// <summary>Whether a cursor position in virtual-desktop physical pixels falls inside <paramref name="rect"/>.</summary>
    public static bool Contains(PixelRect rect, int x, int y)
        => !rect.IsEmpty && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;
}
