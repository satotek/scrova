using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Platform-neutral playback snapshot mapped onto Rust's <see cref="PlaybackEvent"/>.
/// </summary>
public sealed record PlaybackObservation(
    bool HasTrack,
    string? Title,
    string? Artist,
    string? Album,
    string? AlbumArtist,
    string? SourceAppId,
    PlaybackState State,
    TimeSpan? Position,
    TimeSpan? Duration,
    DateTimeOffset ObservedAt)
{
    public const string DefaultSourceId = "windows.unknown";

    public static PlaybackObservation Empty(DateTimeOffset? observedAt = null, string? sourceAppId = null) =>
        new(
            HasTrack: false,
            Title: null,
            Artist: null,
            Album: null,
            AlbumArtist: null,
            SourceAppId: sourceAppId,
            State: PlaybackState.Stopped,
            Position: null,
            Duration: null,
            ObservedAt: observedAt ?? DateTimeOffset.UtcNow);

    public string NormalizedSource =>
        string.IsNullOrWhiteSpace(SourceAppId) ? DefaultSourceId : SourceAppId.Trim();

    public PlaybackEvent ToPlaybackEvent(string? overrideSource = null)
    {
        var source = string.IsNullOrWhiteSpace(overrideSource) ? NormalizedSource : overrideSource.Trim();
        // uniffi-bindgen-cs subtracts DateTime directly from UTC UnixEpoch without checking DateTimeKind,
        // so timestamps crossing FFI must always be UTC.
        var observedUtc = ObservedAt.UtcDateTime;

        if (!HasTrack || string.IsNullOrWhiteSpace(Title))
        {
            return new PlaybackEvent(
                Track: null,
                State: PlaybackState.Stopped,
                Position: null,
                Source: source,
                ObservedAt: observedUtc);
        }

        // Rust's Duration conversion rejects negative values; guard against buggy player timelines.
        TimeSpan? duration = Duration is { } d && d > TimeSpan.Zero ? d : null;
        TimeSpan? position = Position is { } p
            ? (p < TimeSpan.Zero ? TimeSpan.Zero : p)
            : null;

        var track = new Track(
            Title: Title.Trim(),
            Artist: Artist?.Trim() ?? "",
            Album: NullIfBlank(Album),
            AlbumArtist: NullIfBlank(AlbumArtist),
            Duration: duration,
            SourceTrackId: null);

        return new PlaybackEvent(
            Track: track,
            State: State,
            Position: position,
            Source: source,
            ObservedAt: observedUtc);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
