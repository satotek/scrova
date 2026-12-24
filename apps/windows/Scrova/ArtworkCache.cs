using System.Threading.Channels;
using Scrova.Core;
using Scrova.Playback;
using uniffi.scrova_core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Scrova;

/// <summary>
/// Small on-disk thumbnails of covers seen while a track played, so the history can show them
/// after the player has moved on. Neither GSMTC nor the Rust queue keeps artwork per scrobble.
/// </summary>
/// <remarks>Losing the directory only costs the covers of older entries.</remarks>
internal sealed class ArtworkCache
{
    /// <summary>The largest history thumbnail (40 epx) at 300% scale.</summary>
    private const uint MaxPixelSize = 120;

    /// <summary>A few megabytes; enough for the albums of several months of history.</summary>
    private const int MaxFiles = 500;

    private readonly string _directory = ScrovaPaths.ArtworkDirectory;
    // Drained by one reader, so a cover never overwrites the one that replaced it.
    private readonly Channel<PendingCover> _pending =
        Channel.CreateUnbounded<PendingCover>(new UnboundedChannelOptions { SingleReader = true });
    private string? _lastFileName;
    private byte[]? _lastArtwork;

    private readonly record struct PendingCover(string Path, byte[] Artwork, bool Overwrite);

    public ArtworkCache()
    {
        _ = Task.Run(WritePendingAsync);
    }

    /// <summary>Path of the cached cover, or null when this track was never seen with one.</summary>
    public string? Find(Track track)
    {
        var path = Path.Combine(_directory, ArtworkKey.FileName(track));
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Saves the cover in the background. Called for every playback snapshot, in order, from
    /// the observer's thread.
    /// </summary>
    public void Store(Track track, byte[] artwork)
    {
        // The observer hands out the same array until the cover changes, so ticks stop here.
        var sameArtwork = MediaSessionSnapshot.SameArtwork(artwork, _lastArtwork);
        var fileName = ArtworkKey.FileName(track);
        var sameTrack = fileName == _lastFileName;
        if (sameArtwork && sameTrack)
        {
            return;
        }

        _lastFileName = fileName;
        _lastArtwork = artwork;

        // Some players publish the new title before the new cover. A cover that changes while
        // the key stays the same is that correction, so it replaces the one just saved.
        _pending.Writer.TryWrite(new PendingCover(Path.Combine(_directory, fileName), artwork, Overwrite: sameTrack));
    }

    private async Task WritePendingAsync()
    {
        await foreach (var cover in _pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await WriteAsync(cover).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Error("artwork.store", ex);
            }
        }
    }

    private async Task WriteAsync(PendingCover cover)
    {
        if (!cover.Overwrite && File.Exists(cover.Path))
        {
            // Trimming goes by write time, so this keeps albums that are still being played.
            File.SetLastWriteTimeUtc(cover.Path, DateTime.UtcNow);
            return;
        }

        AtomicFile.Write(cover.Path, await EncodeThumbnailAsync(cover.Artwork).ConfigureAwait(false));
        CacheFolder.Trim(_directory, "*.jpg", MaxFiles);
    }

    private static async Task<byte[]> EncodeThumbnailAsync(byte[] artwork)
    {
        using var source = new InMemoryRandomAccessStream();
        await source.WriteAsync(Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(artwork));
        source.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(source);
        var scale = Math.Min(1.0, (double)MaxPixelSize / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.ColorManageToSRgb);

        using var target = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(0.8f, Windows.Foundation.PropertyType.Single),
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, target, options);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();

        var jpeg = new byte[target.Size];
        target.Seek(0);
        using var reader = new DataReader(target);
        await reader.LoadAsync((uint)target.Size);
        reader.ReadBytes(jpeg);
        return jpeg;
    }
}
