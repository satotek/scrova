using uniffi.scrova_core;
using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

/// <summary>
/// Smoke tests for the C# ⇄ Rust FFI boundary against the host-built scrova_ffi library.
/// Mirrors apps/apple/ScrovaKit/Tests/ScrovaKitTests/EngineBridgeTests.swift.
/// </summary>
public sealed class EngineBridgeTests : IDisposable
{
    private static readonly DateTime StartUtc = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).UtcDateTime;

    private static readonly Track SampleTrack = new(
        Title: "Title",
        Artist: "Artist",
        Album: "Album",
        AlbumArtist: null,
        Duration: TimeSpan.FromSeconds(200),
        SourceTrackId: "WIN-TRACK-001");

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"scrova-cs-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private uniffi.scrova_ffi.Scrova CreateScrova()
    {
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.sqlite");
        return new uniffi.scrova_ffi.Scrova(new ScrovaConfig(
            DatabasePath: dbPath,
            LastfmApiKey: "test-key",
            LastfmSharedSecret: "test-secret"));
    }

    private static PlaybackEvent MakeEvent(double positionSeconds) =>
        new(
            Track: SampleTrack,
            State: PlaybackState.Playing,
            Position: TimeSpan.FromSeconds(positionSeconds),
            Source: "Spotify.exe",
            ObservedAt: StartUtc.AddSeconds(positionSeconds));

    [Fact]
    public void CoreVersionIsExposed()
    {
        Assert.False(string.IsNullOrWhiteSpace(ScrovaFfiMethods.CoreVersion()));
    }

    [Fact]
    public void PlaybackProducesNowPlayingThenQueuesScrobble()
    {
        using var scrova = CreateScrova();

        var first = scrova.HandlePlaybackEvent(MakeEvent(0));
        var nowPlaying = Assert.IsType<EngineOutput.NowPlaying>(Assert.Single(first));
        Assert.Equal(SampleTrack, nowPlaying.Track);
        Assert.Equal("Spotify.exe", nowPlaying.Source);

        var scrobbles = new List<Scrobble>();
        for (var seconds = 5; seconds <= 100; seconds += 5)
        {
            foreach (var output in scrova.HandlePlaybackEvent(MakeEvent(seconds)))
            {
                if (output is EngineOutput.Scrobble s)
                {
                    scrobbles.Add(s.ScrobbleValue);
                }
            }
        }

        var scrobble = Assert.Single(scrobbles);
        Assert.Equal(StartUtc, scrobble.StartedAt);
        Assert.Equal(TimestampAccuracy.Observed, scrobble.TimestampAccuracy);
        Assert.Equal(ScrobbleOrigin.LiveObservation, scrobble.Origin);

        // The scrobble was persisted before HandlePlaybackEvent returned.
        Assert.Equal(1UL, scrova.PendingCount());
        Assert.Equal(0UL, scrova.FailedCount());

        var recent = scrova.RecentScrobbles(1);
        var record = Assert.Single(recent);
        Assert.Equal("Title", record.Track.Title);
        Assert.Equal("Artist", record.Track.Artist);
        Assert.IsType<DeliveryStatus.Pending>(record.Status);
    }

    [Fact]
    public async Task FlushWithoutSessionThrowsNotSignedIn()
    {
        using var scrova = CreateScrova();
        await Assert.ThrowsAsync<ScrovaException.NotSignedIn>(() => scrova.Flush());
    }
}
