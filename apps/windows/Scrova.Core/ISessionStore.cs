namespace Scrova.Core;

/// <summary>
/// Authenticated Last.fm session owned by native secure storage.
/// </summary>
public sealed record LastfmSession(string Username, string SessionKey)
{
    // Redact the session key so accidental logging cannot leak credentials.
    public override string ToString() =>
        $"LastfmSession {{ Username = {Username}, SessionKey = [REDACTED] }}";
}

/// <summary>
/// Authenticated ListenBrainz token owned by native secure storage.
/// </summary>
public sealed record ListenBrainzSession(string Username, string Token)
{
    // Redact the token so accidental logging cannot leak credentials.
    public override string ToString() =>
        $"ListenBrainzSession {{ Username = {Username}, Token = [REDACTED] }}";
}

/// <summary>
/// Abstraction over platform-specific secure storage for the Last.fm session key
/// and the ListenBrainz user token.
/// </summary>
public interface ISessionStore
{
    LastfmSession? Load();
    void Save(LastfmSession session);
    void Clear();

    ListenBrainzSession? LoadListenBrainz();
    void SaveListenBrainz(ListenBrainzSession session);
    void ClearListenBrainz();
}

/// <summary>
/// In-memory session store for unit tests and non-Windows environments.
/// </summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly object _sync = new();
    private LastfmSession? _session;
    private ListenBrainzSession? _listenBrainz;

    public InMemorySessionStore(
        LastfmSession? initial = null,
        ListenBrainzSession? initialListenBrainz = null)
    {
        _session = initial;
        _listenBrainz = initialListenBrainz;
    }

    public LastfmSession? Load()
    {
        lock (_sync)
        {
            return _session;
        }
    }

    public void Save(LastfmSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            _session = session;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _session = null;
        }
    }

    public ListenBrainzSession? LoadListenBrainz()
    {
        lock (_sync)
        {
            return _listenBrainz;
        }
    }

    public void SaveListenBrainz(ListenBrainzSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            _listenBrainz = session;
        }
    }

    public void ClearListenBrainz()
    {
        lock (_sync)
        {
            _listenBrainz = null;
        }
    }
}
