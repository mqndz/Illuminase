using System.Runtime.InteropServices;

namespace Illuminase.Rendering.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct WNDCLASSEXW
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

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

internal static partial class NativeMethods
{
    // -- Extended window styles -------------------------------------------------------
    //
    // The exact combination here is what makes the overlay work, and each flag is load
    // bearing:
    //
    //   NOREDIRECTIONBITMAP  Required for a DirectComposition swapchain. Removes the
    //                        window redirection surface entirely, so DWM never keeps a
    //                        CPU-side bitmap of this window.
    //   LAYERED              Required for click-through. See below.
    //   TRANSPARENT          Hit-testing falls through to whatever is underneath.
    //   NOACTIVATE           Never takes focus, never appears in Alt-Tab.
    //   TOOLWINDOW           Stays out of the taskbar.
    //   TOPMOST              Sits above ordinary windows.
    //
    // On LAYERED: this was originally left out, on the theory that layered-window alpha and
    // DirectComposition are competing compositing paths. That was wrong, and the cost was a
    // real bug - the overlay swallowed every click inside the glow band.
    //
    // WS_EX_TRANSPARENT on its own is not enough. Answering WM_NCHITTEST with HTTRANSPARENT
    // is not enough either: a test harness confirmed the window proc runs and returns -1,
    // and clicks still failed to reach the window underneath at all five points probed
    // around the perimeter. WS_EX_LAYERED | WS_EX_TRANSPARENT is the combination the window
    // manager actually honours for cross-process pass-through.
    //
    // The compositing concern only applies to UpdateLayeredWindow, which Illuminase never calls.
    // A single SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA) marks the window fully
    // opaque at the layered level and leaves per-pixel alpha to the premultiplied DComp
    // swapchain, which continues to work - verified by capturing the composited desktop.

    internal const uint WS_EX_TOPMOST = 0x00000008;
    internal const uint WS_EX_TRANSPARENT = 0x00000020;
    internal const uint WS_EX_TOOLWINDOW = 0x00000080;
    internal const uint WS_EX_LAYERED = 0x00080000;
    internal const uint WS_EX_NOACTIVATE = 0x08000000;
    internal const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    internal const uint LWA_ALPHA = 0x00000002;

    /// <summary>
    /// Windows 11 rounds the corners of top-level windows by default. On a full-screen
    /// overlay that clips a small radius out of each corner of the glow, which reads as a
    /// dark notch where two edges of the light should meet.
    /// </summary>
    internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    internal const int DWMWCP_DONOTROUND = 1;

    internal const uint WS_POPUP = 0x80000000;
    internal const uint WS_VISIBLE = 0x10000000;
    internal const uint WS_CHILD = 0x40000000;

    internal const int GWL_EXSTYLE = -20;

    // -- SetWindowPos -----------------------------------------------------------------
    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal const uint SWP_SHOWWINDOW = 0x0040;
    internal const uint SWP_HIDEWINDOW = 0x0080;
    internal const uint SWP_NOOWNERZORDER = 0x0200;

    internal static readonly nint HWND_TOPMOST = -1;
    internal static readonly nint HWND_MESSAGE = -3;

    internal const int SW_HIDE = 0;
    internal const int SW_SHOWNOACTIVATE = 4;

    // -- Messages ---------------------------------------------------------------------
    internal const uint WM_DESTROY = 0x0002;
    internal const uint WM_DISPLAYCHANGE = 0x007E;
    internal const uint WM_SETTINGCHANGE = 0x001A;
    internal const uint WM_DPICHANGED = 0x02E0;
    internal const uint WM_POWERBROADCAST = 0x0218;
    internal const uint WM_WTSSESSION_CHANGE = 0x02B1;
    internal const uint WM_NCHITTEST = 0x0084;
    internal const int HTTRANSPARENT = -1;

    internal const int PM_REMOVE = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    // -- Window class and lifetime ----------------------------------------------------

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint GetModuleHandleW(string? name);

    // -- Positioning and visibility ---------------------------------------------------

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(
        nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(nint hwnd, int cmdShow);

    /// <summary>
    /// Sets the layered-window alpha. Called once with 255 so the window is opaque at the
    /// layered level; the actual per-pixel alpha comes from the DirectComposition swapchain.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindow(nint hwnd);

    // -- Window region ----------------------------------------------------------------
    // Used to cut the centre out of the overlay so that the untouched part of the screen
    // is not merely transparent - it is not part of the window at all.

    internal const int RGN_DIFF = 4;

    [LibraryImport("gdi32.dll")]
    internal static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    internal static partial int CombineRgn(nint dest, nint src1, nint src2, int mode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteObject(nint obj);

    [LibraryImport("user32.dll")]
    internal static partial int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    // -- Message pump -----------------------------------------------------------------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PeekMessageW(out MSG msg, nint hwnd, uint filterMin, uint filterMax, uint removeMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TranslateMessage(ref MSG msg);

    // -- Waitable objects -------------------------------------------------------------

    internal const uint INFINITE = 0xFFFFFFFF;
    internal const uint WAIT_OBJECT_0 = 0;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial uint WaitForSingleObject(nint handle, uint milliseconds);
}
