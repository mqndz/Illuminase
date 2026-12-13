using Illuminase.Core.Settings;
using static Illuminase.Core.Displays.NativeDisplayMethods;

namespace Illuminase.Core.Displays;

/// <summary>
/// Discovers connected displays in physical pixels.
///
/// Everything here assumes the process is marked Per-Monitor-V2 DPI aware in its
/// application manifest. Without that, GetMonitorInfoW returns virtualised coordinates and
/// every rectangle produced by this class is silently wrong on any scaled display - see
/// DisplayInfo for why that matters.
/// </summary>
public static class DisplayEnumerator
{
    /// <summary>
    /// Enumerates displays, ordered with the primary first and the rest left-to-right so
    /// that "Display 1", "Display 2" in the UI match what the user sees in Windows.
    /// Returns an empty list rather than throwing if enumeration fails.
    /// </summary>
    public static IReadOnlyList<DisplayInfo> Enumerate()
    {
        var handles = new List<(nint Handle, PixelRect Bounds)>();

        try
        {
            // The callback is kept alive by the local delegate for the duration of the
            // call; EnumDisplayMonitors is synchronous so no GC handle is needed.
            var callback = new MonitorEnumProc((nint monitor, nint _, ref RECT rect, nint _) =>
            {
                handles.Add((monitor, rect.ToPixelRect()));
                return true;
            });

            if (!EnumDisplayMonitors(nint.Zero, nint.Zero, callback, nint.Zero))
                Log.Warn("EnumDisplayMonitors reported failure; using whatever it produced.");
        }
        catch (Exception ex)
        {
            Log.Error("Display enumeration failed.", ex);
            return [];
        }

        var friendlyNames = BuildFriendlyNameMap();
        var results = new List<DisplayInfo>(handles.Count);

        foreach (var (handle, fallbackBounds) in handles)
        {
            try
            {
                var info = Describe(handle, fallbackBounds, friendlyNames, results.Count + 1);
                if (info is not null) results.Add(info);
            }
            catch (Exception ex)
            {
                // One bad monitor must not lose the others. This happens in practice with
                // virtual display adapters that half-implement the display driver surface.
                Log.Warn($"Skipping a monitor that could not be described (handle {handle}).", ex);
            }
        }

        // Primary first, then by horizontal position. Reindex afterwards so the labels are
        // contiguous and match the order shown.
        var ordered = results
            .OrderByDescending(d => d.IsPrimary)
            .ThenBy(d => d.Bounds.X)
            .ThenBy(d => d.Bounds.Y)
            .Select((d, i) => d with { Index = i + 1 })
            .ToList();

        return ordered;
    }

    private static DisplayInfo? Describe(
        nint handle,
        PixelRect fallbackBounds,
        IReadOnlyDictionary<string, string> friendlyNames,
        int index)
    {
        var mi = new MONITORINFOEXW
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty,
        };

        var bounds = fallbackBounds;
        var workArea = fallbackBounds;
        var deviceName = $"\\\\.\\DISPLAY{index}";
        var isPrimary = index == 1;

        if (GetMonitorInfoW(handle, ref mi))
        {
            bounds = mi.rcMonitor.ToPixelRect();
            workArea = mi.rcWork.ToPixelRect();
            deviceName = mi.szDevice;
            isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
        }
        else
        {
            Log.Warn($"GetMonitorInfoW failed for monitor {handle}; using enumeration bounds.");
        }

        if (bounds.IsEmpty)
        {
            Log.Warn($"Monitor {deviceName} reported an empty rectangle; skipping.");
            return null;
        }

        return new DisplayInfo
        {
            DeviceName = deviceName,
            FriendlyName = friendlyNames.TryGetValue(deviceName, out var name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : "Display",
            Bounds = bounds,
            WorkArea = workArea,
            DpiScale = QueryDpiScale(handle),
            RefreshRate = QueryRefreshRate(deviceName),
            IsPrimary = isPrimary,
            MonitorHandle = handle,
            Index = index,
        };
    }

