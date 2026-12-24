using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Scrova.Core;
using Scrova.Playback;
using uniffi.scrova_core;
using Windows.Storage.Streams;
using Windows.UI;

namespace Scrova.Pages;

/// <summary>The current track with its scrobble progress, and the last scrobble.</summary>
public sealed partial class NowPlayingPage : Page
{
    private readonly DispatcherQueueTimer _ageTimer;

    // Artwork currently shown (or being decoded), and a counter so a slow decode of an
    // older cover never replaces a newer one.
    private byte[]? _shownArtwork;
    private int _artworkVersion;

    private AppServices? _services;
    private Action<AppSection>? _navigate;
    private double? _scrobbleFraction;
    private long? _lastScrobbledRevision;

    public NowPlayingPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        RetryFailedButton.Content = Localized.Get("Retry");
        NoticeSettingsButton.Content = Localized.Get("OpenSettings");
        AutomationProperties.SetName(PlaybackProgress, Localized.Get("ScrobbleProgress"));
        AutomationProperties.SetHelpText(LastScrobbledCard, Localized.Get("ShowsHistory"));

        // Keeps "3m ago" true while the page stays open.
        _ageTimer = DispatcherQueue.CreateTimer();
        _ageTimer.Interval = TimeSpan.FromMinutes(1);
        _ageTimer.Tick += (_, _) =>
        {
            LastScrobbledRow.Row?.RefreshAge(DateTimeOffset.Now);
            NameLastScrobbledCard();
        };
    }

    private ScrovaService? Scrobbler => _services?.Scrobbler;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        (_services, _navigate) = (PageContext)e.Parameter;
        _services.PlaybackChanged += RenderPlayback;
        _services.ScrobblerChanged += RenderScrobbler;
        _lastScrobbledRevision = null;
        _ageTimer.Start();
        RenderPlayback();
        RenderScrobbler();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ageTimer.Stop();
        if (_services is not null)
        {
            _services.PlaybackChanged -= RenderPlayback;
            _services.ScrobblerChanged -= RenderScrobbler;
        }
    }

    // ---- Current track ----

    private void RenderPlayback()
    {
        if (_services?.Playback is not { } playback)
        {
            return;
        }

        RenderArtwork(playback.HasTrack ? playback.Artwork : null);
        TrackPanel.Visibility = VisibleWhen(playback.HasTrack);
        if (!playback.HasTrack)
        {
            TitleText.Text = Localized.Get("NothingPlaying");
            DetailText.Text = Localized.Get("NothingPlayingDetail");
            return;
        }

        var artist = playback.Artist ?? Localized.Get("UnknownArtist");
        TitleText.Text = playback.Title ?? "";
        DetailText.Text = playback.Album is null ? artist : $"{artist} — {playback.Album}";
        SourceText.Text = _services.AppNames.Resolve(playback.SourceAppId) ?? Localized.Get(playback.State switch
        {
            PlaybackState.Playing => "StatePlaying",
            PlaybackState.Paused => "StatePaused",
            _ => "StateStopped",
        });
        TimeText.Text = (playback.Position, playback.Duration) switch
        {
            ({ } position, { } duration) =>
                $"{ScrobbleProgressReading.FormatClock(position)} / {ScrobbleProgressReading.FormatClock(duration)}",
            ({ } position, null) => ScrobbleProgressReading.FormatClock(position),
            _ => "",
        };
        PlaybackProgress.Value = playback is { Position: { } at, Duration: { } length } && length > TimeSpan.Zero
            ? Math.Clamp(at / length * 100, 0, 100)
            : 0;

        RenderScrobbleProgress();
    }

    private void RenderScrobbleProgress()
    {
        var progress = Scrobbler?.CurrentProgress;
        var reading = progress is null ? null : ScrobbleProgressReading.From(progress, DateTimeOffset.UtcNow);
        _scrobbleFraction = reading?.ScrobbleFraction;
        PlaceScrobbleTick();

        StatusPill.Visibility = VisibleWhen(reading is not null);
        if (reading is null)
        {
            return;
        }

        var isPaused = _services?.Playback.State != PlaybackState.Playing;
        var (glyph, text, isCounting) = reading switch
        {
            { Scrobbled: true } => ("\uE73E", reading.StatusText, true),
            { Remaining: null } => ("\uE946", reading.StatusText, false),
            _ when isPaused => ("\uE769", Localized.Format("PausedStatus", reading.StatusText), false),
            _ => ("\uE916", reading.StatusText, true),
        };
        StatusIcon.Glyph = glyph;
        StatusText.Text = text;
        VisualStateManager.GoToState(this, isCounting ? "Counting" : "NotCounting", useTransitions: false);
    }

    private void OnMeterSizeChanged(object sender, SizeChangedEventArgs e) => PlaceScrobbleTick();

    private void PlaceScrobbleTick()
    {
        ScrobbleTick.Visibility = VisibleWhen(_scrobbleFraction is not null);
        if (_scrobbleFraction is { } fraction)
        {
            var left = (Meter.ActualWidth - ScrobbleTick.Width) * fraction;
            ScrobbleTick.Margin = new Thickness(Math.Max(0, left), 0, 0, 0);
        }
    }

    // ---- Account, queue and last scrobble ----

    private void RenderScrobbler()
    {
        RenderScrobbleProgress();
        RenderNotice();
        RenderFailed();
        if (Scrobbler?.HistoryRevision is var revision && revision != _lastScrobbledRevision)
        {
            _lastScrobbledRevision = revision;
            _ = RenderLastScrobbledAsync();
        }
    }

    private void RenderNotice()
    {
        var (title, message, severity, offersSettings) = Scrobbler switch
        {
            null => ("", _services?.SetupFailure, InfoBarSeverity.Error, false),
            { AccountNotice: { } notice } => ("", notice, InfoBarSeverity.Warning, true),
            { LastError: { } error } => ("", error, InfoBarSeverity.Warning, false),
            { Account: AccountState.AwaitingApproval } =>
                (Localized.Get("ApprovalTitle"), Localized.Get("ApprovalDetail"), InfoBarSeverity.Informational, true),
            { CanSendScrobbles: false } =>
                ("", Localized.Get("CoreNotConnected"), InfoBarSeverity.Informational, true),
            _ => ("", null, InfoBarSeverity.Informational, false),
        };

        NoticeBar.Title = title;
        NoticeBar.Message = message ?? "";
        NoticeBar.Severity = severity;
        NoticeSettingsButton.Visibility = VisibleWhen(offersSettings);
        NoticeBar.IsOpen = !string.IsNullOrWhiteSpace(message);
    }

    private void RenderFailed()
    {
        var failed = Scrobbler?.FailedCount ?? 0;
        FailedBar.Message = failed == 1
            ? Localized.Get("FailedOne")
            : Localized.Format("FailedMany", failed);
        RetryFailedButton.IsEnabled = Scrobbler is { IsSending: false };
        FailedBar.IsOpen = failed > 0;
    }

    private async Task RenderLastScrobbledAsync()
    {
        var record = Scrobbler?.LastScrobble;
        if (record is null || _services is not { } services)
        {
            LastScrobbledCard.Visibility = Visibility.Collapsed;
            return;
        }

        var scrobble = await Task.Run(() => ScrobbleWithCover.Find(record, services));
        if (record != Scrobbler?.LastScrobble)
        {
            // A newer scrobble arrived meanwhile and is rendered by its own call.
            return;
        }

        var now = DateTimeOffset.Now;
        if (LastScrobbledRow.Row is { } row && row.Id == record.Id)
        {
            row.Update(scrobble, now);
        }
        else
        {
            LastScrobbledRow.Row = new ScrobbleRow(scrobble, now);
        }

        NameLastScrobbledCard();
        LastScrobbledCard.Visibility = Visibility.Visible;
    }

    private void NameLastScrobbledCard()
    {
        if (LastScrobbledRow.Row is { } row)
        {
            AutomationProperties.SetName(LastScrobbledCard, Localized.Format("LastScrobbledRow", row));
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => _navigate?.Invoke(AppSection.Settings);

    private void OnLastScrobbledClick(object sender, RoutedEventArgs e) => _navigate?.Invoke(AppSection.History);

    private void OnRetryFailedClick(object sender, RoutedEventArgs e) => _ = Scrobbler?.RetryFailedAsync();

    // ---- Artwork ----

    private void OnArtworkFrameSizeChanged(object sender, SizeChangedEventArgs e) =>
        ((FrameworkElement)sender).Height = e.NewSize.Width;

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
            ShowArtwork(null, null);
            return;
        }

        _ = DecodeArtworkAsync(bytes, version);
    }

    private async Task DecodeArtworkAsync(byte[] bytes, int version)
    {
        BitmapImage? bitmap = null;
        Color? tint = null;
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

            // Decoding at the largest size it is shown keeps large covers from holding full-size bitmaps.
            var decoded = new BitmapImage
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = 360,
            };
            await decoded.SetSourceAsync(stream);
            bitmap = decoded;
            tint = await Task.Run(() => ArtworkTint.FromAsync(bytes));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unknown or corrupt image format: keep the fallback icon.
            AppLog.Error("artwork.decode", ex);
        }

        if (version == _artworkVersion)
        {
            ShowArtwork(bitmap, tint);
        }
    }

    private void ShowArtwork(BitmapImage? bitmap, Color? tint)
    {
        ArtworkImage.Source = bitmap;
        ArtworkFallback.Visibility = VisibleWhen(bitmap is null);

        // Interpolating to "Transparent" (transparent black in some renderers) would grey the
        // edges, so the ends keep the hue and drop only the alpha.
        var middle = tint ?? Colors.Transparent;
        var edge = Color.FromArgb(0, middle.R, middle.G, middle.B);
        TintTop.Color = edge;
        TintMiddle.Color = middle;
        TintBottom.Color = edge;
    }

    private static Visibility VisibleWhen(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;
}
