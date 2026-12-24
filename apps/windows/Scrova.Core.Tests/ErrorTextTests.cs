using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ErrorTextTests
{
    [Fact]
    public void DescribeErrorMapsListenBrainzAndNotSignedInMessages()
    {
        Assert.Equal(
            "Connect Last.fm or ListenBrainz to send scrobbles.",
            ErrorText.Describe(new ScrovaException.NotSignedIn()));
        Assert.Equal(
            "ListenBrainz rejected your token. Paste a new one in Settings.",
            ErrorText.Describe(new ScrovaException.ListenBrainzTokenInvalid()));
        Assert.Equal(
            "ListenBrainz error 503: unavailable",
            ErrorText.Describe(new ScrovaException.ListenBrainz(503, "unavailable")));
    }

    [Fact]
    public void DescribeErrorKeepsInternalDetailsOffThePage()
    {
        Assert.Equal(
            "Scrova could not read or save its data on this device.",
            ErrorText.Describe(new ScrovaException.Storage("disk I/O error")));
        Assert.Equal(
            "Something went wrong. The details are in Scrova's log.",
            ErrorText.Describe(new ScrovaException.Internal("decode failed")));
        Assert.Equal(
            "Something went wrong. The details are in Scrova's log.",
            ErrorText.Describe(new InvalidOperationException("no path")));
        Assert.DoesNotContain("Last.fm", ErrorText.Describe(new ScrovaException.Network("offline")));
    }
}
