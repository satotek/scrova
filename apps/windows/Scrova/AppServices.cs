using Microsoft.UI.Dispatching;
using Scrova.Core;
using Scrova.Playback;
using uniffi.scrova_core;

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

    public AppServices(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;

        try
        {
            var credentials = LastfmCredentials.FromAssembly(typeof(App).Assembly);
            Scrobbler = ScrovaService.CreateDefault(credentials, new DpapiSessionStore());
            Scrobbler.StateChanged += (_, _) => _dispatcher.TryEnqueue(() => ScrobblerChanged?.Invoke());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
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

    public AppNameResolver AppNames { get; } = new();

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
        catch (Exception ex) when (ex is not OutOfMemoryException)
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
            State: snapshot.State,
            Position: snapshot.Position,
            Duration: snapshot.Duration,
            ObservedAt: DateTimeOffset.UtcNow);
}
