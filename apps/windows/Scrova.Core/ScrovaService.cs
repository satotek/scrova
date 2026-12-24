using System.Diagnostics;
using System.Net.NetworkInformation;
using uniffi.scrova_core;
using uniffi.scrova_ffi;

namespace Scrova.Core;

/// <summary>Last.fm sign-in state presented to the Windows UI.</summary>
public abstract record AccountState
{
    public sealed record SignedOut : AccountState;

    /// <summary>
    /// Browser is showing Last.fm's approval page while Scrova polls for session approval.
    /// </summary>
    public sealed record AwaitingApproval(Uri ApprovalUrl) : AccountState;

    public sealed record SignedIn(string Username) : AccountState;
}

/// <summary>Outcome of connecting a ListenBrainz token from Settings.</summary>
public enum ListenBrainzConnectResult
{
    Connected,
    InvalidToken,
    NetworkError,

    /// <summary>The token is valid, but this device could not store it.</summary>
    SaveFailed,
}

/// <summary>
/// Coordinates the Rust <see cref="IScrova"/> core, the stored accounts, Last.fm
/// authorization, the ListenBrainz token, the scrobble timing, periodic queue flushing, and
/// network-return recovery.
/// </summary>
public sealed class ScrovaService : IDisposable
{
    /// <summary>
    /// Catches scrobbles whose backoff window has elapsed, mirroring macOS AppModel.
    /// </summary>
    public static readonly TimeSpan DefaultFlushInterval = TimeSpan.FromMinutes(5);

    private readonly IScrova _scrova;
    private readonly bool _ownsScrova;
    private readonly ISessionStore _sessionStore;
    private readonly IScrobbleSettingsStore _scrobbleSettingsStore;
    private readonly LastfmCredentials _credentials;
    private readonly Action<Uri> _openBrowser;
    private readonly TimeSpan _approvalPollInterval;
    private readonly TimeSpan _approvalTimeout;
    private readonly bool _monitorNetwork;

    private readonly object _playbackLock = new();
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _authGate = new(1, 1);
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly SemaphoreSlim _listenBrainzGate = new(1, 1);

    private Timer? _flushTimer;
    private CancellationTokenSource? _approvalCts;
    private string? _lastSource;
    private bool _disposed;

    private AccountState _account = new AccountState.SignedOut();
    private string? _listenBrainzUsername;
    private string? _accountNotice;
    private string? _lastError;
    private bool _isSending;
    private SessionProgress? _currentProgress;
    private ulong _pendingCount;
    private ulong _failedCount;
    private ScrobbleRecord? _lastScrobble;
    private long _historyRevision;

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
        _scrova = scrova ?? throw new ArgumentNullException(nameof(scrova));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _scrobbleSettingsStore = scrobbleSettingsStore ?? throw new ArgumentNullException(nameof(scrobbleSettingsStore));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _openBrowser = openBrowser ?? OpenInDefaultBrowser;
        _ownsScrova = ownsScrova;
        _approvalPollInterval = approvalPollInterval ?? LastfmApproval.DefaultPollInterval;
        _approvalTimeout = approvalTimeout ?? LastfmApproval.DefaultTokenLifetime;
        _monitorNetwork = monitorNetwork;

        ApplySavedScrobbleRules();
        RestoreSession();
        RefreshQueue();

        if (flushInterval is { } interval && interval > TimeSpan.Zero)
        {
            _flushTimer = new Timer(_ => _ = FlushAsync(), null, interval, interval);
        }

        if (_monitorNetwork)
        {
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        }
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

    public AccountState Account
    {
        get { lock (_stateLock) return _account; }
    }

    /// <summary>ListenBrainz account username, or null when disconnected.</summary>
    public string? ListenBrainzUsername
    {
        get { lock (_stateLock) return _listenBrainzUsername; }
    }

    /// <summary>Whether Last.fm or ListenBrainz can currently receive scrobbles.</summary>
    public bool CanSendScrobbles => Account is AccountState.SignedIn || ListenBrainzUsername is not null;

    public string? AccountNotice
    {
        get { lock (_stateLock) return _accountNotice; }
    }

    public string? LastError
    {
        get { lock (_stateLock) return _lastError; }
    }

    public bool IsSending
    {
        get { lock (_stateLock) return _isSending; }
    }

