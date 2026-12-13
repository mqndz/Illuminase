using System.Runtime.InteropServices;
using Illuminase.Core.Colors;
using Illuminase.Core.Settings;

namespace Illuminase.Rendering;

/// <summary>
/// Per-edge gain, used by Spectrum music-sync mode to send different frequency bands to
/// different sides of the display: bass to the bottom, mids to the sides, treble to the top.
/// A gain of 1 everywhere is the neutral, non-spectrum case.
/// </summary>
public readonly record struct EdgeGains(float Top, float Right, float Bottom, float Left)
{
    public static readonly EdgeGains Uniform = new(1f, 1f, 1f, 1f);

    public EdgeGains Scaled(float k) => new(Top * k, Right * k, Bottom * k, Left * k);
}

/// <summary>
/// Everything the renderer needs for one frame, fully resolved.
///
/// By the time a value reaches this struct every source of modulation has already been
/// applied: user settings, animation, audio, battery scaling and idle fading. The renderer
/// therefore contains no policy at all - it draws exactly what it is given, which keeps the
/// interesting behaviour testable without a GPU.
/// </summary>
public readonly record struct LightingFrame
{
    /// <summary>First gradient stop, already eased toward its target.</summary>
    public required RgbColor Primary { get; init; }

    /// <summary>Second gradient stop. Ignored when <see cref="UseGradient"/> is false.</summary>
    public required RgbColor Secondary { get; init; }

    public required bool UseGradient { get; init; }

    /// <summary>0..1. Share of the perimeter dominated by the primary colour.</summary>
    public required float Balance { get; init; }

    /// <summary>0..1. Drives opacity, falloff softness and reach together.</summary>
    public required float Glow { get; init; }

    /// <summary>0..1. Band depth, mapped to physical pixels against the short screen edge.</summary>
    public required float Thickness { get; init; }

    /// <summary>0..1 master multiplier from audio level, idle fading and pausing.</summary>
    public required float Intensity { get; init; }

    /// <summary>0..1. Rotates the gradient around the perimeter for Flow mode.</summary>
    public required float FlowOffset { get; init; }

    public required EdgeGains Edges { get; init; }

    /// <summary>Seconds since the renderer started. Only used to animate the dither pattern.</summary>
    public required float TimeSeconds { get; init; }

    public required QualityLevel Quality { get; init; }

    /// <summary>
    /// Per-position deformation of the perimeter, or null when nothing is driving it.
    ///
    /// Null is the neutral case and reproduces the pre-field behaviour exactly: the renderer
    /// skips the field and the band keeps one depth all the way round. Not "required", so
    /// every existing construction site keeps compiling and keeps meaning what it meant.
    /// </summary>
    public PerimeterField? Field { get; init; }

    /// <summary>
    /// How much of the band depth the field is allowed to add, already scaled by style and
    /// motion depth. Never exceeds <see cref="PerimeterField.MaxDisplacement"/>, which is the
    /// headroom the renderer builds its geometry against.
    /// </summary>
    public float FieldDisplacement { get; init; }

    /// <summary>Brightness of the transient highlight layer, 0 disables it.</summary>
    public float FieldHighlight { get; init; }

    /// <summary>
    /// Weight of the wide, soft ambient layer of the glow, 0..1. Driven by how intense the
    /// current passage of music is, so a big section genuinely spreads further rather than
    /// just getting brighter in place.
    /// </summary>
    public float AmbientWeight { get; init; }

    /// <summary>Weight of the tight core layer that hugs the very edge, 0..1.</summary>
    public float CoreWeight { get; init; }

    public static LightingFrame Neutral => new()
    {
        Primary = RgbColor.FromBytes(0x7C, 0x3A, 0xED),
        Secondary = RgbColor.FromBytes(0x06, 0xB6, 0xD4),
        UseGradient = true,
        Balance = 0.6f,
        Glow = 0.7f,
        Thickness = 0.35f,
        Intensity = 1f,
        FlowOffset = 0f,
        Edges = EdgeGains.Uniform,
        TimeSeconds = 0f,
        Quality = QualityLevel.Balanced,
        Field = null,
        FieldDisplacement = 0f,
        FieldHighlight = 0f,
        AmbientWeight = 0f,
        CoreWeight = 0f,
    };

    /// <summary>
    /// Maps the normalised thickness control to physical pixels.
    ///
    /// The curve is deliberately non-linear. The reference product describes a range from
    /// "a whisper along the bezel" to "a wash that fills the whole room", and a linear
    /// mapping would spend most of the slider travel in the wash region where a few pixels
    /// either way are invisible, leaving no useful precision at the thin end where they are
    /// very visible. An exponent of 1.8 gives the thin rim about half the slider.
    /// </summary>
    public static int ThicknessToPixels(float thickness01, int shortEdgePx)
    {
        // The upper bound has to be computed before it is used as a clamp maximum, and the
        // lower bound folded under it. A surface can legitimately be a couple of pixels for
        // a frame - the settings preview is created at 1x1 and only sized once layout runs -
        // and Math.Clamp throws outright when its minimum exceeds its maximum. That was
        // firing on every frame until the preview got its real size.
        var upper = MathF.Max(shortEdgePx * 0.49f, 1f);
        var lower = MathF.Min(2f, upper);

        var t = Math.Clamp(thickness01, 0f, 1f);
        var maxPx = shortEdgePx * 0.34f;
        var px = 4f + MathF.Pow(t, 1.8f) * (maxPx - 4f);

        return (int)MathF.Round(Math.Clamp(px, lower, upper));
    }
}

