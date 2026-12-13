using Illuminase.Core.Audio;
using Illuminase.Core.Colors;

namespace Illuminase.Rendering;

/// <summary>
/// The shape of the light around the perimeter, sampled at a fixed number of points.
///
/// This is the piece that was missing. Everything upstream of it resolves the music down to a
/// handful of scalars, and a handful of scalars can only make a border brighter or dimmer.
/// A field indexed by position around the edge can make it *move*, and move differently in
/// different places at the same instant, which is the whole difference between a light that
/// pulses and a light that appears to be listening.
///
/// Two values per sample:
///
///   displacement   how far the inner boundary of the band pushes toward the centre of the
///                  screen, as a signed fraction. The outer boundary is the physical screen
///                  edge and cannot move, so all deformation is inward.
///   highlight      a short-lived local brightening that hugs the very edge, used only by
///                  transient impacts.
///
/// Five layers sum into the displacement, and no two of them share a period, so the result
/// never settles into a visible loop:
///
///   1  baseline breath      always on, tiny, audio-independent
///   2  bass swell           broad travelling swell, low arc harmonics
///   3  mid waveform         the travelling waveform, mid arc harmonics
///   4  high detail          fine ripple, high arc harmonics, smoothed per sample
///   5  impacts              discrete transient events that travel and decay
///
/// Every spatial component uses an *integer* number of cycles around the perimeter. That is
/// not decoration: the arc parameter wraps from 1 back to 0 at the top-left corner, and a
/// non-integer harmonic would leave a step there that reads as a permanent notch in the light.
/// Time rates are deliberately irrational relative to each other instead, which is where the
/// non-repeating quality comes from.
///
/// Not thread-safe; owned by the render thread through <see cref="LightingEngine"/>.
/// </summary>
public sealed class PerimeterField
{
    /// <summary>
    /// Points sampled around the perimeter. 256 puts the samples about 24 px apart on a
    /// 1920x1200 display, which is far below anything the eye can resolve as faceting once
    /// the GPU has interpolated between them and the falloff has softened the result.
    /// </summary>
    public const int SampleCount = 256;

    /// <summary>
    /// The largest fraction of the base band depth that displacement may ever add.
    ///
    /// This is a hard contract with the renderer, not a tuning value: GlowSurface builds its
    /// perimeter quads at (1 + MaxDisplacement) times the band depth so that displaced pixels
    /// have geometry to be rasterised into. Raising it here without raising the headroom
    /// there clips the peaks flat.
    /// </summary>
    public const float MaxDisplacement = 0.55f;

    /// <summary>Amplitude of the always-on breath, as a fraction of the band depth.</summary>
    private const float BaselineAmplitude = 0.085f;

    /// <summary>
    /// How quickly an impact reaches full size.
    ///
    /// Not zero. A percussive hit is close enough to instantaneous that the temptation is to
    /// draw it that way, but a bump that appears at full size in a single frame reads as a
    /// pop rather than a strike, and it puts a step into an otherwise continuous surface. Two
    /// frames at 60 Hz is short enough to still feel immediate and long enough to remove it.
    /// </summary>
    private const float ImpactAttackSeconds = 0.035f;

    /// <summary>How many transients can be in flight at once.</summary>
    ///
    /// Ten, not six. An impact stays faintly alive for several times its decay constant, and
    /// at 140 BPM with a Spike-length tail that is comfortably more than six of them at a
    /// time. Running out of slots used to evict an impact that was still visibly contributing,
    /// which showed up as a horizontal seam across the whole field every couple of beats.
    /// </summary>
    private const int ImpactSlots = 10;

    /// <summary>
    /// Narrowest an impact may be, in samples. Below about three samples an impact starts to
    /// alias against the sampling rate and, worse, reads as a discrete bar rather than a
    /// deformation of a continuous edge - which is exactly the cheap-equaliser look to avoid.
    /// </summary>
    private const float MinImpactWidthSamples = 3.5f;

