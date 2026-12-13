using System.Runtime.Versioning;
using Illuminase.Core;
using Illuminase.Core.Colors;
using Illuminase.Core.Media;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Illuminase.Media;

/// <summary>
/// Decodes an SMTC thumbnail stream and hands the pixels to
/// <see cref="PaletteExtractor"/>.
///
/// The only place a real image gets decoded. Downscaling before extraction keeps every track
/// change cheap - a full-resolution cover is unnecessary precision for a three-colour
/// palette - and everything is wrapped so that a corrupt thumbnail, an unsupported codec, or
/// a player that hands back an empty stream degrades to <see cref="AlbumPalette.Failed"/>
/// rather than taking the media pipeline down. That is the concrete mechanism behind the
/// spec's "gracefully fall back to the user's configured colours" requirement.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class AlbumArtDecoder
{
    private const uint TargetSize = 48;

    public static async Task<AlbumPalette> DecodeAsync(IRandomAccessStreamReference thumbnailRef)
    {
        try
        {
            using var stream = await thumbnailRef.OpenReadAsync();
            if (stream.Size == 0) return AlbumPalette.Failed;

            var decoder = await BitmapDecoder.CreateAsync(stream);

            var transform = new BitmapTransform
            {
                ScaledWidth = ScaledDimension(decoder.PixelWidth, decoder.PixelHeight, out var scaledHeight),
                ScaledHeight = scaledHeight,
                InterpolationMode = BitmapInterpolationMode.Linear,
            };

            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);

            var pixels = pixelProvider.DetachPixelData();

            return PaletteExtractor.Extract(pixels, (int)transform.ScaledWidth, (int)transform.ScaledHeight);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not decode album artwork; falling back to configured colours.", ex);
            return AlbumPalette.Failed;
        }
    }

    private static uint ScaledDimension(uint width, uint height, out uint scaledHeight)
    {
        if (width == 0 || height == 0)
        {
            scaledHeight = TargetSize;
            return TargetSize;
        }

        if (width >= height)
        {
            scaledHeight = Math.Max(1, (uint)(TargetSize * height / (double)width));
            return TargetSize;
        }

        var scaledWidth = Math.Max(1, (uint)(TargetSize * width / (double)height));
        scaledHeight = TargetSize;
        return scaledWidth;
    }
}
