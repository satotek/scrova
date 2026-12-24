using Xunit;

namespace Scrova.Core.Tests;

public sealed class PageNoticeTests
{
    private static readonly NoticeState Connected = new(
        SetupFailure: null,
        AccountNotice: null,
        LastError: null,
        Account: new AccountState.SignedIn("alice"),
        CanSendScrobbles: true,
        HasCredentials: true);

    private static readonly NoticeState Disconnected = Connected with
    {
        Account = new AccountState.SignedOut(),
        CanSendScrobbles = false,
    };

    [Fact]
    public void ShowsNothingWhileConnected()
    {
        Assert.Null(PageNotice.ForNowPlaying(Connected));
        Assert.Null(PageNotice.ForSettings(Connected));
    }

    [Fact]
    public void NowPlayingShowsTheMostUrgentNotice()
    {
        // Each step removes the notice that won the one before.
        var state = Disconnected with
        {
            SetupFailure = "setup",
            AccountNotice = new AccountNotice(AccountNoticeKind.Lastfm, "account"),
            LastError = "playback",
            Account = new AccountState.AwaitingApproval(new Uri("https://www.last.fm/api/auth/")),
        };
        Assert.Equal(new PageNotice("setup", NoticeSeverity.Error), PageNotice.ForNowPlaying(state));

        state = state with { SetupFailure = null };
        Assert.Equal(
            new PageNotice("account", NoticeSeverity.Warning, OffersSettings: true),
            PageNotice.ForNowPlaying(state));

        state = state with { AccountNotice = null };
        Assert.Equal(new PageNotice("playback", NoticeSeverity.Warning), PageNotice.ForNowPlaying(state));

        state = state with { LastError = null };
        Assert.Equal("Approve Scrova on Last.fm", PageNotice.ForNowPlaying(state)?.Title);

        state = state with { Account = new AccountState.SignedOut() };
        Assert.Equal("Connect Last.fm or ListenBrainz to send scrobbles.", PageNotice.ForNowPlaying(state)?.Text);
    }

    [Fact]
    public void ListenBrainzAloneIsEnoughForNowPlaying()
    {
        Assert.Null(PageNotice.ForNowPlaying(Disconnected with { CanSendScrobbles = true }));
    }

    [Fact]
    public void SettingsShowsOnlyWhatItsCardsDoNot()
    {
        Assert.Null(PageNotice.ForSettings(Disconnected));
        Assert.Null(PageNotice.ForSettings(Disconnected with { LastError = "playback" }));
        Assert.Equal(
            new PageNotice("setup", NoticeSeverity.Error),
            PageNotice.ForSettings(Disconnected with { SetupFailure = "setup", HasCredentials = false }));
        Assert.Equal(
            "account",
            PageNotice.ForSettings(Disconnected with
            {
                AccountNotice = new AccountNotice(AccountNoticeKind.Settings, "account"),
                HasCredentials = false,
            })?.Text);
        Assert.Equal(
            LastfmCredentials.MissingCredentialsNotice,
            PageNotice.ForSettings(Disconnected with { HasCredentials = false })?.Text);
    }
}
