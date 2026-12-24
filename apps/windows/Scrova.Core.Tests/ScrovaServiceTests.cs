using uniffi.scrova_core;
using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ScrovaServiceTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void ServiceQueuesScrobbleViaRealRustCoreWithoutNetwork()
    {
        var store = new InMemorySessionStore();
        using var service = ScrovaService.CreateDefault(
            LastfmCredentials.Empty,
            store,
            databasePath: _directory.File("scrova.sqlite"),
            enableBackgroundSync: false,
            scrobbleSettingsStore: new InMemoryScrobbleSettingsStore());

        Assert.Null(service.LastScrobble);
        var emptyRevision = service.HistoryRevision;

        var start = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        for (var seconds = 0; seconds <= 105; seconds += 5)
        {
            // Playback alone must not make the history page read the database again.
            Assert.Equal(seconds <= 100 ? emptyRevision : emptyRevision + 1, service.HistoryRevision);
            service.HandlePlayback(new PlaybackObservation(
                HasTrack: true,
                Title: "Blue in Green",
                Artist: "Miles Davis",
                Album: "Kind of Blue",
                AlbumArtist: "Miles Davis",
                SourceAppId: "Spotify.exe",
                State: PlaybackState.Playing,
                Position: TimeSpan.FromSeconds(seconds),
                Duration: TimeSpan.FromSeconds(200),
                ObservedAt: start.AddSeconds(seconds)));
        }

        Assert.Equal(1UL, service.PendingCount);
        Assert.Equal(0UL, service.FailedCount);
        Assert.NotNull(service.CurrentProgress);
        Assert.True(service.CurrentProgress!.Scrobbled);

        var last = service.LastScrobble;
        Assert.NotNull(last);
        Assert.Equal("Blue in Green", last.Track.Title);
        Assert.Equal("Miles Davis", last.Track.Artist);
        Assert.IsType<DeliveryStatus.Pending>(last.Status);
        Assert.Equal(last, Assert.Single(service.ScrobbleHistory(10).Items));

        // Losing the session clears current progress and closes the engine session cleanly.
        service.HandlePlayback(PlaybackObservation.Empty(start.AddSeconds(110)));
        Assert.Null(service.CurrentProgress);
        Assert.Equal(1UL, service.PendingCount);
    }

    [Fact]
    public void SwitchingSourceAppClosesPreviousEngineSession()
    {
        var fake = new FakeScrova();
        using var service = TestService.Create(fake);

        var t0 = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        service.HandlePlayback(new PlaybackObservation(
            true, "Track A", "Artist A", null, null, "Spotify.exe",
            PlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromSeconds(200), t0));

        service.HandlePlayback(new PlaybackObservation(
            true, "Track B", "Artist B", null, null, "AppleMusic",
            PlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromSeconds(180), t0.AddSeconds(10)));

        Assert.Equal(3, fake.ObservedEvents.Count);
        Assert.Equal("Spotify.exe", fake.ObservedEvents[0].Source);
        Assert.Equal(PlaybackState.Playing, fake.ObservedEvents[0].State);
        Assert.Equal("Spotify.exe", fake.ObservedEvents[1].Source);
        Assert.Equal(PlaybackState.Stopped, fake.ObservedEvents[1].State);
        Assert.Null(fake.ObservedEvents[1].Track);
        Assert.Equal("AppleMusic", fake.ObservedEvents[2].Source);
        Assert.Equal(PlaybackState.Playing, fake.ObservedEvents[2].State);
    }

    [Fact]
    public async Task NowPlayingWithARejectedAccountDisconnectsIt()
    {
        var fake = new FakeScrova
        {
            OnPlaybackEvent = @event => [new EngineOutput.NowPlaying(@event.Track!, @event.Source)],
            OnUpdateNowPlaying = () => throw new ScrovaException.ListenBrainzTokenInvalid(),
        };
        var store = new InMemorySessionStore(
            new LastfmSession("alice", "sk"),
            new ListenBrainzSession("carol", "lb-revoked"));
        using var service = TestService.Create(fake, store);

        service.HandlePlayback(new PlaybackObservation(
            true, "Track", "Artist", null, null, "Spotify.exe",
            PlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromSeconds(200), DateTimeOffset.UtcNow));
        await TestService.WaitUntilAsync(() => service.ListenBrainzUsername is null);

        Assert.Null(store.LoadListenBrainz());
        Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.NotNull(store.Load());
    }

    [Fact]
    public void SecretsAreRedactedInToString()
    {
        var creds = new LastfmCredentials("api-key-val", "super-secret-val");
        var session = new LastfmSession("alice", "session-secret-val");
        var listenBrainz = new ListenBrainzSession("alice", "lb-secret-val");

        Assert.DoesNotContain("super-secret-val", creds.ToString());
        Assert.DoesNotContain("session-secret-val", session.ToString());
        Assert.DoesNotContain("lb-secret-val", listenBrainz.ToString());
        Assert.Contains("alice", session.ToString());
        Assert.Contains("alice", listenBrainz.ToString());
    }

    [Fact]
    public void StartupCommandQuotesExecutablePathAndRequestsMinimizedLaunch()
    {
        var cmd = StartupRegistration.FormatRunCommand(@"C:\Program Files\Scrova\Scrova.exe");
        Assert.Equal("\"C:\\Program Files\\Scrova\\Scrova.exe\" --minimized", cmd);
        Assert.True(StartupRegistration.HasMinimizedArgument(["Scrova.exe", "--minimized"]));
        Assert.False(StartupRegistration.HasMinimizedArgument(["Scrova.exe"]));
    }

    [Fact]
    public void ServiceAppliesSavedScrobbleRulesAtStartup()
    {
        var saved = new ScrobbleRules(80, false);
        var settings = new InMemoryScrobbleSettingsStore(saved);
        using var core = TestService.CreateCore(_directory);

        using var service = TestService.Create(core, settings: settings);

        Assert.Equal(saved, core.ScrobbleRules());
        Assert.Equal(saved, service.ScrobbleRules);
    }

    [Fact]
    public void SettingScrobbleRulesSavesAppliesAndRefreshesProgress()
    {
        var settings = new InMemoryScrobbleSettingsStore();
        using var core = TestService.CreateCore(_directory);
        using var service = TestService.Create(core, settings: settings);

        var start = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        service.HandlePlayback(new PlaybackObservation(
            HasTrack: true,
            Title: "Long Song",
            Artist: "Artist",
            Album: null,
            AlbumArtist: null,
            SourceAppId: "Spotify.exe",
            State: PlaybackState.Playing,
            Position: TimeSpan.FromSeconds(50),
            Duration: TimeSpan.FromSeconds(200),
            ObservedAt: start.AddSeconds(50)));
        Assert.Equal(TimeSpan.FromSeconds(100), service.CurrentProgress!.Threshold);

        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        var rules = new ScrobbleRules(80, false);
        service.ScrobbleRules = rules;

        Assert.Equal(rules, settings.Load());
        Assert.Equal(rules, core.ScrobbleRules());
        Assert.Equal(rules, service.ScrobbleRules);
        Assert.Equal(1, raised);
        Assert.Equal(TimeSpan.FromSeconds(160), service.CurrentProgress!.Threshold);
    }

    [Fact]
    public void OutOfRangeScrobblePercentIsClampedByRust()
    {
        var settings = new InMemoryScrobbleSettingsStore();
        using var core = TestService.CreateCore(_directory);
        using var service = TestService.Create(core, settings: settings);

        service.ScrobbleRules = new ScrobbleRules(20, true);
        Assert.Equal(new ScrobbleRules(50, true), core.ScrobbleRules());
        Assert.Equal(new ScrobbleRules(50, true), service.ScrobbleRules);

        service.ScrobbleRules = new ScrobbleRules(95, false);
        Assert.Equal(new ScrobbleRules(90, false), core.ScrobbleRules());
        Assert.Equal(new ScrobbleRules(90, false), service.ScrobbleRules);
    }

    [Fact]
    public void RulesThatCannotBeSavedAreNotApplied()
    {
        var fake = new FakeScrova();
        var settings = new InMemoryScrobbleSettingsStore { SaveFailure = new IOException("disk full") };
        using var service = TestService.Create(fake, settings: settings);
        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        service.ScrobbleRules = new ScrobbleRules(80, false);

        // Raising the change lets Settings put its controls back.
        Assert.Equal(1, raised);
        Assert.Equal(ScrobbleTiming.LastfmDefault, service.ScrobbleRules);
        Assert.Equal("The change could not be saved on this device.", service.AccountNotice?.Text);
    }
}
