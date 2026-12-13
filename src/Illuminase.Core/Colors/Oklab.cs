namespace Illuminase.Core.Colors;

/// <summary>
/// A colour in the Oklab perceptual space (Bjorn Ottosson, 2020).
/// L is perceived lightness; A and B are the green-red and blue-yellow opponent axes.
/// </summary>
public readonly record struct OklabColor(float L, float A, float B)
{
    /// <summary>Chroma - distance from the neutral axis. Grey is 0.</summary>
    public float Chroma => MathF.Sqrt(A * A + B * B);

    /// <summary>Hue angle in radians.</summary>
    public float Hue => MathF.Atan2(B, A);
}

/// <summary>
/// sRGB to Oklab conversion and perceptual interpolation.
///
/// Why this exists at all: interpolating between two colours in sRGB passes through the
/// wrong middle. Blue to orange goes via a dead grey; blue to yellow dips in brightness.
/// Since the whole product is a slow gradient that the user stares at, the midpoint of an
/// interpolation is not a detail - it is most of what they see. Oklab was chosen over
/// CIELAB because it is markedly better behaved for blues, which dominate the default
/// palette and most album artwork.
/// </summary>
public static class Oklab
{
    // -- sRGB transfer function -------------------------------------------------------

    private static float ToLinear(float c)
        => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private static float ToGamma(float c)
        => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;

    // -- Conversion -------------------------------------------------------------------

    public static OklabColor FromRgb(RgbColor rgb)
    {
        var r = ToLinear(rgb.R);
        var g = ToLinear(rgb.G);
        var b = ToLinear(rgb.B);

        // Linear sRGB to an approximate cone response (LMS).
        var l = 0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b;
        var m = 0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b;
        var s = 0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b;

        // Cube root applies the nonlinearity that makes the space perceptually uniform.
        var l_ = MathF.Cbrt(l);
        var m_ = MathF.Cbrt(m);
        var s_ = MathF.Cbrt(s);

        return new OklabColor(
            0.2104542553f * l_ + 0.7936177850f * m_ - 0.0040720468f * s_,
            1.9779984951f * l_ - 2.4285922050f * m_ + 0.4505937099f * s_,
            0.0259040371f * l_ + 0.7827717662f * m_ - 0.8086757660f * s_);
    }

    public static RgbColor ToRgb(OklabColor lab)
    {
        var l_ = lab.L + 0.3963377774f * lab.A + 0.2158037573f * lab.B;
        var m_ = lab.L - 0.1055613458f * lab.A - 0.0638541728f * lab.B;
        var s_ = lab.L - 0.0894841775f * lab.A - 1.2914855480f * lab.B;

        var l = l_ * l_ * l_;
        var m = m_ * m_ * m_;
        var s = s_ * s_ * s_;

        var r = 4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s;
        var g = -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s;
        var b = -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s;

        // Clamp after the gamma encode: values slightly outside the sRGB gamut are common
        // and clipping them here is the standard, visually benign resolution.
        return new RgbColor(
            Math.Clamp(ToGamma(r), 0f, 1f),
            Math.Clamp(ToGamma(g), 0f, 1f),
            Math.Clamp(ToGamma(b), 0f, 1f));
    }

    // -- Interpolation ----------------------------------------------------------------

    /// <summary>Linear interpolation within Oklab, then back to sRGB.</summary>
    public static RgbColor Lerp(RgbColor from, RgbColor to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var a = FromRgb(from);
        var b = FromRgb(to);

        return ToRgb(new OklabColor(
            a.L + (b.L - a.L) * t,
            a.A + (b.A - a.A) * t,
            a.B + (b.B - a.B) * t));
    }

    /// <summary>
    /// Interpolation that travels around the hue circle rather than straight across it,
    /// always taking the shorter arc. Keeps chroma up through the midpoint, so a
    /// blue-to-orange sweep passes through purple and red instead of through grey.
    /// Used for the Flow and Rainbow animation modes.
    /// </summary>
    public static RgbColor LerpThroughHue(RgbColor from, RgbColor to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var a = FromRgb(from);
        var b = FromRgb(to);

        var ca = a.Chroma;
        var cb = b.Chroma;

        // With a near-neutral endpoint there is no meaningful hue to travel through, so
        // fall back to the straight path rather than spinning around an arbitrary angle.
        if (ca < 1e-4f || cb < 1e-4f) return Lerp(from, to, t);

        var ha = a.Hue;
        var hb = b.Hue;

        var delta = hb - ha;
        while (delta > MathF.PI) delta -= 2f * MathF.PI;
        while (delta < -MathF.PI) delta += 2f * MathF.PI;

        var h = ha + delta * t;
        var c = ca + (cb - ca) * t;
        var l = a.L + (b.L - a.L) * t;

        return ToRgb(new OklabColor(l, c * MathF.Cos(h), c * MathF.Sin(h)));
    }

    /// <summary>
    /// Scales perceived lightness while preserving hue and chroma. This is what the glow
    /// control uses so that brightening the light does not wash the colour out, which is
    /// exactly what multiplying the sRGB components would do.
    /// </summary>
    public static RgbColor ScaleLightness(RgbColor color, float factor)
    {
        var lab = FromRgb(color);
        return ToRgb(lab with { L = Math.Clamp(lab.L * factor, 0f, 1f) });
    }
}
