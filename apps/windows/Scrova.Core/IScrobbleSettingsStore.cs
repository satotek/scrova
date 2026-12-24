using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Mirrors the timing constants of scrova-core; UniFFI does not export associated constants.
/// </summary>
public static class ScrobbleTiming
{
    /// <summary><c>EngineConfig::min_track_duration</c>: tracks up to this long never scrobble.</summary>
    public static readonly TimeSpan MinimumTrackDuration = TimeSpan.FromSeconds(30);

    /// <summary><c>ScrobbleRules::default()</c>, which is what Last.fm asks for.</summary>
    public static ScrobbleRules LastfmDefault =>
        new(Percent: 50, CapAtFourMinutes: true);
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
