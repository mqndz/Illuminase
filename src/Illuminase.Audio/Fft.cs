namespace Illuminase.Audio;

/// <summary>
/// In-place iterative radix-2 Cooley-Tukey FFT.
///
/// Hand-rolled rather than pulled from a library because the requirement is narrow: one
/// fixed power-of-two size, real input, magnitude output, running about fifty times a
/// second. At 1024 points that is roughly 5k butterflies per analysis frame, which is
/// nothing - the reason to keep it here is to avoid allocating per frame, which a general
/// purpose API would do.
///
/// Twiddle factors and the bit-reversal permutation are precomputed once per instance.
/// </summary>
public sealed class Fft
{
    private readonly int _size;
    private readonly int _bits;
    private readonly int[] _reverse;
    private readonly float[] _cos;
    private readonly float[] _sin;
    private readonly float[] _window;

    private readonly float[] _re;
    private readonly float[] _im;

    public int Size => _size;

    /// <summary>Number of usable output bins: everything up to Nyquist.</summary>
    public int BinCount => _size / 2;

    public Fft(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0)
            throw new ArgumentException("FFT size must be a power of two.", nameof(size));

        _size = size;
        _bits = (int)Math.Log2(size);

        _re = new float[size];
        _im = new float[size];

        _reverse = new int[size];
        for (var i = 0; i < size; i++) _reverse[i] = BitReverse(i, _bits);

        _cos = new float[size / 2];
        _sin = new float[size / 2];
        for (var i = 0; i < size / 2; i++)
        {
            _cos[i] = MathF.Cos(-2f * MathF.PI * i / size);
            _sin[i] = MathF.Sin(-2f * MathF.PI * i / size);
        }

        // Hann window. Without it, a sine that does not complete a whole number of cycles
        // in the frame smears energy across every bin, which makes the band split
        // meaningless and the beat detector fire on nothing.
        _window = new float[size];
        for (var i = 0; i < size; i++)
            _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (size - 1)));
    }

    /// <summary>
    /// Windows the input, transforms it, and writes magnitudes into
    /// <paramref name="magnitudes"/>, which must hold at least <see cref="BinCount"/> floats.
    /// The input span must be exactly <see cref="Size"/> samples.
    /// </summary>
    public void MagnitudeSpectrum(ReadOnlySpan<float> samples, Span<float> magnitudes)
    {
        if (samples.Length != _size)
            throw new ArgumentException($"Expected {_size} samples, got {samples.Length}.", nameof(samples));
        if (magnitudes.Length < BinCount)
            throw new ArgumentException("Magnitude buffer is too small.", nameof(magnitudes));

        for (var i = 0; i < _size; i++)
        {
            _re[_reverse[i]] = samples[i] * _window[i];
            _im[_reverse[i]] = 0f;
        }

        for (var stage = 1; stage <= _bits; stage++)
        {
            var span = 1 << stage;
            var half = span >> 1;
            var step = _size / span;

            for (var start = 0; start < _size; start += span)
            {
                var twiddle = 0;
                for (var k = 0; k < half; k++)
                {
                    var c = _cos[twiddle];
                    var s = _sin[twiddle];
                    twiddle += step;

                    var i0 = start + k;
                    var i1 = i0 + half;

                    var tr = _re[i1] * c - _im[i1] * s;
                    var ti = _re[i1] * s + _im[i1] * c;

                    _re[i1] = _re[i0] - tr;
                    _im[i1] = _im[i0] - ti;
                    _re[i0] += tr;
                    _im[i0] += ti;
                }
            }
        }

        // Scale by 2/N so a full-scale sine reads as amplitude 1 in its bin regardless of
        // the transform size. The Hann window costs a further factor of two in amplitude,
        // corrected here so band energies stay comparable across window choices.
        var scale = 4f / _size;
        for (var i = 0; i < BinCount; i++)
            magnitudes[i] = MathF.Sqrt(_re[i] * _re[i] + _im[i] * _im[i]) * scale;
    }

    private static int BitReverse(int value, int bits)
    {
        var result = 0;
        for (var i = 0; i < bits; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }
        return result;
    }
}
