using Scrova.Core;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;
using Windows.UI;

namespace Scrova;

/// <summary>Picks the colour behind the current cover. Mirrors <c>apps/apple/Shared/ArtworkTint.swift</c>.</summary>
internal static class ArtworkTint
{
    private const uint SampleSide = 12;

    /// <summary>Returns null for greyscale or unreadable artwork, which has no colour to borrow.</summary>
    public static async Task<Color?> FromAsync(byte[] artwork)
    {
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(CryptographicBuffer.CreateFromByteArray(artwork));
            source.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(source);
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Rgba8,
                BitmapAlphaMode.Ignore,
                new BitmapTransform
                {
                    ScaledWidth = SampleSide,
                    ScaledHeight = SampleSide,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                },
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.ColorManageToSRgb);
            return MostVivid(data.DetachPixelData());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("artwork.tint", ex);
            return null;
        }
    }

    /// <summary>A plain average turns most covers into mud, so one vivid pixel decides.</summary>
    private static Color? MostVivid(byte[] pixels)
    {
        Color? best = null;
        var bestScore = 0.0;
        for (var offset = 0; offset + 3 < pixels.Length; offset += 4)
        {
            var (r, g, b) = (pixels[offset], pixels[offset + 1], pixels[offset + 2]);
            var brightness = Math.Max(r, Math.Max(g, b)) / 255.0;
            var chroma = brightness - Math.Min(r, Math.Min(g, b)) / 255.0;

            // Near-black pixels have unstable hues; near-grey ones have none.
            if (brightness > 0.25 && chroma > 0.2 * brightness && chroma > bestScore)
            {
                bestScore = chroma;
                best = Color.FromArgb(255, r, g, b);
            }
        }

        return best;
    }
}
