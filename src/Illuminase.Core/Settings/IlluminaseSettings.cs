using System.Text.Json.Serialization;

namespace Illuminase.Core.Settings;

// -- Enumerations ---------------------------------------------------------------------
// Serialised by name, so reordering or inserting members does not silently change a saved
// configuration into a different setting.

[JsonConverter(typeof(JsonStringEnumConverter<AnimationMode>))]
public enum AnimationMode
{
    /// <summary>No motion at all. The cheapest mode: renders once and then stops presenting.</summary>
    Static,
    /// <summary>Slow continuous rise and fall of intensity.</summary>
    Breathing,
    /// <summary>The gradient travels around the perimeter.</summary>
    Flow,
    /// <summary>The light expands and contracts.</summary>
    Pulse,
    /// <summary>Hue sweeps continuously around the wheel.</summary>
    Rainbow,
    /// <summary>Motion is driven entirely by the audio analyser.</summary>
    MusicReactive,
}

[JsonConverter(typeof(JsonStringEnumConverter<MusicSyncMode>))]
public enum MusicSyncMode
{
    /// <summary>Audio capture is not started at all.</summary>
    Off,
    /// <summary>Overall level drives glow intensity.</summary>
    Pulse,
    /// <summary>Detected beats fire a pulse envelope.</summary>
    Beat,
    /// <summary>Frequency bands drive different edges: bass bottom, mid sides, treble top.</summary>
    Spectrum,
    /// <summary>Everything at once - level, beats, bands, and gradient movement.</summary>
    FullReactive,
}

[JsonConverter(typeof(JsonStringEnumConverter<VisualizerStyle>))]
public enum VisualizerStyle
{
    /// <summary>Liquid light. Large, slow, low-frequency movement with almost no sharpness.</summary>
    Flow,
    /// <summary>An elegant waveform wrapped around the display. Mid-frequency led, clearly rhythmic.</summary>
    Wave,
    /// <summary>Sharp irregular peaks driven hard by percussion. Energetic without becoming an equaliser.</summary>
    Spike,
    /// <summary>Adaptive. Flowing when the music is calm, waveform on a beat, spiky on a real impact.</summary>
    Hybrid,
}

[JsonConverter(typeof(JsonStringEnumConverter<IdleBehavior>))]
public enum IdleBehavior
{
    /// <summary>Hold the current light exactly as it is.</summary>
    KeepGlowing,
    /// <summary>Fade smoothly to nothing, but stay running.</summary>
    FadeOut,
    /// <summary>Cross-fade into a slow breathing animation.</summary>
    IdleAnimation,
    /// <summary>Turn the overlay off until audio returns.</summary>
    Disable,
}

[JsonConverter(typeof(JsonStringEnumConverter<DisplayTarget>))]
public enum DisplayTarget
{
    PrimaryOnly,
    Selected,
    AllDisplays,
}

[JsonConverter(typeof(JsonStringEnumConverter<FullscreenBehavior>))]
public enum FullscreenBehavior
{
    Never,
    PauseForFullscreen,
    PauseForGames,
}

[JsonConverter(typeof(JsonStringEnumConverter<QualityLevel>))]
public enum QualityLevel
{
    /// <summary>Fewer gradient steps and a cheaper falloff. For very weak integrated GPUs.</summary>
    Low,
    Balanced,
    /// <summary>Full-precision falloff and dithering to remove banding on large washes.</summary>
    High,
}

// -- Settings sections ----------------------------------------------------------------

public sealed record GeneralSettings
{
    public bool LightingEnabled { get; init; } = true;
    public bool LaunchAtStartup { get; init; }
    public FullscreenBehavior FullscreenBehavior { get; init; } = FullscreenBehavior.PauseForFullscreen;
    public bool PauseOnLowBattery { get; init; }
    public int LowBatteryThresholdPercent { get; init; } = 20;

