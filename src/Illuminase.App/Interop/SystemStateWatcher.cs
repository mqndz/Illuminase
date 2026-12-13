using System.Runtime.InteropServices;
using System.Windows.Interop;
using Illuminase.Core;

namespace Illuminase.App.Interop;

/// <summary>
/// A message-only window that watches for the system events the overlay has to react to:
/// displays being added, removed or rescaled, the machine moving between mains and battery,
/// and the session locking or unlocking.
///
/// Everything here is event-driven. The brief calls out "no unnecessary polling", and this
/// is where that is won: registering for GUID_ACDC_POWER_SOURCE notifications costs nothing
/// while plugged in, whereas asking GetSystemPowerStatus on a timer would wake the CPU
/// forever to learn nothing.
/// </summary>
public sealed class SystemStateWatcher : IDisposable
{
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WM_DEVICECHANGE = 0x0219;

    private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;

    private const int WTS_SESSION_LOCK = 0x7;
    private const int WTS_SESSION_UNLOCK = 0x8;

    private const int NOTIFY_FOR_THIS_SESSION = 0;
    private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0;

    private static readonly Guid GuidAcdcPowerSource = new("5d3e9a59-e9D5-4b00-a6bd-ff34ff516548");

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid powerSettingGuid, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(nint handle);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(nint hwnd, int flags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(nint hwnd);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    private readonly HwndSource _source;
    private nint _powerNotifyHandle;
    private bool _disposed;

    /// <summary>
    /// Fired when the set of displays, their resolution, or their DPI may have changed.
    /// Debounced by the consumer, because a single monitor change produces a burst.
    /// </summary>
    public event Action? DisplaysChanged;

    /// <summary>Fired with true when running on battery, false on mains.</summary>
    public event Action<bool>? PowerSourceChanged;

    /// <summary>Fired when the session is locked or unlocked, and after resume from sleep.</summary>
    public event Action<bool>? SessionActiveChanged;

    public bool IsOnBattery { get; private set; }
    public int BatteryPercent { get; private set; } = 100;

    public SystemStateWatcher()
    {
        var parameters = new HwndSourceParameters("IlluminaseSystemWatcher")
        {
            // HWND_MESSAGE: a message-only window. It has no position, is never shown, and
            // never appears in any window enumeration - but still receives broadcasts.
            ParentWindow = -3,
            WindowStyle = 0,
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);

        try
        {
            var guid = GuidAcdcPowerSource;
            _powerNotifyHandle = RegisterPowerSettingNotification(
                _source.Handle, ref guid, DEVICE_NOTIFY_WINDOW_HANDLE);

            if (_powerNotifyHandle == nint.Zero)
                Log.Warn("RegisterPowerSettingNotification failed; battery changes will be missed.");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not register for power setting notifications.", ex);
        }

        try
        {
            WTSRegisterSessionNotification(_source.Handle, NOTIFY_FOR_THIS_SESSION);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not register for session notifications.", ex);
        }

        RefreshPowerStatus(raiseEvent: false);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        try
        {
            switch (msg)
            {
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    DisplaysChanged?.Invoke();
                    break;

                case WM_DEVICECHANGE:
                    // Covers a monitor being physically connected or disconnected, which
                    // does not always produce WM_DISPLAYCHANGE on its own.
                    DisplaysChanged?.Invoke();
                    break;

                case WM_SETTINGCHANGE:
                    // Fires for a great many things; a display-metrics change is the one we
                    // care about, and re-enumerating is cheap enough to just do.
                    DisplaysChanged?.Invoke();
                    break;

                case WM_POWERBROADCAST:
                    HandlePowerBroadcast((int)wParam, lParam);
                    break;

                case WM_WTSSESSION_CHANGE:
                    if ((int)wParam == WTS_SESSION_LOCK) SessionActiveChanged?.Invoke(false);
                    else if ((int)wParam == WTS_SESSION_UNLOCK) SessionActiveChanged?.Invoke(true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Error handling system message 0x{msg:X}.", ex);
        }

        return nint.Zero;
    }

    private void HandlePowerBroadcast(int eventType, nint lParam)
    {
        switch (eventType)
        {
            case PBT_APMPOWERSTATUSCHANGE:
                RefreshPowerStatus(raiseEvent: true);
                break;

            case PBT_POWERSETTINGCHANGE:
                var setting = Marshal.PtrToStructure<PowerBroadcastSetting>(lParam);
                if (setting.PowerSetting == GuidAcdcPowerSource)
                {
                    // Data is 0 for AC, 1 for battery, 2 for a short-term UPS.
                    RefreshPowerStatus(raiseEvent: true);
                }
                break;

            case PBT_APMRESUMESUSPEND:
            case PBT_APMRESUMEAUTOMATIC:
                // Waking from sleep invalidates both the display topology and the graphics
                // device, so treat it as a full refresh.
                Log.Info("Resumed from sleep; refreshing displays and power state.");
                RefreshPowerStatus(raiseEvent: true);
                DisplaysChanged?.Invoke();
                SessionActiveChanged?.Invoke(true);
                break;
        }
    }

    private void RefreshPowerStatus(bool raiseEvent)
    {
        try
        {
            if (!GetSystemPowerStatus(out var status)) return;

            // ACLineStatus: 0 offline, 1 online, 255 unknown. A desktop reports 1; treating
            // unknown as mains is the safe default, since dimming a desktop would be wrong.
            var onBattery = status.ACLineStatus == 0;
            BatteryPercent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : 100;

            if (onBattery == IsOnBattery && !raiseEvent) return;

            var changed = onBattery != IsOnBattery;
            IsOnBattery = onBattery;

            if (changed)
            {
                Log.Info($"Power source is now {(onBattery ? "battery" : "mains")} ({BatteryPercent}%).");
                PowerSourceChanged?.Invoke(onBattery);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read the system power status.", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_powerNotifyHandle != nint.Zero)
            {
                UnregisterPowerSettingNotification(_powerNotifyHandle);
                _powerNotifyHandle = nint.Zero;
            }

            WTSUnRegisterSessionNotification(_source.Handle);
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Error disposing the system state watcher.", ex);
        }
    }
}
