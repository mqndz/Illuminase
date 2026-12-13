using System.Runtime.InteropServices;
using Illuminase.Core;
using Illuminase.Core.Displays;
using Illuminase.Rendering.Interop;
using static Illuminase.Rendering.Interop.NativeMethods;

namespace Illuminase.Rendering;

/// <summary>
/// A borderless, click-through, always-on-top Win32 window covering exactly one display.
///
/// This is a raw Win32 window rather than a WPF one on purpose. WPF's
/// <c>AllowsTransparency="true"</c> silently disables hardware acceleration for the window,
/// which for a surface that animates continuously would cost several percent CPU forever.
/// See docs/ARCHITECTURE.md.
///
/// Create and destroy instances on a thread that pumps messages. Rendering happens on the
/// render thread and does not touch this class beyond reading <see cref="Handle"/>.
/// </summary>
public sealed class OverlayWindow : IDisposable
{
    private const string ClassName = "IlluminaseOverlayWindow";

    private static ushort _classAtom;
    private static WndProcDelegate? _wndProc;   // must outlive every window using the class
    private static readonly object ClassLock = new();

    private nint _hwnd;
    private nint _currentRegion;
    private bool _disposed;

    public nint Handle => _hwnd;
    public PixelRect Bounds { get; private set; }
    public string DeviceName { get; }

    private OverlayWindow(nint hwnd, PixelRect bounds, string deviceName)
    {
        _hwnd = hwnd;
        Bounds = bounds;
        DeviceName = deviceName;
    }

    /// <summary>
    /// Creates an overlay covering the given display, or null if window creation failed.
    /// Returning null rather than throwing because a monitor can vanish between
    /// enumeration and creation, and that is a routine event, not an error.
    /// </summary>
    public static OverlayWindow? Create(DisplayInfo display)
    {
        try
        {
            EnsureClassRegistered();

            var b = display.Bounds;
            var hwnd = CreateWindowExW(
                WS_EX_NOREDIRECTIONBITMAP | WS_EX_LAYERED | WS_EX_TRANSPARENT |
                WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
                ClassName,
                // No title: a titled tool window still shows up as the process
                // MainWindowHandle, which confuses anything looking for the settings window.
                null,
                WS_POPUP,
                b.X, b.Y, b.Width, b.Height,
                nint.Zero, nint.Zero, GetModuleHandleW(null), nint.Zero);

            if (hwnd == nint.Zero)
            {
                Log.Error($"CreateWindowExW failed for {display.DeviceName}: " +
                          $"Win32 error {Marshal.GetLastWin32Error()}");
                return null;
            }

            // A layered window is not composited at all until its attributes have been set
            // once. Alpha 255 means "fully opaque at the layered level"; the real per-pixel
            // alpha still comes from the premultiplied DirectComposition swapchain.
            if (!SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA))
                Log.Warn($"SetLayeredWindowAttributes failed: {Marshal.GetLastWin32Error()}");

            DisableCornerRounding(hwnd);

            // SW_SHOWNOACTIVATE rather than SW_SHOW: showing must not steal focus from
            // whatever the user is actually working in.
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);

