using Xunit;

namespace Scrova.Core.Tests;

public sealed class ScrobbleAgeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    [Theory]
    [InlineData(-60, "Just now")]
    [InlineData(59, "Just now")]
    [InlineData(60, "1m ago")]
    [InlineData(3599, "59m ago")]
    [InlineData(3600, "1h ago")]
    [InlineData(86_399, "23h ago")]
    public void CountsUpToADay(int secondsAgo, string expected)
    {
        Assert.Equal(expected, ScrobbleAge.Describe(Now.UtcDateTime.AddSeconds(-secondsAgo), Now));
    }

    [Fact]
    public void GivesTheLocalTimeAfterADay()
    {
        var started = Now.AddDays(-1);

        // The bindings do not mark the kind, so it must not be taken for local time.
        var unspecified = DateTime.SpecifyKind(started.UtcDateTime, DateTimeKind.Unspecified);

        Assert.Equal(started.ToLocalTime().ToString("g"), ScrobbleAge.Describe(unspecified, Now));
    }
}
