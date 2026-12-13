using Illuminase.Core.Audio;
using Illuminase.Core.Colors;
using Illuminase.Core.Settings;

namespace Illuminase.Rendering;

/// <summary>
/// Turns settings plus an audio signal into a concrete <see cref="LightingFrame"/>, one
/// frame at a time.
///
/// All the behaviour that makes the light feel intentional lives here rather than in the
/// renderer: easing, animation phases, music response, idle transitions and battery
/// scaling. The renderer downstream is deliberately dumb, so everything interesting is
/// testable without a GPU by driving this class with synthetic audio and a fixed timestep.
///
/// Not thread-safe; it is owned by the render thread.
/// </summary>
public sealed class LightingEngine
{
    // Animation phases, each in turns (0..1) so that wrapping is a simple frac.
    private float _breathPhase;
    private float _flowPhase;
    private float _pulsePhase;
    private float _rainbowPhase;
    private float _timeSeconds;

    // Eased state. Every user-facing control goes through a follower so that dragging a
    // slider moves the light smoothly rather than snapping it frame to frame.
    private ColorTransition _primary = new(RgbColor.FromBytes(0x7C, 0x3A, 0xED));
    private ColorTransition _secondary = new(RgbColor.FromBytes(0x06, 0xB6, 0xD4));
    private SmoothValue _glow = new(0.7f, 0.12f);
    private SmoothValue _thickness = new(0.35f, 0.12f);
    private SmoothValue _balance = new(0.6f, 0.12f);
    private SmoothValue _masterIntensity = new(1f, 0.18f);

    // Idle tracking.
    private float _silenceSeconds;
    private SmoothValue _idleBlend = new(0f, 0.9f);

    // Per-edge gains, eased so that Spectrum mode does not judder between analysis frames.
    private SmoothValue _edgeTop = new(1f, 0.10f);
    private SmoothValue _edgeRight = new(1f, 0.10f);
    private SmoothValue _edgeBottom = new(1f, 0.10f);
    private SmoothValue _edgeLeft = new(1f, 0.10f);

    // The perimeter deformation. Owned here rather than by the renderer because deciding how
    // the light moves is policy, and policy lives in this class.
    private readonly PerimeterField _field = new();
    private StyleProfile _style = StyleProfile.Baseline;
    private bool _fieldActive;

    private bool _initialised;

    /// <summary>
    /// True when the last frame still had motion in it. The render loop uses this to skip
    /// presenting entirely when the light is static - the mechanism behind the sub-2% idle
    /// CPU target, since DWM keeps compositing the last presented frame for free.
    /// </summary>
    public bool NeedsContinuousRendering { get; private set; } = true;

    /// <summary>
    /// Global multiplier applied on top of everything else. Used for pausing (fullscreen,
    /// low battery, tray toggle) so that the light fades out rather than vanishing.
    /// </summary>
    public float TargetMasterIntensity { get; set; } = 1f;

    /// <summary>
    /// The master multiplier actually applied on the last frame, after easing. The settings
    /// preview divides it back out so that opening settings while paused still shows what
    /// the light looks like, rather than an alarming black rectangle.
    /// </summary>
    public float LastMasterIntensity { get; private set; } = 1f;

