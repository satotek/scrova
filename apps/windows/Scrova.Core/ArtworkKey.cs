using System.Security.Cryptography;
using System.Text;
using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Names cached covers so a history entry finds the cover that was showing while it played.
/// Mirrors <c>apps/apple/Shared/ArtworkCache.swift</c>.
/// </summary>
public static class ArtworkKey
{
    /// <remarks>
    /// Keyed per album where possible: tracks of one album share a cover, and the album name
    /// survives into the queue while artwork does not.
    /// </remarks>
    public static string FileName(Track track)
    {
        ArgumentNullException.ThrowIfNull(track);

        var key = track.Album is { } album
            ? $"album|{track.AlbumArtist ?? track.Artist}|{album}"
            : $"track|{track.Artist}|{track.Title}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant()));
        return Convert.ToHexStringLower(hash.AsSpan(0, 16)) + ".jpg";
    }
}
