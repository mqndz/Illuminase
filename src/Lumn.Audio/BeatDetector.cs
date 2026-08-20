namespace Lumn.Audio;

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

        var count = Math.Min(magnitudes.Length, _previousMagnitudes.Length);

        var flux = 0f;
        for (var i = 0; i < count; i++)
        {
            // Half-wave rectified: only rises count. A note ending is not a beat.
            var diff = magnitudes[i] - _previousMagnitudes[i];
            if (diff > 0f) flux += diff;
            _previousMagnitudes[i] = magnitudes[i];
        }

        LastFlux = flux;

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

        var multiplier = 2.2f - 1.15f * Math.Clamp(Sensitivity, 0f, 1f);
        var threshold = mean * multiplier;
        LastThreshold = threshold;

        // The absolute floor stops the detector finding beats in near-silence, where the
        // rolling mean is tiny and any dither crosses a relative threshold.
        const float absoluteFloor = 1e-4f;

        if (flux <= threshold || flux < absoluteFloor) return false;
        if (_secondsSinceBeat < RefractorySeconds) return false;

        _secondsSinceBeat = 0;
        return true;
    }

    private void PushHistory(float flux)
    {
        _fluxHistory[_historyIndex] = flux;
        _historyIndex = (_historyIndex + 1) % HistorySize;
        if (_historyFilled < HistorySize) _historyFilled++;
    }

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
    }
}
