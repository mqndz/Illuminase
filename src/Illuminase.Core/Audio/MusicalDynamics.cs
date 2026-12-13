using Illuminase.Core.Colors;

namespace Illuminase.Core.Audio;

/// <summary>
/// The musical layer that sits between raw analysis and the visualiser.
///
/// The analyser answers "how loud, in which bands, and was that a beat". None of that is
/// enough to make a light look like it is listening to music, because none of it has any
/// memory. This class adds the three things that do:
///
///   section energy   how intense this passage of music is, changing over seconds
///   phrase energy    how much has happened in the last second, so repeated hits build
///   onset strength   how hard the last hit was, and a sequence number so nothing is missed
///
/// Deliberately free of any dependency on the capture stack or the GPU. It is driven from
/// the analysis thread - the only place that sees every single onset - and everything it
/// produces is a plain number, so the whole musical model is testable with a fixed timestep
/// and synthetic input.
/// </summary>
public sealed class MusicalDynamics
{
    /// <summary>
    /// How fast phrase energy bleeds away, as a time constant.
    ///
    /// This constant *is* the "musical phrase" window. At 0.55 s a contribution has fallen to
    /// about 70% after 200 ms, 40% after 500 ms and 11% after 1.2 s - so hits inside the
    /// 300-1200 ms window the brief describes stack on each other, and hits further apart
    /// than that do not. An explicit ring buffer of recent transients was the obvious
    /// alternative and produces a near-identical curve with a discontinuity every time an
    /// entry falls out of the window.
    /// </summary>
    private const float PhraseDecaySeconds = 0.55f;

    /// <summary>
    /// How much of the remaining headroom one full-strength onset claims. Below 1, so the
    /// accumulation is self-limiting: each hit closes some of the gap to the ceiling and no
    /// number of hits can ever push past it. This is what keeps the peak bounded without a
    /// hard clamp doing the work and flattening the top of every phrase.
    ///
    /// Deliberately low. At 0.55 a single hit took most of the range on its own and left a
    /// run of three barely higher than one, which defeats the point; a third of the headroom
    /// per hit keeps an isolated beat modest and lets a phrase genuinely build.
    /// </summary>
    private const float PhraseGain = 0.34f;

    /// <summary>Frequency the centroid scale starts at, and the octave span above it.</summary>
    private const float CentroidFloorHz = 80f;
    private const float CentroidCeilingHz = 8000f;

    // Slow enough that a chorus arriving reads as a section change rather than a transient.
    private EnvelopeFollower _sectionEnergy = new(3.0f, 7.0f);

    // A second treble follower, much quicker to let go than the analyser's own. Fine detail
    // needs to stop the instant the hi-hat does; edge brightness does not.
    private EnvelopeFollower _sparkle = new(0.006f, 0.09f);

    // The centroid jumps around frame to frame on real music. Smoothed, it becomes a usable
    // description of timbre rather than noise.
    private SmoothValue _centroid = new(0.5f, 0.30f);

    private float _phraseEnergy;

    /// <summary>Overall intensity of the current passage of music, 0..1, changing over seconds.</summary>
    public float SectionEnergy { get; private set; }

    /// <summary>
    /// Accumulated energy of the current musical phrase, 0..1. Rises with each onset that
    /// lands while the previous ones are still ringing, and releases smoothly afterwards.
    /// </summary>
    public float PhraseEnergy => _phraseEnergy;

    /// <summary>Strength of the most recent onset, 0..1. Held until the next one.</summary>
    public float TransientStrength { get; private set; }

    /// <summary>
    /// Incremented once per onset. A consumer running at a different rate detects a new
    /// transient by the number changing, which a single-frame boolean would not survive.
    /// </summary>
    public int TransientSequence { get; private set; }

    /// <summary>Fast-release treble envelope, 0..1, for fine detail.</summary>
    public float Sparkle { get; private set; }

    /// <summary>
    /// Where the weight of the spectrum sits, 0 (dark) to 1 (bright), on a log frequency
    /// scale. Used to give a transient a plausible place to land on the perimeter: a bright
    /// snare and a deep kick should not both arrive in the same spot.
    /// </summary>
    public float SpectralCentroid { get; private set; }

    /// <summary>
    /// Advances one analysis frame.
    ///
    /// <paramref name="level"/> and <paramref name="treble"/> are the raw normalised values
    /// from the analyser, before its own envelopes - this class applies its own, with very
    /// different time constants, and smoothing twice would just add lag.
    /// </summary>
    public void Update(
        float level,
        float treble,
        ReadOnlySpan<float> magnitudes,
        float binHz,
        bool onset,
        float onsetStrength,
        float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return;

        SectionEnergy = _sectionEnergy.Update(Math.Clamp(level, 0f, 1f), deltaSeconds);
        Sparkle = _sparkle.Update(Math.Clamp(treble, 0f, 1f), deltaSeconds);
        SpectralCentroid = _centroid.Update(MeasureCentroid(magnitudes, binHz), deltaSeconds);

        // Decay first, then add. The other order would let a hit be shortened by the very
        // frame it arrived on.
        _phraseEnergy *= MathF.Exp(-deltaSeconds / PhraseDecaySeconds);

        if (onset)
        {
            var strength = Math.Clamp(onsetStrength, 0f, 1f);

            // A floor on the contribution: the detector already decided this was a beat, so
            // even a hit that barely cleared the threshold should register as one.
            strength = MathF.Max(strength, 0.18f);

            _phraseEnergy += strength * PhraseGain * (1f - _phraseEnergy);
            _phraseEnergy = Math.Clamp(_phraseEnergy, 0f, 1f);

            TransientStrength = strength;
            TransientSequence++;
        }
    }

    /// <summary>
    /// Spectral centroid, mapped onto 0..1 across a log frequency scale.
    ///
    /// Log rather than linear because the interesting range is 100 Hz to a few kHz, and a
    /// linear map against a 24 kHz Nyquist would compress all of it into the bottom tenth of
    /// the control.
    /// </summary>
    private static float MeasureCentroid(ReadOnlySpan<float> magnitudes, float binHz)
    {
        if (magnitudes.Length < 2 || binHz <= 0f) return 0.5f;

        var weighted = 0f;
        var total = 0f;

        for (var i = 1; i < magnitudes.Length; i++)
        {
            var m = magnitudes[i];
            weighted += m * (i * binHz);
            total += m;
        }

        // Silence has no centroid. Returning the midpoint rather than zero stops a gap
        // between tracks from dragging the smoothed value down to "very dark" and then
        // making the first hit of the next track land in the wrong place.
        if (total <= 1e-9f) return 0.5f;

        var hz = Math.Clamp(weighted / total, CentroidFloorHz, CentroidCeilingHz);
        return MathF.Log2(hz / CentroidFloorHz) / MathF.Log2(CentroidCeilingHz / CentroidFloorHz);
    }

    public void Reset()
    {
        _sectionEnergy.Reset();
        _sparkle.Reset();
        _centroid.Snap(0.5f);

        _phraseEnergy = 0f;
        SectionEnergy = 0f;
        Sparkle = 0f;
        SpectralCentroid = 0.5f;
        TransientStrength = 0f;

        // Deliberately not reset: a consumer comparing sequence numbers across a reset would
        // see the counter go backwards and read it as a new transient.
    }
}
