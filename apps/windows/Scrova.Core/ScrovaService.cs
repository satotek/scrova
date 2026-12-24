using uniffi.scrova_core;
using uniffi.scrova_ffi;

namespace Scrova.Core;

/// <summary>
/// What the app talks to: feeds playback to the Rust <see cref="IScrova"/> core, keeps the
/// scrobble timing, and brings together the two accounts and the queue, each of which has its
/// own class.
/// </summary>
public sealed class ScrovaService : IDisposable
{
    /// <summary>
    /// Catches scrobbles whose backoff window has elapsed, mirroring macOS AppModel.
    /// </summary>
    public static readonly TimeSpan DefaultFlushInterval = TimeSpan.FromMinutes(5);

    private readonly IScrova _scrova;
    private readonly bool _ownsScrova;
    private readonly IScrobbleSettingsStore _scrobbleSettingsStore;
    private readonly LastfmCredentials _credentials;

    private readonly AccountNotices _notices = new();
    private readonly LastfmAccountController _lastfm;
    private readonly ListenBrainzAccountController _listenBrainz;
    private readonly QueueFlusher _queue;

    private readonly object _playbackLock = new();
    private readonly object _stateLock = new();
    private string? _lastSource;
    private volatile bool _disposed;

    private string? _lastError;
    private SessionProgress? _currentProgress;

    public ScrovaService(
        IScrova scrova,
        ISessionStore sessionStore,
        IScrobbleSettingsStore scrobbleSettingsStore,
        LastfmCredentials credentials,
        Action<Uri>? openBrowser = null,
        TimeSpan? flushInterval = null,
        TimeSpan? approvalPollInterval = null,
        TimeSpan? approvalTimeout = null,
        bool ownsScrova = false,
        bool monitorNetwork = false)
    {
        ArgumentNullException.ThrowIfNull(sessionStore);
        _scrova = scrova ?? throw new ArgumentNullException(nameof(scrova));
        _scrobbleSettingsStore = scrobbleSettingsStore ?? throw new ArgumentNullException(nameof(scrobbleSettingsStore));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _ownsScrova = ownsScrova;

        ApplySavedScrobbleRules();
        _lastfm = new LastfmAccountController(
            scrova,
            sessionStore,
            credentials,
            _notices,
            NotifyStateChanged,
            openBrowser,
            approvalPollInterval,
            approvalTimeout);
        _listenBrainz = new ListenBrainzAccountController(scrova, sessionStore, _notices, NotifyStateChanged);

        // Last, because the counts depend on which accounts were restored.
        _queue = new QueueFlusher(
            scrova,
            _notices,
            canSend: () => CanSendScrobbles,
            TryClearRejectedAccount,
            NotifyStateChanged,
            flushInterval,
            monitorNetwork);
    }

    public static ScrovaService CreateDefault(
        LastfmCredentials credentials,
        ISessionStore sessionStore,
        string? databasePath = null,
        Action<Uri>? openBrowser = null,
        bool enableBackgroundSync = true,
        IScrobbleSettingsStore? scrobbleSettingsStore = null)
    {
        var dbPath = databasePath ?? ScrovaPaths.DatabasePath;
        var parent = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var config = new ScrovaConfig(
            DatabasePath: dbPath,
            LastfmApiKey: credentials.ApiKey,
            LastfmSharedSecret: credentials.SharedSecret,
            LastfmBaseUrl: null);

        var core = new uniffi.scrova_ffi.Scrova(config);
        var service = new ScrovaService(
            scrova: core,
            sessionStore: sessionStore,
            scrobbleSettingsStore: scrobbleSettingsStore ?? new JsonScrobbleSettingsStore(),
            credentials: credentials,
            openBrowser: openBrowser,
            flushInterval: enableBackgroundSync ? DefaultFlushInterval : null,
            ownsScrova: true,
            monitorNetwork: enableBackgroundSync);

        if (enableBackgroundSync && service.CanSendScrobbles)
        {
            _ = service.FlushAsync();
        }

        return service;
    }

    /// <summary>Raised on any thread whenever account, queue, or playback progress state changes.</summary>
    public event EventHandler? StateChanged;

    public bool HasCredentials => _credentials.IsConfigured;

    public AccountState Account => _lastfm.Account;

    /// <summary>ListenBrainz account username, or null when disconnected.</summary>
    public string? ListenBrainzUsername => _listenBrainz.Username;

    /// <summary>Whether Last.fm or ListenBrainz can currently receive scrobbles.</summary>
    public bool CanSendScrobbles => Account is AccountState.SignedIn || ListenBrainzUsername is not null;

    public AccountNotice? AccountNotice => _notices.Current;

    public string? LastError
    {
        get { lock (_stateLock) return _lastError; }
    }

    public SessionProgress? CurrentProgress
    {
        get { lock (_stateLock) return _currentProgress; }
    }

    public bool IsSending => _queue.IsSending;

    public ulong PendingCount => _queue.PendingCount;

    public ulong FailedCount => _queue.FailedCount;

    /// <summary>The newest entry of the local history, whether or not it has been sent.</summary>
    public ScrobbleRecord? LastScrobble => _queue.LastScrobble;

    /// <summary>
    /// Grows whenever the history may have changed. State changes every second during playback,
    /// so this is what tells a list that reading the database again is worth it.
    /// </summary>
    public long HistoryRevision => _queue.HistoryRevision;

    /// <summary>
    /// One page of the local history, newest first. Pass the previous page's
    /// <see cref="HistoryPage.Next"/> to continue. Reads the database, so call it off the UI thread.
    /// </summary>
    public HistoryPage ScrobbleHistory(uint limit, HistoryCursor? before = null) =>
        _scrova.ScrobbleHistory(limit, before);