    /// <summary>
    /// When true, the UI's spring overshoot, magnetic follow, hover-reveal expansion and the
    /// notch's liquid morph all collapse to a quick simple fade instead - see
    /// Illuminase.App.Motion.MotionPreferences. Does not touch playback, lighting, or any other
    /// functional behaviour; purely a motion-accessibility preference.
    /// </summary>
    public bool ReducedMotion { get; init; }
}

public sealed record LightingSettings
{
    /// <summary>False renders the primary colour alone; true blends primary into secondary.</summary>
    public bool UseGradient { get; init; } = true;

    public string PrimaryColor { get; init; } = "#7C3AED";
    public string SecondaryColor { get; init; } = "#06B6D4";

    /// <summary>
    /// Weight of the primary colour across the perimeter, 0..1. The reference product shows
    /// a 60/40 split as its example, which is 0.6 here.
    /// </summary>
    public double ColorBalance { get; init; } = 0.6;

    /// <summary>Opacity, falloff softness and reach, combined into one 0..1 control.</summary>
    public double Glow { get; init; } = 0.7;

    /// <summary>How far the band extends inward, 0..1. Mapped to pixels against the short screen edge.</summary>
    public double Thickness { get; init; } = 0.35;

    public AnimationMode Animation { get; init; } = AnimationMode.Breathing;

    /// <summary>0..1, mapped to a per-mode range of cycles per second.</summary>
    public double AnimationSpeed { get; init; } = 0.45;

    /// <summary>Time constant for colour crossfades, in seconds.</summary>
    public double TransitionSeconds { get; init; } = 0.6;

    public IdleBehavior IdleBehavior { get; init; } = IdleBehavior.IdleAnimation;

    /// <summary>Silence for this long before idle behaviour engages.</summary>
    public double IdleTimeoutSeconds { get; init; } = 5.0;
}

public sealed record MusicSettings
{
    public MusicSyncMode SyncMode { get; init; } = MusicSyncMode.FullReactive;

    /// <summary>0..1. Scales the analysed level before it drives anything.</summary>
    public double Sensitivity { get; init; } = 0.6;

    /// <summary>0..1. Higher makes the beat detector fire more readily.</summary>
    public double BeatSensitivity { get; init; } = 0.55;

    /// <summary>
    /// Which visualiser behaviour Full Reactive uses. Not a cosmetic filter: each style is a
    /// different set of weights over the frequency bands, transient response and noise, so
    /// they genuinely move differently. See StyleProfile.
    /// </summary>
    public VisualizerStyle Style { get; init; } = VisualizerStyle.Hybrid;

    /// <summary>
    /// 0..1. How far the edge is allowed to deform. The glow has to stay secondary to
    /// whatever is on screen, so this exists to pull the whole effect back rather than
    /// forcing a choice between "expressive" and "distracting".
    /// </summary>
    public double MotionDepth { get; init; } = 0.6;

    /// <summary>Follow the palette of the currently playing album artwork when available.</summary>
    public bool UseAlbumArtColors { get; init; } = true;

    /// <summary>Force the manual colours even when artwork colours are available.</summary>
    public bool OverrideAlbumColors { get; init; }

    /// <summary>
    /// Shows a small always-on-top now-playing window with artwork and transport controls.
    /// Off by default: an always-on-top HUD is a bigger UX commitment than a settings-page
    /// section, and should not surprise anyone who never asked for it.
    /// </summary>
    public bool ShowNowPlayingCard { get; init; }
}

public sealed record DisplaySettings
{
    public DisplayTarget Target { get; init; } = DisplayTarget.PrimaryOnly;

    /// <summary>
    /// Win32 device name, for example <c>\\.\DISPLAY2</c>. Stored rather than an index
    /// because indices shuffle when a monitor is unplugged.
    /// </summary>
    public string? SelectedDeviceName { get; init; }
}

public sealed record PerformanceSettings
{
    public QualityLevel Quality { get; init; } = QualityLevel.Balanced;
    public int FpsLimit { get; init; } = 60;
    public int BatteryFpsLimit { get; init; } = 30;

    /// <summary>Drop to the battery FPS and glow scale automatically when unplugged.</summary>
    public bool OptimizeForBattery { get; init; } = true;

