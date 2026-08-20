namespace Lumn.Core;

/// <summary>
/// Every location Lumn writes to. Everything lives under %APPDATA%\Lumn so that an
/// uninstall can remove the application without touching user settings, and a settings
/// reset can remove this tree without touching the installation.
/// </summary>
public static class LumnPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lumn");

    public static string ConfigFile => Path.Combine(Root, "config.json");
    public static string ProfilesDirectory => Path.Combine(Root, "profiles");
    public static string LogsDirectory => Path.Combine(Root, "logs");
    public static string CacheDirectory => Path.Combine(Root, "cache");

    /// <summary>
    /// Creates the directory tree if it does not exist. Safe to call repeatedly.
    /// </summary>
    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(CacheDirectory);
    }
}
