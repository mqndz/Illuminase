using System.Diagnostics;
using Illuminase.Core;
using Illuminase.Core.Audio;
using Illuminase.Core.Colors;

namespace Illuminase.Audio;

/// <summary>
/// Turns captured system audio into an <see cref="AudioSignal"/> about fifty times a second.
///
/// Runs on its own thread so neither the WASAPI callback nor the render loop ever waits on
/// an FFT. The output is a plain struct read by the renderer; there is no shared mutable
/// state between the two beyond that single assignment.
///
/// Everything here is local. No audio is stored, transmitted or written anywhere.
/// </summary>
public sealed class AudioAnalyzer : IDisposable
{
    private const int FftSize = 1024;
    private const int TargetHz = 50;

    /// <summary>
    /// Roughly a second of audio at 48 kHz. Large enough to absorb a scheduling hiccup,
    /// small enough that the analyser is never working on stale sound.
    /// </summary>
    private const int RingCapacity = 48000;

    /// <summary>
    /// Below this RMS the signal counts as silence. About -58 dBFS: quiet enough not to
    /// trip on dither and the noise floor of a Bluetooth codec, loud enough that genuinely
    /// quiet passages of music still register.
    /// </summary>
    private const float SilenceRms = 0.0013f;

    /// <summary>How long the signal must stay below the floor before reporting no signal.</summary>
    private const double SilenceHoldSeconds = 0.75;

    private readonly AudioRingBuffer _ring = new(RingCapacity);
    private readonly SystemAudioCapture _capture;
    private readonly Fft _fft = new(FftSize);
    private readonly BeatDetector _beatDetector = new(FftSize / 2);
    private readonly MusicalDynamics _dynamics = new();

    private readonly float[] _samples = new float[FftSize];
    private readonly float[] _magnitudes = new float[FftSize / 2];

    private EnvelopeFollower _levelEnvelope = new(0.015f, 0.28f);
    private EnvelopeFollower _bassEnvelope = new(0.012f, 0.22f);
    private EnvelopeFollower _midEnvelope = new(0.018f, 0.24f);
    private EnvelopeFollower _trebleEnvelope = new(0.010f, 0.20f);
    private EnvelopeFollower _beatEnvelope = new(0.008f, 0.30f);

    private Thread? _thread;
    private volatile bool _running;
    // Starts in the silent state: before any audio has been captured there is, by
    // definition, no signal. Starting at zero made the analyser announce a signal on its
    // very first frame and then immediately lose it again.
    private double _silenceSeconds = SilenceHoldSeconds;

    private AudioSignal _signal = AudioSignal.Silent;

    /// <summary>Latest analysed signal. Safe to read from any thread.</summary>
    public AudioSignal Signal => _signal;

    /// <summary>0..1, forwarded to the beat detector.</summary>
    public float BeatSensitivity
    {
        get => _beatDetector.Sensitivity;
        set => _beatDetector.Sensitivity = value;
    }

    public bool IsCapturing => _capture.IsCapturing;
    public string? DeviceName => _capture.DeviceName;

    /// <summary>Raised when the capture device changes or capture starts or stops.</summary>
    public event Action? CaptureStateChanged;

    public AudioAnalyzer()
    {
        _capture = new SystemAudioCapture(_ring);
        _capture.StateChanged += () => CaptureStateChanged?.Invoke();
    }

