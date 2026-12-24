using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Extrapolates <see cref="SessionProgress"/> forward to a given moment so the UI can
/// show remaining listening time until scrobbling without polling Rust every frame.
/// Mirrors <c>apps/apple/Shared/ScrobbleMeter.swift</c>.
/// </summary>
/// <param name="Position">Playhead, when the player reports one.</param>
/// <param name="Remaining">Listening time still needed; null when the track will not scrobble.</param>
/// <param name="ScrobblePosition">
/// Where the playhead will be when the track scrobbles if playback continues. Seeks and pauses
/// are not listening, so a forward seek moves it ahead with the playhead.
/// </param>
/// <param name="ScrobbleFraction">
/// <paramref name="ScrobblePosition"/> as a share of the track, or null when there is no such
/// point on the timeline: already scrobbled, or too much was skipped to get there by the end.
/// </param>
/// <param name="Scrobbled">Whether this play already counted.</param>
/// <param name="StatusText">What the page says about it.</param>
public sealed record ScrobbleProgressReading(
    TimeSpan? Position,
    TimeSpan? Remaining,
    TimeSpan? ScrobblePosition,
    double? ScrobbleFraction,
    bool Scrobbled,
    string StatusText)
{
    public static ScrobbleProgressReading From(SessionProgress progress, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var observedAt = new DateTimeOffset(DateTime.SpecifyKind(progress.ObservedAt, DateTimeKind.Utc));
        var elapsed = progress.State == PlaybackState.Playing
            ? MaxZero(at.ToUniversalTime() - observedAt)
            : TimeSpan.Zero;

        TimeSpan? position = progress.Position is { } pos
            ? ClampToDuration(pos + elapsed, progress.Track.Duration)
            : null;

        TimeSpan? remaining = null;
        TimeSpan? scrobblePosition = null;
        if (!progress.Scrobbled && progress.Threshold is { } threshold)
        {
            remaining = MaxZero(threshold - progress.Played - elapsed);
            if (position is { } currentPos)
            {
                scrobblePosition = currentPos + remaining.Value;
            }
        }

        double? scrobbleFraction =
            scrobblePosition is { } mark && progress.Track.Duration is { } length && length > TimeSpan.Zero && mark <= length
                ? mark / length
                : null;

        string statusText;
        if (progress.Scrobbled)
        {
            statusText = CoreText.Get(CoreText.Scrobbled);
        }
        else if (remaining is { } rem)
        {
            statusText = CoreText.Format(CoreText.ScrobblesIn, FormatClock(rem));
        }
        else if (progress.Track.Duration is { } dur && dur <= ScrobbleTiming.MinimumTrackDuration)
        {
            statusText = CoreText.Get(CoreText.TooShort);
        }
        else
        {
            statusText = CoreText.Get(CoreText.MissingDetails);
        }

        return new ScrobbleProgressReading(
            position,
            remaining,
            scrobblePosition,
            scrobbleFraction,
            progress.Scrobbled,
            statusText);
    }

    public static string FormatClock(TimeSpan value)
    {
        var clamped = MaxZero(value);
        var wholeSeconds = (long)Math.Floor(clamped.TotalSeconds);
        var hours = wholeSeconds / 3600;
        var minutes = (wholeSeconds % 3600) / 60;
        var seconds = wholeSeconds % 60;
        return hours > 0
            ? $"{hours}:{minutes:00}:{seconds:00}"
            : $"{minutes}:{seconds:00}";
    }

    private static TimeSpan MaxZero(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static TimeSpan ClampToDuration(TimeSpan value, TimeSpan? duration) =>
        duration is { } d && value > d ? d : value;
}
