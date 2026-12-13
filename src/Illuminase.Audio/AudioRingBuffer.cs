namespace Illuminase.Audio;

/// <summary>
/// Fixed-capacity single-producer / single-consumer ring of mono float samples.
///
/// The WASAPI capture callback runs on a thread the audio engine owns, and blocking it
/// causes glitches in the audio the user is actually listening to. So the callback does the
/// absolute minimum - downmix and copy - and the FFT happens on our own thread.
///
/// Overwrites the oldest data when full. For a visualiser that is the correct policy: if
/// analysis has fallen behind, the newest audio is what matters and old samples are of no
/// value.
/// </summary>
public sealed class AudioRingBuffer(int capacity)
{
    private readonly float[] _buffer = new float[capacity];
    private readonly Lock _gate = new();
    private int _writeIndex;
    private int _available;

    public int Capacity => _buffer.Length;

    public int Available
    {
        get { lock (_gate) return _available; }
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            foreach (var sample in samples)
            {
                _buffer[_writeIndex] = sample;
                _writeIndex = (_writeIndex + 1) % _buffer.Length;
                if (_available < _buffer.Length) _available++;
            }
        }
    }

    /// <summary>
    /// Copies the most recent <paramref name="count"/> samples into
    /// <paramref name="destination"/>, oldest first. Returns false when fewer than that many
    /// samples have been captured yet.
    ///
    /// Reads the newest window rather than consuming a queue, so successive analysis frames
    /// overlap. That overlap is what keeps the beat detector from missing a transient that
    /// straddles a frame boundary.
    /// </summary>
    public bool ReadLatest(Span<float> destination, int count)
    {
        lock (_gate)
        {
            if (_available < count) return false;

            var start = (_writeIndex - count + _buffer.Length) % _buffer.Length;
            for (var i = 0; i < count; i++)
                destination[i] = _buffer[(start + i) % _buffer.Length];

            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_buffer);
            _writeIndex = 0;
            _available = 0;
        }
    }
}
