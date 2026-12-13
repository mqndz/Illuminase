using Illuminase.Core.Displays;
using Illuminase.Core.Settings;
using Illuminase.Rendering;
using Xunit;

namespace Illuminase.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"illuminase-test-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        foreach (var suffix in new[] { "", ".tmp", ".corrupt" })
            if (File.Exists(_path + suffix)) File.Delete(_path + suffix);
    }

    [Fact]
    public void Missing_file_yields_defaults()
    {
        var store = new SettingsStore(_path);
        var settings = store.Load();

        Assert.Equal(IlluminaseSettings.Default.Lighting.PrimaryColor, settings.Lighting.PrimaryColor);
        Assert.True(settings.General.LightingEnabled);
    }

    [Fact]
    public void Round_trips_every_section()
    {
        var store = new SettingsStore(_path);
        var original = IlluminaseSettings.Default with
        {
            General = new GeneralSettings
            {
                LightingEnabled = false,
                LaunchAtStartup = true,
                FullscreenBehavior = FullscreenBehavior.PauseForGames,
                PauseOnLowBattery = true,
                LowBatteryThresholdPercent = 35,
            },
            Lighting = IlluminaseSettings.Default.Lighting with
            {
                PrimaryColor = "#112233",
                SecondaryColor = "#AABBCC",
                Glow = 0.42,
                Thickness = 0.17,
                Animation = AnimationMode.Rainbow,
                IdleBehavior = IdleBehavior.FadeOut,
            },
            Music = IlluminaseSettings.Default.Music with
            {
                SyncMode = MusicSyncMode.Spectrum,
                Sensitivity = 0.9,
                Style = VisualizerStyle.Spike,
                MotionDepth = 0.28,
                OverrideAlbumColors = true,
            },
            Display = new DisplaySettings
            {
                Target = DisplayTarget.Selected,
                SelectedDeviceName = @"\\.\DISPLAY2",
            },
            Performance = IlluminaseSettings.Default.Performance with
            {
                Quality = QualityLevel.High,
                FpsLimit = 144,
                GpuAcceleration = false,
            },
        };

        store.Save(original);
        var loaded = store.Load();

        Assert.False(loaded.General.LightingEnabled);
        Assert.Equal(FullscreenBehavior.PauseForGames, loaded.General.FullscreenBehavior);
        Assert.Equal(35, loaded.General.LowBatteryThresholdPercent);
        Assert.Equal("#112233", loaded.Lighting.PrimaryColor);
        Assert.Equal(AnimationMode.Rainbow, loaded.Lighting.Animation);
        Assert.Equal(IdleBehavior.FadeOut, loaded.Lighting.IdleBehavior);
        Assert.Equal(MusicSyncMode.Spectrum, loaded.Music.SyncMode);
        Assert.Equal(VisualizerStyle.Spike, loaded.Music.Style);
        Assert.Equal(0.28, loaded.Music.MotionDepth, 6);
        Assert.True(loaded.Music.OverrideAlbumColors);
        Assert.Equal(@"\\.\DISPLAY2", loaded.Display.SelectedDeviceName);
        Assert.Equal(QualityLevel.High, loaded.Performance.Quality);
        Assert.Equal(144, loaded.Performance.FpsLimit);
        Assert.False(loaded.Performance.GpuAcceleration);
    }

    [Fact]
    public void Enums_are_stored_by_name_so_reordering_is_safe()
    {
        var store = new SettingsStore(_path);
        store.Save(IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with { Animation = AnimationMode.Flow },
        });

        var json = File.ReadAllText(_path);
        Assert.Contains("\"Flow\"", json);
    }

    [Fact]
    public void A_section_that_is_present_keeps_the_defaults_of_keys_it_does_not_mention()
    {
        // The failure this guards against is quiet and general: a config written by an older
        // build has a section without a key that a later build added, and the loader hands back
        // 0 or false instead of the default the property declares. Adding any setting to an
        // existing section is enough to trigger it for every existing installation.
        //
        // The source-generated serialiser does exactly that, because it cannot assign init-only
        // properties after construction and so emits one object initialiser covering all of
        // them at once. Reading therefore goes through the reflection-based serialiser; see
        // JsonRead in SettingsStore.
        File.WriteAllText(_path,
            "{\n" +
            "  \"schemaVersion\": 1,\n" +
            "  \"music\": { \"syncMode\": \"FullReactive\", \"sensitivity\": 0.5 },\n" +
            "  \"lighting\": { \"glow\": 0.25 }\n" +
            "}\n");

        var loaded = new SettingsStore(_path).Load();

        // What the file did say.
        Assert.Equal(MusicSyncMode.FullReactive, loaded.Music.SyncMode);
        Assert.Equal(0.5, loaded.Music.Sensitivity, 6);
        Assert.Equal(0.25, loaded.Lighting.Glow, 6);

        // What it did not, including the two settings the visualiser added.
        Assert.Equal(VisualizerStyle.Hybrid, loaded.Music.Style);
        Assert.Equal(0.6, loaded.Music.MotionDepth, 6);
        Assert.Equal(0.55, loaded.Music.BeatSensitivity, 6);
        Assert.True(loaded.Music.UseAlbumArtColors);
        Assert.Equal(0.35, loaded.Lighting.Thickness, 6);
        Assert.Equal("#7C3AED", loaded.Lighting.PrimaryColor);
    }

    [Fact]
    public void Corrupt_file_falls_back_and_is_quarantined()

    {
        // A settings file that cannot be parsed must not stop an ambient light utility from
        // starting, and the unreadable original should be preserved rather than overwritten.
        File.WriteAllText(_path, "{ this is not json");

        var store = new SettingsStore(_path);
        var settings = store.Load();

        Assert.True(settings.General.LightingEnabled);
        Assert.True(File.Exists(_path + ".corrupt"));
    }

    [Fact]
    public void Empty_file_falls_back_to_defaults()
    {
        File.WriteAllText(_path, "");
        Assert.True(new SettingsStore(_path).Load().General.LightingEnabled);
    }

    [Fact]
    public void Unknown_fields_from_a_newer_version_are_ignored()
    {
        File.WriteAllText(_path, """
            {
              "schemaVersion": 99,
              "lighting": { "glow": 0.25, "somethingFromTheFuture": true },
              "totallyNewSection": { "x": 1 }
            }
            """);

        var loaded = new SettingsStore(_path).Load();

        Assert.Equal(0.25, loaded.Lighting.Glow, 0.001);
        Assert.True(loaded.General.LightingEnabled);   // absent section fell back to defaults
    }

    [Fact]
    public void Save_leaves_no_temporary_file_behind()
    {
        var store = new SettingsStore(_path);
        store.Save(IlluminaseSettings.Default);
        store.Save(IlluminaseSettings.Default);

        Assert.True(File.Exists(_path));
        Assert.False(File.Exists(_path + ".tmp"));
    }
}

