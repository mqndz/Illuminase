using Illuminase.Core.Media;

namespace Illuminase.Core.Colors;

/// <summary>
/// Extracts a small palette (dominant / secondary / accent) from a decoded BGRA8 pixel
/// buffer.
///
/// Deliberately takes raw pixels rather than an encoded image: decoding is Windows-specific
/// (WIC via WinRT - see Illuminase.Media's AlbumArtDecoder) and this algorithm has nothing to do
/// with any particular OS API, so keeping it pixel-in makes it directly testable with
/// synthetic buffers - no WinRT, no file I/O, no GPU.
///
/// Works in Oklab rather than raw RGB for the same reason the rest of the colour pipeline
/// does: bucketing and measuring separation in a perceptually uniform space means the result
/// does not depend on which hue happens to dominate the artwork.
/// </summary>
public static class PaletteExtractor
{
    private const float LStep = 0.08f;
    private const float AStep = 0.045f;
    private const float BStep = 0.045f;

    /// <summary>Minimum Oklab distance for two picks to count as visually distinct.</summary>
    private const float MinSeparation = 0.06f;

    /// <summary>Chroma below this is treated as essentially grey when preferring a vivid pick.</summary>
    private const float ChromaThreshold = 0.02f;

    private const int MaxSamples = 4096;
    private const byte AlphaCutoff = 16;

    private readonly record struct Candidate(OklabColor Color, int Count);

    public static AlbumPalette Extract(ReadOnlySpan<byte> bgra8, int width, int height)
    {
        if (width <= 0 || height <= 0) return AlbumPalette.Failed;

        var pixelCount = width * height;
        if (bgra8.Length < pixelCount * 4) return AlbumPalette.Failed;

        // Bounds the cost of a very large source image; a decoded thumbnail is expected to
        // already be small, so this stride is normally 1.
        var stride = Math.Max(1, pixelCount / MaxSamples);

        var buckets = new Dictionary<(int, int, int), (double SumL, double SumA, double SumB, int Count)>();

        for (var i = 0; i < pixelCount; i += stride)
        {
            var offset = i * 4;
            var b = bgra8[offset];
            var g = bgra8[offset + 1];
            var r = bgra8[offset + 2];
            var a = bgra8[offset + 3];

            // Skips transparent padding around a non-square thumbnail rather than letting it
            // bias the histogram toward black.
            if (a < AlphaCutoff) continue;

            var lab = Oklab.FromRgb(RgbColor.FromBytes(r, g, b));
            var key = (
                (int)MathF.Round(lab.L / LStep),
                (int)MathF.Round(lab.A / AStep),
                (int)MathF.Round(lab.B / BStep));

            buckets.TryGetValue(key, out var acc);
            buckets[key] = (acc.SumL + lab.L, acc.SumA + lab.A, acc.SumB + lab.B, acc.Count + 1);
        }

        // Every sampled pixel was fully transparent - a degenerate or empty source image.
        if (buckets.Count == 0) return AlbumPalette.Failed;

        var candidates = buckets
            .Select(kv => new Candidate(
                new OklabColor(
                    (float)(kv.Value.SumL / kv.Value.Count),
                    (float)(kv.Value.SumA / kv.Value.Count),
                    (float)(kv.Value.SumB / kv.Value.Count)),
                kv.Value.Count))
            // Ties (a genuine 50/50 split, e.g. a checkerboard) break on the colour itself so
            // the result is deterministic rather than depending on dictionary iteration order.
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Color.L).ThenBy(c => c.Color.A).ThenBy(c => c.Color.B)
            .ToList();

        var dominant = candidates[0].Color;
        var secondary = PickNext(candidates, dominant) ?? dominant;
        var accent = PickNext(candidates, dominant, secondary) ?? secondary;

        return new AlbumPalette
        {
            Dominant = Oklab.ToRgb(dominant),
            Secondary = Oklab.ToRgb(secondary),
            Accent = Oklab.ToRgb(accent),
            Success = true,
        };
    }

    /// <summary>
    /// Picks the next most frequent bucket that is far enough from everything already taken.
    /// Prefers a bucket with real chroma over a near-neutral one when both qualify, so a
    /// two-tone cover does not collapse into "purple and a slightly different purple".
    /// </summary>
    private static OklabColor? PickNext(List<Candidate> candidates, params OklabColor[] taken)
    {
        OklabColor? bestVivid = null;
        OklabColor? bestAny = null;

        foreach (var candidate in candidates)
        {
            var farEnough = true;
            foreach (var t in taken)
            {
                if (Distance(candidate.Color, t) < MinSeparation) { farEnough = false; break; }
            }
            if (!farEnough) continue;

            bestAny ??= candidate.Color;

            if (candidate.Color.Chroma >= ChromaThreshold)
            {
                bestVivid = candidate.Color;
                break;
            }
        }

        return bestVivid ?? bestAny;
    }

    private static float Distance(OklabColor a, OklabColor b)
    {
        var dl = a.L - b.L;
        var da = a.A - b.A;
        var db = a.B - b.B;
        return MathF.Sqrt(dl * dl + da * da + db * db);
    }
}
