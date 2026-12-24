using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Scrova.Core;
using Scrova.Playback;
using uniffi.scrova_ffi;
using Windows.Storage.Streams;

namespace Scrova.Pages;

public sealed record RecentScrobbleItem(
    string Title,
    string Artist,
    string TimeText,
    string StatusText,
    Visibility StatusVisibility);

/// <summary>The current track with its scrobble progress, and the latest scrobbles.</summary>
public sealed partial class NowPlayingPage : Page
{
    private const int DisplayedRecentLimit = 10;

    private readonly string _emptyTitle;
    private readonly string _emptyArtist;

    // Artwork currently shown (or being decoded), and a counter so a slow decode of an
    // older cover never replaces a newer one.
    private byte[]? _shownArtwork;
    private int _artworkVersion;

    private AppServices? _services;

    public NowPlayingPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        _emptyTitle = TitleText.Text;
        _emptyArtist = ArtistText.Text;
    }

    private ScrovaService? Scrobbler => _services?.Scrobbler;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _services = ((PageContext)e.Parameter).Services;
        _services.PlaybackChanged += RenderPlayback;
        _services.ScrobblerChanged += RenderServiceState;
        RenderPlayback();
        RenderServiceState();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_services is not null)
        {
            _services.PlaybackChanged -= RenderPlayback;
            _services.ScrobblerChanged -= RenderServiceState;
        }
    }

    private async void OnRetryFailedClick(object sender, RoutedEventArgs e)
    {
        if (Scrobbler is null)
        {
            return;
        }

        RetryFailedButton.IsEnabled = false;
        try
        {
            await Scrobbler.RetryFailedAsync();
        }
        finally
        {
            RetryFailedButton.IsEnabled = !Scrobbler.IsSending;
        }
    }

    private void RenderPlayback()
    {
        if (_services?.Playback is not { } s)
        {
            return;
        }

        if (!s.HasTrack)
        {
            TitleText.Text = _emptyTitle;
            ArtistText.Text = _emptyArtist;
            AlbumText.Visibility = Visibility.Collapsed;
            PlaybackDetails.Visibility = Visibility.Collapsed;
            ScrobbleStatusText.Visibility = Visibility.Collapsed;
            PlaybackProgress.Value = 0;
            RenderArtwork(null);
            return;
        }

        TitleText.Text = s.Title ?? "";
        ArtistText.Text = s.Artist ?? "Unknown artist";
        AlbumText.Text = s.Album ?? "";
        AlbumText.Visibility = s.Album is null ? Visibility.Collapsed : Visibility.Visible;
        RenderArtwork(s.Artwork);

        var state = s.State switch
        {
            PlaybackState.Playing => "Playing",
            PlaybackState.Paused => "Paused",
            _ => "Stopped",
        };
        var app = _services.FriendlyAppName(s.SourceAppId);
        StateText.Text = app is null ? state : $"{state} · {app}";

        TimeText.Text = (s.Position, s.Duration) switch
        {
            ({ } p, { } d) => $"{Format(p)} / {Format(d)}",
            ({ } p, null) => Format(p),
            _ => "",
        };
        PlaybackDetails.Visibility = Visibility.Visible;

        PlaybackProgress.Value = s is { Position: { } pos, Duration: { } dur } && dur > TimeSpan.Zero
            ? Math.Clamp(pos / dur * 100, 0, 100)
            : 0;

        RenderScrobbleProgress();
    }

    private void RenderServiceState()
    {
        RenderScrobbleProgress();

        if (Scrobbler is null)
        {
            AccountStatusText.Text = "Rust core unavailable";
            ShowNotice(_services?.SetupFailure);
            return;
        }

        AccountStatusText.Text = Scrobbler.Account switch
        {
            AccountState.SignedIn signedIn => $"Signed in as {signedIn.Username}",
            AccountState.AwaitingApproval => "Waiting for Last.fm approval…",
            _ => "Not signed in to Last.fm",
        };

        var pending = Scrobbler.PendingCount;
        var failed = Scrobbler.FailedCount;
        QueueSummaryText.Text = (pending, failed) switch
        {
            (> 0, > 0) => $"{pending} waiting · {failed} failed",
            (> 0, 0) => $"{pending} waiting to send",
            (0, > 0) => $"{failed} failed",
            _ => "",
        };
        QueueSummaryText.Visibility = pending > 0 || failed > 0 ? Visibility.Visible : Visibility.Collapsed;

        FailedBanner.Visibility = failed > 0 ? Visibility.Visible : Visibility.Collapsed;
        FailedBannerText.Text = failed == 1
            ? "1 scrobble failed to send."
            : $"{failed} scrobbles failed to send.";
        RetryFailedButton.IsEnabled = !Scrobbler.IsSending;

        var recent = Scrobbler.RecentScrobbles;
        if (recent.Count == 0)
        {
            RecentEmptyText.Visibility = Visibility.Visible;
            RecentList.Visibility = Visibility.Collapsed;
            RecentList.ItemsSource = null;
        }
        else
        {
            var now = DateTimeOffset.Now;
            var items = new List<RecentScrobbleItem>(Math.Min(recent.Count, DisplayedRecentLimit));
            foreach (var record in recent.Take(DisplayedRecentLimit))
            {
                var statusText = DescribeStatus(record.Status);
                items.Add(new RecentScrobbleItem(
                    Title: record.Track.Title,
                    Artist: string.IsNullOrWhiteSpace(record.Track.Artist) ? "Unknown artist" : record.Track.Artist,
                    TimeText: FormatRelativeTime(record.StartedAt, now),
                    StatusText: statusText ?? "",
                    StatusVisibility: statusText is null ? Visibility.Collapsed : Visibility.Visible));
            }

            RecentEmptyText.Visibility = Visibility.Collapsed;
            RecentList.Visibility = Visibility.Visible;
            RecentList.ItemsSource = items;
        }

        var notice = _services?.SetupFailure
            ?? Scrobbler.AccountNotice
            ?? Scrobbler.LastError
            ?? (Scrobbler.Account is AccountState.SignedOut && !Scrobbler.HasCredentials
                ? LastfmCredentials.MissingCredentialsNotice
                : null);
        ShowNotice(notice);
    }

    private void RenderScrobbleProgress()
    {
        var progress = Scrobbler?.CurrentProgress;
        if (progress is null || !_services!.Playback.HasTrack)
        {
            ScrobbleStatusText.Visibility = Visibility.Collapsed;
            return;
        }

        var reading = ScrobbleProgressReading.From(progress, DateTimeOffset.UtcNow);
        ScrobbleStatusText.Text = reading.StatusText;
        ScrobbleStatusText.Visibility = Visibility.Visible;
    }

    private void ShowNotice(string? message)
    {
        NoticeText.Text = message ?? "";
        NoticeText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string? DescribeStatus(DeliveryStatus status) =>
        status switch
        {
            DeliveryStatus.Pending or DeliveryStatus.Sending => "Waiting to send",
            DeliveryStatus.Submitted => null,
            DeliveryStatus.Ignored => "Ignored by Last.fm",
            DeliveryStatus.Failed => "Not sent",
            _ => null,
        };

    private static string FormatRelativeTime(DateTime startedAtUtc, DateTimeOffset now)
    {
        var started = new DateTimeOffset(DateTime.SpecifyKind(startedAtUtc, DateTimeKind.Utc)).ToLocalTime();
        var elapsed = now - started;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "Just now";
        }
        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"{(int)elapsed.TotalMinutes}m ago";
        }
        if (elapsed < TimeSpan.FromDays(1))
        {
            return $"{(int)elapsed.TotalHours}h ago";
        }

        return started.ToString("g");
    }

    /// <summary>Shows the cover (decoded on this UI thread), or the note icon when there is none.</summary>
    private void RenderArtwork(byte[]? bytes)
    {
        if (MediaSessionSnapshot.SameArtwork(bytes, _shownArtwork))
        {
            return;
        }

        _shownArtwork = bytes;
        var version = ++_artworkVersion;

        if (bytes is null)
        {
            ShowArtwork(null);
            return;
        }

        _ = DecodeArtworkAsync(bytes, version);
    }

    private async Task DecodeArtworkAsync(byte[] bytes, int version)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);

            // The box is 200 epx; decoding at that size keeps large covers from holding full-size bitmaps.
            var bitmap = new BitmapImage
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = 200,
            };
            await bitmap.SetSourceAsync(stream);

            if (version == _artworkVersion)
            {
                ShowArtwork(bitmap);
            }
        }
        catch (Exception ex)
        {
            // Unknown or corrupt image format: keep the fallback icon.
            AppLog.Error("artwork.decode", ex);
            if (version == _artworkVersion)
            {
                ShowArtwork(null);
            }
        }
    }

    private void ShowArtwork(BitmapImage? bitmap)
    {
        ArtworkImage.Source = bitmap;
        ArtworkImage.Visibility = bitmap is null ? Visibility.Collapsed : Visibility.Visible;
        ArtworkFallback.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}
