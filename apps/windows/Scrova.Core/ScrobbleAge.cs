namespace Scrova.Core;

/// <summary>Says when something was played, the way a list shows it.</summary>
public static class ScrobbleAge
{
    /// <summary>Counts minutes and hours for a day, then gives the local date and time.</summary>
    /// <param name="startedAtUtc">As the core reports it: UTC, whatever its kind says.</param>
    public static string Describe(DateTime startedAtUtc, DateTimeOffset now)
    {
        var started = new DateTimeOffset(DateTime.SpecifyKind(startedAtUtc, DateTimeKind.Utc));
        var elapsed = now - started;
        return elapsed switch
        {
            // Also covers a start in the future, after the clock was set back.
            _ when elapsed < TimeSpan.FromMinutes(1) => CoreText.Get(CoreText.TimeJustNow),
            _ when elapsed < TimeSpan.FromHours(1) => CoreText.Format(CoreText.TimeMinutesAgo, (int)elapsed.TotalMinutes),
            _ when elapsed < TimeSpan.FromDays(1) => CoreText.Format(CoreText.TimeHoursAgo, (int)elapsed.TotalHours),
            _ => started.ToLocalTime().ToString("g"),
        };
    }
}
