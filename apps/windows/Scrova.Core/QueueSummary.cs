namespace Scrova.Core;

/// <summary>What the pages say about scrobbles that have not reached every service.</summary>
/// <param name="Text">Both counts on one line, or that nothing is waiting.</param>
/// <param name="FailedText">What to say about the failed ones alone, or null when there are none.</param>
public sealed record QueueSummary(string Text, string? FailedText, bool HasPending, bool HasFailed)
{
    public static QueueSummary From(ulong pending, ulong failed)
    {
        List<string> parts = [];
        if (pending > 0)
        {
            parts.Add(CoreText.Format(CoreText.QueueWaiting, pending));
        }

        if (failed > 0)
        {
            parts.Add(CoreText.Format(CoreText.QueueNotSent, failed));
        }

        return new QueueSummary(
            parts.Count > 0 ? string.Join(" · ", parts) : CoreText.Get(CoreText.QueueEmpty),
            failed switch
            {
                0 => null,
                1 => CoreText.Get(CoreText.FailedOne),
                _ => CoreText.Format(CoreText.FailedMany, failed),
            },
            HasPending: pending > 0,
            HasFailed: failed > 0);
    }
}
