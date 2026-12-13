using Illuminase.Core.Settings;

namespace Illuminase.Rendering;

/// <summary>
/// The complete set of weights that define how one visualiser style behaves.
///
/// The point of collecting them here is that a style is a *different set of numbers*, not a
/// different filter over the same animation. Flow and Spike run identical code and look
/// nothing alike, because the weights below change which frequency band leads, how sharp and
/// how wide a transient impact is, how fast it travels and how much noise rides on top.
///
/// Every field is a plain multiplier, so styles can be interpolated. That is what Hybrid is.
/// </summary>
public readonly record struct StyleProfile
{
    /// <summary>How strongly bass drives the broad, slow perimeter swell.</summary>
    public required float BassWeight { get; init; }

    /// <summary>How strongly mids drive the travelling waveform.</summary>
    public required float MidWeight { get; init; }

    /// <summary>How strongly treble drives fine surface detail.</summary>
    public required float HighWeight { get; init; }

    /// <summary>Amplitude of a transient impact, before phrase energy scales it.</summary>
    public required float TransientGain { get; init; }

    /// <summary>Half-width of an impact as a fraction of the perimeter. Small is spiky.</summary>
    public required float ImpactWidth { get; init; }

    /// <summary>
    /// Exponent on the raised-cosine profile of an impact. 1 is a soft hump; higher pulls the
    /// shoulders in and leaves a point, which is what separates a spike from a swell without
    /// introducing a discontinuity anywhere.
    /// </summary>
    public required float ImpactSharpness { get; init; }

    /// <summary>How fast an impact travels around the perimeter, in turns per second.</summary>
    public required float ImpactTravelSpeed { get; init; }

    /// <summary>How long an impact takes to fade, as a time constant.</summary>
    public required float ImpactDecaySeconds { get; init; }

    /// <summary>Amplitude of the high-frequency noise layer.</summary>
    public required float NoiseAmount { get; init; }

    /// <summary>Overall scale on the final displacement, as a fraction of the hard maximum.</summary>
    public required float DisplacementScale { get; init; }

    /// <summary>Scale on the always-on procedural breath. Never zero; see PerimeterField.</summary>
    public required float BaselineMotion { get; init; }

    /// <summary>How brightly a transient lights the very edge, on top of the displacement.</summary>
    public required float HighlightGain { get; init; }

    /// <summary>
    /// Liquid light. Bass-led, very wide soft impacts that barely read as impacts at all, and
    /// almost no noise. Built for ambient, chill, acoustic and anything slow.
    /// </summary>
    public static readonly StyleProfile Flow = new()
    {
        BassWeight = 1.00f,
        MidWeight = 0.45f,
        HighWeight = 0.10f,
        TransientGain = 0.35f,
        ImpactWidth = 0.160f,
        ImpactSharpness = 1.0f,
        ImpactTravelSpeed = 0.10f,
        ImpactDecaySeconds = 0.85f,
        NoiseAmount = 0.03f,
        DisplacementScale = 0.75f,
        BaselineMotion = 1.00f,
        HighlightGain = 0.35f,
    };

    /// <summary>Mid-led, clearly rhythmic, visible peaks that still resolve as a curve.</summary>
    public static readonly StyleProfile Wave = new()
    {
        BassWeight = 0.55f,
        MidWeight = 1.00f,
        HighWeight = 0.40f,
        TransientGain = 0.65f,
        ImpactWidth = 0.085f,
        ImpactSharpness = 1.6f,
        ImpactTravelSpeed = 0.22f,
        ImpactDecaySeconds = 0.65f,
        NoiseAmount = 0.10f,
        DisplacementScale = 0.90f,
        BaselineMotion = 0.80f,
        HighlightGain = 0.60f,
    };

    /// <summary>
    /// Percussive. Narrow, sharp, fast-travelling impacts and real high-frequency detail.
    ///
    /// What keeps this from reading as an equaliser is that the spikes are still part of one
    /// continuous edge: they deform the inner boundary of the band rather than being drawn as
    /// separate elements, and the width floor in PerimeterField stops them ever getting
    /// narrow enough to look like bars.
    /// </summary>
    public static readonly StyleProfile Spike = new()
    {
        BassWeight = 0.50f,
        MidWeight = 0.85f,
        HighWeight = 1.00f,
        TransientGain = 1.00f,
        ImpactWidth = 0.038f,
        ImpactSharpness = 3.2f,
        ImpactTravelSpeed = 0.38f,
        ImpactDecaySeconds = 0.45f,
        NoiseAmount = 0.32f,
        DisplacementScale = 1.00f,
        BaselineMotion = 0.60f,
        HighlightGain = 1.00f,
    };

    /// <summary>
    /// Everything audio-driven set to zero. Used by the simple sync modes, which get the
    /// baseline breath and nothing else, so that no mode ever looks completely frozen.
    /// </summary>
    public static readonly StyleProfile Baseline = new()
    {
        BassWeight = 0f,
        MidWeight = 0f,
        HighWeight = 0f,
        TransientGain = 0f,
        ImpactWidth = 0.12f,
        ImpactSharpness = 1.0f,
        ImpactTravelSpeed = 0.10f,
        ImpactDecaySeconds = 0.6f,
        NoiseAmount = 0f,
        DisplacementScale = 0.5f,
        BaselineMotion = 1.0f,
        HighlightGain = 0f,
    };

    /// <summary>
    /// Resolves a style to its weights.
    ///
    /// Hybrid is deliberately not a fourth row of constants. It slides Flow toward Wave as the
    /// music gets more intense over seconds, and then toward Spike as phrase energy builds
    /// over the last second, which is exactly the behaviour asked of it: flowing normally,
    /// waveform-like on a moderate beat, sharp on a real impact. Being a real interpolation
    /// rather than a switch is what stops the transitions reading as mode changes.
    /// </summary>
    public static StyleProfile Resolve(VisualizerStyle style, float sectionEnergy, float phraseEnergy)
        => style switch
        {
            VisualizerStyle.Flow => Flow,
            VisualizerStyle.Wave => Wave,
            VisualizerStyle.Spike => Spike,
            _ => Lerp(
                Lerp(Flow, Wave, Smoothstep(0.15f, 0.65f, sectionEnergy)),
                Spike,
                Smoothstep(0.25f, 0.85f, phraseEnergy)),
        };

    public static StyleProfile Lerp(in StyleProfile a, in StyleProfile b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new StyleProfile
        {
            BassWeight = L(a.BassWeight, b.BassWeight, t),
            MidWeight = L(a.MidWeight, b.MidWeight, t),
            HighWeight = L(a.HighWeight, b.HighWeight, t),
            TransientGain = L(a.TransientGain, b.TransientGain, t),
            ImpactWidth = L(a.ImpactWidth, b.ImpactWidth, t),
            ImpactSharpness = L(a.ImpactSharpness, b.ImpactSharpness, t),
            ImpactTravelSpeed = L(a.ImpactTravelSpeed, b.ImpactTravelSpeed, t),
            ImpactDecaySeconds = L(a.ImpactDecaySeconds, b.ImpactDecaySeconds, t),
            NoiseAmount = L(a.NoiseAmount, b.NoiseAmount, t),
            DisplacementScale = L(a.DisplacementScale, b.DisplacementScale, t),
            BaselineMotion = L(a.BaselineMotion, b.BaselineMotion, t),
            HighlightGain = L(a.HighlightGain, b.HighlightGain, t),
        };
    }

    /// <summary>
    /// Scales everything that produces visible movement, leaving the shape of the motion
    /// alone. This is how the Motion depth control pulls the whole effect back without
    /// turning a spiky style into a flowing one on the way down.
    /// </summary>
    public StyleProfile ScaledBy(float depth) => this with
    {
        DisplacementScale = DisplacementScale * depth,
        HighlightGain = HighlightGain * depth,
    };

    private static float L(float a, float b, float t) => a + (b - a) * t;

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