            Log.Info($"Overlay window created for {display.DeviceName} at {b}.");
            return new OverlayWindow(hwnd, b, display.DeviceName);
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to create the overlay window for {display.DeviceName}.", ex);
            return null;
        }
    }

    /// <summary>
    /// Opts the overlay out of Windows 11 corner rounding.
    ///
    /// DWM rounds top-level windows by default, which on a full-screen overlay clips a small
    /// radius out of each corner. The glow is cut there and the desktop shows through, which
    /// reads as a faint dark notch at each corner of the screen where two edges of the light
    /// should meet.
    /// </summary>
    private static void DisableCornerRounding(nint hwnd)
    {
        try
        {
            var preference = DWMWCP_DONOTROUND;
            var hr = DwmSetWindowAttribute(
                hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));

            // Pre-Windows-11 builds do not know the attribute and return a failure code.
            // There is nothing to opt out of there, so this is not worth reporting loudly.
            if (hr != 0) Log.Debug($"Corner-rounding opt-out unavailable (hr=0x{hr:X8}).");
        }
        catch (DllNotFoundException)
        {
            // dwmapi.dll is always present on supported versions; guard anyway.
        }
        catch (Exception ex)
        {
            Log.Warn("Could not disable corner rounding on the overlay.", ex);
        }
    }

    private static void EnsureClassRegistered()
    {
        lock (ClassLock)
        {
            if (_classAtom != 0) return;

            // Held in a static field so the GC cannot collect the delegate while Windows
            // still holds the function pointer - a classic and very hard to diagnose crash.
            _wndProc = OverlayWndProc;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandleW(null),
                hCursor = nint.Zero,
                hbrBackground = nint.Zero,   // never paint a background; DComp owns the pixels
                lpszClassName = Marshal.StringToHGlobalUni(ClassName),
            };

            _classAtom = RegisterClassExW(ref wc);
            if (_classAtom == 0)
                throw new InvalidOperationException(
                    $"RegisterClassExW failed: Win32 error {Marshal.GetLastWin32Error()}");
        }
    }

    private static nint OverlayWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        // WS_EX_TRANSPARENT already routes hit-testing past this window, but answering
        // HTTRANSPARENT explicitly costs nothing and covers callers that hit-test directly.
        if (msg == WM_NCHITTEST) return HTTRANSPARENT;

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Moves and resizes the overlay to match a display whose geometry has changed.
    /// Returns true if the bounds actually changed, so the caller knows to resize the
    /// swapchain rather than resizing it on every display-change notification.
    /// </summary>
    public bool UpdateBounds(PixelRect bounds)
    {
        if (_hwnd == nint.Zero || bounds == Bounds) return false;

        SetWindowPos(_hwnd, HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER);

        Bounds = bounds;
        return true;
    }

    /// <summary>
    /// Reasserts topmost placement. Other applications that set themselves topmost can
    /// push the overlay down the z-order; this is cheap and is called on a slow timer.
    /// </summary>
    public void RestoreTopmost()
    {
        if (_hwnd == nint.Zero) return;
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public void SetVisible(bool visible)
    {
        if (_hwnd == nint.Zero) return;
        ShowWindow(_hwnd, visible ? SW_SHOWNOACTIVATE : SW_HIDE);
    }

    /// <summary>
    /// Clips the window to the perimeter band, cutting the centre out entirely.
    ///
    /// The shader already writes zero alpha in the middle, so this is not required for
    /// correctness - but it makes "the centre of the screen must remain completely
    /// untouched" a structural guarantee rather than a property of shader arithmetic, and
    /// it gives DWM a smaller region to composite.
    ///
    /// <paramref name="thicknessPx"/> is the band depth in physical pixels. A value that
    /// covers at least half the smaller dimension removes the region entirely, since at
    /// that point the band is the whole window.
    /// </summary>
    public void SetPerimeterRegion(int thicknessPx)
    {
        if (_hwnd == nint.Zero) return;

        try
        {
            var w = Bounds.Width;
            var h = Bounds.Height;

            // Guard against a hole with negative or zero size.
            if (thicknessPx * 2 >= Math.Min(w, h))
            {
                ClearRegion();
                SetWindowRgn(_hwnd, nint.Zero, false);
                return;
            }

            var outer = CreateRectRgn(0, 0, w, h);
            var inner = CreateRectRgn(thicknessPx, thicknessPx, w - thicknessPx, h - thicknessPx);
            var ring = CreateRectRgn(0, 0, 0, 0);

            CombineRgn(ring, outer, inner, RGN_DIFF);
            DeleteObject(outer);
            DeleteObject(inner);

            // SetWindowRgn takes ownership of the region handle on success, so the previous
            // one must be released by the system, not by us - we only track it to delete it
            // if SetWindowRgn fails.
            var previous = _currentRegion;
            if (SetWindowRgn(_hwnd, ring, false) != 0)
            {
                _currentRegion = ring;
                if (previous != nint.Zero) { /* owned by the system, already replaced */ }
            }
            else
            {
                DeleteObject(ring);
                Log.Warn("SetWindowRgn failed; falling back to alpha-only masking.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Failed to apply the perimeter window region.", ex);
        }
    }

    private void ClearRegion()
    {
        if (_currentRegion != nint.Zero)
        {
            // Once handed to SetWindowRgn the system owns it; clearing the field is enough.
            _currentRegion = nint.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hwnd != nint.Zero && IsWindow(_hwnd))
        {
            DestroyWindow(_hwnd);
        }

        _hwnd = nint.Zero;
        ClearRegion();
    }
}
