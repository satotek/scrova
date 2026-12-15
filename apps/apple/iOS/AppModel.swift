import AuthenticationServices
import MediaPlayer
import MusicKit
import Network
import Observation
import ScrovaKit
import SwiftUI
import UIKit

/// iOS counterpart of the menu-bar model. Playback comes from `NowPlayingObserver`;
/// Last.fm traffic stays in Rust.
@MainActor
@Observable
final class AppModel {
    enum Account: Equatable {
        case signedOut
        /// Scrova polls Last.fm until the user approves on this page.
        case awaitingApproval(url: String)
        case signedIn(username: String)
    }

    private let scrova: Scrova?
    private let observer = NowPlayingObserver()
    private let authPresenter = AuthPresenter()
    private var authSession: ASWebAuthenticationSession?
    private var approvalTask: Task<Void, Never>?
    private let pathMonitor = NWPathMonitor()
    private var sawNetworkState = false

    /// ListenBrainz is optional and independent of the Last.fm account.
    let listenBrainz: ListenBrainzConnection

    /// Shared by the History tab and the now-playing "Last scrobbled" row.
    let history: HistoryPager

    private(set) var currentTrack: ScrovaKit.Track?
    private(set) var artwork: UIImage?
    private(set) var tint: Color?
    private(set) var progress: SessionProgress?
    /// Saved on every change and applied to the engine at once, so the meter
    /// of the track that is playing moves to the new threshold right away.
    var scrobbleRules: ScrobbleRules = ScrobbleTiming.load() {
        didSet {
            guard scrobbleRules != oldValue else { return }
            ScrobbleTiming.save(scrobbleRules)
            scrova?.setScrobbleRules(rules: scrobbleRules)
            if progress != nil {
                progress = scrova?.sessionProgress(source: NowPlayingObserver.source)
            }
        }
    }
    private(set) var playbackState: PlaybackState = .stopped
    @ObservationIgnored private var foreground = false
    @ObservationIgnored private var isRecovering = false
    private(set) var recentScrobbles: [ScrobbleRecord] = []
    private(set) var pendingCount: UInt64 = 0
    private(set) var failedCount: UInt64 = 0
    private(set) var isOnline = true
    private(set) var account: Account = .signedOut
    private(set) var accountNotice: String?
    private(set) var isSending = false
    private(set) var setupFailure: String?
    private(set) var libraryDenied = false
    private(set) var libraryAuthorizationStatus: MPMediaLibraryAuthorizationStatus = MPMediaLibrary.authorizationStatus()
    private(set) var musicAuthorizationStatus: MusicAuthorization.Status = MusicAuthorization.currentStatus
    private(set) var listeningHistoryNotice: String?
    private(set) var backgroundRefreshStatus: UIBackgroundRefreshStatus = UIApplication.shared.backgroundRefreshStatus

    init() {
        let core: Scrova?
        do {
            core = try Scrova(config: ScrovaSetup.makeConfig())
        } catch {
            core = nil
            setupFailure = String(localized: "Scrova could not start: \(error.localizedDescription)")
        }
        scrova = core
        core?.setScrobbleRules(rules: ScrobbleTiming.load())
        history = HistoryPager(scrova: core)
        listenBrainz = ListenBrainzConnection(scrova: core)
        restoreSession()
        refreshQueue()
        refreshPermissions()
        observer.onEvent = { [weak self] event in
            self?.ingest(event)
        }
        observer.onArtwork = { [weak self] image in
            guard let self else { return }
            artwork = image
            tint = image?.cgImage.flatMap(ArtworkTint.color)
            if let cgImage = image?.cgImage, let track = currentTrack {
                ArtworkCache.store(cgImage, for: track)
            }
        }
        listenBrainz.onConnected = { [weak self] in self?.sendNow() }
        observer.start()
        startNetworkMonitor()
    }

    func activate() {
        Task {
            let status = await observer.requestAuthorizationIfNeeded()
            libraryAuthorizationStatus = status
            libraryDenied = status == .denied || status == .restricted
            backgroundRefreshStatus = UIApplication.shared.backgroundRefreshStatus
            observer.poll()
            await recoverHistory()
            flush()
        }
        // The view exists, so this is a foreground launch, not a refresh-task wake.
        setForeground(true)
        FlushScheduler.scheduleNext()
    }

    /// Refresh values the Settings permission rows display.
    func refreshPermissions() {
        libraryAuthorizationStatus = MPMediaLibrary.authorizationStatus()
        libraryDenied = libraryAuthorizationStatus == .denied || libraryAuthorizationStatus == .restricted
        musicAuthorizationStatus = RecentlyPlayed.authorizationStatus
        backgroundRefreshStatus = UIApplication.shared.backgroundRefreshStatus
    }