    private struct Impact
    {
        public float Origin;        // turns, where it was born
        public float Direction;     // +1 or -1 around the perimeter
        public float Speed;         // turns per second
        public float Strength;      // 0..1 at birth
        public float Width;         // half-width in turns
        public float Sharpness;     // exponent on the raised cosine
        public float Decay;         // release time constant
        public float Normalise;     // scales the attack-release curve back to a peak of 1
        public float Age;           // seconds since birth
        public bool Active;
    }

    private readonly float[] _displacement = new float[SampleCount];
    private readonly float[] _highlight = new float[SampleCount];

    /// <summary>
    /// One follower per sample, so fine detail rises fast and falls slowly *at each point on
    /// the edge independently*. This is what stops raw high-frequency content being drawn
    /// straight to pixels, which always looks noisy and cheap however good the audio analysis
    /// underneath it is.
    /// </summary>
    private readonly EnvelopeFollower[] _detail = new EnvelopeFollower[SampleCount];

    private readonly Impact[] _impacts = new Impact[ImpactSlots];
    private int _lastSequence = -1;

    private float _time;

    /// <summary>Displacement per sample, -1..1, in units of the hard maximum.</summary>
    public ReadOnlySpan<float> Displacement => _displacement;

    /// <summary>Transient highlight per sample, 0..1.</summary>
    public ReadOnlySpan<float> Highlight => _highlight;

    public PerimeterField()
    {
        // Explicit initialisation is required. A default-constructed EnvelopeFollower has a
        // zero time constant, which makes it snap instantly and quietly removes the smoothing
        // this whole layer exists to provide.
        for (var i = 0; i < SampleCount; i++)
            _detail[i] = new EnvelopeFollower(0.022f, 0.130f);
    }

    /// <summary>
    /// Advances the field by one frame.
    ///
    /// <paramref name="style"/> has already had motion depth folded into it. <paramref
    /// name="drive"/> is the sensitivity-scaled band response: pass zero to run the baseline
    /// breath alone, which is what the simple sync modes do.
    /// </summary>
    public void Update(in AudioSignal audio, in StyleProfile style, float drive, float deltaSeconds)
    {
        deltaSeconds = Math.Clamp(deltaSeconds, 0f, 0.25f);
        _time += deltaSeconds;

        // Up to 2 rather than 1: the caller passes the sensitivity multiplier through here,
        // and that legitimately reaches 1.65 at the top of the control.
        drive = Math.Clamp(drive, 0f, 2f);

        SpawnImpacts(audio, style, drive);
        AdvanceImpacts(deltaSeconds);

        var bass = Math.Clamp(audio.Bass, 0f, 1f) * style.BassWeight * drive;
        var mid = Math.Clamp(audio.Mid, 0f, 1f) * style.MidWeight * drive;
        var high = Math.Clamp(audio.Sparkle, 0f, 1f) * style.HighWeight * drive;
        var breath = BaselineAmplitude * style.BaselineMotion;

        for (var i = 0; i < SampleCount; i++)
        {
            var arc = i / (float)SampleCount;

            var value = breath * Breath(arc);
            value += bass * BassSwell(arc);
            value += mid * MidWave(arc);

            // Smoothed per sample, then scaled - rather than the other way round - so that
            // the release is a property of the point on the edge and not of the amplitude
            // that happened to be passing through it.
            var detailTarget = Detail(arc) * style.NoiseAmount;
            value += high * _detail[i].Update(detailTarget, deltaSeconds);

            var (impactDisplacement, impactHighlight) = ImpactsAt(arc);
            value += impactDisplacement;

            // Soft-clipped rather than clamped.
            //
            // Loud music pushes the sum past 1 regularly, and a hard clamp turns every peak
            // into a plateau - the flattest, least expressive shape available, arriving exactly
            // at the moment the music is most interesting. tanh is gentle in the range normal
            // content occupies, never reaches the limit, and compresses rather than truncating
            // above it, so the field keeps its shape however hard it is driven.
            _displacement[i] = MathF.Tanh(value);
            _highlight[i] = Math.Clamp(impactHighlight, 0f, 1f);
        }
    }