    /// <summary>
    /// Advances all animation state and produces the frame to draw.
    ///
    /// <paramref name="mediaPrimary"/>/<paramref name="mediaSecondary"/> override the
    /// hex-configured colours when supplied - the mechanism behind album-art colour
    /// extraction. They flow through the same easing below, so switching tracks crossfades
    /// exactly like a manual colour change rather than snapping.
    /// </summary>
    public LightingFrame Advance(
        IlluminaseSettings settings,
        AudioSignal audio,
        float deltaSeconds,
        bool onBattery,
        RgbColor? mediaPrimary = null,
        RgbColor? mediaSecondary = null)
    {
        deltaSeconds = Math.Clamp(deltaSeconds, 0f, 0.25f);   // survive a long stall sanely
        _timeSeconds += deltaSeconds;

        var lighting = settings.Lighting;
        var music = settings.Music;
        var perf = settings.Performance;

        // -- Colour ---------------------------------------------------------------------
        var targetPrimary = mediaPrimary ??
            RgbColor.ParseHexOrDefault(lighting.PrimaryColor, RgbColor.FromBytes(0x7C, 0x3A, 0xED));
        var targetSecondary = mediaSecondary ??
            RgbColor.ParseHexOrDefault(lighting.SecondaryColor, RgbColor.FromBytes(0x06, 0xB6, 0xD4));

        var tau = (float)lighting.TransitionSeconds;
        _primary.Tau = tau;
        _secondary.Tau = tau;

        if (!_initialised)
        {
            // First frame: snap rather than fade up from the previous defaults, so startup
            // does not look like a glitch.
            _primary.Snap(targetPrimary);
            _secondary.Snap(targetSecondary);
            _glow.Snap((float)lighting.Glow);
            _thickness.Snap((float)lighting.Thickness);
            _balance.Snap((float)lighting.ColorBalance);
            _initialised = true;
        }

        // -- Idle detection --------------------------------------------------------------
        // Silence and "no audio device at all" are deliberately the same case: both mean
        // no music is playing, and the user chose one behaviour for that.
        var musicActive = music.SyncMode != MusicSyncMode.Off && audio.HasSignal;

        if (musicActive) _silenceSeconds = 0f;
        else _silenceSeconds += deltaSeconds;

        var wantIdle = music.SyncMode != MusicSyncMode.Off &&
                       _silenceSeconds >= (float)lighting.IdleTimeoutSeconds;

        var idle = _idleBlend.Update(wantIdle ? 1f : 0f, deltaSeconds);

        // -- Animation phases ------------------------------------------------------------
        var speed = (float)lighting.AnimationSpeed;
        var effectiveAnimation = ResolveAnimation(lighting.IdleBehavior, lighting.Animation, idle);

        AdvancePhases(effectiveAnimation, speed, audio, musicActive, deltaSeconds);

        // -- Base values -----------------------------------------------------------------
        var glow = _glow.Update((float)lighting.Glow, deltaSeconds);
        var thickness = _thickness.Update((float)lighting.Thickness, deltaSeconds);
        var balance = _balance.Update((float)lighting.ColorBalance, deltaSeconds);

        var primary = _primary.Update(targetPrimary, deltaSeconds);
        var secondary = _secondary.Update(targetSecondary, deltaSeconds);

        // -- Animation contribution ------------------------------------------------------
        var intensity = 1f;
        var flowOffset = 0f;

        switch (effectiveAnimation)
        {
            case AnimationMode.Static:
                break;

            case AnimationMode.Breathing:
                // A sine that never reaches zero: the light should breathe, not blink.
                intensity *= 0.62f + 0.38f * (0.5f + 0.5f * MathF.Sin(_breathPhase * MathF.Tau));
                break;

            case AnimationMode.Flow:
                flowOffset = _flowPhase;
                break;

            case AnimationMode.Pulse:
                // Expand and contract by modulating glow rather than thickness, because
                // changing thickness rebuilds geometry and reshapes the window region.
                glow = Math.Clamp(glow * (0.72f + 0.28f * (0.5f + 0.5f * MathF.Sin(_pulsePhase * MathF.Tau))), 0f, 1f);
                break;

            case AnimationMode.Rainbow:
                primary = RotateHue(primary, _rainbowPhase);
                secondary = RotateHue(secondary, _rainbowPhase + 0.15f);
                flowOffset = _flowPhase;
                break;

            case AnimationMode.MusicReactive:
                // Motion comes entirely from the audio section below. With no signal this
                // holds steady, which is what the idle blend then fades away from.
                break;
        }

        // -- Music response ---------------------------------------------------------------
        var sensitivity = 0.35f + 1.3f * (float)music.Sensitivity;
        var syncOn = music.SyncMode != MusicSyncMode.Off;
        var edges = EdgeGains.Uniform;

        // Every music mode gets the baseline breath, so none of them can ever look frozen.
        // Only Full Reactive gets the audio-driven layers on top of it: the simple modes stay
        // literal, which is the whole reason someone would choose one of them instead.
        _style = music.SyncMode == MusicSyncMode.FullReactive
            ? StyleProfile.Resolve(music.Style, audio.SectionEnergy, audio.PhraseEnergy)
                .ScaledBy((float)music.MotionDepth)
            : StyleProfile.Baseline.ScaledBy((float)music.MotionDepth);

        if (musicActive)
        {
            var level = Math.Clamp(audio.Level * sensitivity, 0f, 1f);
            var beat = Math.Clamp(audio.BeatIntensity, 0f, 1f);
            var section = Math.Clamp(audio.SectionEnergy, 0f, 1f);
            var phrase = Math.Clamp(audio.PhraseEnergy, 0f, 1f);

            switch (music.SyncMode)
            {
                case MusicSyncMode.Pulse:
                    intensity *= 0.42f + 0.58f * level;
                    break;

                case MusicSyncMode.Beat:
                    // Hold a readable floor and add the beat on top, so quiet passages stay
                    // lit instead of going dark between hits.
                    intensity *= 0.55f + 0.45f * beat;
                    break;

                case MusicSyncMode.Spectrum:
                    edges = SpectrumEdges(audio, sensitivity, deltaSeconds);
                    intensity *= 0.5f + 0.5f * level;
                    break;

                case MusicSyncMode.FullReactive:
                    // Brightness follows the shape of the music rather than its loudness.
                    //
                    // Section energy carries most of the weight, so the average state stays
                    // restrained and a chorus genuinely reads brighter than a verse, while
                    // phrase energy supplies the peaks. Level still contributes, but only
                    // enough to keep the response immediate. Driving all of this from level
                    // alone is what made the old version behave like a meter.
                    edges = SpectrumEdges(audio, sensitivity, deltaSeconds);
                    intensity *= Math.Clamp(
                        0.40f + 0.26f * section + 0.20f * level + 0.24f * phrase, 0f, 1.05f);
                    glow = Math.Clamp(glow * (0.86f + 0.26f * section), 0f, 1f);
                    flowOffset = _flowPhase;
                    break;
            }
        }
        else
        {
            // Ease the per-edge gains back to neutral so leaving Spectrum mode, or the music
            // stopping, does not leave one side of the screen brighter than the others.
            edges = SpectrumEdges(AudioSignal.Silent, 1f, deltaSeconds);
        }

        // The field runs whenever music sync is on at all, silence included. That is what
        // keeps the edge alive through a quiet passage instead of freezing it until the next
        // loud one, and it is why the baseline layer inside the field is not derived from the
        // audio. With sync off the field is never touched, so a static glow still renders one
        // frame and then stops presenting entirely.
        _fieldActive = syncOn;
        if (_fieldActive)
            _field.Update(audio, _style, musicActive ? sensitivity : 0f, deltaSeconds);

        // -- Idle behaviour ---------------------------------------------------------------
        if (idle > 0.001f)
        {
            switch (lighting.IdleBehavior)
            {
                case IdleBehavior.KeepGlowing:
                    break;

                case IdleBehavior.FadeOut:
                    intensity *= 1f - idle;
                    break;

                case IdleBehavior.IdleAnimation:
                    // Cross-fade into a slow breath. Blending rather than switching is what
                    // keeps the transition from music to idle from reading as a cut.
                    var breath = 0.55f + 0.3f * (0.5f + 0.5f * MathF.Sin(_breathPhase * MathF.Tau));
                    intensity = intensity * (1f - idle) + breath * idle;
                    break;

                case IdleBehavior.Disable:
                    intensity *= 1f - idle;
                    break;
            }
        }

        // -- Battery scaling ----------------------------------------------------------------
        if (onBattery && perf.OptimizeForBattery)
            glow *= (float)perf.BatteryGlowScale;

        // -- Master (pause / fullscreen / tray toggle) --------------------------------------
        var master = _masterIntensity.Update(Math.Clamp(TargetMasterIntensity, 0f, 1f), deltaSeconds);
        LastMasterIntensity = master;
        intensity *= master;

        NeedsContinuousRendering = ComputeNeedsRendering(
            effectiveAnimation, musicActive, idle, wantIdle, lighting, master,
            targetPrimary, targetSecondary, Math.Clamp(intensity, 0f, 1f));

        return new LightingFrame
        {
            Primary = primary,
            Secondary = secondary,
            UseGradient = lighting.UseGradient,
            Balance = balance,
            Glow = Math.Clamp(glow, 0f, 1f),
            Thickness = Math.Clamp(thickness, 0f, 1f),
            Intensity = Math.Clamp(intensity, 0f, 1f),
            FlowOffset = flowOffset,
            Edges = edges,
            TimeSeconds = _timeSeconds,
            Quality = perf.Quality,

            Field = _fieldActive ? _field : null,
            FieldDisplacement = _fieldActive
                ? _style.DisplacementScale * PerimeterField.MaxDisplacement
                : 0f,
            FieldHighlight = _fieldActive ? _style.HighlightGain : 0f,

            // The wide ambient wash grows with the intensity of the passage and the tight
            // core with the energy of the phrase, so a big moment spreads further and bites
            // harder at the same time rather than simply turning up.
            AmbientWeight = _fieldActive ? 0.22f + 0.42f * Math.Clamp(audio.SectionEnergy, 0f, 1f) : 0f,
            CoreWeight = _fieldActive ? 0.28f + 0.40f * Math.Clamp(audio.PhraseEnergy, 0f, 1f) : 0f,
        };
    }

