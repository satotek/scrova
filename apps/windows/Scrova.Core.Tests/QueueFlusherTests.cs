using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class QueueFlusherTests
{
    [Fact]
    public async Task QuittingDuringASendLetsItEnd()
    {
        var sending = new TaskCompletionSource<FlushReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeScrova { OnFlushAsync = () => sending.Task };
        var service = TestService.Create(fake, new InMemorySessionStore(new LastfmSession("alice", "sk")));
        var flush = service.FlushAsync();

        service.Dispose();
        sending.SetResult(new FlushReport(1, 0, 0, 0, 0));

        await flush.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SendingToListenBrainzKeepsTheExpiredLastfmNotice()
    {
        var fake = new FakeScrova { OnFlush = () => throw new ScrovaException.SessionInvalid() };
        using var service = TestService.Create(
            fake,
            new InMemorySessionStore(new LastfmSession("alice", "sk"), new ListenBrainzSession("carol", "lb-token")));
        await service.FlushAsync();
        Assert.Equal(AccountNoticeKind.Lastfm, service.AccountNotice?.Kind);

        fake.OnFlush = null;
        Assert.NotNull(await service.FlushAsync());

        Assert.Equal(AccountNoticeKind.Lastfm, service.AccountNotice?.Kind);

        fake.CompleteResults.Enqueue(() => new LastfmAccount("alice", "sk-new", false));
        await service.StartSignInAsync();
        Assert.Null(service.AccountNotice);
    }

    [Fact]
    public async Task ASuccessfulSendClearsTheNoticeOfAFailedOne()
    {
        var fake = new FakeScrova { OnFlush = () => throw new ScrovaException.Network("offline") };
        using var service = TestService.Create(fake, new InMemorySessionStore(new LastfmSession("alice", "sk")));
        await service.FlushAsync();
        Assert.Equal(AccountNoticeKind.Sending, service.AccountNotice?.Kind);

        fake.OnFlush = null;
        await service.FlushAsync();

        Assert.Null(service.AccountNotice);
    }

    [Fact]
    public async Task RetryFailedRequeuesAndFlushesWhenSignedIn()
    {
        var fake = new FakeScrova { RetryFailedResult = 2 };
        using var service = TestService.Create(fake, new InMemorySessionStore(new LastfmSession("alice", "sk-valid")));

        var count = await service.RetryFailedAsync();

        Assert.Equal(2u, count);
        Assert.Equal(1, fake.RetryFailedCalls);
        Assert.Equal(1, fake.FlushCalls);
    }

    [Fact]
    public async Task FlushSendsWhenOnlyListenBrainzIsConnected()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(
            initialListenBrainz: new ListenBrainzSession("carol", "lb-token"));
        using var service = TestService.Create(fake, store);

        await service.FlushAsync();

        Assert.Equal(1, fake.FlushCalls);
    }
}
