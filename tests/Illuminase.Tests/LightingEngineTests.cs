using Illuminase.Core.Audio;
using Illuminase.Core.Colors;
using Illuminase.Core.Settings;
using Illuminase.Rendering;
using Xunit;

namespace Illuminase.Tests;

/// <summary>
/// The lighting engine holds all the behaviour that makes the light feel intentional, and it
/// is deliberately free of any GPU dependency so that behaviour can be driven with synthetic
/// audio and a fixed timestep.
/// </summary>
public class LightingEngineTests
{
    private const float Step = 1f / 60f;

    private static IlluminaseSettings Settings(
        AnimationMode animation = AnimationMode.Static,
        MusicSyncMode sync = MusicSyncMode.Off,
        IdleBehavior idle = IdleBehavior.KeepGlowing,
        double idleTimeout = 1.0) => IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with
            {
                Animation = animation,
                IdleBehavior = idle,
                IdleTimeoutSeconds = idleTimeout,
            },
            Music = IlluminaseSettings.Default.Music with { SyncMode = sync },
        };

    private static AudioSignal Loud(float level = 0.8f) => new()
    {
        Level = level,
        Bass = level,
        Mid = level * 0.5f,
        Treble = level * 0.4f,
        BeatIntensity = 0.5f,
        HasSignal = true,
    };

    private static LightingFrame Run(
        LightingEngine engine, IlluminaseSettings settings, AudioSignal audio, double seconds)
    {
        var frame = LightingFrame.Neutral;
        var steps = (int)(seconds / Step);
        for (var i = 0; i < steps; i++) frame = engine.Advance(settings, audio, Step, onBattery: false);
        return frame;
    }

    [Fact]
    public void Static_with_no_audio_settles_and_stops_requesting_frames()
    {
        // This is the mechanism behind the sub-2% idle CPU figure. If it regresses, the app
        // silently starts burning a core for a picture that never changes.
        var engine = new LightingEngine();
        Run(engine, Settings(), AudioSignal.Silent, seconds: 3);

        Assert.False(engine.NeedsContinuousRendering);
    }

    [Theory]
    [InlineData(AnimationMode.Breathing)]
    [InlineData(AnimationMode.Flow)]
    [InlineData(AnimationMode.Pulse)]
    [InlineData(AnimationMode.Rainbow)]
    public void Animated_modes_keep_requesting_frames(AnimationMode mode)
    {
        var engine = new LightingEngine();
        Run(engine, Settings(mode), AudioSignal.Silent, seconds: 3);

        Assert.True(engine.NeedsContinuousRendering);
    }

    [Fact]
    public void Breathing_never_reaches_zero()
    {
        // The light should breathe, not blink. A minimum well above zero is what separates
        // the two.
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Breathing);

        var minimum = float.MaxValue;
        for (var i = 0; i < 60 * 40; i++)
        {
            var frame = engine.Advance(settings, AudioSignal.Silent, Step, onBattery: false);
            minimum = MathF.Min(minimum, frame.Intensity);
        }

        Assert.True(minimum > 0.15f, $"Breathing dipped to {minimum:0.000}, which reads as a blink");
    }

    [Fact]
    public void Flow_advances_the_gradient_offset()
    {
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Flow);

        var first = Run(engine, settings, AudioSignal.Silent, seconds: 0.5);
        var later = Run(engine, settings, AudioSignal.Silent, seconds: 2.0);

        Assert.NotEqual(first.FlowOffset, later.FlowOffset);
        Assert.InRange(later.FlowOffset, 0f, 1f);
    }

    [Fact]
    public void Pulse_sync_scales_intensity_with_level()
    {
        var quiet = new LightingEngine();
        var loud = new LightingEngine();
        var settings = Settings(AnimationMode.Static, MusicSyncMode.Pulse);

        var quietFrame = Run(quiet, settings, Loud(0.05f), seconds: 2);
        var loudFrame = Run(loud, settings, Loud(1.0f), seconds: 2);

        Assert.True(loudFrame.Intensity > quietFrame.Intensity,
            $"Loud {loudFrame.Intensity:0.000} should exceed quiet {quietFrame.Intensity:0.000}");
    }

    [Fact]
    public void Spectrum_sync_sends_bass_to_the_bottom_and_treble_to_the_top()
    {
        // The mapping the brief specifies. Bass-heavy audio must brighten the bottom edge
        // more than the top.
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Static, MusicSyncMode.Spectrum);

        var bassHeavy = new AudioSignal
        {
            Level = 0.8f, Bass = 1.0f, Mid = 0.1f, Treble = 0.05f,
            BeatIntensity = 0f, HasSignal = true,
        };

        var frame = Run(engine, settings, bassHeavy, seconds: 3);

        Assert.True(frame.Edges.Bottom > frame.Edges.Top,
            $"Bottom {frame.Edges.Bottom:0.000} should exceed top {frame.Edges.Top:0.000} on bass-heavy audio");
        Assert.True(frame.Edges.Bottom > frame.Edges.Left);
    }

    [Fact]
    public void Spectrum_edges_return_to_neutral_when_the_music_stops()
    {
        // Otherwise one side of the screen stays permanently brighter after the track ends.
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Static, MusicSyncMode.Spectrum, idleTimeout: 60);

        Run(engine, settings, new AudioSignal
        {
            Level = 0.8f, Bass = 1f, Mid = 0.05f, Treble = 0.05f, HasSignal = true,
        }, seconds: 3);

        var after = Run(engine, settings, AudioSignal.Silent, seconds: 3);

        Assert.Equal(1f, after.Edges.Top, 0.05);
        Assert.Equal(1f, after.Edges.Bottom, 0.05);
    }

    [Fact]
    public void FadeOut_idle_behaviour_reaches_darkness()
    {
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Static, MusicSyncMode.Pulse, IdleBehavior.FadeOut, idleTimeout: 0.5);

        Run(engine, settings, Loud(), seconds: 1);
        var faded = Run(engine, settings, AudioSignal.Silent, seconds: 8);

        Assert.InRange(faded.Intensity, 0f, 0.05f);
    }

    [Fact]
    public void KeepGlowing_idle_behaviour_stays_lit()
    {
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Static, MusicSyncMode.Pulse, IdleBehavior.KeepGlowing, idleTimeout: 0.5);

        Run(engine, settings, Loud(), seconds: 1);
        var idle = Run(engine, settings, AudioSignal.Silent, seconds: 8);

        Assert.True(idle.Intensity > 0.1f, $"KeepGlowing went dark at {idle.Intensity:0.000}");
    }

    [Fact]
    public void Idle_transition_is_gradual_rather_than_a_cut()
    {
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Static, MusicSyncMode.Pulse, IdleBehavior.FadeOut, idleTimeout: 0.5);

        Run(engine, settings, Loud(), seconds: 1);

        var previous = engine.Advance(settings, AudioSignal.Silent, Step, onBattery: false).Intensity;
        var largestJump = 0f;

        for (var i = 0; i < 60 * 6; i++)
        {
            var current = engine.Advance(settings, AudioSignal.Silent, Step, onBattery: false).Intensity;
            largestJump = MathF.Max(largestJump, MathF.Abs(current - previous));
            previous = current;
        }

        Assert.True(largestJump < 0.05f, $"Idle transition jumped by {largestJump:0.000} in one frame");
    }

    [Fact]
    public void Master_intensity_fades_rather_than_cutting()
    {
        // Pausing from the tray should read as the light going out, not being switched off.
        var engine = new LightingEngine();
        var settings = Settings(AnimationMode.Static);

        Run(engine, settings, AudioSignal.Silent, seconds: 1);
        engine.TargetMasterIntensity = 0f;

        var immediate = engine.Advance(settings, AudioSignal.Silent, Step, onBattery: false);
        Assert.True(immediate.Intensity > 0.3f, "Pausing cut the light instead of fading it");

        var settled = Run(engine, settings, AudioSignal.Silent, seconds: 3);
        Assert.InRange(settled.Intensity, 0f, 0.02f);
    }

    [Fact]
    public void Battery_reduces_glow_when_optimisation_is_on()
    {
        var mains = new LightingEngine();
        var battery = new LightingEngine();
        var settings = Settings();

        LightingFrame Drive(LightingEngine engine, bool onBattery)
        {
            var frame = LightingFrame.Neutral;
            for (var i = 0; i < 180; i++) frame = engine.Advance(settings, AudioSignal.Silent, Step, onBattery);
            return frame;
        }

        Assert.True(Drive(battery, true).Glow < Drive(mains, false).Glow);
    }

    [Fact]
    public void Survives_an_absurd_time_step()
    {
        // A long stall - a sleep/wake, or a debugger break - must not make every follower
        // jump straight to its target or produce a NaN.
        var engine = new LightingEngine();
        var frame = engine.Advance(Settings(AnimationMode.Breathing), Loud(), 45f, onBattery: false);

        Assert.InRange(frame.Intensity, 0f, 1f);
        Assert.InRange(frame.Glow, 0f, 1f);
        Assert.False(float.IsNaN(frame.FlowOffset));
    }

    [Fact]
    public void Invalid_colour_strings_do_not_break_the_frame()
    {
        var engine = new LightingEngine();
        var settings = IlluminaseSettings.Default with
        {
            Lighting = IlluminaseSettings.Default.Lighting with
            {
                PrimaryColor = "not a colour",
                SecondaryColor = "",
            },
        };

        var frame = engine.Advance(settings, AudioSignal.Silent, Step, onBattery: false);

        Assert.InRange(frame.Primary.R, 0f, 1f);
        Assert.InRange(frame.Secondary.G, 0f, 1f);
    }

    // -- Media (album-art) colours -----------------------------------------------------
    // mediaPrimary/mediaSecondary are additive optional parameters so the 80+ cases above,
    // none of which pass them, must keep behaving exactly as before.

    [Fact]
    public void Null_media_colours_behave_identically_to_the_original_signature()
    {
        var settings = Settings();

        var withDefaultParams = Run(new LightingEngine(), settings, AudioSignal.Silent, seconds: 2);
        var withExplicitNulls = RunWithMedia(new LightingEngine(), settings, AudioSignal.Silent, seconds: 2, null, null);

        Assert.Equal(withDefaultParams.Primary, withExplicitNulls.Primary);
        Assert.Equal(withDefaultParams.Secondary, withExplicitNulls.Secondary);
    }

    [Fact]
    public void Media_colours_override_the_configured_hex_colours_once_settled()
    {
        var settings = Settings();
        var mediaPrimary = RgbColor.FromBytes(0x11, 0x22, 0x33);
        var mediaSecondary = RgbColor.FromBytes(0x44, 0x55, 0x66);

        var frame = RunWithMedia(
            new LightingEngine(), settings, AudioSignal.Silent, seconds: 5, mediaPrimary, mediaSecondary);

        Assert.InRange(frame.Primary.R, mediaPrimary.R - 0.01f, mediaPrimary.R + 0.01f);
        Assert.InRange(frame.Secondary.B, mediaSecondary.B - 0.01f, mediaSecondary.B + 0.01f);

        // Not the configured hex default it would have settled on without a media override.
        Assert.NotEqual(RgbColor.FromBytes(0x7C, 0x3A, 0xED), frame.Primary);
    }

    [Fact]
    public void Media_colours_ease_through_the_same_transition_rather_than_snapping()
    {
        var engine = new LightingEngine();
        var settings = Settings();

        // Establish a settled starting colour first, exactly as the app would on startup.
        Run(engine, settings, AudioSignal.Silent, seconds: 2);

        var mediaPrimary = RgbColor.FromBytes(0x00, 0xFF, 0x00);
        var firstFrame = engine.Advance(settings, AudioSignal.Silent, Step, onBattery: false, mediaPrimary, null);

        // One frame after the media colour appears, it must not have snapped there instantly -
        // the whole point of routing it through the same ColorTransition as a manual change.
        Assert.NotEqual(mediaPrimary, firstFrame.Primary);
    }

    private static LightingFrame RunWithMedia(
        LightingEngine engine, IlluminaseSettings settings, AudioSignal audio, double seconds,
        RgbColor? mediaPrimary, RgbColor? mediaSecondary)
    {
        var frame = LightingFrame.Neutral;
        var steps = (int)(seconds / Step);
        for (var i = 0; i < steps; i++)
            frame = engine.Advance(settings, audio, Step, onBattery: false, mediaPrimary, mediaSecondary);
        return frame;
    }
}
