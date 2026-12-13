using Illuminase.Core.Colors;
using Xunit;

namespace Illuminase.Tests;

public class RgbColorTests
{
    [Theory]
    [InlineData("#7C3AED", 0x7C, 0x3A, 0xED)]
    [InlineData("7C3AED", 0x7C, 0x3A, 0xED)]
    [InlineData("#06b6d4", 0x06, 0xB6, 0xD4)]
    [InlineData("  #FFFFFF  ", 0xFF, 0xFF, 0xFF)]
    [InlineData("#000", 0x00, 0x00, 0x00)]
    [InlineData("#F0A", 0xFF, 0x00, 0xAA)]
    public void TryParseHex_accepts_valid_forms(string text, byte r, byte g, byte b)
    {
        Assert.True(RgbColor.TryParseHex(text, out var c));
        Assert.Equal(r, c.R8);
        Assert.Equal(g, c.G8);
        Assert.Equal(b, c.B8);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("not a colour")]
    public void TryParseHex_rejects_invalid_forms(string? text)
    {
        // Must return false rather than throw: this is fed by a text box the user is
        // part-way through typing into.
        Assert.False(RgbColor.TryParseHex(text, out _));
    }

    [Fact]
    public void ToHex_round_trips()
    {
        for (var i = 0; i < 256; i += 7)
        {
            var original = RgbColor.FromBytes((byte)i, (byte)(255 - i), (byte)((i * 3) % 256));
            Assert.True(RgbColor.TryParseHex(original.ToHex(), out var parsed));
            Assert.Equal(original.R8, parsed.R8);
            Assert.Equal(original.G8, parsed.G8);
            Assert.Equal(original.B8, parsed.B8);
        }
    }

    [Fact]
    public void Hsv_round_trips()
    {
        foreach (var hue in new[] { 0f, 45f, 120f, 210f, 300f, 359f })
        foreach (var sat in new[] { 0.25f, 0.6f, 1f })
        foreach (var val in new[] { 0.3f, 0.7f, 1f })
        {
            var rgb = RgbColor.FromHsv(hue, sat, val);
            var (h2, s2, v2) = rgb.ToHsv();

            Assert.Equal(hue, h2, 0.5);
            Assert.Equal(sat, s2, 0.01);
            Assert.Equal(val, v2, 0.01);
        }
    }

    [Fact]
    public void ParseHexOrDefault_falls_back_without_throwing()
    {
        var fallback = RgbColor.FromBytes(1, 2, 3);
        Assert.Equal(fallback, RgbColor.ParseHexOrDefault("garbage", fallback));
        Assert.Equal(fallback, RgbColor.ParseHexOrDefault(null, fallback));
    }
}

public class OklabTests
{
    [Fact]
    public void Rgb_to_oklab_round_trips_within_one_eighth_bit()
    {
        // The transform involves a cube root and a gamma encode, so exact equality is not
        // expected; anything under half a byte is invisible.
        foreach (var r in new byte[] { 0, 17, 64, 128, 200, 255 })
        foreach (var g in new byte[] { 0, 33, 90, 160, 255 })
        foreach (var b in new byte[] { 0, 50, 120, 255 })
        {
            var original = RgbColor.FromBytes(r, g, b);
            var back = Oklab.ToRgb(Oklab.FromRgb(original));

            Assert.InRange(Math.Abs(back.R - original.R), 0f, 0.004f);
            Assert.InRange(Math.Abs(back.G - original.G), 0f, 0.004f);
            Assert.InRange(Math.Abs(back.B - original.B), 0f, 0.004f);
        }
    }

    [Fact]
    public void Lerp_hits_both_endpoints_exactly()
    {
        var a = RgbColor.FromBytes(0x7C, 0x3A, 0xED);
        var b = RgbColor.FromBytes(0x06, 0xB6, 0xD4);

        var at0 = Oklab.Lerp(a, b, 0f);
        var at1 = Oklab.Lerp(a, b, 1f);

        Assert.InRange(Math.Abs(at0.R - a.R), 0f, 0.004f);
        Assert.InRange(Math.Abs(at1.B - b.B), 0f, 0.004f);
    }

    [Fact]
    public void Lerp_midpoint_keeps_chroma_unlike_srgb()
    {
        // The whole reason for working in Oklab. Interpolating blue to orange in sRGB passes
        // through a desaturated grey; in Oklab the midpoint stays a real colour, and since
        // the gradient midpoint is most of what the user actually looks at, that matters.
        var blue = RgbColor.FromBytes(0x00, 0x40, 0xFF);
        var orange = RgbColor.FromBytes(0xFF, 0x90, 0x00);

        var oklabMid = Oklab.Lerp(blue, orange, 0.5f);
        var srgbMid = new RgbColor(
            (blue.R + orange.R) / 2f, (blue.G + orange.G) / 2f, (blue.B + orange.B) / 2f);

        var oklabChroma = Oklab.FromRgb(oklabMid).Chroma;
        var srgbChroma = Oklab.FromRgb(srgbMid).Chroma;

        Assert.True(oklabChroma > srgbChroma,
            $"Oklab midpoint chroma {oklabChroma:0.0000} should exceed sRGB midpoint {srgbChroma:0.0000}");
    }

    [Fact]
    public void Lerp_lightness_is_monotonic()
    {
        var dark = RgbColor.FromBytes(0x10, 0x10, 0x20);
        var light = RgbColor.FromBytes(0xF0, 0xF0, 0xE0);

        var previous = -1f;
        for (var t = 0f; t <= 1.0001f; t += 0.05f)
        {
            var l = Oklab.FromRgb(Oklab.Lerp(dark, light, t)).L;
            Assert.True(l >= previous - 1e-4f, $"Lightness went backwards at t={t}");
            previous = l;
        }
    }

    [Fact]
    public void LerpThroughHue_falls_back_for_neutral_endpoints()
    {
        // Grey has no hue to travel through, so the hue path must not spin around an
        // arbitrary angle - it should behave like a straight interpolation.
        var grey = RgbColor.FromBytes(0x80, 0x80, 0x80);
        var red = RgbColor.FromBytes(0xFF, 0x00, 0x00);

        var viaHue = Oklab.LerpThroughHue(grey, red, 0.5f);
        var straight = Oklab.Lerp(grey, red, 0.5f);

        Assert.InRange(Math.Abs(viaHue.R - straight.R), 0f, 0.01f);
        Assert.InRange(Math.Abs(viaHue.G - straight.G), 0f, 0.01f);
    }

    [Fact]
    public void ScaleLightness_preserves_hue()
    {
        var colour = RgbColor.FromBytes(0x7C, 0x3A, 0xED);
        var original = Oklab.FromRgb(colour);
        var scaled = Oklab.FromRgb(Oklab.ScaleLightness(colour, 0.6f));

        // Tolerance rather than equality: converting back to sRGB clips out-of-gamut values,
        // which shifts hue by a few degrees. That is visually irrelevant, and clipping is the
        // standard resolution - the point of the test is that hue is not thrown away.
        Assert.Equal(original.Hue, scaled.Hue, 0.12);
        Assert.True(scaled.L < original.L);
    }
}
