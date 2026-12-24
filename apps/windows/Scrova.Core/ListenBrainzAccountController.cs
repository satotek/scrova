using uniffi.scrova_core;
using uniffi.scrova_ffi;

namespace Scrova.Core;

/// <summary>Outcome of connecting a ListenBrainz token from Settings.</summary>
public enum ListenBrainzConnectResult
{
    Connected,
    InvalidToken,
    NetworkError,

    /// <summary>The token is valid, but this device could not store it.</summary>
    SaveFailed,
}

/// <summary>Owns the ListenBrainz account: the stored token and what the core sends with.</summary>
internal sealed class ListenBrainzAccountController : IDisposable
{
    private readonly IScrova _scrova;
    private readonly ISessionStore _sessionStore;
    private readonly AccountNotices _notices;
    private readonly Action _changed;

    // Guards every change of the account. Never disposed, because a validation that is still
    // running passes through it afterwards.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile string? _username;
    private volatile bool _disposed;

    /// <param name="changed">Called on any thread after the account or its notice changed.</param>
    public ListenBrainzAccountController(
        IScrova scrova,
        ISessionStore sessionStore,
        AccountNotices notices,
        Action changed)
    {
        _scrova = scrova;
        _sessionStore = sessionStore;
        _notices = notices;
        _changed = changed;

        if (_sessionStore.LoadListenBrainz() is { } session)
        {
            _scrova.SetListenbrainzToken(session.Token);
            _username = session.Username;
        }
    }

    /// <summary>Null when disconnected.</summary>
    public string? Username => _username;

    public async Task<ListenBrainzConnectResult> ConnectAsync(string token)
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

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return ListenBrainzConnectResult.NetworkError;
            }

            _sessionStore.SaveListenBrainz(new ListenBrainzSession(account.Username, token));
            _scrova.SetListenbrainzToken(token);
            _username = account.Username;
            _notices.Clear(AccountNoticeKind.ListenBrainz);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("listenbrainz.save", ex);
            return ListenBrainzConnectResult.SaveFailed;
        }
        finally
        {
            _gate.Release();
        }

        _changed();
        return ListenBrainzConnectResult.Connected;
    }

    /// <param name="notice">Why the account is disconnected, or null when the user asked for it.</param>
    public void Disconnect(string? notice = null)
    {
        _gate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            // The core stops sending first: a file that cannot be deleted must not keep it connected.
            _scrova.SetListenbrainzToken(null);
            _username = null;
            _notices.Set(
                AccountNoticeKind.ListenBrainz,
                StoredAccount.Remove("listenbrainz.clear-token", _sessionStore.ClearListenBrainz, notice));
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
        _disposed = true;
        _gate.Release();
    }
}