    /// <summary>
    /// Saved on every change and applied to the core at once, so the in-progress
    /// meter moves to the new threshold immediately.
    /// </summary>
    public ScrobbleRules ScrobbleRules
    {
        get => _scrova.ScrobbleRules();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_disposed)
            {
                return;
            }

            try
            {
                _scrobbleSettingsStore.Save(value);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Keeping the old rules avoids a timing that silently reverts at the next start.
                AppLog.Error("scrobble-rules.save", ex);
                _notices.Set(AccountNoticeKind.Settings, CoreText.Get(CoreText.SettingsNotSaved));
                NotifyStateChanged();
                return;
            }

            _notices.Clear(AccountNoticeKind.Settings);

            SessionProgress? progress = null;
            bool hasSession;
            lock (_playbackLock)
            {
                _scrova.SetScrobbleRules(value);
                hasSession = _lastSource is not null;
                if (hasSession)
                {
                    progress = _scrova.SessionProgress(_lastSource!);
                }
            }

            if (hasSession)
            {
                lock (_stateLock)
                {
                    _currentProgress = progress;
                }
            }

            NotifyStateChanged();
        }
    }

    // ---- Accounts and queue ----

    public async Task StartSignInAsync()
    {
        if (await _lastfm.SignInAsync().ConfigureAwait(false))
        {
            await FlushAsync().ConfigureAwait(false);
        }
    }

    public void ReopenApprovalPage() => _lastfm.ReopenApprovalPage();

    public void CancelSignIn() => _lastfm.CancelSignIn();

    public void SignOut() => _lastfm.SignOut();

    public async Task<ListenBrainzConnectResult> ConnectListenBrainzAsync(string token)
    {
        var result = await _listenBrainz.ConnectAsync(token).ConfigureAwait(false);
        if (result == ListenBrainzConnectResult.Connected)
        {
            await FlushAsync().ConfigureAwait(false);
        }

        return result;
    }

    public void DisconnectListenBrainz() => _listenBrainz.Disconnect();

    public Task<FlushReport?> FlushAsync(CancellationToken cancellationToken = default) =>
        _queue.FlushAsync(cancellationToken);

    public Task<uint> RetryFailedAsync(CancellationToken cancellationToken = default) =>
        _queue.RetryFailedAsync(cancellationToken);

    /// <summary>
    /// Forgets the account a service no longer accepts. Returns false when the error is about
    /// something else.
    /// </summary>
    private bool TryClearRejectedAccount(Exception error)
    {
        switch (error)
        {
            case ScrovaException.SessionInvalid:
                AppLog.Error("lastfm.session", error);
                _lastfm.SignOut(ErrorText.Describe(error));
                return true;

            case ScrovaException.ListenBrainzTokenInvalid:
                AppLog.Error("listenbrainz.token", error);
                _listenBrainz.Disconnect(ErrorText.Describe(error));
                return true;

            default:
                return false;
        }
    }

    // ---- Playback ingestion ----

    public void HandlePlayback(PlaybackObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        List<EngineOutput> outputs = [];
        SessionProgress? progress = null;
        string? error = null;

        lock (_playbackLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                progress = FeedEngine(observation, outputs);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ErrorText.Describe(ex);
                AppLog.Error("playback.handle", ex);
            }
        }

        lock (_stateLock)
        {
            _currentProgress = progress;
            _lastError = error;
        }

        foreach (var nowPlaying in outputs.OfType<EngineOutput.NowPlaying>())
        {
            if (CanSendScrobbles)
            {
                // Last.fm asks clients not to retry Now Playing updates; fire and drop transient errors.
                _ = SendNowPlayingAsync(nowPlaying.Track);
            }
        }

        if (outputs.OfType<EngineOutput.Scrobble>().Any())
        {
            _queue.Refresh();
            _ = FlushAsync();
        }
        else
        {
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// Adds what the engine reports to <paramref name="outputs"/>, which keeps the part before a
    /// failure. Caller holds <see cref="_playbackLock"/>.
    /// </summary>
    private SessionProgress? FeedEngine(PlaybackObservation observation, List<EngineOutput> outputs)
    {
        var nextSource = observation.HasTrack ? observation.NormalizedSource : null;

        // Close the previous player's engine session when switching apps or losing
        // the session so idle time afterwards is never credited to the old track.
        if (_lastSource is not null && !string.Equals(_lastSource, nextSource, StringComparison.Ordinal))
        {
            var stopEvent = PlaybackObservation
                .Empty(observation.ObservedAt, _lastSource)
                .ToPlaybackEvent(_lastSource);
            outputs.AddRange(_scrova.HandlePlaybackEvent(stopEvent));
        }

        _lastSource = nextSource;
        if (nextSource is null)
        {
            return null;
        }

        outputs.AddRange(_scrova.HandlePlaybackEvent(observation.ToPlaybackEvent(nextSource)));
        return _scrova.SessionProgress(nextSource);
    }

    private async Task SendNowPlayingAsync(Track track)
    {
        try
        {
            await _scrova.UpdateNowPlaying(track).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!TryClearRejectedAccount(ex))
            {
                AppLog.Error("now-playing.update", ex);
            }
        }
    }

    private void ApplySavedScrobbleRules()
    {
        try
        {
            _scrova.SetScrobbleRules(_scrobbleSettingsStore.Load());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failed settings read must not stop playback; the core keeps Last.fm's defaults.
            AppLog.Error("scrobble-rules.load", ex);
        }
    }

    private void NotifyStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.Dispose();
        _lastfm.Dispose();
        _listenBrainz.Dispose();

        if (_ownsScrova && _scrova is IDisposable disposable)
        {
            disposable.Dispose();
        }

        StateChanged = null;
    }
}