    // -- Layer 1: baseline breath ----------------------------------------------------------

    /// <summary>
    /// A slow drift that runs whether or not anything is playing. Amplitudes sum to 1 so the
    /// caller can scale it directly.
    ///
    /// This is the layer that answers "a mellow song must not look like nothing is happening".
    /// It is deliberately not derived from the audio at all - audio modulates it, but silence
    /// cannot switch it off.
    /// </summary>
    private float Breath(float arc)
    {
        const float tau = MathF.Tau;
        return 0.42f * MathF.Sin(tau * (1f * arc + 0.0430f * _time))
             + 0.33f * MathF.Sin(tau * (2f * arc - 0.0310f * _time + 0.37f))
             + 0.25f * MathF.Sin(tau * (3f * arc + 0.0193f * _time + 0.11f));
    }

    // -- Layer 2: bass ---------------------------------------------------------------------

    /// <summary>
    /// Broad movement from the low end.
    ///
    /// Mostly travelling rather than static, which is what gives the four edges different
    /// phases of the same swell without any of them being special-cased: they occupy
    /// different stretches of the perimeter, so a wave rolling around it reaches them at
    /// different times. On a typical widescreen display the top and bottom edges end up
    /// close to antiphase and the sides in quadrature, entirely as a consequence of geometry.
    ///
    /// The small constant term is the part that is legitimately global - heavier bass really
    /// should mean a slightly deeper band everywhere - but it is kept well under the
    /// travelling components so it never becomes the whole effect.
    /// </summary>
    private float BassSwell(float arc)
    {
        const float tau = MathF.Tau;
        return 0.24f
             + 0.62f * MathF.Sin(tau * (1f * arc - 0.0550f * _time))
             + 0.34f * MathF.Sin(tau * (2f * arc + 0.0370f * _time + 1.70f));
    }

    // -- Layer 3: mids ---------------------------------------------------------------------

    /// <summary>
    /// The travelling waveform.
    ///
    /// Four components on coprime arc harmonics, moving at unrelated speeds in both
    /// directions, each with a phase that itself drifts slowly. Nothing here shares a period
    /// with anything else, so the waveform keeps evolving instead of cycling - which is the
    /// difference between this and a sine wave that looks identical every few seconds.
    /// </summary>
    private float MidWave(float arc)
    {
        const float tau = MathF.Tau;

        var a = 0.40f * MathF.Sin(tau * (3f * arc + 0.0810f * _time + 0.50f * MathF.Sin(tau * 0.0170f * _time)));
        var b = 0.28f * MathF.Sin(tau * (5f * arc - 0.1130f * _time + 0.50f * MathF.Sin(tau * 0.0110f * _time + 1.3f)));
        var c = 0.19f * MathF.Sin(tau * (7f * arc + 0.1470f * _time + 0.50f * MathF.Sin(tau * 0.0230f * _time + 2.1f)));
        var d = 0.13f * MathF.Sin(tau * (11f * arc - 0.0610f * _time + 0.50f * MathF.Sin(tau * 0.0070f * _time + 0.8f)));

        return a + b + c + d;
    }

    // -- Layer 4: highs --------------------------------------------------------------------

    /// <summary>
    /// Fine surface detail: high arc harmonics with unrelated drift rates, which reads as
    /// band-limited noise while remaining exactly periodic around the loop and free of the
    /// frame-to-frame jitter that real noise would introduce.
    /// </summary>
    private float Detail(float arc)
    {
        const float tau = MathF.Tau;

        return 0.34f * MathF.Sin(tau * (13f * arc + 0.310f * _time))
             + 0.27f * MathF.Sin(tau * (17f * arc - 0.230f * _time + 1.9f))
             + 0.21f * MathF.Sin(tau * (23f * arc + 0.410f * _time + 0.6f))
             + 0.18f * MathF.Sin(tau * (31f * arc - 0.170f * _time + 2.7f));
    }

    // -- Layer 5: impacts ------------------------------------------------------------------

