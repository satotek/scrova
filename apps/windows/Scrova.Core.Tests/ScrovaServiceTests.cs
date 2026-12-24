using uniffi.scrova_core;
using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ScrovaServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"scrova-svc-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private string NewDatabasePath()
    {
        Directory.CreateDirectory(_tempDir);
        return Path.Combine(_tempDir, $"{Guid.NewGuid():N}.sqlite");
    }

    [Fact]
    public void ServiceQueuesScrobbleViaRealRustCoreWithoutNetwork()
    {
        var store = new InMemorySessionStore();
        using var service = ScrovaService.CreateDefault(
            LastfmCredentials.Empty,
            store,
            databasePath: NewDatabasePath(),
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
    public void ServiceRestoresAndClearsPersistedSession()
    {
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk-initial"));
        var dbPath = NewDatabasePath();
        using var core = new uniffi.scrova_ffi.Scrova(new ScrovaConfig(dbPath, "key", "secret"));
        using var service = new ScrovaService(
            core,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        var signedIn = Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.Equal("alice", signedIn.Username);
        Assert.True(core.IsSignedIn());

        service.SignOut();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(store.Load());
        Assert.False(core.IsSignedIn());
    }

    [Fact]
    public async Task SignInWithoutCredentialsSetsNoticeAndStaysSignedOut()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Equal(LastfmCredentials.MissingCredentialsNotice, service.AccountNotice);
        Assert.Equal(0, fake.BeginAuthorizationCalls);
    }

    [Fact]
    public async Task SignInPollsThroughPendingAndNetworkThenPersistsAndFlushes()
    {
        var fake = new FakeScrova();
        fake.CompleteResults.Enqueue(() => throw new ScrovaException.AuthorizationPending());
        fake.CompleteResults.Enqueue(() => throw new ScrovaException.Network("offline"));
        fake.CompleteResults.Enqueue(() => new LastfmAccount("bob", "sk-approved", false));

        var store = new InMemorySessionStore();
        Uri? openedUrl = null;
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"),
            openBrowser: uri => openedUrl = uri,
            approvalPollInterval: TimeSpan.FromMilliseconds(5),
            approvalTimeout: TimeSpan.FromSeconds(5));

        await service.StartSignInAsync();

        Assert.Equal(new Uri("https://www.last.fm/api/auth/?api_key=key&token=tok-1"), openedUrl);
        var signedIn = Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.Equal("bob", signedIn.Username);
        Assert.Null(service.AccountNotice);
        Assert.Equal(new LastfmSession("bob", "sk-approved"), store.Load());
        Assert.Equal("sk-approved", fake.SessionKey);
        Assert.Equal(1, fake.FlushCalls);
    }

    [Fact]
    public async Task FlushWithInvalidSessionSignsOutAndKeepsNotice()
    {
        var fake = new FakeScrova
        {
            OnFlush = () => throw new ScrovaException.SessionInvalid(),
        };
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk-revoked"));
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        await service.FlushAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(store.Load());
        Assert.Null(fake.SessionKey);
        Assert.Contains("Sign in again", service.AccountNotice);
    }

    [Fact]
    public async Task QuittingDuringASendLetsItEnd()
    {
        var sending = new TaskCompletionSource<FlushReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeScrova { OnFlushAsync = () => sending.Task };
        var service = new ScrovaService(
            fake,
            new InMemorySessionStore(new LastfmSession("alice", "sk")),
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));
        var flush = service.FlushAsync();

        service.Dispose();
        sending.SetResult(new FlushReport(1, 0, 0, 0, 0));

        await flush.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RetryFailedRequeuesAndFlushesWhenSignedIn()
    {
        var fake = new FakeScrova { RetryFailedResult = 2 };
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk-valid"));
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        var count = await service.RetryFailedAsync();

        Assert.Equal(2u, count);
        Assert.Equal(1, fake.RetryFailedCalls);
        Assert.Equal(1, fake.FlushCalls);
    }

    [Fact]
    public async Task CancelSignInAbortsPollingAndReturnsToSignedOut()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeScrova
        {
            OnCompleteAuthorization = _ =>
            {
                started.TrySetResult();
                throw new ScrovaException.AuthorizationPending();
            },
        };
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"),
            openBrowser: _ => { },
            approvalPollInterval: TimeSpan.FromSeconds(10),
            approvalTimeout: TimeSpan.FromMinutes(5));

        var signInTask = service.StartSignInAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<AccountState.AwaitingApproval>(service.Account);

        service.CancelSignIn();
        await signInTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(service.AccountNotice);
        Assert.Null(store.Load());
    }

    [Fact]
    public async Task SigningInAgainReplacesTheFirstAttemptWithoutDisturbingTheSecond()
    {
        var firstRequest = new TaskCompletionSource<AuthRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approve = new TaskCompletionSource<LastfmAccount>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeScrova { OnCompleteAuthorizationAsync = _ => approve.Task };
        fake.AuthorizationRequests.Enqueue(firstRequest.Task);
        fake.AuthorizationRequests.Enqueue(Task.FromResult(FakeScrova.ApprovalRequest("tok-2")));
        List<Uri> opened = [];
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"),
            openBrowser: opened.Add);

        var first = service.StartSignInAsync();
        var second = service.StartSignInAsync();
        await WaitUntilAsync(() => service.Account is AccountState.AwaitingApproval);

        // The first request failing late must not sign out the attempt the user is approving.
        firstRequest.SetException(new ScrovaException.Network("offline"));
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsType<AccountState.AwaitingApproval>(service.Account);
        Assert.Null(service.AccountNotice);
        Assert.Contains("tok-2", Assert.Single(opened).Query);

        approve.SetResult(new LastfmAccount("bob", "sk-approved", false));
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("bob", Assert.IsType<AccountState.SignedIn>(service.Account).Username);
        Assert.Equal(new LastfmSession("bob", "sk-approved"), store.Load());
    }

    [Fact]
    public async Task SigningInAgainWhileTheFirstAttemptPollsKeepsTheSecondWaiting()
    {
        var fake = new FakeScrova { OnCompleteAuthorization = _ => throw new ScrovaException.AuthorizationPending() };
        using var service = new ScrovaService(
            fake,
            new InMemorySessionStore(),
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"),
            openBrowser: _ => { },
            approvalPollInterval: TimeSpan.FromMilliseconds(5),
            approvalTimeout: TimeSpan.FromMinutes(5));

        var first = service.StartSignInAsync();
        await WaitUntilAsync(() => service.Account is AccountState.AwaitingApproval);
        var second = service.StartSignInAsync();
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(second.IsCompleted);
        Assert.IsType<AccountState.AwaitingApproval>(service.Account);
        Assert.Null(service.AccountNotice);

        service.CancelSignIn();
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<AccountState.SignedOut>(service.Account);
    }

    [Theory]
    [InlineData("")]
    [InlineData("file:///C:/Windows")]
    public async Task InvalidApprovalUrlEndsTheAttemptAndAllowsAnother(string url)
    {
        var fake = new FakeScrova();
        fake.AuthorizationRequests.Enqueue(Task.FromResult(new AuthRequest("tok-1", url)));
        fake.CompleteResults.Enqueue(() => new LastfmAccount("bob", "sk-approved", false));
        List<Uri> opened = [];
        using var service = new ScrovaService(
            fake,
            new InMemorySessionStore(),
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"),
            openBrowser: opened.Add);

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Equal("Last.fm did not return an approval page.", service.AccountNotice);
        Assert.Empty(opened);

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.Null(service.AccountNotice);
    }

    [Fact]
    public async Task DisposeEndsAPendingSignIn()
    {
        var fake = new FakeScrova { OnCompleteAuthorization = _ => throw new ScrovaException.AuthorizationPending() };
        var service = new ScrovaService(
            fake,
            new InMemorySessionStore(),
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"),
            openBrowser: _ => { },
            approvalPollInterval: TimeSpan.FromSeconds(10),
            approvalTimeout: TimeSpan.FromMinutes(5));
        var signIn = service.StartSignInAsync();
        await WaitUntilAsync(() => service.Account is AccountState.AwaitingApproval);

        service.Dispose();

        await signIn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; !condition(); attempt++)
        {
            Assert.True(attempt < 500, "The expected state was not reached.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public void SwitchingSourceAppClosesPreviousEngineSession()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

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
    public async Task ConnectListenBrainzValidatesPersistsSetsAndFlushes()
    {
        var fake = new FakeScrova
        {
            ValidListenBrainzToken = "lb-valid",
            ListenBrainzUsername = "carol",
        };
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        var result = await service.ConnectListenBrainzAsync("  lb-valid  ");

        Assert.Equal(ListenBrainzConnectResult.Connected, result);
        Assert.Equal("carol", service.ListenBrainzUsername);
        Assert.Equal(new ListenBrainzSession("carol", "lb-valid"), store.LoadListenBrainz());
        Assert.Equal("lb-valid", fake.ListenBrainzToken);
        Assert.Equal(1, fake.ValidateListenBrainzCalls);
        Assert.Equal(1, fake.FlushCalls);
        Assert.True(service.CanSendScrobbles);
        Assert.True(raised > 0);
    }

    [Fact]
    public async Task ConnectListenBrainzRejectsInvalidTokenWithoutPersisting()
    {
        var fake = new FakeScrova { ValidListenBrainzToken = "lb-valid" };
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        var result = await service.ConnectListenBrainzAsync("wrong-token");

        Assert.Equal(ListenBrainzConnectResult.InvalidToken, result);
        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.Equal(0, fake.FlushCalls);
        Assert.False(service.CanSendScrobbles);
    }

    [Fact]
    public async Task ConnectListenBrainzReportsNetworkFailureWithoutPersisting()
    {
        var fake = new FakeScrova
        {
            OnValidateListenBrainzToken = _ => throw new ScrovaException.Network("offline"),
        };
        var store = new InMemorySessionStore();
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        var result = await service.ConnectListenBrainzAsync("lb-valid");

        Assert.Equal(ListenBrainzConnectResult.NetworkError, result);
        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.Equal(0, fake.FlushCalls);
    }

    [Fact]
    public async Task ConnectListenBrainzReportsATokenThatCannotBeSaved()
    {
        var fake = new FakeScrova();
        using var service = new ScrovaService(
            fake,
            new InMemorySessionStore { SaveFailure = new IOException("disk full") },
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        var result = await service.ConnectListenBrainzAsync("lb-valid");

        Assert.Equal(ListenBrainzConnectResult.SaveFailed, result);
        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(fake.ListenBrainzToken);
    }

    [Fact]
    public void DisconnectListenBrainzClearsPersistedTokenAndState()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("dave", "lb-token"));
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        Assert.Equal("dave", service.ListenBrainzUsername);
        Assert.Equal("lb-token", fake.ListenBrainzToken);

        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        service.DisconnectListenBrainz();

        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.False(service.CanSendScrobbles);
        Assert.True(raised > 0);
    }

    [Fact]
    public void ServiceRestoresAndDisconnectsPersistedListenBrainzSession()
    {
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("carol", "lb-persisted"));
        using var core = new uniffi.scrova_ffi.Scrova(new ScrovaConfig(NewDatabasePath(), "key", "secret"));
        using var service = new ScrovaService(
            core,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        Assert.Equal("carol", service.ListenBrainzUsername);
        Assert.True(core.IsListenbrainzConnected());

        service.DisconnectListenBrainz();

        Assert.Null(service.ListenBrainzUsername);
        Assert.False(core.IsListenbrainzConnected());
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
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        service.HandlePlayback(new PlaybackObservation(
            true, "Track", "Artist", null, null, "Spotify.exe",
            PlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromSeconds(200), DateTimeOffset.UtcNow));
        await WaitUntilAsync(() => service.ListenBrainzUsername is null);

        Assert.Null(store.LoadListenBrainz());
        Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.NotNull(store.Load());
    }

    [Fact]
    public async Task FlushSendsWhenOnlyListenBrainzIsConnected()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("carol", "lb-token"));
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        await service.FlushAsync();

        Assert.Equal(1, fake.FlushCalls);
    }

    [Fact]
    public async Task FlushWithInvalidListenBrainzTokenClearsTokenAndKeepsNotice()
    {
        var fake = new FakeScrova
        {
            OnFlush = () => throw new ScrovaException.ListenBrainzTokenInvalid(),
        };
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("carol", "lb-revoked"));
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        Assert.Equal("carol", service.ListenBrainzUsername);

        await service.FlushAsync();

        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Equal(
            "ListenBrainz rejected your token. Paste a new one in Settings.",
            service.AccountNotice);
    }

    [Fact]
    public void DescribeErrorMapsListenBrainzAndNotSignedInMessages()
    {
        Assert.Equal(
            "Connect Last.fm or ListenBrainz to send scrobbles.",
            ScrovaService.DescribeError(new ScrovaException.NotSignedIn()));
        Assert.Equal(
            "ListenBrainz rejected your token. Paste a new one in Settings.",
            ScrovaService.DescribeError(new ScrovaException.ListenBrainzTokenInvalid()));
        Assert.Equal(
            "ListenBrainz error 503: unavailable",
            ScrovaService.DescribeError(new ScrovaException.ListenBrainz(503, "unavailable")));
    }

    [Fact]
    public void DescribeErrorKeepsInternalDetailsOffThePage()
    {
        Assert.Equal(
            "Scrova could not read or save its data on this device.",
            ScrovaService.DescribeError(new ScrovaException.Storage("disk I/O error")));
        Assert.Equal(
            "Something went wrong. The details are in Scrova's log.",
            ScrovaService.DescribeError(new ScrovaException.Internal("decode failed")));
        Assert.Equal(
            "Something went wrong. The details are in Scrova's log.",
            ScrovaService.DescribeError(new InvalidOperationException("no path")));
        Assert.DoesNotContain("Last.fm", ScrovaService.DescribeError(new ScrovaException.Network("offline")));
    }

    [Fact]
    public async Task SignInWithoutANetworkNamesLastfm()
    {
        var fake = new FakeScrova();
        fake.AuthorizationRequests.Enqueue(Task.FromException<AuthRequest>(new ScrovaException.Network("offline")));
        using var service = new ScrovaService(
            fake,
            new InMemorySessionStore(),
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        await service.StartSignInAsync();

        Assert.Equal("Last.fm is unreachable. Scrobbles stay queued.", service.AccountNotice);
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
        using var core = new uniffi.scrova_ffi.Scrova(new ScrovaConfig(NewDatabasePath(), "key", "secret"));

        using var service = new ScrovaService(
            core,
            new InMemorySessionStore(),
            settings,
            new LastfmCredentials("key", "secret"));

        Assert.Equal(saved, core.ScrobbleRules());
        Assert.Equal(saved, service.ScrobbleRules);
    }

    [Fact]
    public void SettingScrobbleRulesSavesAppliesAndRefreshesProgress()
    {
        var settings = new InMemoryScrobbleSettingsStore();
        using var core = new uniffi.scrova_ffi.Scrova(new ScrovaConfig(NewDatabasePath(), "key", "secret"));
        using var service = new ScrovaService(
            core,
            new InMemorySessionStore(),
            settings,
            new LastfmCredentials("key", "secret"));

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
        using var core = new uniffi.scrova_ffi.Scrova(new ScrovaConfig(NewDatabasePath(), "key", "secret"));
        using var service = new ScrovaService(
            core,
            new InMemorySessionStore(),
            settings,
            new LastfmCredentials("key", "secret"));

        service.ScrobbleRules = new ScrobbleRules(20, true);
        Assert.Equal(new ScrobbleRules(50, true), core.ScrobbleRules());
        Assert.Equal(new ScrobbleRules(50, true), service.ScrobbleRules);

        service.ScrobbleRules = new ScrobbleRules(95, false);
        Assert.Equal(new ScrobbleRules(90, false), core.ScrobbleRules());
        Assert.Equal(new ScrobbleRules(90, false), service.ScrobbleRules);
    }

    [Fact]
    public void SignOutWorksWhenTheSavedSessionCannotBeDeleted()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk")) { ClearFailure = new IOException("in use") };
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        service.SignOut();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(fake.SessionKey);
        Assert.StartsWith("The saved sign-in could not be removed.", service.AccountNotice);
    }

    [Fact]
    public void DisconnectListenBrainzWorksWhenTheSavedTokenCannotBeDeleted()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(initialListenBrainz: new ListenBrainzSession("carol", "lb-token"))
        {
            ClearFailure = new UnauthorizedAccessException("denied"),
        };
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            LastfmCredentials.Empty);

        service.DisconnectListenBrainz();

        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(fake.ListenBrainzToken);
        Assert.StartsWith("The saved sign-in could not be removed.", service.AccountNotice);
    }

    [Fact]
    public async Task ExpiredSessionSignsOutWhenTheSavedSessionCannotBeDeleted()
    {
        var fake = new FakeScrova { OnFlush = () => throw new ScrovaException.SessionInvalid() };
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk")) { ClearFailure = new IOException("in use") };
        using var service = new ScrovaService(
            fake,
            store,
            new InMemoryScrobbleSettingsStore(),
            new LastfmCredentials("key", "secret"));

        await service.FlushAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Contains("Sign in again", service.AccountNotice);
    }

    [Fact]
    public void RulesThatCannotBeSavedAreNotApplied()
    {
        var fake = new FakeScrova();
        var settings = new InMemoryScrobbleSettingsStore { SaveFailure = new IOException("disk full") };
        using var service = new ScrovaService(
            fake,
            new InMemorySessionStore(),
            settings,
            LastfmCredentials.Empty);
        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        service.ScrobbleRules = new ScrobbleRules(80, false);

        // Raising the change lets Settings put its controls back.
        Assert.Equal(1, raised);
        Assert.Equal(ScrobbleTiming.LastfmDefault, service.ScrobbleRules);
        Assert.Equal("The change could not be saved on this device.", service.AccountNotice);
    }

    private sealed class FakeScrova : IScrova
    {
        public string? SessionKey { get; private set; }
        public string? ListenBrainzToken { get; private set; }
        public string ValidListenBrainzToken { get; set; } = "lb-valid";
        public string ListenBrainzUsername { get; set; } = "carol";
        public int BeginAuthorizationCalls { get; private set; }
        public int FlushCalls { get; private set; }
        public int RetryFailedCalls { get; private set; }
        public int ValidateListenBrainzCalls { get; private set; }
        public uint RetryFailedResult { get; set; }
        public Queue<Task<AuthRequest>> AuthorizationRequests { get; } = new();
        public Queue<Func<LastfmAccount>> CompleteResults { get; } = new();
        public Func<string, Task<LastfmAccount>>? OnCompleteAuthorizationAsync { get; set; }
        public Func<string, LastfmAccount>? OnCompleteAuthorization { get; set; }
        public Func<string, ListenBrainzAccount>? OnValidateListenBrainzToken { get; set; }
        public Func<FlushReport>? OnFlush { get; set; }
        public Func<Task<FlushReport>>? OnFlushAsync { get; set; }
        public Func<PlaybackEvent, EngineOutput[]>? OnPlaybackEvent { get; set; }
        public Action? OnUpdateNowPlaying { get; set; }
        public ScrobbleRules Rules { get; private set; } = ScrobbleTiming.LastfmDefault;
        public List<PlaybackEvent> ObservedEvents { get; } = [];

        public Task<AuthRequest> BeginAuthorization()
        {
            BeginAuthorizationCalls++;
            return AuthorizationRequests.TryDequeue(out var request)
                ? request
                : Task.FromResult(ApprovalRequest("tok-1"));
        }

        public static AuthRequest ApprovalRequest(string token) =>
            new(token, $"https://www.last.fm/api/auth/?api_key=key&token={token}");

        public Task<LastfmAccount> CompleteAuthorization(string token)
        {
            if (OnCompleteAuthorizationAsync is not null)
            {
                return OnCompleteAuthorizationAsync(token);
            }

            if (OnCompleteAuthorization is not null)
            {
                return Task.FromResult(OnCompleteAuthorization(token));
            }

            var next = CompleteResults.Dequeue();
            return Task.FromResult(next());
        }

        public ulong FailedCount() => 0;

        public Task<FlushReport> Flush()
        {
            FlushCalls++;
            if (OnFlushAsync is not null)
            {
                return OnFlushAsync();
            }

            if (OnFlush is not null)
            {
                return Task.FromResult(OnFlush());
            }

            return Task.FromResult(new FlushReport(0, 0, 0, 0, 0));
        }

        public EngineOutput[] HandlePlaybackEvent(PlaybackEvent @event)
        {
            ObservedEvents.Add(@event);
            return OnPlaybackEvent?.Invoke(@event) ?? [];
        }
        public bool IsListenbrainzConnected() => ListenBrainzToken is not null;
        public bool IsSignedIn() => SessionKey is not null;
        public DateTime? LibraryScannedAt(string source) => null;
        public ulong PendingCount() => 0;
        public ScrobbleRecord[] RecentScrobbles(uint limit) => [];
        public RecoveryReport RecoverLibraryHistory(string source, LibraryItem[] items) => new(false, 0, 0);
        public RecoveryReport RecoverRecentlyPlayed(string source, Track[] items, Track? nowPlaying, TimeSpan? nowPlayingPosition, bool nowPlayingIsPlaying) => new(false, 0, 0);

        public uint RetryFailed()
        {
            RetryFailedCalls++;
            return RetryFailedResult;
        }

        public HistoryPage ScrobbleHistory(uint limit, HistoryCursor? before) => new([], null);
        public ScrobbleRules ScrobbleRules() => Rules;
        public SessionProgress? SessionProgress(string source) => null;
        public void SetListenbrainzToken(string? token) => ListenBrainzToken = token;
        public void SetSessionKey(string? sessionKey) => SessionKey = sessionKey;
        public void SetScrobbleRules(ScrobbleRules rules) => Rules = rules;
        public Task UpdateNowPlaying(Track track)
        {
            OnUpdateNowPlaying?.Invoke();
            return Task.CompletedTask;
        }

        public Task<ListenBrainzAccount> ValidateListenbrainzToken(string token)
        {
            ValidateListenBrainzCalls++;
            if (OnValidateListenBrainzToken is not null)
            {
                return Task.FromResult(OnValidateListenBrainzToken(token));
            }

            if (!string.Equals(token, ValidListenBrainzToken, StringComparison.Ordinal))
            {
                throw new ScrovaException.ListenBrainzTokenInvalid();
            }

            return Task.FromResult(new ListenBrainzAccount(ListenBrainzUsername));
        }
    }
}