    /// <summary>
    /// Effective DPI for this specific monitor. Falls back to 1.0 rather than the system
    /// DPI: in a mixed-DPI setup the system value would be confidently wrong, whereas 1.0
    /// is at least an honest default.
    /// </summary>
    private static double QueryDpiScale(nint handle)
    {
        try
        {
            if (GetDpiForMonitor(handle, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch (DllNotFoundException)
        {
            // shcore.dll is absent before Windows 8.1.
        }
        catch (Exception ex)
        {
            Log.Warn("GetDpiForMonitor failed.", ex);
        }

        return 1.0;
    }

    private static int QueryRefreshRate(string deviceName)
    {
        try
        {
            var mode = new DEVMODEW
            {
                dmDeviceName = string.Empty,
                dmFormName = string.Empty,
                dmSize = (ushort)System.Runtime.InteropServices.Marshal.SizeOf<DEVMODEW>(),
            };

            if (EnumDisplaySettingsW(deviceName, ENUM_CURRENT_SETTINGS, ref mode))
                return (int)mode.dmDisplayFrequency;
        }
        catch (Exception ex)
        {
            Log.Warn($"EnumDisplaySettingsW failed for {deviceName}.", ex);
        }

        return 0;
    }

    /// <summary>
    /// Maps <c>\\.\DISPLAYn</c> to the monitor description reported by the display driver.
    /// Not the EDID product name in every case, but far better than showing raw device
    /// paths in the settings UI.
    /// </summary>
    private static Dictionary<string, string> BuildFriendlyNameMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            for (uint adapterIndex = 0; ; adapterIndex++)
            {
                var adapter = NewDisplayDevice();
                if (!EnumDisplayDevicesW(null, adapterIndex, ref adapter, 0)) break;

                var monitor = NewDisplayDevice();
                // Index 0 of an adapter is the attached monitor; adapters without one are skipped.
                if (EnumDisplayDevicesW(adapter.DeviceName, 0, ref monitor, 0))
                    map[adapter.DeviceName] = monitor.DeviceString;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not build the display friendly-name map.", ex);
        }

        return map;

        static DISPLAY_DEVICEW NewDisplayDevice() => new()
        {
            cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<DISPLAY_DEVICEW>(),
            DeviceName = string.Empty,
            DeviceString = string.Empty,
            DeviceID = string.Empty,
            DeviceKey = string.Empty,
        };
    }

    /// <summary>
    /// Resolves which displays the overlay should currently cover, given the user setting
    /// and the displays that are actually connected right now.
    ///
    /// The graceful-recovery rule from the brief lives here: if the display the user chose
    /// has been unplugged, fall back to the primary rather than showing nothing. The stored
    /// preference is left untouched, so reconnecting the monitor restores the choice.
    /// </summary>
    public static IReadOnlyList<DisplayInfo> ResolveTargets(
        IReadOnlyList<DisplayInfo> connected,
        DisplaySettings settings)
    {
        if (connected.Count == 0) return [];

        switch (settings.Target)
        {
            case DisplayTarget.AllDisplays:
                return connected;

            case DisplayTarget.Selected:
                var match = connected.FirstOrDefault(
                    d => string.Equals(d.DeviceName, settings.SelectedDeviceName, StringComparison.OrdinalIgnoreCase));

                if (match is not null) return [match];

                Log.Info($"Selected display {settings.SelectedDeviceName} is not connected; " +
                         "falling back to the primary display.");
                return [Primary(connected)];

            case DisplayTarget.PrimaryOnly:
            default:
                return [Primary(connected)];
        }
    }

    public static DisplayInfo Primary(IReadOnlyList<DisplayInfo> displays)
        => displays.FirstOrDefault(d => d.IsPrimary) ?? displays[0];
}
