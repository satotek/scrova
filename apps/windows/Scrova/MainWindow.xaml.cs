using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Scrova.Core;
using Scrova.Playback;
using uniffi.scrova_ffi;
using Windows.ApplicationModel;
using Windows.Storage.Streams;
using Windows.System;
using CorePlaybackState = uniffi.scrova_core.PlaybackState;

namespace Scrova;

public sealed record RecentScrobbleItem(
    string Title,
    string Artist,
    string TimeText,
    string StatusText,
    Visibility StatusVisibility);

public sealed partial class MainWindow : Window
{
    private const int DisplayedRecentLimit = 10;

    private readonly MediaSessionObserver _observer = new();
    private readonly ScrovaService? _service;
    private readonly string? _setupFailure;
    private readonly string _emptyTitle;
    private readonly string _emptyArtist;

    // AppUserModelID → display name (null when there is nothing worth showing).
    private readonly Dictionary<string, string?> _appNames = new(StringComparer.OrdinalIgnoreCase);

    // Artwork currently shown (or being decoded), and a counter so a slow decode of an
    // older cover never replaces a newer one.
    private byte[]? _shownArtwork;
    private int _artworkVersion;

    private SettingsWindow? _settingsWindow;
    private bool _isQuitting;

    public MainWindow()
    {
        InitializeComponent();
        WindowSizing.Resize(this, 440, 760);
        TitleBarTheming.Attach(this);
        AppIcon.Apply(this);

        TrayIcon.Icon = AppIcon.LoadForTray();
        TrayIcon.LeftClickCommand = new DelegateCommand(ShowMainWindow);
        // Ensure the tray icon is created immediately even when launched --minimized.
        TrayIcon.ForceCreate(enablesEfficiencyMode: false);

        // Ctrl+, opens Settings from anywhere in the window (VK_OEM_COMMA has no VirtualKey name).
        SettingsButton.KeyboardAccelerators.Add(new KeyboardAccelerator
        {
            Key = (VirtualKey)188,
            Modifiers = VirtualKeyModifiers.Control,
        });

        _emptyTitle = TitleText.Text;
        _emptyArtist = ArtistText.Text;

        try
        {
            var credentials = LastfmCredentials.FromAssembly(typeof(App).Assembly);
            _service = ScrovaService.CreateDefault(credentials, new DpapiSessionStore());
            _service.StateChanged += (_, _) => DispatcherQueue.TryEnqueue(RenderServiceState);
        }
        catch (Exception ex)
        {
            _setupFailure = $"Scrova could not start: {ex.Message}";
            Debug.WriteLine($"[Scrova] core initialization failed: {ex}");
        }

        // Feed GSMTC snapshots into the Rust core on the observer's serialized background
        // thread so scrobbling keeps running even while this window is hidden in the tray.
        _observer.SnapshotChanged += (_, snapshot) =>
        {
            _service?.HandlePlayback(ToObservation(snapshot));
            DispatcherQueue.TryEnqueue(() => RenderSnapshot(snapshot));
        };

        // Closing the window hides it to the system tray instead of exiting the process.
        AppWindow.Closing += (_, e) =>
        {
            if (!_isQuitting)
            {
                e.Cancel = true;
                AppWindow.Hide();
            }
        };

        Closed += (_, _) =>
        {
            _observer.Dispose();
            _service?.Dispose();
            TrayIcon.Dispose();
            _settingsWindow?.Close();
        };

        RenderServiceState();
        _ = StartObserverAsync();
    }

