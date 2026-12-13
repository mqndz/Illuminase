namespace Illuminase.Core.Audio;

/// <summary>
/// The analysed state of the system audio at one instant, normalised to 0..1.
///
/// Lives in Illuminase.Core rather than Illuminase.Audio so that the lighting engine can consume it
/// without depending on the capture stack. That keeps the engine testable by feeding it
/// synthetic signals, and it means the renderer runs identically whether the numbers came
/// from WASAPI or from a unit test.
///
/// Every value here has already been through an envelope follower. Nothing downstream
/// should apply further smoothing.
/// </summary>
public readonly record struct AudioSignal
{
    /// <summary>Overall loudness envelope, 0..1.</summary>
    public float Level { get; init; }

    /// <summary>Energy in roughly 20-250 Hz, 0..1.</summary>
    public float Bass { get; init; }

    /// <summary>Energy in roughly 250 Hz - 2 kHz, 0..1.</summary>
    public float Mid { get; init; }

    /// <summary>Energy in roughly 2-16 kHz, 0..1.</summary>
    public float Treble { get; init; }

    /// <summary>
    /// Decaying envelope fired by the beat detector: jumps toward 1 on an onset and falls
    /// away over a few hundred milliseconds. Not a boolean, because the renderer wants a
    /// value it can multiply, not an event it has to smooth itself.
    /// </summary>
    public float BeatIntensity { get; init; }

    /// <summary>
    /// Overall intensity of the current passage of music, 0..1, changing over seconds rather
    /// than beats. Quiet verse low, chorus high. See MusicalDynamics.
    /// </summary>
    public float SectionEnergy { get; init; }

    /// <summary>
    /// Accumulated energy of the current musical phrase, 0..1. Repeated onsets close
    /// together build it toward a peak; it then releases smoothly. This is what lets the
    /// visualiser respond to a run of hits as one gesture instead of three separate flashes.
    /// </summary>
    public float PhraseEnergy { get; init; }

    /// <summary>Strength of the most recent onset, 0..1, held until the next one.</summary>
    public float TransientStrength { get; init; }

    /// <summary>
    /// Incremented once per detected onset. Consumers spawn a visual impact when this
    /// changes, which is what makes them immune to sampling this struct at a rate that does
    /// not divide evenly into the analysis rate.
    /// </summary>
    public int TransientSequence { get; init; }

    /// <summary>
    /// Treble with a much shorter release than <see cref="Treble"/>, for fine detail that
    /// has to stop the instant the sound does.
    /// </summary>
    public float Sparkle { get; init; }

    /// <summary>Where the weight of the spectrum sits, 0 dark to 1 bright, on a log scale.</summary>
    public float SpectralCentroid { get; init; }

    /// <summary>
    /// False when nothing is playing - either genuine silence, no render stream at all, or
    /// no audio device. The lighting engine uses this to decide when to go idle, and it
    /// must not distinguish between those causes: all three mean "no music".
    /// </summary>
    public bool HasSignal { get; init; }

    public static AudioSignal Silent => new()
    {
        Level = 0f,
        Bass = 0f,
        Mid = 0f,
        Treble = 0f,
        BeatIntensity = 0f,
        SectionEnergy = 0f,
        PhraseEnergy = 0f,
        TransientStrength = 0f,
        TransientSequence = 0,
        Sparkle = 0f,
        SpectralCentroid = 0.5f,
        HasSignal = false,
    };
}