    public SessionProgress? CurrentProgress
    {
        get { lock (_stateLock) return _currentProgress; }
    }

    public ulong PendingCount
    {
        get { lock (_stateLock) return _pendingCount; }
    }

    public ulong FailedCount
    {
        get { lock (_stateLock) return _failedCount; }
    }

    /// <summary>The newest entry of the local history, whether or not it has been sent.</summary>
    public ScrobbleRecord? LastScrobble
    {
        get { lock (_stateLock) return _lastScrobble; }
    }

    /// <summary>
    /// Grows whenever the history may have changed. State changes every second during playback,
    /// so this is what tells a list that reading the database again is worth it.
    /// </summary>
    public long HistoryRevision
    {
        get { lock (_stateLock) return _historyRevision; }
    }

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
                SetNotice(CoreText.Get(CoreText.SettingsNotSaved));
                NotifyStateChanged();
                return;
            }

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

    // ---- Playback ingestion ----

    public void HandlePlayback(PlaybackObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        if (_disposed)
        {
            return;
        }

        List<EngineOutput> allOutputs = [];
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
                var nextSource = observation.HasTrack ? observation.NormalizedSource : null;

                // Close the previous player's engine session when switching apps or losing
                // the session so idle time afterwards is never credited to the old track.
                if (_lastSource is not null && !string.Equals(_lastSource, nextSource, StringComparison.Ordinal))
                {
                    var stopEvent = PlaybackObservation
                        .Empty(observation.ObservedAt, _lastSource)
                        .ToPlaybackEvent(_lastSource);
                    allOutputs.AddRange(_scrova.HandlePlaybackEvent(stopEvent));
                }

                _lastSource = nextSource;

                if (nextSource is not null)
                {
                    var playbackEvent = observation.ToPlaybackEvent(nextSource);
                    allOutputs.AddRange(_scrova.HandlePlaybackEvent(playbackEvent));
                    progress = _scrova.SessionProgress(nextSource);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = DescribeError(ex);
                AppLog.Error("playback.handle", ex);
            }
        }

        bool queuedScrobble = false;
        foreach (var output in allOutputs)
        {
            switch (output)
            {
                case EngineOutput.NowPlaying nowPlaying:
                    if (CanSendScrobbles)
                    {
                        // Last.fm asks clients not to retry Now Playing updates; fire and drop transient errors.
                        _ = SendNowPlayingAsync(nowPlaying.Track);
                    }
                    break;

                case EngineOutput.Scrobble:
                    queuedScrobble = true;
                    break;
            }
        }

        lock (_stateLock)
        {
            _currentProgress = progress;
            _lastError = error;
        }

        if (queuedScrobble)
        {
            RefreshQueue();
            _ = FlushAsync();
        }
        else
        {
            NotifyStateChanged();
        }
    }

    private async Task SendNowPlayingAsync(Track track)
    {
        try
        {
            await _scrova.UpdateNowPlaying(track).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsAccountRejected(ex))
        {
            ClearRejectedAccount(ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("now-playing.update", ex);
        }
    }

    // ---- Last.fm authorization ----

    public async Task StartSignInAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (!_credentials.IsConfigured)
        {
            lock (_stateLock)
            {
                _accountNotice = LastfmCredentials.MissingCredentialsNotice;
            }
            NotifyStateChanged();
            return;
        }

        using var attempt = new CancellationTokenSource();
        if (!await BeginSignInAttemptAsync(attempt).ConfigureAwait(false))
        {
            return;
        }

        NotifyStateChanged();

        var signedIn = false;
        try
        {
            signedIn = await RunSignInAttemptAsync(attempt).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            // Whoever cancelled the attempt already set the state that replaces it.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("lastfm.sign-in", ex);
            // Sign-in talks to Last.fm alone, so here a network error can name it.
            var notice = ex is ScrovaException.Network ? CoreText.Get(CoreText.LastfmUnreachable) : DescribeError(ex);
            await FailSignInAttemptAsync(attempt, notice).ConfigureAwait(false);
        }
        finally
        {
            await EndSignInAttemptAsync(attempt).ConfigureAwait(false);
        }

        if (signedIn)
        {
            await FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Makes <paramref name="attempt"/> the current one, cancelling the one before it. Only the
    /// call that created an attempt disposes it, because it may still be using the token.
    /// </summary>
    private async Task<bool> BeginSignInAttemptAsync(CancellationTokenSource attempt)
    {
        await _authGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The button can be clicked again before the page shows that the account is connected.
            if (_disposed || Account is AccountState.SignedIn)
            {
                return false;
            }

            _approvalCts?.Cancel();
            _approvalCts = attempt;
            lock (_stateLock)
            {
                _accountNotice = null;
            }

            return true;
        }
        finally
        {
            _authGate.Release();
        }
    }

    /// <summary>Returns whether the account was connected.</summary>
    private async Task<bool> RunSignInAttemptAsync(CancellationTokenSource attempt)
    {
        var request = await _scrova.BeginAuthorization().ConfigureAwait(false);
        attempt.Token.ThrowIfCancellationRequested();

        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var approvalUrl)
            || (approvalUrl.Scheme != Uri.UriSchemeHttps && approvalUrl.Scheme != Uri.UriSchemeHttp))
        {
            await FailSignInAttemptAsync(attempt, CoreText.Get(CoreText.NoApprovalPage)).ConfigureAwait(false);
            return false;
        }

        if (!await UpdateSignInAttemptAsync(attempt, () => SetAccount(new AccountState.AwaitingApproval(approvalUrl)))
                .ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            _openBrowser(approvalUrl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Polling goes on: the page can be opened again from Settings.
            AppLog.Error("lastfm.open-approval", ex);
            await UpdateSignInAttemptAsync(attempt, () => SetNotice(CoreText.Get(CoreText.BrowserUnavailable)))
                .ConfigureAwait(false);
        }

        var account = await LastfmApproval.WaitForSessionAsync(
            _scrova,
            request.Token,
            _approvalPollInterval,
            _approvalTimeout,
            attempt.Token).ConfigureAwait(false);

        return await UpdateSignInAttemptAsync(attempt, () =>
        {
            _sessionStore.Save(new LastfmSession(account.Username, account.SessionKey));
            _scrova.SetSessionKey(account.SessionKey);
            SetAccount(new AccountState.SignedIn(account.Username));
            SetNotice(null);
        }).ConfigureAwait(false);
    }

    private Task FailSignInAttemptAsync(CancellationTokenSource attempt, string notice) =>
        UpdateSignInAttemptAsync(attempt, () =>
        {
            SetAccount(new AccountState.SignedOut());
            SetNotice(notice);
        });

    /// <summary>
    /// Runs <paramref name="update"/> unless a newer attempt, a cancel or a sign-out has replaced
    /// this one, whose state it must not overwrite. Returns whether it ran.
    /// </summary>
    private async Task<bool> UpdateSignInAttemptAsync(CancellationTokenSource attempt, Action update)
    {
        await _authGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !ReferenceEquals(_approvalCts, attempt))
            {
                return false;
            }

            update();
        }
        finally
        {
            _authGate.Release();
        }

        NotifyStateChanged();
        return true;
    }

    /// <summary>Forgets the attempt before its creator disposes it, so nobody cancels it afterwards.</summary>
    private async Task EndSignInAttemptAsync(CancellationTokenSource attempt)
    {
        await _authGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_approvalCts, attempt))
            {
                _approvalCts = null;
            }
        }
        finally
        {
            _authGate.Release();
        }
    }

    public void ReopenApprovalPage()
    {
        if (Account is AccountState.AwaitingApproval awaiting)
        {
            try
            {
                _openBrowser(awaiting.ApprovalUrl);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Error("lastfm.open-approval", ex);
                lock (_stateLock)
                {
                    _accountNotice = CoreText.Get(CoreText.BrowserUnavailable);
                }
                NotifyStateChanged();
            }
        }
    }

    public void CancelSignIn()
    {
        _authGate.Wait();
        try
        {
            _approvalCts?.Cancel();
            _approvalCts = null;
            lock (_stateLock)
            {
                if (_account is AccountState.AwaitingApproval)
                {
                    _account = new AccountState.SignedOut();
                }
                _accountNotice = null;
            }
        }
        finally
        {
            _authGate.Release();
        }

        NotifyStateChanged();
    }

    public void SignOut() => ClearLastfm(notice: null);

    /// <param name="notice">Why the account was disconnected, or null when the user asked for it.</param>
    private void ClearLastfm(string? notice)
    {
        _authGate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            _approvalCts?.Cancel();
            _approvalCts = null;

            // The core stops sending first: a file that cannot be deleted must not keep it signed in.
            _scrova.SetSessionKey(null);
            var removed = TryClearStored("lastfm.clear-session", _sessionStore.Clear);
            SetAccount(new AccountState.SignedOut());
            SetNotice(notice ?? (removed ? null : CoreText.Get(CoreText.CredentialsNotRemoved)));
        }
        finally
        {
            _authGate.Release();
        }

        NotifyStateChanged();
    }

    // ---- ListenBrainz ----

    public async Task<ListenBrainzConnectResult> ConnectListenBrainzAsync(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (_disposed)
        {
            return ListenBrainzConnectResult.NetworkError;
        }

        token = token.Trim();

        ListenBrainzAccount account;
        try
        {
            account = await _scrova.ValidateListenbrainzToken(token).ConfigureAwait(false);
        }
        catch (ScrovaException.ListenBrainzTokenInvalid)
        {
            return ListenBrainzConnectResult.InvalidToken;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("listenbrainz.validate", ex);
            return ListenBrainzConnectResult.NetworkError;
        }

        if (_disposed)
        {
            return ListenBrainzConnectResult.NetworkError;
        }

        await _listenBrainzGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return ListenBrainzConnectResult.NetworkError;
            }

            try
            {
                _sessionStore.SaveListenBrainz(new ListenBrainzSession(account.Username, token));
                _scrova.SetListenbrainzToken(token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Error("listenbrainz.save", ex);
                return ListenBrainzConnectResult.SaveFailed;
            }

            lock (_stateLock)
            {
                _listenBrainzUsername = account.Username;
                _accountNotice = null;
            }
        }
        finally
        {
            _listenBrainzGate.Release();
        }

        NotifyStateChanged();
        await FlushAsync().ConfigureAwait(false);
        return ListenBrainzConnectResult.Connected;
    }

    public void DisconnectListenBrainz() => ClearListenBrainz(notice: null);

    /// <param name="notice">Why the account was disconnected, or null when the user asked for it.</param>
    private void ClearListenBrainz(string? notice)
    {
        _listenBrainzGate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            _scrova.SetListenbrainzToken(null);
            var removed = TryClearStored("listenbrainz.clear-token", _sessionStore.ClearListenBrainz);
            notice ??= removed ? null : CoreText.Get(CoreText.CredentialsNotRemoved);
            lock (_stateLock)
            {
                _listenBrainzUsername = null;
                if (notice is not null
                    || string.Equals(_accountNotice, CoreText.Get(CoreText.ListenBrainzTokenRejected), StringComparison.Ordinal))
                {
                    _accountNotice = notice;
                }
            }
        }
        finally
        {
            _listenBrainzGate.Release();
        }

        NotifyStateChanged();
    }

    // ---- Accounts a service no longer accepts ----

    private static bool IsAccountRejected(Exception error) =>
        error is ScrovaException.SessionInvalid or ScrovaException.ListenBrainzTokenInvalid;

    /// <summary>Forgets the account named by an error that <see cref="IsAccountRejected"/> matches.</summary>
    private void ClearRejectedAccount(Exception error)
    {
        if (error is ScrovaException.SessionInvalid)
        {
            AppLog.Error("lastfm.session", error);
            ClearLastfm(DescribeError(error));
        }
        else
        {
            AppLog.Error("listenbrainz.token", error);
            ClearListenBrainz(DescribeError(error));
        }
    }

    // ---- Queue & flushing ----

    public async Task<FlushReport?> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !CanSendScrobbles)
        {
            return null;
        }

        // Non-blocking try-enter mirrors macOS AppModel's `!isSending` guard so overlapping
        // triggers (timer + scrobble + manual button) collapse cleanly.
        if (!await _flushGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        lock (_stateLock)
        {
            _isSending = true;
        }
        NotifyStateChanged();

        try
        {
            if (_disposed || !CanSendScrobbles)
            {
                return null;
            }

            var report = await _scrova.Flush().ConfigureAwait(false);
            lock (_stateLock)
            {
                _accountNotice = null;
            }
            return report;
        }
        catch (Exception ex) when (IsAccountRejected(ex))
        {
            ClearRejectedAccount(ex);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("queue.flush", ex);
            lock (_stateLock)
            {
                _accountNotice = DescribeError(ex);
            }
            return null;
        }
        finally
        {
            lock (_stateLock)
            {
                _isSending = false;
            }
            RefreshQueue();
            _flushGate.Release();
        }
    }

    public async Task<uint> RetryFailedAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return 0;
        }

        uint retried;
        try
        {
            retried = _scrova.RetryFailed();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("queue.retry-failed", ex);
            lock (_stateLock)
            {
                _accountNotice = DescribeError(ex);
            }
            NotifyStateChanged();
            return 0;
        }

        RefreshQueue();
        if (retried > 0 && CanSendScrobbles)
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        return retried;
    }

    public void RefreshQueue()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var pending = _scrova.PendingCount();
            var failed = _scrova.FailedCount();
            var last = _scrova.RecentScrobbles(1).FirstOrDefault();

            lock (_stateLock)
            {
                _pendingCount = pending;
                _failedCount = failed;
                _lastScrobble = last;
                _historyRevision++;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("queue.refresh", ex);
        }

        NotifyStateChanged();
    }

    /// <summary>What to tell the user. Technical details belong in the log, not on the page.</summary>
    public static string DescribeError(Exception error) =>
        error switch
        {
            ScrovaException.Network => CoreText.Get(CoreText.ServerUnreachable),
            ScrovaException.ApiKeySuspended => CoreText.Get(CoreText.ApiKeySuspended),
            ScrovaException.NotSignedIn => CoreText.Get(CoreText.NotConnected),
            ScrovaException.SessionInvalid => CoreText.Get(CoreText.SessionInvalid),
            ScrovaException.ListenBrainzTokenInvalid => CoreText.Get(CoreText.ListenBrainzTokenRejected),
            ScrovaException.ListenBrainz listenBrainz =>
                CoreText.Format(CoreText.ListenBrainzError, listenBrainz.status, listenBrainz.detail),
            ScrovaException.Lastfm lastfm =>
                CoreText.Format(CoreText.LastfmError, lastfm.code, lastfm.detail),
            LastfmApprovalExpiredException expired => expired.Message,
            ScrovaException.Storage or IOException or UnauthorizedAccessException => CoreText.Get(CoreText.StorageFailed),
            _ => CoreText.Get(CoreText.UnexpectedError),
        };

    // ---- Private helpers ----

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

    private void RestoreSession()
    {
        var session = _sessionStore.Load();
        if (session is not null)
        {
            _scrova.SetSessionKey(session.SessionKey);
            lock (_stateLock)
            {
                _account = new AccountState.SignedIn(session.Username);
            }
        }

        var listenBrainz = _sessionStore.LoadListenBrainz();
        if (listenBrainz is not null)
        {
            _scrova.SetListenbrainzToken(listenBrainz.Token);
            lock (_stateLock)
            {
                _listenBrainzUsername = listenBrainz.Username;
            }
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable && !_disposed && CanSendScrobbles && PendingCount > 0)
        {
            _ = FlushAsync();
        }
    }

    private static bool TryClearStored(string operation, Action clear)
    {
        try
        {
            clear();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error(operation, ex);
            return false;
        }
    }

    private void SetAccount(AccountState account)
    {
        lock (_stateLock)
        {
            _account = account;
        }
    }

    private void SetNotice(string? notice)
    {
        lock (_stateLock)
        {
            _accountNotice = notice;
        }
    }

    private void NotifyStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private static void OpenInDefaultBrowser(Uri uri)
    {
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_monitorNetwork)
        {
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        }

        _flushTimer?.Dispose();
        _flushTimer = null;

        _authGate.Wait();
        try
        {
            _approvalCts?.Cancel();
            _approvalCts = null;
        }
        finally
        {
            _authGate.Release();
        }

        if (_ownsScrova && _scrova is IDisposable disposable)
        {
            disposable.Dispose();
        }

        // The gates stay undisposed: a sign-in or a send that is still running releases them when
        // it ends, and a SemaphoreSlim holds nothing to free unless its wait handle is used.
        StateChanged = null;
    }
}
