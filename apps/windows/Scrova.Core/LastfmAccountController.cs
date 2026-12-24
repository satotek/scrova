using System.Diagnostics;
using uniffi.scrova_core;
using uniffi.scrova_ffi;

namespace Scrova.Core;

/// <summary>
/// Owns the Last.fm account: the desktop approval flow, the stored session and what the core
/// signs requests with. At most one sign-in attempt is current at a time.
/// </summary>
internal sealed class LastfmAccountController : IDisposable
{
    private readonly IScrova _scrova;
    private readonly ISessionStore _sessionStore;
    private readonly LastfmCredentials _credentials;
    private readonly AccountNotices _notices;
    private readonly Action _changed;
    private readonly Action<Uri> _openBrowser;
    private readonly TimeSpan _approvalPollInterval;
    private readonly TimeSpan _approvalTimeout;

    // Guards every change of the account. Never disposed: a cancelled sign-in still passes
    // through it, and a SemaphoreSlim holds nothing to free unless its wait handle is used.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _attempt;
    private volatile AccountState _account = new AccountState.SignedOut();
    private volatile bool _disposed;

    /// <param name="changed">Called on any thread after the account or its notice changed.</param>
    public LastfmAccountController(
        IScrova scrova,
        ISessionStore sessionStore,
        LastfmCredentials credentials,
        AccountNotices notices,
        Action changed,
        Action<Uri>? openBrowser,
        TimeSpan? approvalPollInterval,
        TimeSpan? approvalTimeout)
    {
        _scrova = scrova;
        _sessionStore = sessionStore;
        _credentials = credentials;
        _notices = notices;
        _changed = changed;
        _openBrowser = openBrowser ?? OpenInDefaultBrowser;
        _approvalPollInterval = approvalPollInterval ?? LastfmApproval.DefaultPollInterval;
        _approvalTimeout = approvalTimeout ?? LastfmApproval.DefaultTokenLifetime;

        if (_sessionStore.Load() is { } session)
        {
            _scrova.SetSessionKey(session.SessionKey);
            _account = new AccountState.SignedIn(session.Username);
        }
    }

    public AccountState Account => _account;

    /// <summary>Runs until the user approves, cancels or starts over. Returns whether the account was connected.</summary>
    public async Task<bool> SignInAsync()
    {
        if (_disposed)
        {
            return false;
        }

        if (!_credentials.IsConfigured)
        {
            _notices.Set(AccountNoticeKind.Lastfm, LastfmCredentials.MissingCredentialsNotice);
            _changed();
            return false;
        }

        using var attempt = new CancellationTokenSource();
        if (!await BeginAttemptAsync(attempt).ConfigureAwait(false))
        {
            return false;
        }

        _changed();

        try
        {
            return await RunAttemptAsync(attempt).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            // Whoever cancelled the attempt already set the state that replaces it.
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("lastfm.sign-in", ex);
            // Sign-in talks to Last.fm alone, so here a network error can name it.
            var notice = ex is ScrovaException.Network ? CoreText.Get(CoreText.LastfmUnreachable) : ErrorText.Describe(ex);
            await FailAttemptAsync(attempt, notice).ConfigureAwait(false);
            return false;
        }
        finally
        {
            await EndAttemptAsync(attempt).ConfigureAwait(false);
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
                _notices.Set(AccountNoticeKind.Lastfm, CoreText.Get(CoreText.BrowserUnavailable));
                _changed();
            }
        }
    }

    public void CancelSignIn()
    {
        _gate.Wait();
        try
        {
            CancelAttempt();
            if (_account is AccountState.AwaitingApproval)
            {
                _account = new AccountState.SignedOut();
            }

            _notices.Clear(AccountNoticeKind.Lastfm);
        }
        finally
        {
            _gate.Release();
        }

        _changed();
    }

    /// <param name="notice">Why the account is disconnected, or null when the user asked for it.</param>
    public void SignOut(string? notice = null)
    {
        _gate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            CancelAttempt();

            // The core stops sending first: a file that cannot be deleted must not keep it signed in.
            _scrova.SetSessionKey(null);
            _account = new AccountState.SignedOut();
            _notices.Set(
                AccountNoticeKind.Lastfm,
                StoredAccount.Remove("lastfm.clear-session", _sessionStore.Clear, notice));
        }
        finally
        {
            _gate.Release();
        }

        _changed();
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _disposed = true;
            CancelAttempt();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- One sign-in attempt ----

    /// <summary>
    /// Makes <paramref name="attempt"/> the current one, cancelling the one before it. Only the
    /// call that created an attempt disposes it, because it may still be using the token.
    /// </summary>
    private async Task<bool> BeginAttemptAsync(CancellationTokenSource attempt)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The button can be clicked again before the page shows that the account is connected.
            if (_disposed || Account is AccountState.SignedIn)
            {
                return false;
            }

            _attempt?.Cancel();
            _attempt = attempt;
            _notices.Clear(AccountNoticeKind.Lastfm);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Returns whether the account was connected.</summary>
    private async Task<bool> RunAttemptAsync(CancellationTokenSource attempt)
    {
        var request = await _scrova.BeginAuthorization().ConfigureAwait(false);
        attempt.Token.ThrowIfCancellationRequested();

        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var approvalUrl)
            || (approvalUrl.Scheme != Uri.UriSchemeHttps && approvalUrl.Scheme != Uri.UriSchemeHttp))
        {
            await FailAttemptAsync(attempt, CoreText.Get(CoreText.NoApprovalPage)).ConfigureAwait(false);
            return false;
        }

        if (!await UpdateAttemptAsync(attempt, () => _account = new AccountState.AwaitingApproval(approvalUrl))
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
            await UpdateAttemptAsync(attempt, () =>
                    _notices.Set(AccountNoticeKind.Lastfm, CoreText.Get(CoreText.BrowserUnavailable)))
                .ConfigureAwait(false);
        }

        var account = await LastfmApproval.WaitForSessionAsync(
            _scrova,
            request.Token,
            _approvalPollInterval,
            _approvalTimeout,
            attempt.Token).ConfigureAwait(false);

        return await UpdateAttemptAsync(attempt, () =>
        {
            _sessionStore.Save(new LastfmSession(account.Username, account.SessionKey));
            _scrova.SetSessionKey(account.SessionKey);
            _account = new AccountState.SignedIn(account.Username);
            _notices.Clear(AccountNoticeKind.Lastfm);
        }).ConfigureAwait(false);
    }

    private Task FailAttemptAsync(CancellationTokenSource attempt, string notice) =>
        UpdateAttemptAsync(attempt, () =>
        {
            _account = new AccountState.SignedOut();
            _notices.Set(AccountNoticeKind.Lastfm, notice);
        });

    /// <summary>
    /// Runs <paramref name="update"/> unless a newer attempt, a cancel or a sign-out has replaced
    /// this one, whose state it must not overwrite. Returns whether it ran.
    /// </summary>
    private async Task<bool> UpdateAttemptAsync(CancellationTokenSource attempt, Action update)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !ReferenceEquals(_attempt, attempt))
            {
                return false;
            }

            update();
        }
        finally
        {
            _gate.Release();
        }

        _changed();
        return true;
    }

    /// <summary>Forgets the attempt before its creator disposes it, so nobody cancels it afterwards.</summary>
    private async Task EndAttemptAsync(CancellationTokenSource attempt)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_attempt, attempt))
            {
                _attempt = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Caller holds <see cref="_gate"/>.</summary>
    private void CancelAttempt()
    {
        _attempt?.Cancel();
        _attempt = null;
    }

    private static void OpenInDefaultBrowser(Uri uri)
    {
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
