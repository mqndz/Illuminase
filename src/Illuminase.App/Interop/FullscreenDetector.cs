using System.Runtime.InteropServices;
using System.Text;
using Illuminase.Core;
using Illuminase.Core.Settings;

namespace Illuminase.App.Interop;

/// <summary>
/// Decides whether a fullscreen application is running and whether the lighting should
/// therefore pause.
///
/// Two signals are combined, because neither is sufficient alone:
///
///  - <c>SHQueryUserNotificationState</c> reports the shell's own view, including
///    QUNS_RUNNING_D3D_FULL_SCREEN for exclusive-fullscreen Direct3D. This is authoritative
///    for real games but misses borderless-windowed ones, which is how most modern games
///    actually run.
///  - Comparing the foreground window rectangle against its monitor catches
///    borderless-windowed applications, but on its own would also fire for a maximised
///    browser, which is not what the user means by "fullscreen".
///
/// So the geometry check additionally requires the window to have no caption, which is what
/// distinguishes a borderless fullscreen app from a maximised ordinary window.
/// </summary>
public static class FullscreenDetector
{
    private enum UserNotificationState
    {
        NotPresent = 1,
        Busy = 2,
        RunningDirect3dFullScreen = 3,
        PresentationMode = 4,
        AcceptsNotifications = 5,
        QuietTime = 6,
        App = 7,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private const int GWL_STYLE = -16;
    private const long WS_CAPTION = 0x00C00000;
    private const long WS_THICKFRAME = 0x00040000;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out UserNotificationState state);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder buffer, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    /// <summary>
    /// Shell-owned surfaces that are borderless and can be monitor-sized, but are not
    /// applications going fullscreen. Without this list the light pauses whenever the user
    /// clicks the desktop, opens Start, or invokes search - which reads as the app randomly
    /// switching itself off.
    /// </summary>
    private static readonly string[] ShellClasses =
    [
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow",
        "Windows.UI.Composition.DesktopWindowContentBridge",
        "XamlExplorerHostIslandWindow",
        "Xaml_WindowedPopupClass",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "EdgeUiInputTopWndClass",
        "NativeHWNDHost",
        "Shell_LightDismissOverlay",
        "TaskListThumbnailWnd",
        "SysShadow",
        "TaskSwitcherWnd",
        "TaskSwitcherOverlayWnd",
    ];

    /// <summary>
    /// Processes whose windows are shell surfaces rather than applications. explorer.exe in
    /// particular owns the desktop, the taskbar and several full-monitor overlays; a real
    /// File Explorer window is caught separately because it has a caption and so fails the
    /// borderless test anyway.
    /// </summary>
    private static readonly string[] ShellProcesses =
        ["explorer", "StartMenuExperienceHost", "SearchHost", "ShellExperienceHost", "TextInputHost"];

    /// <summary>Set once so a misfiring detector can be diagnosed without a debugger.</summary>
    private static string _lastDiagnostic = string.Empty;

    public readonly record struct DetectionResult(bool IsFullscreen, bool IsExclusiveDirect3D, string? ProcessName)
    {
        public static readonly DetectionResult None = new(false, false, null);
    }

    public static DetectionResult Detect()
    {
        try
        {
            var exclusive = false;

            if (SHQueryUserNotificationState(out var state) == 0)
            {
                if (state is UserNotificationState.RunningDirect3dFullScreen
                          or UserNotificationState.PresentationMode)
                    exclusive = true;
            }

            var hwnd = GetForegroundWindow();
            if (hwnd == nint.Zero) return Exclusive(exclusive);

            var className = GetClassName(hwnd);
            if (ShellClasses.Contains(className, StringComparer.OrdinalIgnoreCase))
                return Exclusive(exclusive);

            var processName = GetProcessName(hwnd);
            if (processName is not null &&
                ShellProcesses.Contains(processName, StringComparer.OrdinalIgnoreCase))
            {
                // A real File Explorer window has a caption, so it is never reached here as
                // "fullscreen" anyway; everything else explorer owns is shell furniture.
                return Exclusive(exclusive);
            }

            if (!GetWindowRect(hwnd, out var windowRect)) return Exclusive(exclusive);

            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi)) return Exclusive(exclusive);

            // A couple of pixels of tolerance: some applications sit one pixel outside the
            // monitor rectangle deliberately.
            var coversMonitor =
                windowRect.Left <= mi.rcMonitor.Left + 2 &&
                windowRect.Top <= mi.rcMonitor.Top + 2 &&
                windowRect.Right >= mi.rcMonitor.Right - 2 &&
                windowRect.Bottom >= mi.rcMonitor.Bottom - 2;

            // No caption and no resize frame is what separates a borderless fullscreen game
            // from a merely maximised window.
            var style = (long)GetWindowLongPtrW(hwnd, GWL_STYLE);
            var borderless = (style & WS_CAPTION) == 0 && (style & WS_THICKFRAME) == 0;

            var isFullscreen = exclusive || (coversMonitor && borderless);

            if (isFullscreen)
            {
                // Logged once per distinct trigger so that a false positive can be traced to
                // the window that caused it without turning on debug logging.
                var diagnostic = $"{className}/{processName} exclusive={exclusive} " +
                                 $"covers={coversMonitor} borderless={borderless}";
                if (diagnostic != _lastDiagnostic)
                {
                    _lastDiagnostic = diagnostic;
                    Log.Debug($"Fullscreen detected: {diagnostic}");
                }
            }

            return new DetectionResult(isFullscreen, exclusive, isFullscreen ? processName : null);
        }
        catch (Exception ex)
        {
            Log.Warn("Fullscreen detection failed; assuming no fullscreen application.", ex);
            return DetectionResult.None;
        }
    }

    /// <summary>
    /// Applies the user's policy to a detection result.
    ///
    /// "Games only" is approximated by exclusive Direct3D fullscreen or presentation mode.
    /// There is no reliable way for a normal application to know that another process is a
    /// game, so this is documented as an approximation rather than presented as exact - see
    /// docs/REFERENCE_ANALYSIS.md.
    /// </summary>
    public static bool ShouldPause(in DetectionResult result, FullscreenBehavior behavior) => behavior switch
    {
        FullscreenBehavior.Never => false,
        FullscreenBehavior.PauseForFullscreen => result.IsFullscreen,
        FullscreenBehavior.PauseForGames => result.IsExclusiveDirect3D,
        _ => false,
    };

    /// <summary>
    /// Result for the case where the geometry test does not apply but the shell has reported
    /// exclusive Direct3D or presentation mode, which is authoritative on its own.
    /// </summary>
    private static DetectionResult Exclusive(bool exclusive)
        => exclusive ? new DetectionResult(true, true, null) : DetectionResult.None;

    private static string GetClassName(nint hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassNameW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    private static string? GetProcessName(nint hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return null;

            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            // The process may have exited, or be one we cannot open. Not worth reporting.
            return null;
        }
    }
}
