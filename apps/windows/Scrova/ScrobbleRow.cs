using System.ComponentModel;
using Scrova.Core;
using uniffi.scrova_ffi;

namespace Scrova;

/// <summary>A scrobble with its cached cover, or null when the cover was never seen.</summary>
internal sealed record ScrobbleWithCover(ScrobbleRecord Record, string? ArtworkPath)
{
    /// <summary>Hashes a file name and checks the disk, so call it off the UI thread.</summary>
    public static ScrobbleWithCover Find(ScrobbleRecord record, AppServices services) =>
        new(record, services.FindArtwork(record.Track));
}

/// <summary>One scrobble as the lists show it.</summary>
/// <remarks>
/// Updated in place when its status or age changes, so a list keeps its scroll position and
/// does not decode the cover again.
/// </remarks>
public sealed partial class ScrobbleRow : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(null);
    private static readonly PropertyChangedEventArgs TimeTextOnly = new(nameof(TimeText));

    private ScrobbleRecord _record;

    internal ScrobbleRow(ScrobbleWithCover scrobble, DateTimeOffset now)
    {
        (_record, ArtworkPath) = scrobble;
        TimeText = DescribeTime(_record.StartedAt, now);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public long Id => _record.Id;

    public string Title => _record.Track.Title;

    public string Artist => string.IsNullOrWhiteSpace(_record.Track.Artist)
        ? Localized.Get("UnknownArtist")
        : _record.Track.Artist;

    public string TimeText { get; private set; }

    /// <summary>Path of the cached cover, or null to show the note icon.</summary>
    public string? ArtworkPath { get; private set; }

    public string StatusText => Localized.Get(_record.Status switch
    {
        DeliveryStatus.Submitted => "StatusSent",
        DeliveryStatus.Ignored => "StatusIgnored",
        DeliveryStatus.Failed => "StatusNotSent",
        _ => "StatusWaiting",
    });

    public string StatusGlyph => _record.Status switch
    {
        DeliveryStatus.Submitted => "\uE73E", // CheckMark
        DeliveryStatus.Ignored => "\uE733",   // Blocked
        DeliveryStatus.Failed => "\uE783",    // Error
        _ => "\uE823",                        // Clock
    };

    public bool IsFailed => _record.Status is DeliveryStatus.Failed;

    /// <summary>List items use this as their accessible name.</summary>
    public override string ToString() => $"{Title}, {Artist}, {StatusText}, {TimeText}";

    internal void Update(ScrobbleWithCover scrobble, DateTimeOffset now)
    {
        var timeText = DescribeTime(scrobble.Record.StartedAt, now);
        if (scrobble.Record == _record && scrobble.ArtworkPath == ArtworkPath && timeText == TimeText)
        {
            return;
        }

        (_record, ArtworkPath) = scrobble;
        TimeText = timeText;
        PropertyChanged?.Invoke(this, AllProperties);
    }

    /// <summary>Recomputes only the age, which changes without the scrobble changing.</summary>
    internal void RefreshAge(DateTimeOffset now)
    {
        var timeText = DescribeTime(_record.StartedAt, now);
        if (timeText != TimeText)
        {
            TimeText = timeText;
            PropertyChanged?.Invoke(this, TimeTextOnly);
        }
    }

    private static string DescribeTime(DateTime startedAtUtc, DateTimeOffset now)
    {
        var started = new DateTimeOffset(DateTime.SpecifyKind(startedAtUtc, DateTimeKind.Utc)).ToLocalTime();
        var elapsed = now - started;
        return elapsed switch
        {
            _ when elapsed < TimeSpan.FromMinutes(1) => Localized.Get("TimeJustNow"),
            _ when elapsed < TimeSpan.FromHours(1) => Localized.Format("TimeMinutesAgo", (int)elapsed.TotalMinutes),
            _ when elapsed < TimeSpan.FromDays(1) => Localized.Format("TimeHoursAgo", (int)elapsed.TotalHours),
            _ => started.ToString("g"),
        };
    }
}
