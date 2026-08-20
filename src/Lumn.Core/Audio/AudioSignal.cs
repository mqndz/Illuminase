namespace Lumn.Core.Audio;

/// <summary>
/// The analysed state of the system audio at one instant, normalised to 0..1.
///
/// Lives in Lumn.Core rather than Lumn.Audio so that the lighting engine can consume it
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
        HasSignal = false,
    };
}
