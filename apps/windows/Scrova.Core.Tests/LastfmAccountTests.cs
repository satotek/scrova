using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class LastfmAccountTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void ServiceRestoresAndClearsPersistedSession()
    {
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk-initial"));
        using var core = TestService.CreateCore(_directory);
        using var service = TestService.Create(core, store);

        var signedIn = Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.Equal("alice", signedIn.Username);
        Assert.True(core.IsSignedIn());

        service.SignOut();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(store.Load());
        Assert.False(core.IsSignedIn());
    }

    [Fact]
    public async Task SignInWithoutCredentialsSetsNoticeAndStaysSignedOut()
    {
        var fake = new FakeScrova();
        using var service = TestService.Create(fake, credentials: LastfmCredentials.Empty);

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Equal(LastfmCredentials.MissingCredentialsNotice, service.AccountNotice?.Text);
        Assert.Equal(0, fake.BeginAuthorizationCalls);
    }

    [Fact]
    public async Task SignInPollsThroughPendingAndNetworkThenPersistsAndFlushes()
    {
        var fake = new FakeScrova();
        fake.CompleteResults.Enqueue(() => throw new ScrovaException.AuthorizationPending());
        fake.CompleteResults.Enqueue(() => throw new ScrovaException.Network("offline"));
        fake.CompleteResults.Enqueue(() => new LastfmAccount("bob", "sk-approved", false));

        var store = new InMemorySessionStore();
        Uri? openedUrl = null;
        using var service = TestService.Create(fake, store, openBrowser: uri => openedUrl = uri);

        await service.StartSignInAsync();

        Assert.Equal(new Uri("https://www.last.fm/api/auth/?api_key=key&token=tok-1"), openedUrl);
        var signedIn = Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.Equal("bob", signedIn.Username);
        Assert.Null(service.AccountNotice);
        Assert.Equal(new LastfmSession("bob", "sk-approved"), store.Load());
        Assert.Equal("sk-approved", fake.SessionKey);
        Assert.Equal(1, fake.FlushCalls);
    }

    [Fact]
    public async Task FlushWithInvalidSessionSignsOutAndKeepsNotice()
    {
        var fake = new FakeScrova
        {
            OnFlush = () => throw new ScrovaException.SessionInvalid(),
        };
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk-revoked"));
        using var service = TestService.Create(fake, store);

        await service.FlushAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(store.Load());
        Assert.Null(fake.SessionKey);
        Assert.Contains("Sign in again", service.AccountNotice?.Text);
    }

    [Fact]
    public async Task CancelSignInAbortsPollingAndReturnsToSignedOut()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeScrova
        {
            OnCompleteAuthorization = _ =>
            {
                started.TrySetResult();
                throw new ScrovaException.AuthorizationPending();
            },
        };
        var store = new InMemorySessionStore();
        using var service = TestService.Create(fake, store, approvalPollInterval: TimeSpan.FromSeconds(10));

        var signInTask = service.StartSignInAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<AccountState.AwaitingApproval>(service.Account);

        service.CancelSignIn();
        await signInTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(service.AccountNotice);
        Assert.Null(store.Load());
    }

    [Fact]
    public async Task SigningInAgainReplacesTheFirstAttemptWithoutDisturbingTheSecond()
    {
        var firstRequest = new TaskCompletionSource<AuthRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approve = new TaskCompletionSource<LastfmAccount>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeScrova { OnCompleteAuthorizationAsync = _ => approve.Task };
        fake.AuthorizationRequests.Enqueue(firstRequest.Task);
        fake.AuthorizationRequests.Enqueue(Task.FromResult(FakeScrova.ApprovalRequest("tok-2")));
        List<Uri> opened = [];
        var store = new InMemorySessionStore();
        using var service = TestService.Create(fake, store, openBrowser: opened.Add);

        var first = service.StartSignInAsync();
        var second = service.StartSignInAsync();
        await TestService.WaitUntilAsync(() => service.Account is AccountState.AwaitingApproval);

        // The first request failing late must not sign out the attempt the user is approving.
        firstRequest.SetException(new ScrovaException.Network("offline"));
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsType<AccountState.AwaitingApproval>(service.Account);
        Assert.Null(service.AccountNotice);
        Assert.Contains("tok-2", Assert.Single(opened).Query);

        approve.SetResult(new LastfmAccount("bob", "sk-approved", false));
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("bob", Assert.IsType<AccountState.SignedIn>(service.Account).Username);
        Assert.Equal(new LastfmSession("bob", "sk-approved"), store.Load());
    }

    [Fact]
    public async Task SigningInAgainWhileTheFirstAttemptPollsKeepsTheSecondWaiting()
    {
        var fake = new FakeScrova { OnCompleteAuthorization = _ => throw new ScrovaException.AuthorizationPending() };
        using var service = TestService.Create(fake);

        var first = service.StartSignInAsync();
        await TestService.WaitUntilAsync(() => service.Account is AccountState.AwaitingApproval);
        var second = service.StartSignInAsync();
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(second.IsCompleted);
        Assert.IsType<AccountState.AwaitingApproval>(service.Account);
        Assert.Null(service.AccountNotice);

        service.CancelSignIn();
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<AccountState.SignedOut>(service.Account);
    }

    [Theory]
    [InlineData("")]
    [InlineData("file:///C:/Windows")]
    public async Task InvalidApprovalUrlEndsTheAttemptAndAllowsAnother(string url)
    {
        var fake = new FakeScrova();
        fake.AuthorizationRequests.Enqueue(Task.FromResult(new AuthRequest("tok-1", url)));
        fake.CompleteResults.Enqueue(() => new LastfmAccount("bob", "sk-approved", false));
        List<Uri> opened = [];
        using var service = TestService.Create(fake, openBrowser: opened.Add);

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Equal("Last.fm did not return an approval page.", service.AccountNotice?.Text);
        Assert.Empty(opened);

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedIn>(service.Account);
        Assert.Null(service.AccountNotice);
    }

    [Fact]
    public async Task DisposeEndsAPendingSignIn()
    {
        var fake = new FakeScrova { OnCompleteAuthorization = _ => throw new ScrovaException.AuthorizationPending() };
        var service = TestService.Create(fake, approvalPollInterval: TimeSpan.FromSeconds(10));
        var signIn = service.StartSignInAsync();
        await TestService.WaitUntilAsync(() => service.Account is AccountState.AwaitingApproval);

        service.Dispose();

        await signIn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SignInWithoutANetworkNamesLastfm()
    {
        var fake = new FakeScrova();
        fake.AuthorizationRequests.Enqueue(Task.FromException<AuthRequest>(new ScrovaException.Network("offline")));
        using var service = TestService.Create(fake);

        await service.StartSignInAsync();

        Assert.Equal("Last.fm is unreachable. Scrobbles stay queued.", service.AccountNotice?.Text);
    }

    [Fact]
    public async Task ASessionThatCannotBeSavedIsNotUsed()
    {
        var fake = new FakeScrova();
        fake.CompleteResults.Enqueue(() => new LastfmAccount("bob", "sk-approved", false));
        using var service = TestService.Create(
            fake,
            new InMemorySessionStore { SaveFailure = new IOException("disk full") });

        await service.StartSignInAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(fake.SessionKey);
        Assert.Equal("Scrova could not read or save its data on this device.", service.AccountNotice?.Text);
    }

    [Fact]
    public void SignOutWorksWhenTheSavedSessionCannotBeDeleted()
    {
        var fake = new FakeScrova();
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk")) { ClearFailure = new IOException("in use") };
        using var service = TestService.Create(fake, store);

        service.SignOut();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Null(fake.SessionKey);
        Assert.StartsWith("The saved sign-in could not be removed.", service.AccountNotice?.Text);
    }

    [Fact]
    public async Task ExpiredSessionSignsOutWhenTheSavedSessionCannotBeDeleted()
    {
        var fake = new FakeScrova { OnFlush = () => throw new ScrovaException.SessionInvalid() };
        var store = new InMemorySessionStore(new LastfmSession("alice", "sk")) { ClearFailure = new IOException("in use") };
        using var service = TestService.Create(fake, store);

        await service.FlushAsync();

        Assert.IsType<AccountState.SignedOut>(service.Account);
        Assert.Contains("Sign in again", service.AccountNotice?.Text);
    }
}
