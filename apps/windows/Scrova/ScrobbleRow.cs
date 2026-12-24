using System.ComponentModel;
using Scrova.Core;
using uniffi.scrova_ffi;

namespace Scrova;

/// <summary>One scrobble as the lists show it.</summary>
/// <remarks>
/// Updated in place when its status or age changes, so a list keeps its scroll position and
/// does not decode the cover again.
/// </remarks>
public sealed partial class ScrobbleRow : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(null);

    private ScrobbleRecord _record;

    internal ScrobbleRow(ScrobbleRecord record, AppServices services, DateTimeOffset now)
    {
        _record = record;
        TimeText = DescribeTime(record.StartedAt, now);
        ArtworkPath = services.FindArtwork(record.Track);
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

    internal void Update(ScrobbleRecord record, AppServices services, DateTimeOffset now)
    {
        var timeText = DescribeTime(record.StartedAt, now);
        // A cover can be saved after its row appeared, but one that is there does not go away.
        var artworkPath = ArtworkPath ?? services.FindArtwork(record.Track);
        if (record == _record && timeText == TimeText && artworkPath == ArtworkPath)
        {
            return;
        }

        _record = record;
        TimeText = timeText;
        ArtworkPath = artworkPath;
        PropertyChanged?.Invoke(this, AllProperties);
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