    /// <summary>
    /// Starts a new impact when the analyser reports an onset the field has not seen yet.
    ///
    /// Comparing sequence numbers rather than watching a flag is what makes this correct: the
    /// analyser runs at 50 Hz and the renderer at whatever the display does, so a per-frame
    /// boolean would be both missed and double-counted depending on the ratio.
    /// </summary>
    private void SpawnImpacts(in AudioSignal audio, in StyleProfile style, float drive)
    {
        if (_lastSequence < 0)
        {
            // First frame. Adopt the current count rather than firing for every onset that
            // happened before this field existed.
            _lastSequence = audio.TransientSequence;
            return;
        }

        if (audio.TransientSequence == _lastSequence) return;

        var missed = audio.TransientSequence - _lastSequence;
        _lastSequence = audio.TransientSequence;

        if (style.TransientGain <= 0f || drive <= 0f) return;

        // If more than one onset landed between frames they are merged. At the detector's
        // 180 ms refractory period against a 60 Hz render loop this effectively never
        // happens, but merging is the right failure: two impacts at the same instant and
        // nearly the same place would just look like one louder one anyway.
        var strength = Math.Clamp(audio.TransientStrength, 0f, 1f);
        if (missed > 1) strength = MathF.Min(1f, strength * 1.15f);

        // Phrase energy is what makes a run of hits build. The third hit of a bar lands on
        // top of the energy the first two left behind, so it is drawn bigger - the visualiser
        // responding to the phrase rather than to three unrelated events.
        //
        // Quadratic in phrase energy rather than linear. Linear was tried first and the build
        // was there in the numbers but not on screen: three hits in a row grew the impact by
        // about a sixth, which nobody would notice. Squaring it keeps an isolated hit modest
        // while letting a real run roughly half again as large.
        var phrase = Math.Clamp(audio.PhraseEnergy, 0f, 1f);
        var phraseBoost = 0.40f + 1.40f * phrase * phrase;
        var amplitude = style.TransientGain * strength * phraseBoost;

        var hash = Hash(audio.TransientSequence);

        // Where the hit lands is derived from its timbre, so a bright snare and a deep kick
        // consistently arrive in different places and the placement feels considered rather
        // than random. The hash only jitters it, by about a tenth of a turn, so repeated hits
        // of the same character cluster without ever landing in precisely the same spot.
        //
        // Deliberately expressed in perimeter arc rather than "the top edge": the engine
        // produces one frame for every attached display, and those displays do not share an
        // aspect ratio, so there is no single arc position that means "top" for all of them.
        var centroid = Math.Clamp(audio.SpectralCentroid, 0f, 1f);
        var jitter = (hash - 0.5f) * 0.22f;
        var origin = Frac(0.5f - 0.5f * centroid + jitter);

        ref var impact = ref _impacts[QuietestSlot()];

        impact.Origin = origin;
        impact.Direction = (Hash(audio.TransientSequence * 7919 + 13) < 0.5f) ? -1f : 1f;
        impact.Speed = style.ImpactTravelSpeed * (0.75f + 0.5f * hash);
        impact.Strength = amplitude;
        impact.Width = MathF.Max(style.ImpactWidth, MinImpactWidthSamples / SampleCount);
        impact.Sharpness = style.ImpactSharpness;
        // A big moment should linger as well as hit harder.
        impact.Decay = style.ImpactDecaySeconds * (0.85f + 0.55f * phrase);

        // The attack costs the envelope some of its height; put it back, so Strength still
        // means what it says whatever the decay constant works out to.
        var timeToPeak = ImpactAttackSeconds * MathF.Log(1f + impact.Decay / ImpactAttackSeconds);
        impact.Normalise = 1f / MathF.Max(RawEnvelope(timeToPeak, impact.Decay), 1e-4f);
        impact.Age = 0f;
        impact.Active = true;
    }

    /// <summary>
    /// The unnormalised attack-release curve: rises over the attack, falls over the decay.
    /// </summary>
    private static float RawEnvelope(float age, float decay)
        => (1f - MathF.Exp(-age / ImpactAttackSeconds)) * MathF.Exp(-age / decay);