    /// <summary>
    /// Chooses which animation actually runs, accounting for the idle cross-fade. Once idle
    /// has taken over with the IdleAnimation behaviour, the configured animation stops
    /// driving the phases so that the breath is not fighting a flow underneath it.
    /// </summary>
    private static AnimationMode ResolveAnimation(IdleBehavior idleBehavior, AnimationMode configured, float idle)
        => idleBehavior == IdleBehavior.IdleAnimation && idle > 0.98f
            ? AnimationMode.Breathing
            : configured;

    private void AdvancePhases(
        AnimationMode mode, float speed01, AudioSignal audio, bool musicActive, float dt)
    {
        // Speed ranges are per-mode because the same cycles-per-second feels very different
        // as a brightness breath and as a colour travelling around a 6000-pixel perimeter.
        var breathHz = Lerp(0.045f, 0.32f, speed01);
        var flowHz = Lerp(0.012f, 0.22f, speed01);
        var pulseHz = Lerp(0.08f, 0.75f, speed01);
        var rainbowHz = Lerp(0.015f, 0.16f, speed01);

        _breathPhase = Frac(_breathPhase + breathHz * dt);
        _pulsePhase = Frac(_pulsePhase + pulseHz * dt);
        _rainbowPhase = Frac(_rainbowPhase + rainbowHz * dt);

        // In Full Reactive the gradient travels faster when the bass is heavier, which is
        // what makes the movement read as belonging to the music rather than running
        // alongside it.
        var flowRate = musicActive ? flowHz * (0.6f + 1.4f * audio.Bass) : flowHz;
        _flowPhase = Frac(_flowPhase + flowRate * dt);

        _ = mode;   // phases advance unconditionally; the mode selects which one is used
    }