    private async Task StartObserverAsync()
    {
        try
        {
            await _observer.StartAsync();
        }
        catch (Exception ex)
        {
            // GSMTC unavailable (e.g. stripped-down Windows). Keep showing the empty state.
            Debug.WriteLine($"[Scrova.Gsmtc] could not start: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---- Tray & window lifecycle ----

    public void ShowMainWindow()
    {
        AppWindow.Show();
        Activate();
    }

    private void OnTrayOpenClick(object sender, RoutedEventArgs e) => ShowMainWindow();

    private void OnTraySettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    private void OnTrayQuitClick(object sender, RoutedEventArgs e) => QuitApplication();

    private void QuitApplication()
    {
        _isQuitting = true;
        _settingsWindow?.Close();
        Close();
        Application.Current.Exit();
    }

    // ---- Settings ----

    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>Opens the Settings window, or brings the open one to the front.</summary>
    private void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            var window = new SettingsWindow(_service, _setupFailure);
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_settingsWindow, window))
                {
                    _settingsWindow = null;
                }
            };
            _settingsWindow = window;
        }

        _settingsWindow.Activate();
    }

    private async void OnRetryFailedClick(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            return;
        }

        RetryFailedButton.IsEnabled = false;
        try
        {
            await _service.RetryFailedAsync();
        }
        finally
        {
            RetryFailedButton.IsEnabled = !_service.IsSending;
        }
    }

    // ---- Now Playing & Rust service rendering ----

    private void RenderSnapshot(MediaSessionSnapshot s)
    {
        if (!s.HasTrack)
        {
            TitleText.Text = _emptyTitle;
            ArtistText.Text = _emptyArtist;
            AlbumText.Visibility = Visibility.Collapsed;
            PlaybackDetails.Visibility = Visibility.Collapsed;
            ScrobbleStatusText.Visibility = Visibility.Collapsed;
            PlaybackProgress.Value = 0;
            TrayIcon.ToolTipText = "Scrova";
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
        var app = FriendlyAppName(s.SourceAppId);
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

        var tooltipTrack = s.Artist is null ? s.Title : $"{s.Artist} – {s.Title}";
        // Windows tray tooltips truncate past 127 characters; keep it compact.
        var tooltip = $"Scrova · {tooltipTrack}";
        TrayIcon.ToolTipText = tooltip.Length <= 120 ? tooltip : tooltip[..119] + "…";

        RenderScrobbleProgress();
    }

    private void RenderServiceState()
    {
        RenderScrobbleProgress();

        if (_service is null)
        {
            AccountStatusText.Text = "Rust core unavailable";
            ShowNotice(_setupFailure);
            return;
        }

        AccountStatusText.Text = _service.Account switch
        {
            AccountState.SignedIn signedIn => $"Signed in as {signedIn.Username}",
            AccountState.AwaitingApproval => "Waiting for Last.fm approval…",
            _ => "Not signed in to Last.fm",
        };

        var pending = _service.PendingCount;
        var failed = _service.FailedCount;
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
        RetryFailedButton.IsEnabled = !_service.IsSending;

        var recent = _service.RecentScrobbles;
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

        var notice = _setupFailure
            ?? _service.AccountNotice
            ?? _service.LastError
            ?? (_service.Account is AccountState.SignedOut && !_service.HasCredentials
                ? LastfmCredentials.MissingCredentialsNotice
                : null);
        ShowNotice(notice);
    }

    private void RenderScrobbleProgress()
    {
        var progress = _service?.CurrentProgress;
        if (progress is null || !_observer.Current.HasTrack)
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

    private static PlaybackObservation ToObservation(MediaSessionSnapshot snapshot) =>
        new(
            HasTrack: snapshot.HasTrack,
            Title: snapshot.Title,
            Artist: snapshot.Artist,
            Album: snapshot.Album,
            AlbumArtist: snapshot.AlbumArtist,
            SourceAppId: snapshot.SourceAppId,
            State: snapshot.State switch
            {
                PlaybackState.Playing => CorePlaybackState.Playing,
                PlaybackState.Paused => CorePlaybackState.Paused,
                _ => CorePlaybackState.Stopped,
            },
            Position: snapshot.Position,
            Duration: snapshot.Duration,
            ObservedAt: DateTimeOffset.UtcNow);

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
            Debug.WriteLine($"[Scrova] artwork decode failed: {ex.GetType().Name}: {ex.Message}");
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

    // ---- Source app name ----

    /// <summary>
    /// Human-readable name of the app that owns the session, or null when none can be
    /// determined. Packaged apps resolve through their manifest ("Apple Music");
    /// otherwise the AUMID is trimmed ("Spotify.exe" → "Spotify"). A bare entry-point
    /// name such as "App" ("Vendor.Product_hash!App") says nothing, so it yields null.
    /// </summary>
    private string? FriendlyAppName(string? appId)
    {
        if (appId is null)
        {
            return null;
        }

        if (!_appNames.TryGetValue(appId, out var name))
        {
            name = ResolveAppName(appId);
            _appNames[appId] = name;
        }

        return name;
    }

    private static string? ResolveAppName(string appId)
    {
        try
        {
            var displayName = AppInfo.GetFromAppUserModelId(appId)?.DisplayInfo?.DisplayName;
            if (Meaningful(displayName) is { } resolved)
            {
                return resolved;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not a packaged app (e.g. "Spotify.exe"), or the package is gone.
        }

        var name = appId[(appId.LastIndexOf('!') + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return Meaningful(name);
    }

    private static string? Meaningful(string? name)
    {
        name = name?.Trim();
        return string.IsNullOrEmpty(name) || name.Equals("App", StringComparison.OrdinalIgnoreCase) ? null : name;
    }
}
