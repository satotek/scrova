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

    /// <summary>Thrown when an account is saved, like a full disk.</summary>
    public Exception? SaveFailure { get; init; }

    /// <summary>Thrown when a saved account is removed, like a locked file.</summary>
    public Exception? ClearFailure { get; init; }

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
        ThrowIfSet(SaveFailure);
        lock (_sync)
        {
            _session = session;
        }
    }

    public void Clear()
    {
        ThrowIfSet(ClearFailure);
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
        ThrowIfSet(SaveFailure);
        lock (_sync)
        {
            _listenBrainz = session;
        }
    }

    public void ClearListenBrainz()
    {
        ThrowIfSet(ClearFailure);
        lock (_sync)
        {
            _listenBrainz = null;
        }
    }

    private static void ThrowIfSet(Exception? failure)
    {
        if (failure is not null)
        {
            throw failure;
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

    /// <summary>Thrown by <see cref="Save"/>, like a full disk.</summary>
    public Exception? SaveFailure { get; init; }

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
        if (SaveFailure is not null)
        {
            throw SaveFailure;
        }

        lock (_sync)
        {
            _rules = rules;
        }
    }
}