    /// <summary>
    /// Maps frequency bands onto edges: bass to the bottom, treble to the top, mids to the
    /// sides, exactly as the brief specifies. The gains are eased because the analyser runs
    /// at about 50 Hz while the renderer runs at 60 or more, and stepping between analysis
    /// frames would be visible as a flicker.
    /// </summary>
    private EdgeGains SpectrumEdges(AudioSignal audio, float sensitivity, float dt)
    {
        const float floorGain = 0.35f;

        var bass = Math.Clamp(audio.Bass * sensitivity, 0f, 1f);
        var mid = Math.Clamp(audio.Mid * sensitivity, 0f, 1f);
        var treble = Math.Clamp(audio.Treble * sensitivity, 0f, 1f);

        var targetTop = audio.HasSignal ? floorGain + (1f - floorGain) * treble : 1f;
        var targetBottom = audio.HasSignal ? floorGain + (1f - floorGain) * bass : 1f;
        var targetSides = audio.HasSignal ? floorGain + (1f - floorGain) * mid : 1f;

        return new EdgeGains(
            _edgeTop.Update(targetTop, dt),
            _edgeRight.Update(targetSides, dt),
            _edgeBottom.Update(targetBottom, dt),
            _edgeLeft.Update(targetSides, dt));
    }

    private bool ComputeNeedsRendering(
        AnimationMode mode, bool musicActive, float idle, bool wantIdle,
        LightingSettings lighting, float master, RgbColor targetPrimaryRgb, RgbColor targetSecondaryRgb,
        float intensity)
    {
        // Anything still in motion, or still easing toward a target, needs more frames.
        if (mode != AnimationMode.Static) return true;
        if (musicActive) return true;

        // The perimeter field is always drifting, so while it is driving anything visible
        // there is a new frame to draw every refresh. Gated on the frame actually being
        // visible: once idle has faded the light to nothing there is no point animating a
        // shape nobody can see, and that gate is what preserves the near-zero idle cost.
        if (_fieldActive && intensity > 0.002f) return true;

        // Mid-transition into or out of idle.
        if (MathF.Abs(idle - (wantIdle ? 1f : 0f)) > 0.002f) return true;

        // Mid-transition on any user control or the master fade.
        if (!_glow.HasSettled((float)lighting.Glow)) return true;
        if (!_thickness.HasSettled((float)lighting.Thickness)) return true;
        if (!_balance.HasSettled((float)lighting.ColorBalance)) return true;
        if (MathF.Abs(master - TargetMasterIntensity) > 0.002f) return true;

        // Colour crossfades: compare in Oklab, where a just-noticeable difference is
        // roughly uniform, so the threshold means the same thing for every hue. Compared
        // against whatever target actually fed Advance this frame - the configured hex
        // colour, or an album-art colour when one is overriding it - so a settled album
        // colour reads as settled instead of perpetually chasing the unused hex value.
        var targetPrimary = Oklab.FromRgb(targetPrimaryRgb);
        var currentPrimary = _primary.CurrentLab;
        if (LabDistance(targetPrimary, currentPrimary) > 0.002f) return true;

        var targetSecondary = Oklab.FromRgb(targetSecondaryRgb);
        if (LabDistance(targetSecondary, _secondary.CurrentLab) > 0.002f) return true;

        return false;
    }

