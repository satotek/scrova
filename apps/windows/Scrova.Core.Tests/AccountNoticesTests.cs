using Xunit;

namespace Scrova.Core.Tests;

public sealed class AccountNoticesTests
{
    [Fact]
    public void ShowsTheMostImportantUnresolvedNotice()
    {
        var notices = new AccountNotices();
        Assert.Null(notices.Current);

        notices.Set(AccountNoticeKind.Sending, "offline");
        notices.Set(AccountNoticeKind.Lastfm, "expired");
        notices.Set(AccountNoticeKind.ListenBrainz, "rejected");
        Assert.Equal(new AccountNotice(AccountNoticeKind.Lastfm, "expired"), notices.Current);

        notices.Clear(AccountNoticeKind.Lastfm);
        Assert.Equal(new AccountNotice(AccountNoticeKind.ListenBrainz, "rejected"), notices.Current);

        notices.Set(AccountNoticeKind.ListenBrainz, null);
        Assert.Equal(new AccountNotice(AccountNoticeKind.Sending, "offline"), notices.Current);
    }
}
