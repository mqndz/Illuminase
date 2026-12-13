namespace Illuminase.Core;

/// <summary>
/// One-time carry-over of settings from the app's earlier name. The data folder used to be
/// %APPDATA%\Lumn; it is now %APPDATA%\Illuminase. The old folder is copied, never moved or
/// deleted, so a downgrade or a mistake loses nothing.
/// </summary>
public static class LegacyDataMigration
{
    private const string ConfigFileName = "config.json";

    /// <summary>
    /// Copies <paramref name="legacyRoot"/> into <paramref name="newRoot"/> when the old folder
    /// has user data (config.json or saved profiles) and the new one has none. The new folder may already exist (the logger
    /// creates it on first use), so existing files are never overwritten and existing
    /// subfolders are merged into. Returns true if a copy was attempted and completed.
    /// </summary>
    public static bool MigrateIfNeeded(string legacyRoot, string newRoot)
    {
        if (!HasUserData(legacyRoot) || HasUserData(newRoot))
            return false;

        try
        {
            CopyDirectory(legacyRoot, newRoot);
            return true;
        }
        catch (Exception)
        {
            // No cleanup: nothing is overwritten, so a partial copy loses nothing, and
            // config.json is copied last so the next launch retries until it lands.
            return false;
        }
    }

    /// <summary>Runs the migration between the real per-user folders.</summary>
    public static bool Run() => MigrateIfNeeded(IlluminasePaths.LegacyRoot, IlluminasePaths.Root);

    /// <summary>
    /// A settings file or at least one saved profile. config.json is only written once a
    /// setting changes, so profiles alone also count.
    /// </summary>
    private static bool HasUserData(string root)
    {
        if (File.Exists(Path.Combine(root, ConfigFileName)))
            return true;
        var profiles = Path.Combine(root, "profiles");
        return Directory.Exists(profiles) && Directory.EnumerateFiles(profiles, "*.json").Any();
    }

    private static void CopyDirectory(string source, string target, bool isRoot = true)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)), isRoot: false);

        string? config = null;
        foreach (var file in Directory.GetFiles(source))
        {
            if (isRoot && Path.GetFileName(file) == ConfigFileName) { config = file; continue; }
            CopyIfAbsent(file, target);
        }
        if (config is not null) CopyIfAbsent(config, target);
    }

    private static void CopyIfAbsent(string file, string targetDir)
    {
        var dest = Path.Combine(targetDir, Path.GetFileName(file));
        if (!File.Exists(dest)) File.Copy(file, dest);
    }
}