public class SettingsValidationTests
{
    [Fact]
    public void Clamps_out_of_range_values()
    {
        var wild = IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with
            {
                Glow = 47,
                Thickness = -3,
                ColorBalance = 100,
                TransitionSeconds = 0,
                IdleTimeoutSeconds = 99999,
            },
            Music = IlluminaseSettings.Default.Music with { Sensitivity = -1, BeatSensitivity = 5 },
            Performance = IlluminaseSettings.Default.Performance with { FpsLimit = 100000, BatteryGlowScale = 0 },
            General = IlluminaseSettings.Default.General with { LowBatteryThresholdPercent = 300 },
        };

        var v = wild.Validated();

        Assert.InRange(v.Lighting.Glow, 0, 1);
        Assert.InRange(v.Lighting.Thickness, 0, 1);
        Assert.InRange(v.Lighting.ColorBalance, 0, 1);
        Assert.InRange(v.Lighting.TransitionSeconds, 0.05, 5);
        Assert.InRange(v.Lighting.IdleTimeoutSeconds, 0.5, 120);
        Assert.InRange(v.Music.Sensitivity, 0, 1);
        Assert.InRange(v.Music.BeatSensitivity, 0, 1);
        Assert.InRange(v.Performance.FpsLimit, 15, 240);
        Assert.InRange(v.Performance.BatteryGlowScale, 0.1, 1);
        Assert.InRange(v.General.LowBatteryThresholdPercent, 5, 95);
    }

    [Fact]
    public void Leaves_valid_values_untouched()
    {
        var settings = IlluminaseSettings.Default;
        Assert.Equal(settings, settings.Validated());
    }
}

public class DisplayTargetTests
{
    private static DisplayInfo Display(int index, string device, bool primary) => new()
    {
        DeviceName = device,
        FriendlyName = $"Monitor {index}",
        Bounds = new PixelRect((index - 1) * 1920, 0, 1920, 1200),
        WorkArea = new PixelRect((index - 1) * 1920, 0, 1920, 1128),
        DpiScale = 1.5,
        RefreshRate = 60,
        IsPrimary = primary,
        MonitorHandle = index,
        Index = index,
    };

