namespace Illuminase.Core.Audio;

/// <summary>
/// A synthetic stand-in for the analyser, used by the development panel on the Music page.
///
/// Tuning a music-reactive effect against real music is slow: you need the right song, at the
/// right moment, playing at the right volume, and you cannot ask it to hit three times in a
/// row on demand. This produces a plausible <see cref="AudioSignal"/> from an energy control
/// and a button, so the behaviour that is hardest to observe - a run of transients building
/// into a peak and then releasing - can be triggered deliberately.
///
/// Everything downstream of it is the real thing. In particular it drives an actual
/// <see cref="MusicalDynamics"/>, so the phrase accumulator being exercised here is the same
/// code that runs on real audio, not a mock of it. Only the band energies and the onsets are
/// invented.
/// </summary>
public sealed class SimulatedAudioSource
{
    private const int Bins = 64;
    private const float BinHz = 46.9f;   // roughly a 1024-point FFT at 48 kHz

    private readonly MusicalDynamics _dynamics = new();
    private readonly float[] _magnitudes = new float[Bins];

    private float _time;
    private float _secondsToNextBeat;
    private float _beatEnvelope;
    private int _beatIndex;
    private int _pendingPeaks;

    /// <summary>0..1. How intense the imaginary music currently is.</summary>
    public float Energy { get; set; } = 0.5f;

    /// <summary>When false, only manually triggered peaks produce onsets.</summary>
    public bool AutoBeats { get; set; } = true;

    /// <summary>
    /// Queues a strong transient for the next frame. Called repeatedly in quick succession,
    /// this is exactly the test the cumulative-peak behaviour needs: each press should land
    /// on the energy the previous ones left behind and read visibly bigger than the last.
    /// </summary>
    public void TriggerPeak() => Interlocked.Increment(ref _pendingPeaks);

    /// <summary>Produces one frame of synthetic analysis.</summary>
    public AudioSignal Advance(float deltaSeconds)
    {
        deltaSeconds = Math.Clamp(deltaSeconds, 0f, 0.25f);
        _time += deltaSeconds;

        var energy = Math.Clamp(Energy, 0f, 1f);

        // -- Beats -----------------------------------------------------------------------
        var onset = false;
        var strength = 0f;

        if (Interlocked.Exchange(ref _pendingPeaks, 0) > 0)
        {
            onset = true;
            strength = 1f;
        }

        if (AutoBeats)
        {
            _secondsToNextBeat -= deltaSeconds;
            if (_secondsToNextBeat <= 0f)
            {
                // 90 BPM when calm, 150 when driving.
                var bpm = 90f + 60f * energy;
                _secondsToNextBeat += 60f / bpm;
                _beatIndex++;

                // A four-beat pattern with the accent on the first, so the phrase accumulator
                // has something with real shape to chew on rather than a metronome.
                var accent = (_beatIndex % 4) switch
                {
                    0 => 1.00f,
                    2 => 0.70f,
                    _ => 0.45f,
                };

                onset = true;
                strength = MathF.Max(strength, accent * (0.35f + 0.65f * energy));
            }
        }

        // -- Bands -----------------------------------------------------------------------
        // Slow unrelated wobbles on top of the energy control, so the simulated signal is not
        // a flat line that would hide exactly the sort of stillness this panel exists to spot.
        var wobbleA = 0.5f + 0.5f * MathF.Sin(MathF.Tau * 0.13f * _time);
        var wobbleB = 0.5f + 0.5f * MathF.Sin(MathF.Tau * 0.21f * _time + 1.7f);
        var wobbleC = 0.5f + 0.5f * MathF.Sin(MathF.Tau * 0.37f * _time + 0.4f);

        var level = Math.Clamp(energy * (0.72f + 0.28f * wobbleA), 0f, 1f);
        var bass = Math.Clamp(energy * (0.80f + 0.30f * wobbleB), 0f, 1f);
        var mid = Math.Clamp(energy * (0.62f + 0.38f * wobbleA), 0f, 1f);
        var treble = Math.Clamp(energy * (0.45f + 0.55f * wobbleC), 0f, 1f);

        FillSpectrum(energy, wobbleC);

        // Decays over a few hundred milliseconds like the real beat envelope, rather than
        // being a single-frame spike that a 20 Hz panel would mostly miss.
        _beatEnvelope = onset ? 1f : MathF.Max(0f, _beatEnvelope - deltaSeconds * 3.2f);

        _dynamics.Update(level, treble, _magnitudes, BinHz, onset, strength, deltaSeconds);

        return new AudioSignal
        {
            Level = level,
            Bass = bass,
            Mid = mid,
            Treble = treble,

            BeatIntensity = _beatEnvelope,

            SectionEnergy = _dynamics.SectionEnergy,
            PhraseEnergy = _dynamics.PhraseEnergy,
            TransientStrength = _dynamics.TransientStrength,
            TransientSequence = _dynamics.TransientSequence,
            Sparkle = _dynamics.Sparkle,
            SpectralCentroid = _dynamics.SpectralCentroid,
            HasSignal = energy > 0.001f,
        };
    }

    /// <summary>
    /// A plausible spectrum: a low-frequency hump that dominates when calm and a rising
    /// high end as energy climbs, so the centroid the dynamics compute actually moves and
    /// impacts do not all land in the same place.
    /// </summary>
    private void FillSpectrum(float energy, float tilt)
    {
        for (var i = 0; i < Bins; i++)
        {
            var f = i / (float)(Bins - 1);
            var low = MathF.Exp(-f * 9f);
            var high = MathF.Exp(-(1f - f) * 5f) * (0.15f + 0.85f * energy) * tilt;
            _magnitudes[i] = 0.002f + 0.05f * energy * (low + high);
        }
    }

    public void Reset()
    {
        _dynamics.Reset();
        _time = 0f;
        _secondsToNextBeat = 0f;
        _beatIndex = 0;
        _beatEnvelope = 0f;
        Interlocked.Exchange(ref _pendingPeaks, 0);
    }
}
