using uniffi.scrova_ffi;

namespace Scrova.Core.Tests;

internal static class TestService
{
    /// <summary>
    /// A service that can sign in but never opens a real browser. Tests pass only what they are
    /// about.
    /// </summary>
    public static ScrovaService Create(
        IScrova scrova,
        ISessionStore? sessions = null,
        IScrobbleSettingsStore? settings = null,
        LastfmCredentials? credentials = null,
        Action<Uri>? openBrowser = null,
        TimeSpan? approvalPollInterval = null) =>
        new(
            scrova,
            sessions ?? new InMemorySessionStore(),
            settings ?? new InMemoryScrobbleSettingsStore(),
            credentials ?? new LastfmCredentials("key", "secret"),
            openBrowser: openBrowser ?? (_ => { }),
            approvalPollInterval: approvalPollInterval ?? TimeSpan.FromMilliseconds(5),
            approvalTimeout: TimeSpan.FromMinutes(5));

    /// <summary>A real core on its own empty database.</summary>
    public static uniffi.scrova_ffi.Scrova CreateCore(TempDirectory directory) =>
        new(new ScrovaConfig(directory.File($"{Guid.NewGuid():N}.sqlite"), "test-key", "test-secret"));

    /// <summary>Waits for something another task does.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; !condition(); attempt++)
        {
            Xunit.Assert.True(attempt < 500, "The expected state was not reached.");
            await Task.Delay(10);
        }
    }
}
