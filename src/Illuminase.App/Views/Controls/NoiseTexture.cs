using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Illuminase.App.Views.Controls;

/// <summary>
/// A small tileable film-grain texture for the background-depth treatment in spec §21,
/// generated once in code rather than shipped as a binary asset - a few hundred random bytes
/// cost nothing to compute at startup and need no source-control tracking or licensing
/// thought. Meant to be tiled via <c>ImageBrush TileMode="Tile"</c> at a very low opacity (2-3%
/// per the spec) - the bitmap itself is plain, visible noise; the subtlety comes entirely from
/// how translucent the caller renders it.
/// </summary>
public static class NoiseTexture
{
    private static BitmapSource? _cached;

    /// <summary>A 64x64 Pbgra32 bitmap of independent per-pixel grey noise, frozen for cross-thread reuse.</summary>
    public static BitmapSource Tile => _cached ??= Generate(64);

    private static BitmapSource Generate(int size)
    {
        var bmp = new WriteableBitmap(size, size, 96, 96, PixelFormats.Pbgra32, null);
        var pixels = new byte[size * size * 4];

        // A fixed seed: the grain should look the same on every launch rather than shifting
        // pattern each time, which would read as a rendering glitch rather than texture.
        var rng = new Random(0xC0FFEE);

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var v = (byte)rng.Next(40, 216);
            pixels[i] = v;       // B
            pixels[i + 1] = v;   // G
            pixels[i + 2] = v;   // R
            pixels[i + 3] = 255; // A - opacity is applied by the caller's brush/element instead
        }

        bmp.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        bmp.Freeze();
        return bmp;
    }
}
