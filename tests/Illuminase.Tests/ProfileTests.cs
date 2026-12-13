using Illuminase.Core.Settings;
using Xunit;

namespace Illuminase.Tests;

public class IlluminaseProfileTests
{
    [Fact]
    public void FromSettings_and_ApplyTo_round_trip_every_bundled_section()
    {
        var settings = IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with { PrimaryColor = "#112233", Glow = 0.42 },
            Music = IlluminaseSettings.Default.Music with { SyncMode = MusicSyncMode.Spectrum },
            Display = new DisplaySettings { Target = DisplayTarget.Selected, SelectedDeviceName = @"\\.\DISPLAY2" },
            Performance = IlluminaseSettings.Default.Performance with { FpsLimit = 144 },
            General = IlluminaseSettings.Default.General with { LaunchAtStartup = true },
        };

        var profile = IlluminaseProfile.FromSettings("Test Profile", settings);
        var applied = profile.ApplyTo(IlluminaseSettings.Default);

        Assert.Equal("#112233", applied.Lighting.PrimaryColor);
        Assert.Equal(0.42, applied.Lighting.Glow);
        Assert.Equal(MusicSyncMode.Spectrum, applied.Music.SyncMode);
        Assert.Equal(DisplayTarget.Selected, applied.Display.Target);
        Assert.Equal(144, applied.Performance.FpsLimit);
        Assert.Equal("Test Profile", applied.ActiveProfile);

        // General is deliberately not part of a profile - a machine/user preference, not a look.
        Assert.False(applied.General.LaunchAtStartup);
    }
}

public class ProfileStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"illuminase-profiles-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        var store = new ProfileStore(_directory);
        var profile = new IlluminaseProfile
        {
            Name = "Chill",
            Lighting = new LightingSettings { PrimaryColor = "#AABBCC" },
        };

        store.Save(profile);
        var loaded = store.Load("Chill");

        Assert.NotNull(loaded);
        Assert.Equal("#AABBCC", loaded!.Lighting.PrimaryColor);
    }

    [Fact]
    public void List_names_reflects_saved_profiles()
    {
        var store = new ProfileStore(_directory);
        store.Save(new IlluminaseProfile { Name = "Work" });
        store.Save(new IlluminaseProfile { Name = "Gaming" });

        var names = store.ListNames();

        Assert.Contains("Work", names);
        Assert.Contains("Gaming", names);
        Assert.Equal(2, names.Count);
    }

    [Fact]
    public void Delete_removes_the_profile()
    {
        var store = new ProfileStore(_directory);
        store.Save(new IlluminaseProfile { Name = "Temp" });

        store.Delete("Temp");

        Assert.False(store.Exists("Temp"));
        Assert.Null(store.Load("Temp"));
    }

    [Fact]
    public void Name_with_invalid_filename_characters_round_trips_through_the_sanitiser()
    {
        var store = new ProfileStore(_directory);
        const string name = "Chill / Work?";

        store.Save(new IlluminaseProfile { Name = name });

        Assert.Contains(name, store.ListNames());
        Assert.NotNull(store.Load(name));
    }

    [Fact]
    public void Missing_profile_loads_as_null_rather_than_throwing()
    {
        var store = new ProfileStore(_directory);
        Assert.Null(store.Load("Does not exist"));
    }

    [Fact]
    public void SeedDefaultsIfEmpty_writes_the_five_named_profiles_exactly_once()
    {
        var store = new ProfileStore(_directory);

        store.SeedDefaultsIfEmpty();
        var namesAfterFirstSeed = store.ListNames();

        Assert.Equal(["Chill", "Gaming", "Minimal", "Spotify", "Work"], namesAfterFirstSeed);

        // A user edit must survive a second call - SeedDefaultsIfEmpty only acts when the
        // profile directory is genuinely empty.
        store.Save(new IlluminaseProfile { Name = "Work", Lighting = new LightingSettings { PrimaryColor = "#FFFFFF" } });
        store.SeedDefaultsIfEmpty();

        Assert.Equal("#FFFFFF", store.Load("Work")!.Lighting.PrimaryColor);
        Assert.Equal(5, store.ListNames().Count);
    }
}