    /// <summary>How much one impact is contributing right now.</summary>
    private static float Envelope(in Impact impact)
        => impact.Strength * impact.Normalise * RawEnvelope(impact.Age, impact.Decay);

    /// <summary>
    /// The slot that would cost least to reuse: a free one, or failing that whichever live
    /// impact is currently contributing the least. Recycling the oldest is the obvious rule
    /// and the wrong one, because the oldest impact is not necessarily the faintest once
    /// strengths differ, and cutting off one that is still visible steps the whole field.
    /// </summary>
    private int QuietestSlot()
    {
        var best = 0;
        var quietest = float.MaxValue;

        for (var i = 0; i < ImpactSlots; i++)
        {
            ref var impact = ref _impacts[i];
            if (!impact.Active) return i;

            var remaining = Envelope(impact);
            if (remaining >= quietest) continue;

            quietest = remaining;
            best = i;
        }

        return best;
    }

    private void AdvanceImpacts(float deltaSeconds)
    {
        for (var i = 0; i < ImpactSlots; i++)
        {
            ref var impact = ref _impacts[i];
            if (!impact.Active) continue;

            impact.Age += deltaSeconds;

            // Retired once it can no longer contribute a visible amount, so the per-sample
            // loop below skips it entirely rather than adding a few thousandths for ever.
            if (impact.Age > impact.Decay * 5f) impact.Active = false;
        }
    }

    /// <summary>
    /// Sums every live impact at one point on the perimeter, returning its contribution to
    /// displacement and to the highlight layer.
    /// </summary>
    private (float Displacement, float Highlight) ImpactsAt(float arc)
    {
        var displacement = 0f;
        var highlight = 0f;

        for (var i = 0; i < ImpactSlots; i++)
        {
            ref var impact = ref _impacts[i];
            if (!impact.Active) continue;

            var position = Frac(impact.Origin + impact.Direction * impact.Speed * impact.Age);

            // Shortest way round: an impact at 0.98 is close to a point at 0.02.
            var delta = MathF.Abs(arc - position);
            if (delta > 0.5f) delta = 1f - delta;
            if (delta >= impact.Width) continue;

            // A raised cosine reaches zero with zero gradient at both shoulders, so the bump
            // joins the surrounding edge without a seam however sharp the exponent makes it.
            var shape = 0.5f + 0.5f * MathF.Cos(MathF.PI * delta / impact.Width);
            if (impact.Sharpness != 1f) shape = MathF.Pow(shape, impact.Sharpness);

            var amplitude = Envelope(impact);

            displacement += amplitude * shape;

            // The highlight decays several times faster than the displacement, so a hit
            // flashes and is gone while the shape it made is still settling. That gap is most
            // of what makes an impact feel like an event rather than a bulge.
            highlight += amplitude * shape * MathF.Exp(-impact.Age / (impact.Decay * 0.28f));
        }

        return (displacement, highlight);
    }

    // -- Helpers ---------------------------------------------------------------------------

    /// <summary>
    /// Deterministic 0..1 hash of an integer. Deterministic on purpose: the same run of
    /// onsets produces the same placement every time, which is what stops the movement
    /// looking arbitrary, while the sequence number advancing stops it looking repetitive.
    /// </summary>
    private static float Hash(int n)
    {
        unchecked
        {
            var x = (uint)n * 2654435761u;
            x ^= x >> 15;
            x *= 2246822519u;
            x ^= x >> 13;
            x *= 3266489917u;
            x ^= x >> 16;
            return (x & 0xFFFFFF) / (float)0x1000000;
        }
    }

    private static float Frac(float v) => v - MathF.Floor(v);

    /// <summary>Clears every layer and cancels any impact still in flight.</summary>
    public void Reset()
    {
        Array.Clear(_displacement);
        Array.Clear(_highlight);
        Array.Clear(_impacts);

        for (var i = 0; i < SampleCount; i++)
            _detail[i] = new EnvelopeFollower(0.022f, 0.130f);

        _lastSequence = -1;
        _time = 0f;
    }
}
