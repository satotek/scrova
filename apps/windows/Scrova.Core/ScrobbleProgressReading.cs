using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Extrapolates <see cref="SessionProgress"/> forward to a given moment so the UI can
/// show remaining listening time until scrobbling without polling Rust every frame.
/// Mirrors <c>apps/apple/Shared/ScrobbleMeter.swift</c>.
/// </summary>
public sealed record ScrobbleProgressReading(
    TimeSpan? Position,
    TimeSpan? Remaining,
    TimeSpan? ScrobblePosition,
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

        string statusText;
        if (progress.Scrobbled)
        {
            statusText = CoreText.Get(CoreText.Scrobbled);
        }
        else if (remaining is { } rem)
        {
            statusText = CoreText.Format(CoreText.ScrobblesIn, FormatClock(rem));
        }
        else if (progress.Track.Duration is { } dur && dur <= TimeSpan.FromSeconds(30))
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
