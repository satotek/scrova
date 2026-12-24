using Xunit;

namespace Scrova.Core.Tests;

public sealed class QueueSummaryTests
{
    [Theory]
    [InlineData(0, 0, "Nothing waiting to send", null)]
    [InlineData(3, 0, "3 waiting to send", null)]
    [InlineData(0, 1, "1 not sent", "1 scrobble was not sent")]
    [InlineData(3, 2, "3 waiting to send · 2 not sent", "2 scrobbles were not sent")]
    public void DescribesBothCounts(ulong pending, ulong failed, string text, string? failedText)
    {
        Assert.Equal(
            new QueueSummary(text, failedText, HasPending: pending > 0, HasFailed: failed > 0),
            QueueSummary.From(pending, failed));
    }
}
