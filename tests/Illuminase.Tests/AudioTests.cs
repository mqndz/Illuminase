using Illuminase.Audio;
using Illuminase.Core.Colors;
using Xunit;

namespace Illuminase.Tests;

public class EnvelopeFollowerTests
{
    [Fact]
    public void Rises_much_faster_than_it_falls()
    {
        // The asymmetry is the single most important property of the music-reactive feel: a
        // symmetric follower either misses transients or flickers. This test is what stops
        // someone "simplifying" it back to one time constant.
        var follower = new EnvelopeFollower(attackSeconds: 0.015f, releaseSeconds: 0.25f);

        var stepsToRise = 0;
        while (follower.Current < 0.9f && stepsToRise < 10_000)
        {
            follower.Update(1f, 0.001f);
            stepsToRise++;
        }

        var stepsToFall = 0;
        while (follower.Current > 0.1f && stepsToFall < 10_000)
        {
            follower.Update(0f, 0.001f);
            stepsToFall++;
        }

        Assert.True(stepsToFall > stepsToRise * 5,
            $"Release ({stepsToFall} ms) should be far slower than attack ({stepsToRise} ms)");
    }

    [Fact]
    public void Reaches_its_target()
    {
        var follower = new EnvelopeFollower(0.01f, 0.01f);
        for (var i = 0; i < 1000; i++) follower.Update(0.75f, 0.001f);

        Assert.Equal(0.75f, follower.Current, 0.01);
    }

    [Fact]
    public void Ignores_non_positive_time_steps()
    {
        var follower = new EnvelopeFollower();
        follower.Update(1f, 0.1f);
        var before = follower.Current;

        follower.Update(1f, 0f);
        follower.Update(1f, -1f);

        Assert.Equal(before, follower.Current);
    }
}

public class SmoothValueTests
{
    [Fact]
    public void Is_frame_rate_independent()
    {
        // The same elapsed time must produce the same result whether it arrived as one big
        // step or many small ones. A naive `current += (target - current) * k` fails this,
        // and would make the light ease differently at 30 FPS on battery than at 60 on mains.
        var coarse = new SmoothValue(0f, 0.25f);
        var fine = new SmoothValue(0f, 0.25f);

        for (var i = 0; i < 10; i++) coarse.Update(1f, 0.05f);      // 10 x 50 ms
        for (var i = 0; i < 100; i++) fine.Update(1f, 0.005f);      // 100 x 5 ms

        Assert.Equal(coarse.Current, fine.Current, 0.005);
    }

    [Fact]
    public void HasSettled_reports_arrival()
    {
        var value = new SmoothValue(0f, 0.05f);
        Assert.False(value.HasSettled(1f));

        for (var i = 0; i < 500; i++) value.Update(1f, 0.01f);
        Assert.True(value.HasSettled(1f));
    }

    [Fact]
    public void Snap_jumps_immediately()
    {
        var value = new SmoothValue(0f, 10f);
        value.Snap(0.42f);
        Assert.Equal(0.42f, value.Current, 0.0001);
    }
}

public class ColorTransitionTests
{
    [Fact]
    public void Eases_toward_the_target_without_overshooting()
    {
        var transition = new ColorTransition(RgbColor.Black, 0.2f);
        var target = RgbColor.FromBytes(0x7C, 0x3A, 0xED);

        var previousDistance = float.MaxValue;
        for (var i = 0; i < 200; i++)
        {
            var current = transition.Update(target, 0.01f);
            var distance = MathF.Abs(current.R - target.R)
                         + MathF.Abs(current.G - target.G)
                         + MathF.Abs(current.B - target.B);

            Assert.True(distance <= previousDistance + 1e-4f, "Transition moved away from its target");
            previousDistance = distance;
        }

        Assert.InRange(previousDistance, 0f, 0.02f);
    }

