using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Illuminase.Core;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// Hosts the real glow renderer inside the settings window as a live preview.
///
/// This is an <see cref="HwndHost"/> wrapping a plain child window that the render thread
/// draws into with the same shader, the same constants and the same code path as the display
/// overlay. There is exactly one implementation of the glow, so the preview cannot drift
/// from what the user will actually see - which is the whole point of a preview, and the one
/// thing a separately-written mock-up always eventually gets wrong.
///
/// The alternative, a WPF <c>ShaderEffect</c>, was rejected twice over: it is limited to
/// Shader Model 3.0, and compiling for it needs fxc.exe from the Windows SDK, which is not
/// installed on the build machine.
/// </summary>
public sealed class GlowPreview : HwndHost
{
    private const string ClassName = "IlluminasePreviewHost";
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;

    private static ushort _classAtom;
    private static NativeWndProc? _wndProc;
    private static readonly object ClassLock = new();

    private delegate nint NativeWndProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public nint lpszMenuName;
        public nint lpszClassName;
        public nint hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);

    private nint _hwnd;

    /// <summary>
    /// Raised once the child window exists, carrying its handle and pixel size. The host
    /// hands this to the render controller, which attaches a surface to it.
    /// </summary>
    public event Action<nint, int, int>? SurfaceReady;

    /// <summary>Raised before the window is destroyed, so the surface can be released first.</summary>
    public event Action? SurfaceReleasing;

    /// <summary>Raised when the preview is resized, in physical pixels.</summary>
    public event Action<int, int>? SurfaceResized;

    /// <summary>
    /// Raised when the preview becomes visible or hidden.
    ///
    /// Switching away from the Lighting page only collapses it - the surface stays attached -
    /// so without this the renderer keeps drawing a preview nobody can see, for as long as
    /// the settings window is open.
    /// </summary>
    public event Action<bool>? SurfaceVisibilityChanged;

    public GlowPreview()
    {
        IsVisibleChanged += (_, e) => SurfaceVisibilityChanged?.Invoke((bool)e.NewValue);
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        EnsureClassRegistered();

        // Size is corrected immediately afterwards by the layout pass; starting at 1x1
        // avoids a visible flash at the wrong size.
        _hwnd = CreateWindowExW(
            0, ClassName, null, WS_CHILD | WS_VISIBLE,
            0, 0, 1, 1, hwndParent.Handle, nint.Zero, GetModuleHandleW(null), nint.Zero);

        if (_hwnd == nint.Zero)
        {
            Log.Error($"Failed to create the preview child window: " +
                      $"Win32 error {Marshal.GetLastWin32Error()}");
            return new HandleRef(this, nint.Zero);
        }

        var (w, h) = PixelSize();
        SurfaceReady?.Invoke(_hwnd, w, h);

        return new HandleRef(this, _hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        SurfaceReleasing?.Invoke();

        if (_hwnd != nint.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);

        if (_hwnd == nint.Zero) return;

        var (w, h) = PixelSize();
        if (w > 0 && h > 0) SurfaceResized?.Invoke(w, h);
    }

    /// <summary>
    /// Converts the WPF layout size into physical pixels.
    ///
    /// Necessary because WPF works in device-independent units and the renderer works in
    /// physical pixels. On the 150%-scaling machine this was developed against, skipping
    /// this conversion would make the preview render at two thirds of its actual size and
    /// then be stretched, which looks soft and blurs the rim.
    /// </summary>
    private (int Width, int Height) PixelSize()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        var h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        return (Math.Max(w, 1), Math.Max(h, 1));
    }

    private static void EnsureClassRegistered()
    {
        lock (ClassLock)
        {
            if (_classAtom != 0) return;

            // Static field so the GC cannot collect the delegate while Windows still holds
            // the function pointer.
            _wndProc = DefaultProc;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandleW(null),
                // No background brush: DirectComposition owns every pixel, and letting GDI
                // erase first would flash the window grey on resize.
                hbrBackground = nint.Zero,
                lpszClassName = Marshal.StringToHGlobalUni(ClassName),
            };

            _classAtom = RegisterClassExW(ref wc);
            if (_classAtom == 0)
                Log.Error($"RegisterClassExW for the preview host failed: " +
                          $"Win32 error {Marshal.GetLastWin32Error()}");
        }
    }

    private const uint WM_MOUSEWHEEL = 0x020A;

    [DllImport("user32.dll")]
    private static extern nint GetParent(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    /// <summary>
    /// Forwards the mouse wheel up to the hosting WPF window.
    ///
    /// A child HWND consumes input over its own area, so without this the preview is a dead
    /// zone in the middle of a scrolling page: the wheel does nothing while the pointer is
    /// over it. Passing the message to the parent lets the ScrollViewer handle it as if the
    /// preview were an ordinary WPF element.
    /// </summary>
    private static nint DefaultProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_MOUSEWHEEL)
        {
            var parent = GetParent(hwnd);
            if (parent != nint.Zero) return SendMessageW(parent, msg, wParam, lParam);
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
