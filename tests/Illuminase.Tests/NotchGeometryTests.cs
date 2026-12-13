using Illuminase.Core.Displays;
using Xunit;

namespace Illuminase.Tests;

/// <summary>
/// The notch's hover rectangles. Worth testing because they are no longer a window whose
/// wrongness would be visible on screen - they are rectangles compared against the cursor, and a
/// silently mis-centred or mis-scaled one just means "the notch never opens", which is the exact
/// failure an earlier rework was fixing (docs/DESIGN_CORRECTION.md section 8).
/// </summary>
public class NotchGeometryTests
{
    // The rectangles are the capsule plus a margin on the sides and the bottom, but not the top:
    // the capsule is flush with the screen edge, so there is nothing above it to forgive.
    private const int CollapsedWidth = (int)(NotchGeometry.CollapsedWidthDip + NotchGeometry.ForgivenessDip * 2);
    private const int CollapsedHeight = (int)(NotchGeometry.CollapsedHeightDip + NotchGeometry.ForgivenessDip);
    private const int ExpandedWidth = (int)(NotchGeometry.ExpandedWidthDip + NotchGeometry.ForgivenessDip * 2);

    private static DisplayInfo Display(PixelRect bounds, double scale, bool primary = true) => new()
    {
        DeviceName = @"\\.\DISPLAY1",
        FriendlyName = "Monitor 1",
        Bounds = bounds,
        WorkArea = bounds,
        DpiScale = scale,
        RefreshRate = 60,
        IsPrimary = primary,
        MonitorHandle = 1,
        Index = 1,
    };

    [Fact]
    public void Hot_zone_is_centred_on_the_display_and_flush_with_its_top()
    {
        var zone = NotchGeometry.HotZone(Display(new PixelRect(0, 0, 1920, 1200), scale: 1.0), expanded: false);

        Assert.Equal(0, zone.Y);
        Assert.Equal(CollapsedWidth, zone.Width);
        Assert.Equal(CollapsedHeight, zone.Height);

        // Equal gaps either side is the property that matters, not the literal left edge - to
        // within a pixel, since an odd width cannot be split evenly by integer division.
        Assert.InRange(Math.Abs((1920 - zone.Right) - zone.X), 0, 1);
    }

    /// <summary>
    /// The region has to follow the shape that is actually drawn. An earlier build compared the
    /// cursor against one fixed strip unioned with the whole notch window, which matched neither
    /// state - so reaching down into the expanded panel could read as having left it.
    /// </summary>
    [Fact]
    public void Expanded_hot_zone_is_larger_than_the_collapsed_one_and_contains_it()
    {
        var display = Display(new PixelRect(0, 0, 1920, 1200), scale: 1.0);

        var collapsed = NotchGeometry.HotZone(display, expanded: false);
        var expanded = NotchGeometry.HotZone(display, expanded: true);

        Assert.Equal(ExpandedWidth, expanded.Width);
        Assert.True(expanded.Width > collapsed.Width);
        Assert.True(expanded.Height > collapsed.Height);

        Assert.True(expanded.X <= collapsed.X);
        Assert.True(expanded.Right >= collapsed.Right);
        Assert.True(expanded.Bottom >= collapsed.Bottom);
    }

    [Fact]
    public void Hot_zone_scales_with_dpi_so_it_feels_the_same_size_on_every_monitor()
    {
        var zone = NotchGeometry.HotZone(Display(new PixelRect(0, 0, 1920, 1200), scale: 1.5), expanded: false);

        Assert.Equal((int)Math.Round(CollapsedWidth * 1.5), zone.Width);
        Assert.Equal((int)Math.Round(CollapsedHeight * 1.5), zone.Height);
        Assert.Equal((1920 - zone.Width) / 2, zone.X);
    }

    [Fact]
    public void Hot_zone_is_offset_onto_a_display_that_does_not_start_at_the_origin()
    {
        // A second monitor to the left of, and above, the primary - negative virtual-desktop
        // coordinates are normal and were the easiest thing for a DIP round-trip to get wrong.
        var zone = NotchGeometry.HotZone(Display(new PixelRect(-1920, -120, 1920, 1080), scale: 1.0), expanded: false);

        Assert.Equal(-120, zone.Y);
        Assert.Equal(-1920 + (1920 - CollapsedWidth) / 2, zone.X);
    }

    [Fact]
    public void Hot_zone_never_grows_wider_than_the_display()
    {
        var zone = NotchGeometry.HotZone(Display(new PixelRect(0, 0, 400, 600), scale: 2.0), expanded: false);

        Assert.Equal(400, zone.Width);
        Assert.Equal(0, zone.X);
    }

    [Fact]
    public void Contains_covers_the_top_left_edge_and_excludes_the_far_edge()
    {
        var zone = new PixelRect(100, 0, 420, 32);

        Assert.True(NotchGeometry.Contains(zone, 100, 0));
        Assert.True(NotchGeometry.Contains(zone, 519, 31));
        Assert.False(NotchGeometry.Contains(zone, 520, 31));
        Assert.False(NotchGeometry.Contains(zone, 300, 32));
        Assert.False(NotchGeometry.Contains(zone, 99, 10));
    }

    [Fact]
    public void Contains_rejects_an_empty_rectangle()
    {
        // The state RepositionNotch leaves behind before displays are first enumerated - it must
        // never read as "the cursor is in the notch".
        Assert.False(NotchGeometry.Contains(default, 0, 0));
    }
}
