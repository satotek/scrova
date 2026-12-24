namespace Scrova.Core;

/// <summary>Spaces out retries of something that no event will announce when it works again.</summary>
public static class RetryBackoff
{
    public static readonly TimeSpan First = TimeSpan.FromSeconds(1);

    /// <summary>Short enough that a player which recovers mid-track can still be scrobbled.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    /// <param name="failures">Failures in a row so far, at least 1.</param>
    public static TimeSpan DelayAfter(int failures)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failures, 1);

        // Bounding the exponent as well keeps a player that hangs for days from overflowing.
        var delay = First * Math.Pow(2, Math.Min(failures - 1, 10));
        return delay < Longest ? delay : Longest;
    }
}
