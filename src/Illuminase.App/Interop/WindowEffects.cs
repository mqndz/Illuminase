using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Illuminase.Core;

namespace Illuminase.App.Interop;

/// <summary>
/// Applies the Windows 11 Mica backdrop and dark title-bar treatment to a WPF window.
///
/// About twenty lines of interop instead of a UI control library. A library would bring its
/// own control styles, its own theming model and its own release cadence, all to provide one
/// window material - and its default look would then be fighting the bespoke design this app
/// actually wants.
///
/// Degrades silently: on Windows 10 the attributes are simply ignored and the window keeps
/// its own dark background, which is a perfectly acceptable result.
/// </summary>
public static class WindowEffects
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    private const int DWMSBT_MAINWINDOW = 2;      // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong32(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hwnd, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(nint hwnd, int index, int value);

    private static nint GetWindowLongPtr(nint hwnd, int index)
        => nint.Size == 8 ? GetWindowLongPtr64(hwnd, index) : GetWindowLong32(hwnd, index);

    private static nint SetWindowLongPtr(nint hwnd, int index, nint value)
        => nint.Size == 8 ? SetWindowLongPtr64(hwnd, index, value) : SetWindowLong32(hwnd, index, (int)value);

    /// <summary>
    /// Call after the window handle exists (from SourceInitialized or Loaded).
    ///
    /// For Mica to be visible, the WPF window background must be transparent, otherwise WPF
    /// paints over the material the compositor drew. That is why this also clears the
    /// background - forgetting to is the usual reason Mica "does not work".
    /// </summary>
    public static void ApplyMica(Window window, bool acrylic = false)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == nint.Zero)
            {
                Log.Warn("ApplyMica called before the window handle existed.");
                return;
            }

            var dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            var backdrop = acrylic ? DWMSBT_TRANSIENTWINDOW : DWMSBT_MAINWINDOW;
            var hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

            if (hr == 0)
            {
                // Let the compositor's material show through.
                window.Background = Brushes.Transparent;

                var source = HwndSource.FromHwnd(hwnd);
                if (source?.CompositionTarget is not null)
                    source.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            else
            {
                // Windows 10, or a build without backdrop support. Keep the opaque canvas
                // colour the window already has.
                Log.Info("System backdrop not available; using the solid dark canvas instead.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not apply the window backdrop.", ex);
        }
    }

    /// <summary>
    /// Sets WS_EX_NOACTIVATE on the window, the one piece of the hover-reveal notch that has
    /// no first-class WPF property (ShowActivated only controls the very first Show()). This
    /// is what stops a click on a transport button inside the revealed notch panel from
    /// stealing foreground focus from whatever the user was working in - the same technique
    /// Windows' own OSD-style flyouts use.
    /// </summary>
    public static void ApplyNoActivate(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == nint.Zero)
            {
                Log.Warn("ApplyNoActivate called before the window handle existed.");
                return;
            }

            var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not apply WS_EX_NOACTIVATE.", ex);
        }
    }
}
