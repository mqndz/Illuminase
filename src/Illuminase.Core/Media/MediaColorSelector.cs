using Illuminase.Core.Colors;
using Illuminase.Core.Settings;

namespace Illuminase.Core.Media;

/// <summary>
/// Decides whether the lighting should follow the album artwork or the user's configured
/// colours, given the current Music settings and the latest extracted palette.
///
/// Pulled out as its own pure function, rather than inlined where it is used, so the four
/// boolean combinations of "use album colours" x "override" x "extraction succeeded" are each
/// independently unit-testable without a live SMTC session or a decoded image.
/// </summary>
public static class MediaColorSelector
{
    /// <summary>Returns null for both when the configured lighting colours should be used unchanged.</summary>
    public static (RgbColor? Primary, RgbColor? Secondary) Resolve(MusicSettings music, AlbumPalette palette)
    {
        if (!music.UseAlbumArtColors || music.OverrideAlbumColors || !palette.Success)
            return (null, null);

        return (palette.Dominant, palette.Secondary);
    }
}
