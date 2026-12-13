using System.Globalization;

namespace Illuminase.Core.Colors;

/// <summary>
/// A colour in the sRGB gamut, stored as normalised 0..1 components.
///
/// Floats rather than bytes because everything downstream of this type - gradient
/// interpolation, Oklab conversion, shader constants - works in floating point, and
/// quantising to 8 bits at every step visibly bands a slow gradient.
/// </summary>
public readonly record struct RgbColor(float R, float G, float B)
{
    public static readonly RgbColor Black = new(0f, 0f, 0f);
    public static readonly RgbColor White = new(1f, 1f, 1f);

    public static RgbColor FromBytes(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f);

    public byte R8 => (byte)Math.Clamp(MathF.Round(R * 255f), 0f, 255f);
    public byte G8 => (byte)Math.Clamp(MathF.Round(G * 255f), 0f, 255f);
    public byte B8 => (byte)Math.Clamp(MathF.Round(B * 255f), 0f, 255f);

    /// <summary>Relative luminance (Rec. 709), used for contrast decisions in the UI.</summary>
    public float Luminance => 0.2126f * R + 0.7152f * G + 0.0722f * B;

    public RgbColor Clamped() => new(
        Math.Clamp(R, 0f, 1f),
        Math.Clamp(G, 0f, 1f),
        Math.Clamp(B, 0f, 1f));

    public string ToHex() => string.Create(CultureInfo.InvariantCulture, $"#{R8:X2}{G8:X2}{B8:X2}");

    /// <summary>
    /// Parses #RRGGBB, #RGB, or the same without the leading hash. Returns false rather than
    /// throwing, because this is fed directly by a text box the user is mid-way through typing in.
    /// </summary>
    public static bool TryParseHex(string? text, out RgbColor color)
    {
        color = Black;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];

        if (s.Length == 3)
        {
            // #RGB shorthand: each nibble is doubled, so F -> FF.
            if (!byte.TryParse(s[..1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r3) ||
                !byte.TryParse(s[1..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g3) ||
                !byte.TryParse(s[2..3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b3))
                return false;

            color = FromBytes((byte)(r3 * 17), (byte)(g3 * 17), (byte)(b3 * 17));
            return true;
        }

        if (s.Length != 6) return false;

        if (!byte.TryParse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return false;

        color = FromBytes(r, g, b);
        return true;
    }

    public static RgbColor ParseHexOrDefault(string? text, RgbColor fallback)
        => TryParseHex(text, out var c) ? c : fallback;

    /// <summary>
    /// HSV to RGB. Used by the colour wheel control, where the user is manipulating hue and
    /// saturation directly and a perceptual space would make the wheel behave unexpectedly.
    /// </summary>
    public static RgbColor FromHsv(float hueDegrees, float saturation, float value)
    {
        var h = ((hueDegrees % 360f) + 360f) % 360f / 60f;
        var s = Math.Clamp(saturation, 0f, 1f);
        var v = Math.Clamp(value, 0f, 1f);

        var c = v * s;
        var x = c * (1f - MathF.Abs(h % 2f - 1f));
        var m = v - c;

        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x),
        };

        return new RgbColor(r + m, g + m, b + m);
    }

    public (float Hue, float Saturation, float Value) ToHsv()
    {
        var max = MathF.Max(R, MathF.Max(G, B));
        var min = MathF.Min(R, MathF.Min(G, B));
        var delta = max - min;

        float hue;
        if (delta < 1e-6f) hue = 0f;
        else if (max == R) hue = 60f * (((G - B) / delta) % 6f);
        else if (max == G) hue = 60f * ((B - R) / delta + 2f);
        else hue = 60f * ((R - G) / delta + 4f);

        if (hue < 0f) hue += 360f;

        var sat = max < 1e-6f ? 0f : delta / max;
        return (hue, sat, max);
    }
}