    private static readonly DisplayInfo[] Two =
    [
        Display(1, @"\\.\DISPLAY1", primary: true),
        Display(2, @"\\.\DISPLAY2", primary: false),
    ];

    [Fact]
    public void PrimaryOnly_picks_the_primary()
    {
        var targets = DisplayEnumerator.ResolveTargets(Two, new DisplaySettings
        {
            Target = DisplayTarget.PrimaryOnly,
        });

        Assert.Single(targets);
        Assert.True(targets[0].IsPrimary);
    }

    [Fact]
    public void AllDisplays_returns_everything()
    {
        var targets = DisplayEnumerator.ResolveTargets(Two, new DisplaySettings
        {
            Target = DisplayTarget.AllDisplays,
        });

        Assert.Equal(2, targets.Count);
    }

    [Fact]
    public void Selected_picks_the_named_device()
    {
        var targets = DisplayEnumerator.ResolveTargets(Two, new DisplaySettings
        {
            Target = DisplayTarget.Selected,
            SelectedDeviceName = @"\\.\DISPLAY2",
        });

        Assert.Single(targets);
        Assert.Equal(@"\\.\DISPLAY2", targets[0].DeviceName);
    }

    [Fact]
    public void Selected_falls_back_to_primary_when_unplugged()
    {
        // The graceful-recovery rule: a monitor being unplugged must not leave the user with
        // no light at all, and must not destroy their stored preference either.
        var onlyPrimary = new[] { Two[0] };

        var targets = DisplayEnumerator.ResolveTargets(onlyPrimary, new DisplaySettings
        {
            Target = DisplayTarget.Selected,
            SelectedDeviceName = @"\\.\DISPLAY2",
        });

        Assert.Single(targets);
        Assert.True(targets[0].IsPrimary);
    }

    [Fact]
    public void No_displays_returns_empty_rather_than_throwing()
    {
        Assert.Empty(DisplayEnumerator.ResolveTargets([], new DisplaySettings()));
    }

    [Fact]
    public void Primary_falls_back_to_the_first_when_none_is_flagged()
    {
        var none = new[] { Display(1, @"\\.\DISPLAY1", primary: false) };
        Assert.Equal(@"\\.\DISPLAY1", DisplayEnumerator.Primary(none).DeviceName);
    }
}

public class ThicknessMappingTests
{
    [Theory]
    [InlineData(1200)]
    [InlineData(1080)]
    [InlineData(2160)]
    public void Is_monotonic_and_bounded(int shortEdge)
    {
        var previous = -1;
        for (var t = 0f; t <= 1.0001f; t += 0.02f)
        {
            var px = LightingFrame.ThicknessToPixels(t, shortEdge);

            Assert.True(px >= previous, $"Thickness went backwards at t={t}");
            Assert.InRange(px, 2, (int)(shortEdge * 0.49) + 1);
            previous = px;
        }
    }

    [Fact]
    public void Gives_the_thin_end_useful_resolution()
    {
        // A linear mapping would spend most of the slider in the wash region where a few
        // pixels are invisible. The curve should keep the lower half genuinely thin.
        var atHalf = LightingFrame.ThicknessToPixels(0.5f, 1200);
        var atMax = LightingFrame.ThicknessToPixels(1f, 1200);

        Assert.True(atHalf < atMax * 0.4,
            $"Midpoint {atHalf}px should be well under 40% of maximum {atMax}px");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Survives_a_degenerate_surface(int shortEdge)
    {
        // The settings preview is created at 1x1 and only sized once layout runs, so the
        // renderer really does ask for a thickness against a one-pixel edge. This used to
        // throw from Math.Clamp - minimum greater than maximum - on every frame until the
        // preview got its real size.
        for (var t = 0f; t <= 1f; t += 0.25f)
        {
            var px = LightingFrame.ThicknessToPixels(t, shortEdge);
            Assert.True(px >= 0, $"Negative thickness {px} at shortEdge={shortEdge}, t={t}");
        }
    }

    [Fact]
    public void Clamps_out_of_range_input()
    {
        Assert.Equal(
            LightingFrame.ThicknessToPixels(0f, 1200),
            LightingFrame.ThicknessToPixels(-5f, 1200));

        Assert.Equal(
            LightingFrame.ThicknessToPixels(1f, 1200),
            LightingFrame.ThicknessToPixels(9f, 1200));
    }
}
