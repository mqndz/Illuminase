using Microsoft.Win32;
using Illuminase.Core;

namespace Illuminase.App.Interop;

/// <summary>
/// "Start with Windows", implemented as an HKEY_CURRENT_USER Run entry.
///
/// Per-user deliberately. The alternatives - a scheduled task, an HKLM Run entry, or a
/// shortcut in the machine Startup folder - all require administrator rights, and Illuminase has
/// no business asking for elevation to turn a light on at login.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Illuminase";
    private const string LegacyValueName = "Lumn";

    /// <summary>
    /// The app used to register itself as "Lumn". If that entry is still there, remove it and
    /// write the new one pointing at this exe, so "start with Windows" survives the rename.
    /// </summary>
    public static void MigrateLegacyEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(LegacyValueName) is null)
                return;

            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            SetEnabled(true);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not migrate the legacy startup registration.", ex);
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read the startup registration.", ex);
            return false;
        }
    }

    /// <summary>
    /// Enables or disables launch at login. Returns true if the registry now matches the
    /// requested state, so the UI can revert its toggle rather than lie about a write that
    /// a policy restriction blocked.
    /// </summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null)
            {
                Log.Warn("Could not open the Run key for writing.");
                return false;
            }

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    Log.Warn("Could not determine the executable path; startup not registered.");
                    return false;
                }

                // Quoted because Program Files paths contain spaces, and --minimised so a
                // login does not throw the settings window in the user's face.
                key.SetValue(ValueName, $"\"{exe}\" --minimised");
                Log.Info("Registered Illuminase to start with Windows.");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Info("Removed the Illuminase startup registration.");
            }

            return IsEnabled() == enabled;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to update the startup registration.", ex);
            return false;
        }
    }
}
