using uniffi.scrova_core;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ScrobbleSettingsStoreTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    private string SettingsPath => _directory.File("settings.json");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void JsonStoreRoundTripsRules()
    {
        var store = new JsonScrobbleSettingsStore(SettingsPath);
        var rules = new ScrobbleRules(70, false);

        store.Save(rules);

        Assert.Equal(rules, new JsonScrobbleSettingsStore(SettingsPath).Load());
    }

    [Fact]
    public void JsonStoreReturnsDefaultsWhenFileIsMissing()
    {
        var store = new JsonScrobbleSettingsStore(SettingsPath);

        Assert.Equal(new ScrobbleRules(50, true), store.Load());
    }

    [Fact]
    public void JsonStoreReturnsDefaultsWhenFileIsCorrupt()
    {
        File.WriteAllText(SettingsPath, "{ not json");

        var store = new JsonScrobbleSettingsStore(SettingsPath);

        Assert.Equal(new ScrobbleRules(50, true), store.Load());
    }

    [Fact]
    public void JsonStoreFallsBackForMissingFields()
    {
        File.WriteAllText(SettingsPath, """{ "percent": 80 }""");

        var store = new JsonScrobbleSettingsStore(SettingsPath);

        Assert.Equal(new ScrobbleRules(80, true), store.Load());
    }
}