    public void Start()
    {
        if (_running) return;
        _running = true;

        _capture.Start();

        _thread = new Thread(AnalysisLoop)
        {
            IsBackground = true,
            Name = "Illuminase.AudioAnalysis",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _capture.Stop();
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
        _signal = AudioSignal.Silent;
        _dynamics.Reset();
        _beatDetector.Reset();
    }

    private void AnalysisLoop()
    {
        var clock = Stopwatch.StartNew();
        var lastTicks = clock.ElapsedTicks;
        var periodMs = 1000 / TargetHz;

        while (_running)
        {
            try
            {
                var nowTicks = clock.ElapsedTicks;
                var dt = (nowTicks - lastTicks) / (double)Stopwatch.Frequency;
                lastTicks = nowTicks;

                // Guard against a long stall producing an absurd delta that would make every
                // envelope jump straight to its target.
                dt = Math.Clamp(dt, 0.001, 0.2);

                if (_ring.ReadLatest(_samples, FftSize))
                    Analyse(dt);
                else
                    Decay(dt);

                Thread.Sleep(periodMs);
            }
            catch (Exception ex)
            {
                Log.Error("Audio analysis frame failed; continuing.", ex);
                Thread.Sleep(200);
                lastTicks = clock.ElapsedTicks;
            }
        }
    }

    private void Analyse(double dt)
    {
        var dtf = (float)dt;

        // -- Level ---------------------------------------------------------------------
        var sumSquares = 0f;
        foreach (var s in _samples) sumSquares += s * s;
        var rms = MathF.Sqrt(sumSquares / FftSize);

        var hasSignal = rms >= SilenceRms;
        if (hasSignal) _silenceSeconds = 0;
        else _silenceSeconds += dt;

        var settledSilent = _silenceSeconds >= SilenceHoldSeconds;

        // -- Spectrum ------------------------------------------------------------------
        _fft.MagnitudeSpectrum(_samples, _magnitudes);

        var binHz = _capture.SampleRate / (float)FftSize;
        var bass = BandEnergy(20f, 250f, binHz);
        var mid = BandEnergy(250f, 2000f, binHz);
        var treble = BandEnergy(2000f, 16000f, binHz);

        // -- Beat ----------------------------------------------------------------------
        // Suppressed during settled silence, otherwise the detector happily finds onsets in
        // the noise floor between tracks.
        var beat = !settledSilent && _beatDetector.Process(_magnitudes, dt);
        var beatTarget = beat ? 1f : 0f;

        // -- Musical dynamics ------------------------------------------------------------
        // Fed the raw band values rather than the enveloped ones below: this layer applies
        // its own time constants, and smoothing the same number twice only adds lag.
        // Suppressed during settled silence for the same reason the beat detector is.
        _dynamics.Update(
            settledSilent ? 0f : NormaliseDb(rms, -58f, -8f),
            settledSilent ? 0f : treble,
            _magnitudes, binHz, beat, _beatDetector.LastStrength, dtf);

        // The beat envelope is driven to 1 on an onset and then allowed to fall. Feeding 0
        // on non-beat frames with a slow release gives the decaying pulse the renderer wants.
        var beatValue = _beatEnvelope.Update(beatTarget, dtf);

        _signal = new AudioSignal
        {
            Level = _levelEnvelope.Update(NormaliseDb(rms, -58f, -8f), dtf),
            Bass = _bassEnvelope.Update(bass, dtf),
            Mid = _midEnvelope.Update(mid, dtf),
            Treble = _trebleEnvelope.Update(treble, dtf),
            BeatIntensity = beatValue,
            SectionEnergy = _dynamics.SectionEnergy,
            PhraseEnergy = _dynamics.PhraseEnergy,
            TransientStrength = _dynamics.TransientStrength,
            TransientSequence = _dynamics.TransientSequence,
            Sparkle = _dynamics.Sparkle,
            SpectralCentroid = _dynamics.SpectralCentroid,
            HasSignal = !settledSilent,
        };

        ReportSignalTransition(!settledSilent);
    }

    private bool _reportedHasSignal;

    /// <summary>
    /// Logs when Illuminase starts or stops hearing audio. Only on the transition, so the log
    /// stays readable - and this is the first thing worth knowing when someone reports that
    /// music sync is not working.
    /// </summary>
    private void ReportSignalTransition(bool hasSignal)
    {
        if (hasSignal == _reportedHasSignal) return;

        _reportedHasSignal = hasSignal;
        Log.Info(hasSignal
            ? $"Audio signal detected (level {_signal.Level:0.00}, bass {_signal.Bass:0.00}, " +
              $"mid {_signal.Mid:0.00}, treble {_signal.Treble:0.00})."
            : "Audio signal lost; entering idle.");
    }

    /// <summary>
    /// Runs the envelopes down when no audio is arriving at all. Without this the last
    /// values would be frozen in place and the light would hold whatever brightness it had
    /// when the music stopped.
    /// </summary>
    private void Decay(double dt)
    {
        var dtf = (float)dt;
        _silenceSeconds += dt;

        // No spectrum to hand it, so the centroid holds and everything else runs down.
        _dynamics.Update(0f, 0f, [], 0f, false, 0f, dtf);

        _signal = new AudioSignal
        {
            Level = _levelEnvelope.Update(0f, dtf),
            Bass = _bassEnvelope.Update(0f, dtf),
            Mid = _midEnvelope.Update(0f, dtf),
            Treble = _trebleEnvelope.Update(0f, dtf),
            BeatIntensity = _beatEnvelope.Update(0f, dtf),
            SectionEnergy = _dynamics.SectionEnergy,
            PhraseEnergy = _dynamics.PhraseEnergy,
            TransientStrength = _dynamics.TransientStrength,
            TransientSequence = _dynamics.TransientSequence,
            Sparkle = _dynamics.Sparkle,
            SpectralCentroid = _dynamics.SpectralCentroid,
            HasSignal = _silenceSeconds < SilenceHoldSeconds,
        };

        ReportSignalTransition(_signal.HasSignal);
    }

    private float BandEnergy(float lowHz, float highHz, float binHz)
    {
        var lowBin = Math.Max(1, (int)(lowHz / binHz));
        var highBin = Math.Min(_magnitudes.Length - 1, (int)(highHz / binHz));
        if (highBin <= lowBin) return 0f;

        var sum = 0f;
        for (var i = lowBin; i <= highBin; i++) sum += _magnitudes[i];

        // Mean rather than total, so a wide band is not automatically louder than a narrow
        // one - treble spans 300 bins and bass spans 5.
        var mean = sum / (highBin - lowBin + 1);
        return NormaliseDb(mean, -70f, -18f);
    }

    /// <summary>
    /// Maps a linear amplitude onto 0..1 through a decibel scale.
    ///
    /// Linear amplitude is the wrong axis for a visualiser: perceived loudness is roughly
    /// logarithmic, so a linear mapping leaves the light almost off through most of normal
    /// listening and then saturating at the top. Working in dB spreads the interesting
    /// range across the whole control.
    /// </summary>
    private static float NormaliseDb(float amplitude, float floorDb, float ceilingDb)
    {
        if (amplitude <= 1e-9f) return 0f;

        var db = 20f * MathF.Log10(amplitude);
        return Math.Clamp((db - floorDb) / (ceilingDb - floorDb), 0f, 1f);
    }

    public void Dispose()
    {
        Stop();
        _capture.Dispose();
    }
}
