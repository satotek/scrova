namespace Scrova.Core;

/// <summary>
/// Undoes player-specific quirks in what apps publish to the system media session, so the
/// scrobble carries the artist and album the player actually meant.
/// </summary>
public static class PlayerMetadata
{
    // Apple Music for Windows leaves AlbumTitle empty and reports "Artist — Album" as both the
    // artist and the album artist, which would otherwise create a bogus artist on Last.fm and
    // ListenBrainz.
    private const string AppleMusicAppIdPrefix = "AppleInc.AppleMusicWin";
    private const string AppleMusicSeparator = " \u2014 ";

    public static (string? Artist, string? Album, string? AlbumArtist) Normalize(
        string? sourceAppId, string? artist, string? album, string? albumArtist)
    {
        var (fixedArtist, fixedAlbum) = NormalizeArtist(sourceAppId, artist, album);
        if (albumArtist is null || fixedArtist == artist)
        {
            return (fixedArtist, fixedAlbum, albumArtist);
        }

        // The album artist carries the same joined string; strip the album part from it too.
        var suffix = AppleMusicSeparator + fixedAlbum?.Trim();
        var fixedAlbumArtist = albumArtist == artist
            ? fixedArtist
            : albumArtist.EndsWith(suffix, StringComparison.Ordinal) && albumArtist.Length > suffix.Length
                ? albumArtist[..^suffix.Length].Trim()
                : albumArtist;
        return (fixedArtist, fixedAlbum, fixedAlbumArtist);
    }

    private static (string? Artist, string? Album) NormalizeArtist(string? sourceAppId, string? artist, string? album)
    {
        if (artist is null || !IsAppleMusic(sourceAppId))
        {
            return (artist, album);
        }

        if (!string.IsNullOrWhiteSpace(album))
        {
            // Should Apple start filling AlbumTitle, the artist may still carry the album suffix.
            var suffix = AppleMusicSeparator + album.Trim();
            return artist.EndsWith(suffix, StringComparison.Ordinal) && artist.Length > suffix.Length
                ? (artist[..^suffix.Length], album)
                : (artist, album);
        }

        // Split at the first separator: names containing " — " are rarer in artists than in
        // album titles, which often carry " — EP" style qualifiers.
        var index = artist.IndexOf(AppleMusicSeparator, StringComparison.Ordinal);
        if (index <= 0 || index + AppleMusicSeparator.Length >= artist.Length)
        {
            return (artist, album);
        }

        var splitArtist = artist[..index].Trim();
        var splitAlbum = artist[(index + AppleMusicSeparator.Length)..].Trim();
        return splitArtist.Length == 0 || splitAlbum.Length == 0
            ? (artist, album)
            : (splitArtist, splitAlbum);
    }

    private static bool IsAppleMusic(string? sourceAppId) =>
        sourceAppId is not null
        && sourceAppId.StartsWith(AppleMusicAppIdPrefix, StringComparison.OrdinalIgnoreCase);
}
