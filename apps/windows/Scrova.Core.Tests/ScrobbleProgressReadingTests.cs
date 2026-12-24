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

    [Theory]
    // Played from the start: the mark is the threshold itself.
    [InlineData(20, 20, 0.5)]
    // 60 seconds were skipped, so it moves ahead by as much.
    [InlineData(80, 20, 0.8)]
    // Rewound: less of the track is needed than its position suggests.
    [InlineData(10, 60, 0.25)]
    // The last moment still counts; one second later the track ends first.
    [InlineData(120, 20, 1.0)]
    [InlineData(121, 20, null)]
    public void MarksWherePlaybackWillScrobble(int position, int played, double? fraction)
    {
        var progress = Playing(position, played);

        var reading = ScrobbleProgressReading.From(progress, new DateTimeOffset(ObservedUtc));
        var later = ScrobbleProgressReading.From(progress, new DateTimeOffset(ObservedUtc).AddSeconds(5));

        Assert.Equal(fraction, reading.ScrobbleFraction);
        // The mark holds still while the playhead moves towards it.
        if (fraction < 1)
        {
            Assert.Equal(fraction, later.ScrobbleFraction);
        }
    }

    [Fact]
    public void HasNoMarkOnceScrobbledOrWithoutATimeline()
    {
        var now = new DateTimeOffset(ObservedUtc);
        var playing = Playing(position: 20, played: 20);

        Assert.Null(ScrobbleProgressReading.From(playing with { Scrobbled = true }, now).ScrobbleFraction);
        Assert.Null(ScrobbleProgressReading.From(playing with { Position = null }, now).ScrobbleFraction);
        Assert.Null(ScrobbleProgressReading.From(playing with { Threshold = null }, now).ScrobbleFraction);
        Assert.Null(ScrobbleProgressReading
            .From(playing with { Track = playing.Track with { Duration = null } }, now).ScrobbleFraction);
    }

    private static SessionProgress Playing(int position, int played) =>
        new(
            Track: new Track("Song", "Artist", null, null, TimeSpan.FromSeconds(200), null),
            State: PlaybackState.Playing,
            Played: TimeSpan.FromSeconds(played),
            Threshold: TimeSpan.FromSeconds(100),
            Scrobbled: false,
            Position: TimeSpan.FromSeconds(position),
            ObservedAt: ObservedUtc);
}
