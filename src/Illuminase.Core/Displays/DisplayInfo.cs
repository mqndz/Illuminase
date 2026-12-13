namespace Illuminase.Core.Displays;

/// <summary>
/// A rectangle in <b>physical</b> pixels. Deliberately its own type rather than
/// System.Drawing.Rectangle so that a logical-pixel value cannot be passed where a
/// physical one is required without the mistake being visible at the call site.
/// </summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public int ShortEdge => Math.Min(Width, Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public override string ToString() => $"{Width}x{Height} @ ({X},{Y})";
}

/// <summary>
/// One connected display, described in the terms the overlay actually needs.
///
/// <see cref="Bounds"/> is in physical pixels. This is the whole reason this type exists:
/// on the development machine the panel is 1920x1200 at 150% scaling, and a process that
/// is not per-monitor DPI aware is told the screen is 1280x800. An overlay positioned with
/// those numbers would cover two thirds of the screen and miss the edges entirely. Every
/// coordinate that reaches the renderer comes from here, in physical pixels, always.
/// </summary>
public sealed record DisplayInfo
{
    /// <summary>Win32 device name, for example <c>\\.\DISPLAY1</c>. Stable identity across sessions.</summary>
    public required string DeviceName { get; init; }

    /// <summary>Human-readable name, from the monitor EDID where available.</summary>
    public required string FriendlyName { get; init; }

    /// <summary>Full monitor rectangle in physical pixels, in virtual-desktop coordinates.</summary>
    public required PixelRect Bounds { get; init; }

    /// <summary>Work area (excludes the taskbar), physical pixels. Not used by the overlay, shown in the UI.</summary>
    public required PixelRect WorkArea { get; init; }

    /// <summary>DPI scale factor, where 1.0 is 96 DPI. 1.5 on the development machine.</summary>
    public required double DpiScale { get; init; }

    /// <summary>Vertical refresh in Hz, used to pick a sensible default frame cap.</summary>
    public required int RefreshRate { get; init; }

    public required bool IsPrimary { get; init; }

    /// <summary>Opaque HMONITOR. Not persisted - it changes between sessions.</summary>
    public required nint MonitorHandle { get; init; }

    /// <summary>Index for display, 1-based, in the order Windows enumerates monitors.</summary>
    public required int Index { get; init; }

    /// <summary>
    /// The label shown in the settings UI, matching the format the brief specifies:
    /// name, resolution, refresh rate, and whether it is primary.
    /// </summary>
    public string DisplayLabel => $"Display {Index}";

    public string ResolutionLabel => $"{Bounds.Width} × {Bounds.Height}";

    public string RefreshLabel => RefreshRate > 0 ? $"{RefreshRate} Hz" : "Unknown refresh";

    public string ScaleLabel => $"{DpiScale * 100:0}% scaling";

    public override string ToString()
        => $"{DisplayLabel} ({FriendlyName}) {ResolutionLabel} {RefreshLabel} " +
           $"{ScaleLabel}{(IsPrimary ? " [primary]" : string.Empty)}";
}
