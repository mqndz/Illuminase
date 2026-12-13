namespace Illuminase.Core.Colors;

/// <summary>
/// A frame-rate-independent exponential follower over a scalar.
///
/// The update is <c>current += (target - current) * (1 - exp(-dt / tau))</c> rather than
/// the more common <c>current += (target - current) * k</c>, because the latter changes
/// speed when the frame rate changes - a light that eases differently at 30 FPS on battery
/// than at 60 FPS on mains would be an obvious defect.
///
/// <paramref name="Tau"/> is the time constant in seconds: the value covers roughly 63% of
/// the remaining distance every tau.
/// </summary>
public struct SmoothValue(float initial, float tau)
{
    private float _current = initial;

    public float Tau { get; set; } = MathF.Max(tau, 1e-4f);
    public readonly float Current => _current;

    public float Update(float target, float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return _current;

        var k = 1f - MathF.Exp(-deltaSeconds / Tau);
        _current += (target - _current) * k;
        return _current;
    }

    /// <summary>Jumps straight to a value. Used on startup and after a settings reset.</summary>
    public void Snap(float value) => _current = value;

    /// <summary>True once the follower is within <paramref name="epsilon"/> of its target.</summary>
    public readonly bool HasSettled(float target, float epsilon = 1e-3f)
        => MathF.Abs(target - _current) <= epsilon;
}

/// <summary>
/// An asymmetric follower: fast on the way up, slow on the way down.
///
/// This is the single most important piece of the music-reactive feel. A symmetric
/// follower either responds too slowly to catch a transient, or decays fast enough to
/// flicker. Rising almost immediately and falling gently is what makes the light appear to
/// breathe with the music rather than strobe at it, and it matches how the reference
/// product is described ("react every beat", not "flash").
/// </summary>
public struct EnvelopeFollower(float attackSeconds = 0.015f, float releaseSeconds = 0.25f)
{
    private float _current;

    public float AttackSeconds { get; set; } = MathF.Max(attackSeconds, 1e-4f);
    public float ReleaseSeconds { get; set; } = MathF.Max(releaseSeconds, 1e-4f);
    public readonly float Current => _current;

    public float Update(float input, float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return _current;

        var tau = input > _current ? AttackSeconds : ReleaseSeconds;
        var k = 1f - MathF.Exp(-deltaSeconds / tau);
        _current += (input - _current) * k;
        return _current;
    }

    public void Reset() => _current = 0f;
}

/// <summary>
/// Eases a colour toward a target in Oklab. The rule from the brief is that colours must
/// never switch abruptly (section 7), which applies equally to the user dragging a picker
/// and to album artwork changing between tracks.
///
/// Interpolation runs from the colour currently displayed toward the target every tick, so
/// retargeting mid-transition is continuous - there is no snap when a second track change
/// arrives before the first crossfade has finished.
/// </summary>
public struct ColorTransition(RgbColor initial, float tau = 0.6f)
{
    private OklabColor _current = Oklab.FromRgb(initial);

    public float Tau { get; set; } = MathF.Max(tau, 1e-4f);

    public readonly RgbColor Current => Oklab.ToRgb(_current);
    public readonly OklabColor CurrentLab => _current;

    public RgbColor Update(RgbColor target, float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return Current;

        var t = Oklab.FromRgb(target);
        var k = 1f - MathF.Exp(-deltaSeconds / Tau);

        _current = new OklabColor(
            _current.L + (t.L - _current.L) * k,
            _current.A + (t.A - _current.A) * k,
            _current.B + (t.B - _current.B) * k);

        return Current;
    }

    public void Snap(RgbColor color) => _current = Oklab.FromRgb(color);
}