    /// MusicKit is opt-in from Settings; fetching listening history without
    /// permission would prompt at launch, which the recovery design avoids.
    func requestMusicAuthorization() async {
        let status = await RecentlyPlayed.requestAuthorization()
        musicAuthorizationStatus = status
        if status == .authorized {
            await recoverHistory()
        }
    }

    func setForeground(_ isForeground: Bool) {
        let returning = isForeground && !foreground
        foreground = isForeground
        observer.setForeground(isForeground)
        // The process often survives in the background, so launch is not the
        // only time to look for plays made while away: a walk with the screen
        // off ends with the app being brought back, not relaunched.
        if returning {
            Task {
                await recoverHistory()
                flush()
            }
        }
    }

    func signIn() {
        guard let scrova else { return }
        guard ScrovaSetup.hasLastfmCredentials else {
            accountNotice = ScrovaSetup.missingCredentialsNotice
            return
        }
        approvalTask?.cancel()
        accountNotice = nil
        approvalTask = Task {
            do {
                let request = try await scrova.beginAuthorization()
                account = .awaitingApproval(url: request.url)
                openApprovalPage(request.url)
                let lastfm = try await LastfmApproval.waitForSession(scrova, token: request.token)
                try KeychainStore.saveSessionKey(lastfm.sessionKey)
                UserDefaults.standard.set(lastfm.username, forKey: ScrovaSetup.usernameDefaultsKey)
                account = .signedIn(username: lastfm.username)
                // Last.fm only says "you may close this window"; do it for the user.
                authSession?.cancel()
                flush()
            } catch is CancellationError {
                // cancelSignIn already reset the state.
            } catch {
                authSession?.cancel()
                account = .signedOut
                accountNotice = ScrovaSetup.describe(error)
            }
        }
    }

    func reopenApprovalPage() {
        guard case .awaitingApproval(let url) = account else { return }
        openApprovalPage(url)
    }

    func cancelSignIn() {
        approvalTask?.cancel()
        approvalTask = nil
        authSession?.cancel()
        account = .signedOut
        accountNotice = nil
    }

    func signOut() {
        try? KeychainStore.deleteSessionKey()
        UserDefaults.standard.removeObject(forKey: ScrovaSetup.usernameDefaultsKey)
        scrova?.setSessionKey(sessionKey: nil)
        account = .signedOut
    }

    func flush() {
        Task { await flushAwaiting() }
    }

    /// The user asked for this explicitly. NWPathMonitor can lag a moment
    /// behind the interface, so a manual send tries even when it says offline.
    func sendNow() {
        Task { await flushAwaiting(ignoreOffline: true) }
    }

    /// Sends permanently failed scrobbles again. Last.fm rejected them once
    /// (usually bad metadata), so this is a deliberate user action rather than
    /// an automatic retry.
    func retryFailed() {
        guard let scrova else { return }
        do {
            _ = try scrova.retryFailed()
            refreshQueue()
            flush()
        } catch {
            accountNotice = ScrovaSetup.describe(error)
        }
    }

    func dismissAccountNotice() {
        accountNotice = nil
    }

    /// Queues plays that happened while Scrova was closed. Safe to repeat: Rust
    /// derives each recovered scrobble's ID from the track and start time.
    func recoverHistory() async {
        guard let scrova, !isRecovering else { return }
        // Launch and the first foreground transition both ask; one scan suffices.
        isRecovering = true
        defer { isRecovering = false }

        if MPMediaLibrary.authorizationStatus() == .authorized {
            do {
                let baseline = try scrova.libraryScannedAt(source: NowPlayingObserver.source)
                // A large library takes a while to enumerate; keep it off the main actor.
                let items = await Task.detached(priority: .utility) {
                    LibraryHistory.items(baselineAt: baseline)
                }.value
                let report = try scrova.recoverLibraryHistory(source: NowPlayingObserver.source, items: items)
                if report.queued > 0 { refreshQueue() }
            } catch {
                accountNotice = ScrovaSetup.describe(error)
            }
        }

        // MusicKit covers streams outside the library; it must not be gated on
        // media-library access, which is a separate permission.
        await recoverRecentlyPlayed(scrova)
    }

