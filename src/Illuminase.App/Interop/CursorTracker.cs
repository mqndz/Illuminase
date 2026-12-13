using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Illuminase.Core.Displays;

namespace Illuminase.App.Interop;

/// <summary>
/// The cursor and foreground-window queries the hover-reveal notch runs on its watch timer.
///
/// Polling replaced an invisible always-on-top hit-test window (<c>NotchHotZoneWindow</c>) for
/// two reasons, both recorded in docs/DESIGN_CORRECTION.md section 8. The window had been made
/// <c>AllowsTransparency</c> with a fully transparent background, and Windows does not hit-test
/// alpha-0 pixels of a layered window - every mouse message passed straight through it, so
/// <c>MouseEnter</c> never fired and the notch never opened at all. Making it hit-testable again
/// would have fixed that but reintroduced a worse problem: a 420x32 topmost strip at the
/// top-centre of the primary display swallows clicks meant for other applications' tab strips
/// and title bars. Reading the cursor position directly has neither failure mode.
/// </summary>
public static class CursorTracker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    /// <summary>
    /// The cursor in virtual-desktop <b>physical</b> pixels - the same space
    /// <see cref="DisplayInfo.Bounds"/> and <see cref="NotchGeometry.HotZone"/> use. The process
    /// is per-monitor DPI aware (see app.manifest), so no conversion is needed or wanted here.
    /// Null when the call fails, which the caller must treat as "cursor unknown", not "outside".
    /// </summary>
    public static (int X, int Y)? Position()
        => GetCursorPos(out var p) ? (p.X, p.Y) : null;

    /// <summary>
    /// Whether any of <paramref name="windows"/> currently owns the foreground. Windows with no
    /// handle yet (never shown) simply do not match. Used to keep the notch out of the way while
    /// Illuminase itself is the app being used, without requiring it to be closed to the tray first.
    /// </summary>
    public static bool IsAnyForeground(params Window?[] windows)
    {
        var foreground = GetForegroundWindow();
        if (foreground == nint.Zero) return false;

        foreach (var window in windows)
        {
            if (window is null) continue;
            if (new WindowInteropHelper(window).Handle == foreground) return true;
        }

        return false;
    }
}
