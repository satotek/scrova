using Xunit;

namespace Scrova.Core.Tests;

public sealed class RetryBackoffTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(int.MaxValue, 30)]
    public void DoublesUpToTheLongestDelay(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), RetryBackoff.DelayAfter(failures));
    }

    [Fact]
    public void NeedsAFailure()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RetryBackoff.DelayAfter(0));
    }
}
