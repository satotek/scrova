using uniffi.scrova_core;

namespace Scrova.Core.Tests;

internal sealed class InMemorySessionStore : ISessionStore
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

internal sealed class InMemoryScrobbleSettingsStore : IScrobbleSettingsStore
{
    private readonly object _sync = new();
    private ScrobbleRules _rules;

    public InMemoryScrobbleSettingsStore(ScrobbleRules? initial = null)
    {
        _rules = initial ?? ScrobbleTiming.LastfmDefault;
    }

    public ScrobbleRules Load()
    {
        lock (_sync)
        {
            return _rules;
        }
    }

    public void Save(ScrobbleRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        lock (_sync)
        {
            _rules = rules;
        }
    }
}
