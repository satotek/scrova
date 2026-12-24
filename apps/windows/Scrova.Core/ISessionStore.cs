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
