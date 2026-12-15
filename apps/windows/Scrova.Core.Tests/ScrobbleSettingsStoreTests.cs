using uniffi.scrova_core;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ScrobbleSettingsStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"scrova-settings-test-{Guid.NewGuid():N}");

    private string SettingsPath => Path.Combine(_tempDir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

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
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(SettingsPath, "{ not json");

        var store = new JsonScrobbleSettingsStore(SettingsPath);

        Assert.Equal(new ScrobbleRules(50, true), store.Load());
    }

    [Fact]
    public void JsonStoreFallsBackForMissingFields()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(SettingsPath, """{ "percent": 80 }""");

        var store = new JsonScrobbleSettingsStore(SettingsPath);

        Assert.Equal(new ScrobbleRules(80, true), store.Load());
    }
}
