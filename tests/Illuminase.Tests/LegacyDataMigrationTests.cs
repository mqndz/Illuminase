using Illuminase.Core;
using Xunit;

namespace Illuminase.Tests;

public class LegacyDataMigrationTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), $"illuminase-migrate-test-{Guid.NewGuid():N}");
    private string Old => Path.Combine(_base, "Lumn");
    private string New => Path.Combine(_base, "Illuminase");

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch { }
    }

    [Fact]
    public void Copies_config_and_profiles_when_only_the_old_folder_exists()
    {
        Directory.CreateDirectory(Path.Combine(Old, "profiles"));
        File.WriteAllText(Path.Combine(Old, "config.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(Old, "profiles", "Night.json"), "{\"b\":2}");

        var migrated = LegacyDataMigration.MigrateIfNeeded(Old, New);

        Assert.True(migrated);
        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(New, "config.json")));
        Assert.Equal("{\"b\":2}", File.ReadAllText(Path.Combine(New, "profiles", "Night.json")));
        Assert.True(File.Exists(Path.Combine(Old, "config.json")), "the old folder must be left in place");
    }

    [Fact]
    public void Copies_when_the_new_root_exists_but_has_no_config()
    {
        Directory.CreateDirectory(Path.Combine(Old, "profiles"));
        File.WriteAllText(Path.Combine(Old, "config.json"), "old");
        File.WriteAllText(Path.Combine(Old, "profiles", "Night.json"), "p");
        Directory.CreateDirectory(Path.Combine(New, "logs"));
        File.WriteAllText(Path.Combine(New, "logs", "illuminase.log"), "log");
        Directory.CreateDirectory(Path.Combine(New, "profiles"));

        Assert.True(LegacyDataMigration.MigrateIfNeeded(Old, New));

        Assert.Equal("old", File.ReadAllText(Path.Combine(New, "config.json")));
        Assert.Equal("p", File.ReadAllText(Path.Combine(New, "profiles", "Night.json")));
        Assert.Equal("log", File.ReadAllText(Path.Combine(New, "logs", "illuminase.log")));
    }

    [Fact]
    public void Does_nothing_when_the_new_root_already_has_config()
    {
        Directory.CreateDirectory(Old);
        File.WriteAllText(Path.Combine(Old, "config.json"), "old");
        File.WriteAllText(Path.Combine(Old, "extra.txt"), "x");
        Directory.CreateDirectory(New);
        File.WriteAllText(Path.Combine(New, "config.json"), "new");

        Assert.False(LegacyDataMigration.MigrateIfNeeded(Old, New));

        Assert.Equal("new", File.ReadAllText(Path.Combine(New, "config.json")));
        Assert.False(File.Exists(Path.Combine(New, "extra.txt")));
    }

    [Fact]
    public void Copies_profiles_when_the_legacy_folder_has_profiles_but_no_config()
    {
        // The settings file is only written once a setting changes, so a user can have
        // saved profiles and no config.json at all.
        Directory.CreateDirectory(Path.Combine(Old, "profiles"));
        File.WriteAllText(Path.Combine(Old, "profiles", "Work.json"), "w");
        Directory.CreateDirectory(Path.Combine(New, "logs"));

        Assert.True(LegacyDataMigration.MigrateIfNeeded(Old, New));

        Assert.Equal("w", File.ReadAllText(Path.Combine(New, "profiles", "Work.json")));
    }

    [Fact]
    public void Does_nothing_when_the_new_root_already_has_profiles()
    {
        Directory.CreateDirectory(Path.Combine(Old, "profiles"));
        File.WriteAllText(Path.Combine(Old, "profiles", "Work.json"), "old");
        Directory.CreateDirectory(Path.Combine(New, "profiles"));
        File.WriteAllText(Path.Combine(New, "profiles", "Party.json"), "new");

        Assert.False(LegacyDataMigration.MigrateIfNeeded(Old, New));
        Assert.False(File.Exists(Path.Combine(New, "profiles", "Work.json")));
    }

    [Fact]
    public void Does_nothing_when_the_legacy_folder_has_no_user_data()
    {
        Directory.CreateDirectory(Old);
        File.WriteAllText(Path.Combine(Old, "other.txt"), "x");

        Assert.False(LegacyDataMigration.MigrateIfNeeded(Old, New));
        Assert.False(Directory.Exists(New));
    }

    [Fact]
    public void Does_not_overwrite_an_existing_file_in_the_target()
    {
        Directory.CreateDirectory(Path.Combine(Old, "logs"));
        File.WriteAllText(Path.Combine(Old, "config.json"), "old");
        File.WriteAllText(Path.Combine(Old, "logs", "illuminase.log"), "old log");
        Directory.CreateDirectory(Path.Combine(New, "logs"));
        File.WriteAllText(Path.Combine(New, "logs", "illuminase.log"), "new log");

        Assert.True(LegacyDataMigration.MigrateIfNeeded(Old, New));

        Assert.Equal("new log", File.ReadAllText(Path.Combine(New, "logs", "illuminase.log")));
    }

    [Fact]
    public void Does_nothing_when_neither_folder_exists()
    {
        Assert.False(LegacyDataMigration.MigrateIfNeeded(Old, New));
        Assert.False(Directory.Exists(New));
    }
}
