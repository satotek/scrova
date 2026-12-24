using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ListenBrainzAccountTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task ConnectListenBrainzValidatesPersistsSetsAndFlushes()
    {
        var fake = new FakeScrova
        {
            ValidListenBrainzToken = "lb-valid",
            ListenBrainzUsername = "carol",
        };
        var store = new InMemorySessionStore();
        using var service = TestService.Create(fake, store);

        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        var result = await service.ConnectListenBrainzAsync("  lb-valid  ");

        Assert.Equal(ListenBrainzConnectResult.Connected, result);
        Assert.Equal("carol", service.ListenBrainzUsername);
        Assert.Equal(new ListenBrainzSession("carol", "lb-valid"), store.LoadListenBrainz());
        Assert.Equal("lb-valid", fake.ListenBrainzToken);
        Assert.Equal(1, fake.ValidateListenBrainzCalls);
        Assert.Equal(1, fake.FlushCalls);
        Assert.True(service.CanSendScrobbles);
        Assert.True(raised > 0);
    }

    [Fact]
    public async Task ConnectListenBrainzRejectsInvalidTokenWithoutPersisting()
    {
        var fake = new FakeScrova { ValidListenBrainzToken = "lb-valid" };
        var store = new InMemorySessionStore();
        using var service = TestService.Create(fake, store);

        var result = await service.ConnectListenBrainzAsync("wrong-token");

        Assert.Equal(ListenBrainzConnectResult.InvalidToken, result);
        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.Equal(0, fake.FlushCalls);
        Assert.False(service.CanSendScrobbles);
    }

    [Fact]
    public async Task ConnectListenBrainzReportsNetworkFailureWithoutPersisting()
    {
        var fake = new FakeScrova
        {
            OnValidateListenBrainzToken = _ => throw new ScrovaException.Network("offline"),
        };
        var store = new InMemorySessionStore();
        using var service = TestService.Create(fake, store);

        var result = await service.ConnectListenBrainzAsync("lb-valid");

        Assert.Equal(ListenBrainzConnectResult.NetworkError, result);
        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.Equal(0, fake.FlushCalls);
    }

    [Fact]
    public async Task ConnectListenBrainzReportsATokenThatCannotBeSaved()
    {
        var fake = new FakeScrova();
        using var service = TestService.Create(fake, new InMemorySessionStore { SaveFailure = new IOException("disk full") });

        var result = await service.ConnectListenBrainzAsync("lb-valid");

        Assert.Equal(ListenBrainzConnectResult.SaveFailed, result);
        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(fake.ListenBrainzToken);
    }

    [Fact]
    public void DisconnectListenBrainzClearsPersistedTokenAndState()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("dave", "lb-token"));
        using var service = TestService.Create(fake, store);

        Assert.Equal("dave", service.ListenBrainzUsername);
        Assert.Equal("lb-token", fake.ListenBrainzToken);

        var raised = 0;
        service.StateChanged += (_, _) => raised++;

        service.DisconnectListenBrainz();

        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.False(service.CanSendScrobbles);
        Assert.True(raised > 0);
    }

    [Fact]
    public void ServiceRestoresAndDisconnectsPersistedListenBrainzSession()
    {
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("carol", "lb-persisted"));
        using var core = TestService.CreateCore(_directory);
        using var service = TestService.Create(core, store);

        Assert.Equal("carol", service.ListenBrainzUsername);
        Assert.True(core.IsListenbrainzConnected());

        service.DisconnectListenBrainz();

        Assert.Null(service.ListenBrainzUsername);
        Assert.False(core.IsListenbrainzConnected());
    }

    [Fact]
    public async Task FlushWithInvalidListenBrainzTokenClearsTokenAndKeepsNotice()
    {
        var fake = new FakeScrova
        {
            OnFlush = () => throw new ScrovaException.ListenBrainzTokenInvalid(),
        };
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("carol", "lb-revoked"));
        using var service = TestService.Create(fake, store);

        Assert.Equal("carol", service.ListenBrainzUsername);

        await service.FlushAsync();

        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(store.LoadListenBrainz());
        Assert.Null(fake.ListenBrainzToken);
        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Equal(
            "ListenBrainz rejected your token. Paste a new one in Settings.",
            service.AccountNotice?.Text);
    }

    [Fact]
    public void DisconnectListenBrainzWorksWhenTheSavedTokenCannotBeDeleted()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(initialListenBrainz: new ListenBrainzSession("carol", "lb-token"))
        {
            ClearFailure = new UnauthorizedAccessException("denied"),
        };
        using var service = TestService.Create(fake, store);

        service.DisconnectListenBrainz();

        Assert.Null(service.ListenBrainzUsername);
        Assert.Null(fake.ListenBrainzToken);
        Assert.StartsWith("The saved sign-in could not be removed.", service.AccountNotice?.Text);
    }
}
