using Microsoft.UI.Dispatching;
using Scrova.Core;
using Scrova.Playback;
using uniffi.scrova_core;
using Windows.ApplicationModel;
using CorePlaybackState = uniffi.scrova_core.PlaybackState;
using PlaybackState = Scrova.Playback.PlaybackState;

namespace Scrova;

public enum AppSection
{
    NowPlaying,
    History,
    Settings,
}

/// <summary>What a page needs from the window, passed as its navigation parameter.</summary>
internal sealed record PageContext(AppServices Services, Action<AppSection> Navigate);

/// <summary>
/// Owns playback observation and the Rust core for the life of the process, independent of
/// which page is showing or whether the window is hidden in the tray.
/// </summary>
internal sealed class AppServices : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly MediaSessionObserver _observer = new();
    private readonly ArtworkCache _artwork = new();

    // AppUserModelID → display name (null when there is nothing worth showing).
    private readonly Dictionary<string, string?> _appNames = new(StringComparer.OrdinalIgnoreCase);

    public AppServices(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;

        try
        {
            var credentials = LastfmCredentials.FromAssembly(typeof(App).Assembly);
            Scrobbler = ScrovaService.CreateDefault(credentials, new DpapiSessionStore());
            Scrobbler.StateChanged += (_, _) => _dispatcher.TryEnqueue(() => ScrobblerChanged?.Invoke());
        }
        catch (Exception ex)
        {
            AppLog.Error("core.start", ex);
            SetupFailure = Localized.Format("StartFailed", ScrovaService.DescribeError(ex));
        }

        // Feed GSMTC snapshots into the Rust core on the observer's serialized background
        // thread so scrobbling keeps running even while the window is hidden in the tray.
        _observer.SnapshotChanged += (_, snapshot) =>
        {
            var observation = ToObservation(snapshot);
            Scrobbler?.HandlePlayback(observation);
            if (snapshot.Artwork is { } artwork && observation.ToPlaybackEvent().Track is { } track)
            {
                _artwork.Store(track, artwork);
            }

            _dispatcher.TryEnqueue(() =>
            {
                Playback = snapshot;
                PlaybackChanged?.Invoke();
            });
        };
    }

    /// <summary>Null when the Rust core could not start; <see cref="SetupFailure"/> says why.</summary>
    public ScrovaService? Scrobbler { get; }

    public string? SetupFailure { get; }

    /// <summary>Path of the cover saved while the track played, or null.</summary>
    public string? FindArtwork(Track track) => _artwork.Find(track);

    /// <summary>The latest snapshot delivered to the UI thread.</summary>
    public MediaSessionSnapshot Playback { get; private set; } = MediaSessionSnapshot.Empty;

    /// <summary>Raised on the UI thread when account, queue or progress state changes.</summary>
    public event Action? ScrobblerChanged;

    /// <summary>Raised on the UI thread when <see cref="Playback"/> changes.</summary>
    public event Action? PlaybackChanged;

    public async Task StartObservingAsync()
    {
        try
        {
            await _observer.StartAsync();
        }
        catch (Exception ex)
        {
            // GSMTC unavailable (e.g. stripped-down Windows). Keep showing the empty state.
            AppLog.Error("gsmtc.start", ex);
        }
    }

    public void Dispose()
    {
        _observer.Dispose();
        Scrobbler?.Dispose();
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

    /// <summary>
    /// Human-readable name of the app that owns the session, or null when none can be
    /// determined. Packaged apps resolve through their manifest ("Apple Music");
    /// otherwise the AUMID is trimmed ("Spotify.exe" → "Spotify"). A bare entry-point
    /// name such as "App" ("Vendor.Product_hash!App") says nothing, so it yields null.
    /// </summary>
    public string? FriendlyAppName(string? appId)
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