    /// <summary>Glow multiplier applied while on battery.</summary>
    public double BatteryGlowScale { get; init; } = 0.7;

    /// <summary>
    /// Off falls back to the WARP software rasteriser. Present as an escape hatch for
    /// broken drivers; it is genuinely slower and the UI says so.
    /// </summary>
    public bool GpuAcceleration { get; init; } = true;
}

// -- Root -----------------------------------------------------------------------------

public sealed record IlluminaseSettings
{
    /// <summary>Bumped when a migration is needed. Unknown future versions load on a best-effort basis.</summary>
    public int SchemaVersion { get; init; } = 1;

    public GeneralSettings General { get; init; } = new();
    public LightingSettings Lighting { get; init; } = new();
    public MusicSettings Music { get; init; } = new();
    public DisplaySettings Display { get; init; } = new();
    public PerformanceSettings Performance { get; init; } = new();

    /// <summary>Name of the active profile, or null when running the unnamed default configuration.</summary>
    public string? ActiveProfile { get; init; }

    public static IlluminaseSettings Default => new();

    /// <summary>
    /// Clamps every numeric field into its valid range and restores any missing section.
    ///
    /// Applied after loading so a hand-edited or partial config.json produces a usable app
    /// rather than a broken renderer, and after profile import for the same reason.
    ///
    /// The null coalescing is load-bearing despite the non-nullable declarations above.
    /// System.Text.Json will happily assign null to a section when the JSON contains an
    /// explicit <c>"lighting": null</c>, or when a section is absent in some deserialisation
    /// paths - and a config written by a future version, or by hand, can do exactly that.
    /// Without this, loading such a file threw a NullReferenceException and the whole
    /// configuration was quarantined and replaced with defaults.
    /// </summary>
    public IlluminaseSettings Validated()
    {
        // Bind each section to a local first. Reading the property again inside the `with`
        // expressions would dereference the original, null one and defeat the guard.
        var general = General ?? new GeneralSettings();
        var lighting = Lighting ?? new LightingSettings();
        var music = Music ?? new MusicSettings();
        var display = Display ?? new DisplaySettings();
        var performance = Performance ?? new PerformanceSettings();

        return this with
        {
            General = general with
            {
                LowBatteryThresholdPercent = Math.Clamp(general.LowBatteryThresholdPercent, 5, 95),
            },

            Lighting = lighting with
            {
                PrimaryColor = string.IsNullOrWhiteSpace(lighting.PrimaryColor)
                    ? "#7C3AED" : lighting.PrimaryColor,
                SecondaryColor = string.IsNullOrWhiteSpace(lighting.SecondaryColor)
                    ? "#06B6D4" : lighting.SecondaryColor,
                ColorBalance = Math.Clamp(lighting.ColorBalance, 0d, 1d),
                Glow = Math.Clamp(lighting.Glow, 0d, 1d),
                Thickness = Math.Clamp(lighting.Thickness, 0d, 1d),
                AnimationSpeed = Math.Clamp(lighting.AnimationSpeed, 0d, 1d),
                TransitionSeconds = Math.Clamp(lighting.TransitionSeconds, 0.05d, 5d),
                IdleTimeoutSeconds = Math.Clamp(lighting.IdleTimeoutSeconds, 0.5d, 120d),
            },

            Music = music with
            {
                Sensitivity = Math.Clamp(music.Sensitivity, 0d, 1d),
                BeatSensitivity = Math.Clamp(music.BeatSensitivity, 0d, 1d),
                MotionDepth = Math.Clamp(music.MotionDepth, 0d, 1d),
            },

            Display = display,

            Performance = performance with
            {
                FpsLimit = Math.Clamp(performance.FpsLimit, 15, 240),
                BatteryFpsLimit = Math.Clamp(performance.BatteryFpsLimit, 15, 240),
                BatteryGlowScale = Math.Clamp(performance.BatteryGlowScale, 0.1d, 1d),
            },
        };
    }
}
