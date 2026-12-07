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
/// Abstraction over platform-specific secure storage for the Last.fm session key.
/// </summary>
public interface ISessionStore
{
    LastfmSession? Load();
    void Save(LastfmSession session);
    void Clear();
}

/// <summary>
/// In-memory session store for unit tests and non-Windows environments.
/// </summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly object _sync = new();
    private LastfmSession? _session;

    public InMemorySessionStore(LastfmSession? initial = null)
    {
        _session = initial;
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
}