/// <summary>
/// The GPU constant buffer, laid out to match the <c>GlowParams</c> cbuffer in Glow.hlsl
/// exactly. Every float4 boundary is respected, so HLSL packing rules introduce no
/// surprises; total size is 112 bytes.
///
/// If a field is added here it must be added in the same position in the shader.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct GlowConstants
{
    public float ResolutionX;
    public float ResolutionY;
    public float Thickness;
    public float FalloffPower;

    public float Intensity;
    public float FlowOffset;
    public float BalanceExponent;
    public float Time;

    public float PrimaryL;
    public float PrimaryA;
    public float PrimaryB;
    public float PrimaryPad;

    public float SecondaryL;
    public float SecondaryA;
    public float SecondaryB;
    public float SecondaryPad;

    public float EdgeTop;
    public float EdgeRight;
    public float EdgeBottom;
    public float EdgeLeft;

    public float DitherAmount;
    public float UseGradient;
    public float CornerBoost;
    public float Pad;

    public float DisplacementScale;
    public float HighlightGain;
    public float AmbientWeight;
    public float CoreWeight;

    /// <summary>
    /// Translates the resolved frame into shader uniforms.
    ///
    /// The glow control is deliberately mapped onto three things at once - opacity,
    /// falloff exponent and corner reach - because that is what reads as "more light"
    /// rather than "more opaque". Mapping it to opacity alone produces a flat, stickered
    /// look; mapping it to blur radius alone makes low settings invisible.
    /// </summary>
    public static GlowConstants From(in LightingFrame frame, int widthPx, int heightPx)
    {
        var glow = Math.Clamp(frame.Glow, 0f, 1f);
        var shortEdge = Math.Min(widthPx, heightPx);

        var primaryLab = Oklab.FromRgb(frame.Primary);
        var secondaryLab = Oklab.FromRgb(frame.Secondary);

        // Balance 0.5 is an even split. Converting to an exponent keeps the gradient smooth
        // at every setting, which a hard split point would not.
        var balance = Math.Clamp(frame.Balance, 0.05f, 0.95f);
        var balanceExponent = balance / (1f - balance);

        var dither = frame.Quality switch
        {
            QualityLevel.Low => 0f,
            QualityLevel.High => 2.0f / 255f,
            _ => 1.0f / 255f,
        };

        return new GlowConstants
        {
            ResolutionX = widthPx,
            ResolutionY = heightPx,
            Thickness = LightingFrame.ThicknessToPixels(frame.Thickness, shortEdge),
            FalloffPower = Lerp(3.2f, 1.05f, glow),

            Intensity = Lerp(0.18f, 1.0f, glow) * Math.Clamp(frame.Intensity, 0f, 1f),
            FlowOffset = frame.FlowOffset,
            BalanceExponent = balanceExponent,
            Time = frame.TimeSeconds,

            PrimaryL = primaryLab.L,
            PrimaryA = primaryLab.A,
            PrimaryB = primaryLab.B,

            SecondaryL = secondaryLab.L,
            SecondaryA = secondaryLab.A,
            SecondaryB = secondaryLab.B,

            EdgeTop = frame.Edges.Top,
            EdgeRight = frame.Edges.Right,
            EdgeBottom = frame.Edges.Bottom,
            EdgeLeft = frame.Edges.Left,

            DitherAmount = dither,
            UseGradient = frame.UseGradient ? 1f : 0f,
            // Gentle. A corner genuinely receives light from two edges, so some lift is
            // right, but the first working version of the corner maths measured 23%
            // brighter at the corner than mid-edge, which read as four hot spots rather
            // than an even rim. Around 12% looks natural.
            CornerBoost = 0.08f + 0.20f * glow,

            // Zero displacement and zero highlight make the shader collapse to the
            // single-layer band it drew before the field existed, which is what every
            // non-reactive path still wants.
            DisplacementScale = Math.Clamp(frame.FieldDisplacement, 0f, PerimeterField.MaxDisplacement),
            HighlightGain = Math.Max(frame.FieldHighlight, 0f),
            // Dropped entirely on the Low tier. Each one costs a pow per pixel, and the
            // tier exists for GPUs where that is worth saving; the deformation itself is the
            // point of the effect and stays.
            AmbientWeight = frame.Quality == QualityLevel.Low ? 0f : Math.Clamp(frame.AmbientWeight, 0f, 1f),
            CoreWeight = frame.Quality == QualityLevel.Low ? 0f : Math.Clamp(frame.CoreWeight, 0f, 1f),
        };
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
