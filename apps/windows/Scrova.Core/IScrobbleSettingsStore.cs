using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Mirrors <c>ScrobbleRules::MIN_PERCENT</c> / <c>MAX_PERCENT</c> and the Last.fm
/// default in scrova-core; UniFFI does not export associated constants.
/// </summary>
public static class ScrobbleTiming
{
    public const byte MinPercent = 50;
    public const byte MaxPercent = 90;

    public static ScrobbleRules LastfmDefault =>
        new(Percent: MinPercent, CapAtFourMinutes: true);
}

/// <summary>
/// Persistence for the user's scrobble timing. Rust owns clamping and applying
/// the rule; this only stores what the settings UI selected.
/// </summary>
public interface IScrobbleSettingsStore
{
    /// <summary>Returns the saved rules, or the Last.fm default when nothing usable is stored.</summary>
    ScrobbleRules Load();

    void Save(ScrobbleRules rules);
}

/// <summary>
/// In-memory settings store for unit tests and non-Windows environments.
/// </summary>
public sealed class InMemoryScrobbleSettingsStore : IScrobbleSettingsStore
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
