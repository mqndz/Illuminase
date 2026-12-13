using Illuminase.Core.Colors;

namespace Illuminase.Core.Media;

/// <summary>
/// A small palette pulled from the currently playing track's artwork.
///
/// <see cref="Success"/> is false whenever extraction did not happen or did not produce a
/// usable result - no session, no artwork, a decode failure, or an image with essentially no
/// colour to extract. Consumers check this rather than treating a default-initialised
/// <see cref="RgbColor"/> as a real answer, so a genuinely black album cover cannot be
/// mistaken for "extraction failed".
/// </summary>
public readonly record struct AlbumPalette
{
    public RgbColor Dominant { get; init; }
    public RgbColor Secondary { get; init; }
    public RgbColor Accent { get; init; }
    public bool Success { get; init; }

    public static AlbumPalette Failed => new() { Success = false };
}