    [Fact]
    public void Retargeting_mid_transition_stays_continuous()
    {
        // Album art changing twice in quick succession must not produce a visible snap.
        var transition = new ColorTransition(RgbColor.Black, 0.3f);
        var first = RgbColor.FromBytes(0xFF, 0x00, 0x00);
        var second = RgbColor.FromBytes(0x00, 0x00, 0xFF);

        for (var i = 0; i < 10; i++) transition.Update(first, 0.01f);
        var atSwitch = transition.Current;

        var afterSwitch = transition.Update(second, 0.01f);

        var jump = MathF.Abs(afterSwitch.R - atSwitch.R)
                 + MathF.Abs(afterSwitch.G - atSwitch.G)
                 + MathF.Abs(afterSwitch.B - atSwitch.B);

        Assert.True(jump < 0.1f, $"Retargeting produced a jump of {jump:0.000}");
    }
}

public class FftTests
{
    private const int SampleRate = 48000;
    private const int Size = 1024;

    [Fact]
    public void Rejects_non_power_of_two_sizes()
    {
        Assert.Throws<ArgumentException>(() => new Fft(1000));
        Assert.Throws<ArgumentException>(() => new Fft(0));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(4000)]
    [InlineData(120)]
    public void Puts_a_sine_in_the_expected_bin(double frequency)
    {
        var fft = new Fft(Size);
        var samples = new float[Size];
        for (var i = 0; i < Size; i++)
            samples[i] = (float)Math.Sin(2 * Math.PI * frequency * i / SampleRate);

        var magnitudes = new float[fft.BinCount];
        fft.MagnitudeSpectrum(samples, magnitudes);

        var peakBin = 0;
        for (var i = 1; i < magnitudes.Length; i++)
            if (magnitudes[i] > magnitudes[peakBin]) peakBin = i;

        var binWidth = SampleRate / (double)Size;
        var expectedBin = frequency / binWidth;

        // Within one bin: the Hann window spreads energy over a couple of neighbours.
        Assert.InRange(peakBin, expectedBin - 1.5, expectedBin + 1.5);
    }

    [Fact]
    public void Silence_produces_no_energy()
    {
        var fft = new Fft(Size);
        var magnitudes = new float[fft.BinCount];
        fft.MagnitudeSpectrum(new float[Size], magnitudes);

        Assert.All(magnitudes, m => Assert.InRange(m, 0f, 1e-6f));
    }

    [Fact]
    public void Validates_input_length()
    {
        var fft = new Fft(Size);
        Assert.Throws<ArgumentException>(() =>
            fft.MagnitudeSpectrum(new float[Size - 1], new float[fft.BinCount]));
    }
}

public class BeatDetectorTests
{
    private const int SampleRate = 48000;
    private const int Size = 1024;
    private const double FrameSeconds = 0.02;   // the analyser runs at about 50 Hz

    /// <summary>
    /// Runs a generated waveform through the real FFT and beat detector, one analysis frame
    /// at a time, and returns the times at which onsets fired.
    /// </summary>
    private static List<double> DetectBeats(Func<double, float> waveform, double seconds, float sensitivity)
    {
        var fft = new Fft(Size);
        var detector = new BeatDetector(fft.BinCount) { Sensitivity = sensitivity };

        var magnitudes = new float[fft.BinCount];
        var samples = new float[Size];
        var beats = new List<double>();

        var frames = (int)(seconds / FrameSeconds);
        for (var frame = 0; frame < frames; frame++)
        {
            var t0 = frame * FrameSeconds;
            for (var i = 0; i < Size; i++)
                samples[i] = waveform(t0 + i / (double)SampleRate);

            fft.MagnitudeSpectrum(samples, magnitudes);
            if (detector.Process(magnitudes, FrameSeconds)) beats.Add(t0);
        }

        return beats;
    }

    private static float ClickTrack(double t, double bpm)
    {
        var period = 60.0 / bpm;
        var phase = t % period;

        // A sustained bass note plus a short percussive click, which is what the detector
        // has to separate on real music.
        var bass = 0.2 * Math.Sin(2 * Math.PI * 80 * t);
        var click = phase < 0.04 ? 0.6 * Math.Exp(-phase / 0.01) * Math.Sin(2 * Math.PI * 3200 * t) : 0.0;

        return (float)Math.Clamp(bass + click, -1.0, 1.0);
    }

