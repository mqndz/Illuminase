namespace Illuminase.Audio;

/// <summary>
/// Onset detection by spectral flux with an adaptive threshold.
///
/// Amplitude thresholding - the obvious approach - does not work on real music. A loud
/// sustained pad crosses any fixed threshold continuously, while a kick under a quiet mix
/// never reaches it. Spectral flux measures how much the *shape* of the spectrum changed
/// since the last frame, counting only increases, which is what a percussive onset actually
/// looks like: a sudden broadband rise. Comparing that against a rolling mean of recent flux
/// makes the detector self-calibrating across quiet and loud passages.
///
/// A refractory period suppresses the double-trigger that otherwise fires on the decay of a
/// sharp transient.
/// </summary>
public sealed class BeatDetector
{
    /// <summary>About 1.5 seconds of history at the 50 Hz analysis rate.</summary>
    private const int HistorySize = 75;

    /// <summary>Minimum gap between onsets. 180 ms allows up to about 330 BPM.</summary>
    private const double RefractorySeconds = 0.18;

    private readonly float[] _previousMagnitudes;
    private readonly float[] _fluxHistory = new float[HistorySize];
    private int _historyIndex;
    private int _historyFilled;
    private double _secondsSinceBeat = RefractorySeconds;
    private bool _primed;

    /// <summary>
    /// 0..1, higher fires more readily. Maps onto how far above the rolling mean the flux
    /// has to rise, from 2.2x (conservative) down to 1.05x (very eager).
    /// </summary>
    public float Sensitivity { get; set; } = 0.55f;

    /// <summary>Flux of the most recent frame, exposed for diagnostics and tests.</summary>
    public float LastFlux { get; private set; }

    /// <summary>The adaptive threshold the last frame was compared against.</summary>
    public float LastThreshold { get; private set; }

    /// <summary>
    /// How hard the last accepted onset hit, 0..1. Zero on every frame that is not an onset.
    ///
    /// The boolean return of <see cref="Process"/> answers "was there a beat"; a visualiser
    /// also needs "how big". Measuring that as flux relative to the adaptive threshold rather
    /// than as absolute flux keeps it self-calibrating in the same way the detection is: a
    /// kick that only just clears the running baseline reads low whatever the mastering
    /// level, and a drop that buries it reads high. The 1.5 divisor puts a typical strong
    /// percussive hit near the top of the range without clipping every hit to 1.
    /// </summary>
    public float LastStrength { get; private set; }

    /// <summary>
    /// Share of the last frame's flux carried by its single largest bin. Low means a
    /// broadband rise (percussive); high means a few bins moved (tonal). Exposed for
    /// diagnostics and tests.
    /// </summary>
    public float LastConcentration { get; private set; }

    public BeatDetector(int binCount)
    {
        _previousMagnitudes = new float[binCount];
    }

    /// <summary>
    /// Feeds one magnitude spectrum and returns true if this frame is an onset.
    /// <paramref name="deltaSeconds"/> is the time since the previous call.
    /// </summary>
    public bool Process(ReadOnlySpan<float> magnitudes, double deltaSeconds)
    {
        _secondsSinceBeat += deltaSeconds;

        // Cleared up front so every early return below reports "no onset, no strength"
        // without each one having to remember to.
        LastStrength = 0f;

        var count = Math.Min(magnitudes.Length, _previousMagnitudes.Length);

        var flux = 0f;
        var largestBinRise = 0f;

        for (var i = 0; i < count; i++)
        {
            // Half-wave rectified: only rises count. A note ending is not a beat.
            var diff = magnitudes[i] - _previousMagnitudes[i];
            if (diff > 0f)
            {
                flux += diff;
                if (diff > largestBinRise) largestBinRise = diff;
            }
            _previousMagnitudes[i] = magnitudes[i];
        }

        LastFlux = flux;

        // How concentrated the rise is: the share of the total flux carried by its single
        // largest bin.
        //
        // This is what separates a percussive onset from a sustained tone. A kick or a snare
        // lifts energy across hundreds of bins at once, so no single bin carries much of the
        // total. A steady sine that is not centred on a bin leaks into a handful of
        // neighbours, and that leakage shifts as the analysis window slides through its
        // cycle - producing flux that looks like an onset to a threshold test but is
        // concentrated in those few bins.
        //
        // Measured, not guessed. At the frames this detector fires on:
        //
        //   percussive click over a bass tone   0.102
        //   sustained 440 Hz sine               0.240
        //
        // Hence the 0.18 cut-off below, which sits between them with margin on both sides.
        // Without this test the detector reported 18 phantom beats in five seconds of a pure
        // tone; with it, that drops to zero while real detection is unaffected (17 of 19
        // beats on a 120 BPM track played through the actual output device, versus 17
        // before).
        LastConcentration = flux > 1e-9f ? largestBinRise / flux : 1f;

        // The very first frame compares against an all-zero spectrum, which always looks
        // like a huge onset. Swallow it.
        if (!_primed)
        {
            _primed = true;
            PushHistory(flux);
            return false;
        }

        var mean = MeanHistory();
        PushHistory(flux);

        if (_historyFilled < 8)
        {
            // Not enough history to have a meaningful baseline yet.
            LastThreshold = float.MaxValue;
            return false;
        }

        // Relative to the rolling mean, which is what makes the detector self-calibrating
        // across quiet and loud passages.
        //
        // A mean-plus-standard-deviations threshold was tried here instead and rejected: it
        // did suppress the tonal false positives, but on real percussive audio it halved the
        // detection rate, reporting 120 BPM material at 60. The concentration test above
        // handles those false positives without costing any real detections.
        var sensitivity = Math.Clamp(Sensitivity, 0f, 1f);
        var multiplier = 2.2f - 1.15f * sensitivity;

        var threshold = mean * multiplier;
        LastThreshold = threshold;

        // The absolute floor stops the detector finding beats in near-silence, where the
        // rolling mean is tiny and any dither crosses a relative threshold.
        const float absoluteFloor = 1e-4f;

        // Above this share of the flux in one bin, the rise is tonal rather than percussive.
        const float maxConcentration = 0.18f;

        if (flux <= threshold || flux < absoluteFloor) return false;
        if (LastConcentration > maxConcentration) return false;
        if (_secondsSinceBeat < RefractorySeconds) return false;

        _secondsSinceBeat = 0;
        LastStrength = Math.Clamp((flux / MathF.Max(threshold, 1e-9f) - 1f) / 1.5f, 0f, 1f);
        return true;
    }

    private void PushHistory(float flux)
    {
        _fluxHistory[_historyIndex] = flux;
        _historyIndex = (_historyIndex + 1) % HistorySize;
        if (_historyFilled < HistorySize) _historyFilled++;
    }

    /// <summary>Mean flux over the recent history window.</summary>
    private float MeanHistory()
    {
        if (_historyFilled == 0) return 0f;

        var sum = 0f;
        for (var i = 0; i < _historyFilled; i++) sum += _fluxHistory[i];
        return sum / _historyFilled;
    }

    public void Reset()
    {
        Array.Clear(_previousMagnitudes);
        Array.Clear(_fluxHistory);
        _historyIndex = 0;
        _historyFilled = 0;
        _secondsSinceBeat = RefractorySeconds;
        _primed = false;
        LastConcentration = 0f;
        LastStrength = 0f;
    }
}
