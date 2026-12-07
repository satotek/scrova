using uniffi.scrova_core;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ScrobbleProgressReadingTests
{
    private static readonly DateTime ObservedUtc = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).UtcDateTime;

    [Fact]
    public void ExtrapolatesRemainingTimeWhilePlaying()
    {
        var progress = new SessionProgress(
            Track: new Track("Song", "Artist", null, null, TimeSpan.FromSeconds(200), null),
            State: PlaybackState.Playing,
            Played: TimeSpan.FromSeconds(20),
            Threshold: TimeSpan.FromSeconds(100),
            Scrobbled: false,
            Position: TimeSpan.FromSeconds(20),
            ObservedAt: ObservedUtc);

        var reading = ScrobbleProgressReading.From(progress, new DateTimeOffset(ObservedUtc).AddSeconds(15));

        Assert.Equal(TimeSpan.FromSeconds(35), reading.Position);
        Assert.Equal(TimeSpan.FromSeconds(65), reading.Remaining);
        Assert.Equal("Scrobbles in 1:05", reading.StatusText);
    }

    [Fact]
    public void DoesNotAdvanceWhilePaused()
    {
        var progress = new SessionProgress(
            Track: new Track("Song", "Artist", null, null, TimeSpan.FromSeconds(200), null),
            State: PlaybackState.Paused,
            Played: TimeSpan.FromSeconds(20),
            Threshold: TimeSpan.FromSeconds(100),
            Scrobbled: false,
            Position: TimeSpan.FromSeconds(20),
            ObservedAt: ObservedUtc);

        var reading = ScrobbleProgressReading.From(progress, new DateTimeOffset(ObservedUtc).AddSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(20), reading.Position);
        Assert.Equal(TimeSpan.FromSeconds(80), reading.Remaining);
        Assert.Equal("Scrobbles in 1:20", reading.StatusText);
    }

    [Fact]
    public void ReportsScrobbledAndShortTracks()
    {
        var scrobbled = new SessionProgress(
            Track: new Track("Song", "Artist", null, null, TimeSpan.FromSeconds(200), null),
            State: PlaybackState.Playing,
            Played: TimeSpan.FromSeconds(100),
            Threshold: TimeSpan.FromSeconds(100),
            Scrobbled: true,
            Position: TimeSpan.FromSeconds(100),
            ObservedAt: ObservedUtc);

        Assert.Equal("Scrobbled", ScrobbleProgressReading.From(scrobbled, new DateTimeOffset(ObservedUtc)).StatusText);

        var tooShort = new SessionProgress(
            Track: new Track("Intro", "Artist", null, null, TimeSpan.FromSeconds(25), null),
            State: PlaybackState.Playing,
            Played: TimeSpan.FromSeconds(10),
            Threshold: null,
            Scrobbled: false,
            Position: TimeSpan.FromSeconds(10),
            ObservedAt: ObservedUtc);

        Assert.Equal("Too short to scrobble", ScrobbleProgressReading.From(tooShort, new DateTimeOffset(ObservedUtc)).StatusText);
    }
}
