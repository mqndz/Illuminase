using Illuminase.Core.Colors;
using Illuminase.Core.Media;
using Illuminase.Core.Settings;
using Xunit;

namespace Illuminase.Tests;

public class PaletteExtractorTests
{
    private static byte[] SolidBuffer(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var o = i * 4;
            pixels[o] = b;
            pixels[o + 1] = g;
            pixels[o + 2] = r;
            pixels[o + 3] = a;
        }
        return pixels;
    }

    [Fact]
    public void Solid_colour_buffer_extracts_that_colour_as_dominant()
    {
        var pixels = SolidBuffer(8, 8, 0xE0, 0x40, 0x30);
        var palette = PaletteExtractor.Extract(pixels, 8, 8);

        Assert.True(palette.Success);
        Assert.InRange(palette.Dominant.R8, 0xE0 - 2, 0xE0 + 2);
        Assert.InRange(palette.Dominant.G8, 0x40 - 2, 0x40 + 2);
        Assert.InRange(palette.Dominant.B8, 0x30 - 2, 0x30 + 2);
    }

    [Fact]
    public void Checkerboard_extracts_both_source_colours()
    {
        const int size = 8;
        var pixels = new byte[size * size * 4];

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var o = (y * size + x) * 4;
                var red = (x + y) % 2 == 0;

                pixels[o] = (byte)(red ? 0x10 : 0xE0);     // B
                pixels[o + 1] = (byte)(red ? 0x10 : 0x20); // G
                pixels[o + 2] = (byte)(red ? 0xE0 : 0x10); // R
                pixels[o + 3] = 255;
            }
        }

        var palette = PaletteExtractor.Extract(pixels, size, size);

        Assert.True(palette.Success);

        // Order between Dominant/Secondary is not guaranteed for an exact tie, but both
        // source colours must appear as one or the other.
        var picks = new[] { palette.Dominant, palette.Secondary };
        Assert.Contains(picks, c => c.R8 > 200 && c.G8 < 60 && c.B8 < 60);
        Assert.Contains(picks, c => c.B8 > 200 && c.R8 < 60);
    }

    [Fact]
    public void Near_monochrome_buffer_still_succeeds_with_a_grey_fallback()
    {
        var pixels = SolidBuffer(8, 8, 0x80, 0x80, 0x82);
        var palette = PaletteExtractor.Extract(pixels, 8, 8);

        Assert.True(palette.Success);
        Assert.InRange(palette.Dominant.Luminance, 0.4f, 0.65f);
    }

    [Fact]
    public void Fully_transparent_buffer_fails()
    {
        var pixels = SolidBuffer(8, 8, 0xFF, 0x00, 0x00, a: 0);
        var palette = PaletteExtractor.Extract(pixels, 8, 8);

        Assert.False(palette.Success);
    }

    [Fact]
    public void Degenerate_dimensions_fail_without_throwing()
    {
        Assert.False(PaletteExtractor.Extract(ReadOnlySpan<byte>.Empty, 0, 0).Success);
        Assert.False(PaletteExtractor.Extract(new byte[4], 8, 8).Success); // buffer too short for the claimed size
    }
}

public class MediaColorSelectorTests
{
    private static readonly AlbumPalette SuccessPalette = new()
    {
        Dominant = RgbColor.FromBytes(0xE0, 0x40, 0x30),
        Secondary = RgbColor.FromBytes(0x30, 0x40, 0xE0),
        Accent = RgbColor.FromBytes(0x40, 0xE0, 0x30),
        Success = true,
    };

    [Fact]
    public void Uses_album_colours_when_enabled_not_overridden_and_extraction_succeeded()
    {
        var music = new MusicSettings { UseAlbumArtColors = true, OverrideAlbumColors = false };
        var (primary, secondary) = MediaColorSelector.Resolve(music, SuccessPalette);

        Assert.Equal(SuccessPalette.Dominant, primary);
        Assert.Equal(SuccessPalette.Secondary, secondary);
    }

    [Fact]
    public void Falls_back_to_configured_colours_when_disabled()
    {
        var music = new MusicSettings { UseAlbumArtColors = false, OverrideAlbumColors = false };
        var (primary, secondary) = MediaColorSelector.Resolve(music, SuccessPalette);

        Assert.Null(primary);
        Assert.Null(secondary);
    }

    [Fact]
    public void Falls_back_to_configured_colours_when_overridden()
    {
        var music = new MusicSettings { UseAlbumArtColors = true, OverrideAlbumColors = true };
        var (primary, secondary) = MediaColorSelector.Resolve(music, SuccessPalette);

        Assert.Null(primary);
        Assert.Null(secondary);
    }

    [Fact]
    public void Falls_back_to_configured_colours_when_extraction_failed()
    {
        var music = new MusicSettings { UseAlbumArtColors = true, OverrideAlbumColors = false };
        var (primary, secondary) = MediaColorSelector.Resolve(music, AlbumPalette.Failed);

        Assert.Null(primary);
        Assert.Null(secondary);
    }
}

public class NowPlayingInfoTests
{
    [Fact]
    public void None_reports_no_session_and_closed_state()
    {
        var info = NowPlayingInfo.None;

        Assert.False(info.HasSession);
        Assert.Equal(PlaybackState.Closed, info.State);
        Assert.Null(info.Title);
    }
}