    /// <summary>
    /// Rotates a colour around the Oklab hue circle. Used by Rainbow mode, and correct in a
    /// way that rotating HSV hue is not: it preserves perceived lightness, so the sweep does
    /// not visibly brighten through yellow and darken through blue.
    /// </summary>
    private static RgbColor RotateHue(RgbColor color, float turns)
    {
        var lab = Oklab.FromRgb(color);
        var chroma = lab.Chroma;
        if (chroma < 1e-4f) return color;   // grey has no hue to rotate

        var hue = lab.Hue + turns * MathF.Tau;
        return Oklab.ToRgb(new OklabColor(lab.L, chroma * MathF.Cos(hue), chroma * MathF.Sin(hue)));
    }

    private static float LabDistance(OklabColor a, OklabColor b)
    {
        var dl = a.L - b.L;
        var da = a.A - b.A;
        var db = a.B - b.B;
        return MathF.Sqrt(dl * dl + da * da + db * db);
    }

    private static float Frac(float v) => v - MathF.Floor(v);
    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    /// <summary>Resets easing state, used when settings are reset or a profile is switched.</summary>
    public void Reset()
    {
        _initialised = false;
        _silenceSeconds = 0f;
        _idleBlend.Snap(0f);
        _masterIntensity.Snap(TargetMasterIntensity);
        _field.Reset();
        _style = StyleProfile.Baseline;
        _fieldActive = false;
        NeedsContinuousRendering = true;
    }
}