    [Fact]
    public void Finds_beats_at_the_right_tempo()
    {
        const double bpm = 120;
        var beats = DetectBeats(t => ClickTrack(t, bpm), seconds: 12, sensitivity: 0.6f);

        Assert.True(beats.Count >= 15, $"Expected roughly 24 beats in 12 s at 120 BPM, found {beats.Count}");

        var intervals = new List<double>();
        for (var i = 1; i < beats.Count; i++) intervals.Add(beats[i] - beats[i - 1]);
        intervals.Sort();

        var median = intervals[intervals.Count / 2];
        var expected = 60.0 / bpm;

        // Generous tolerance: the analysis frame is 20 ms, so onset times quantise to that.
        Assert.InRange(median, expected - 0.06, expected + 0.06);
    }

    [Fact]
    public void Finds_no_beats_in_silence()
    {
        var beats = DetectBeats(_ => 0f, seconds: 5, sensitivity: 0.9f);
        Assert.Empty(beats);
    }

    [Fact]
    public void Finds_no_beats_in_a_steady_tone()
    {
        // A sustained pad crosses any fixed amplitude threshold continuously. Spectral flux
        // should see nothing, because the shape of the spectrum is not changing.
        var beats = DetectBeats(t => (float)(0.5 * Math.Sin(2 * Math.PI * 440 * t)), seconds: 5, sensitivity: 0.6f);
        Assert.True(beats.Count <= 1, $"A steady tone should not produce beats, found {beats.Count}");
    }

    [Fact]
    public void Respects_the_refractory_period()
    {
        // 600 BPM is 10 onsets a second; the 180 ms refractory period caps it near 5.
        var beats = DetectBeats(t => ClickTrack(t, 600), seconds: 5, sensitivity: 1.0f);

        for (var i = 1; i < beats.Count; i++)
            Assert.True(beats[i] - beats[i - 1] >= 0.17,
                $"Beats {i - 1} and {i} were only {beats[i] - beats[i - 1]:0.000}s apart");
    }

    [Fact]
    public void Reset_clears_history()
    {
        var detector = new BeatDetector(64);
        var loud = new float[64];
        Array.Fill(loud, 1f);

        for (var i = 0; i < 20; i++) detector.Process(loud, FrameSeconds);
        detector.Reset();

        Assert.Equal(0f, detector.LastFlux);
    }
}

public class AudioRingBufferTests
{
    [Fact]
    public void Reports_insufficient_data()
    {
        var ring = new AudioRingBuffer(100);
        ring.Write(new float[10]);
        Assert.False(ring.ReadLatest(new float[50], 50));
    }

    [Fact]
    public void Returns_the_most_recent_samples_oldest_first()
    {
        var ring = new AudioRingBuffer(10);
        ring.Write([1, 2, 3, 4, 5, 6, 7, 8]);

        var destination = new float[4];
        Assert.True(ring.ReadLatest(destination, 4));
        Assert.Equal([5f, 6f, 7f, 8f], destination);
    }

    [Fact]
    public void Overwrites_oldest_when_full()
    {
        // For a visualiser this is the correct policy: if analysis has fallen behind, the
        // newest audio is what matters.
        var ring = new AudioRingBuffer(4);
        ring.Write([1, 2, 3, 4, 5, 6]);

        var destination = new float[4];
        Assert.True(ring.ReadLatest(destination, 4));
        Assert.Equal([3f, 4f, 5f, 6f], destination);
        Assert.Equal(4, ring.Available);
    }

    [Fact]
    public void Clear_empties_the_buffer()
    {
        var ring = new AudioRingBuffer(10);
        ring.Write([1, 2, 3]);
        ring.Clear();

        Assert.Equal(0, ring.Available);
        Assert.False(ring.ReadLatest(new float[1], 1));
    }
}