    private func recoverRecentlyPlayed(_ scrova: Scrova) async {
        musicAuthorizationStatus = RecentlyPlayed.authorizationStatus
        guard musicAuthorizationStatus == .authorized else { return }
        do {
            let items = try await RecentlyPlayed.fetch()
            let hint = RecentlyPlayed.nowPlayingHint()
            let report = try scrova.recoverRecentlyPlayed(
                source: NowPlayingObserver.source,
                items: items,
                nowPlaying: hint.track,
                nowPlayingPosition: hint.position,
                nowPlayingIsPlaying: hint.isPlaying
            )
            if report.queued > 0 { refreshQueue() }
            listeningHistoryNotice = nil
        } catch MusicTokenRequestError.developerTokenRequestFailed {
            // The build is not signed for the MusicKit app service (sideloaded,
            // or a team without it). Users cannot act on that, so stay quiet;
            // library history and live tracking keep working.
            listeningHistoryNotice = nil
        } catch {
            listeningHistoryNotice = String(
                localized: "Apple Music listening history is unavailable: \(error.localizedDescription)"
            )
        }
    }

    func flushAwaiting(ignoreOffline: Bool = false) async {
        guard let scrova, canSend, !isSending else { return }
        // The queue is durable, so waiting for the reconnect is cheaper than a
        // request that is certain to fail and would flash an error on screen.
        guard isOnline || ignoreOffline else {
            refreshQueue()
            return
        }
        isSending = true
        defer {
            isSending = false
            refreshQueue()
        }
        do {
            _ = try await scrova.flush()
            accountNotice = nil
        } catch ScrovaError.ListenBrainzTokenInvalid {
            listenBrainz.tokenWasRejected()
            accountNotice = String(localized: "ListenBrainz rejected your token. Paste a new one in Settings.")
        } catch ScrovaError.SessionInvalid {
            signOut()
            accountNotice = String(localized: "Last.fm signed Scrova out. Sign in again; queued scrobbles are kept.")
        } catch ScrovaError.Network {
            // The path monitor will flush again on reconnect; keep the UI quiet.
            accountNotice = nil
        } catch {
            accountNotice = ScrovaSetup.describe(error)
        }
    }

    private func openApprovalPage(_ urlString: String) {
        guard let url = URL(string: urlString), url.scheme == "https" || url.scheme == "http" else {
            accountNotice = String(localized: "Last.fm did not return an approval page.")
            return
        }
        // Last.fm's desktop flow never redirects back, so a nil scheme: the
        // sheet closes when the user cancels or when polling sees the approval.
        // Polling keeps going if the user closes it early, since they may
        // already have approved.
        let session = ASWebAuthenticationSession(url: url, callbackURLScheme: nil) { [weak self] _, _ in
            Task { @MainActor in self?.authSession = nil }
        }
        session.presentationContextProvider = authPresenter
        authSession = session
        if !session.start() {
            accountNotice = String(localized: "Could not open the Last.fm page.")
        }
    }

    /// Sending works with either service; plays still queue with neither.
    private var canSend: Bool {
        if case .signedIn = account { return true }
        return listenBrainz.isConnected
    }

    private func ingest(_ event: PlaybackEvent) {
        playbackState = event.state
        currentTrack = event.state == .stopped ? nil : event.track
        guard let scrova else { return }
        let outputs: [EngineOutput]
        do {
            outputs = try scrova.handlePlaybackEvent(event: event)
        } catch {
            accountNotice = ScrovaSetup.describe(error)
            return
        }
        progress = scrova.sessionProgress(source: event.source)
        for output in outputs {
            switch output {
            case .nowPlaying(let track, _):
                guard canSend else { continue }
                // Last.fm asks clients not to retry Now Playing; drop failures.
                Task { try? await scrova.updateNowPlaying(track: track) }
            case .scrobble:
                refreshQueue()
                flush()
            }
        }
    }

    /// A failed flush only retries on the next scrobble or foreground entry, so
    /// a phone that regains connectivity while Scrova is open would keep the
    /// queue waiting. Flush as soon as the path becomes usable again.
    private func startNetworkMonitor() {
        pathMonitor.pathUpdateHandler = { [weak self] path in
            let online = path.status == .satisfied
            Task { @MainActor in
                self?.networkChanged(online: online)
            }
        }
        pathMonitor.start(queue: DispatchQueue(label: "dev.satotek.scrova.network"))
    }

    private func networkChanged(online: Bool) {
        let wasOffline = sawNetworkState && !isOnline
        sawNetworkState = true
        isOnline = online
        if online && wasOffline {
            flush()
        }
    }

    private func restoreSession() {
        guard let scrova,
              let key = try? KeychainStore.loadSessionKey(),
              let username = UserDefaults.standard.string(forKey: ScrovaSetup.usernameDefaultsKey)
        else { return }
        scrova.setSessionKey(sessionKey: key)
        account = .signedIn(username: username)
    }

    private func refreshQueue() {
        guard let scrova else { return }
        recentScrobbles = (try? scrova.recentScrobbles(limit: 10)) ?? []
        pendingCount = (try? scrova.pendingCount()) ?? 0
        failedCount = (try? scrova.failedCount()) ?? 0
        history.invalidate()
    }
}

