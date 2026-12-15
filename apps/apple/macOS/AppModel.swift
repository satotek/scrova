import AppKit
import Network
import Observation
import ScrovaKit
import ServiceManagement
import SwiftUI

/// Owns the Rust core and the Music.app observer. The menu bar window is not
/// created until the icon is clicked, so observation starts here.
@MainActor
@Observable
final class AppModel {
    enum Account: Equatable {
        case signedOut
        /// The browser is showing Last.fm's approval page; Scrova polls until
        /// the user approves it.
        case awaitingApproval(url: URL)
        case signedIn(username: String)
    }

    private let scrova: Scrova?
    private let observer = MusicObserver()
    private var flushTimer: Timer?
    private var approvalTask: Task<Void, Never>?
    private let pathMonitor = NWPathMonitor()
    private var sawNetworkState = false

    /// ListenBrainz is optional and independent of the Last.fm account.
    let listenBrainz: ListenBrainzConnection

    /// Shared by the menu and the separate History window.
    let history: HistoryPager

    private(set) var currentTrack: Track?
    private(set) var artwork: NSImage?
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
                progress = scrova?.sessionProgress(source: MusicObserver.source)
            }
        }
    }
    private(set) var playbackState: PlaybackState = .stopped
    private(set) var recentScrobbles: [ScrobbleRecord] = []
    private(set) var pendingCount: UInt64 = 0
    private(set) var failedCount: UInt64 = 0
    private(set) var isOnline = true
    private(set) var account: Account = .signedOut
    private(set) var accountNotice: String?
    private(set) var isSending = false
    private(set) var automationDenied = false
    private(set) var readFailure: String?
    private(set) var setupFailure: String?
    private(set) var launchesAtLogin = false
    private(set) var loginItemNotice: String?
    /// Login item problems are only worth mentioning once the user asks for it.
    private(set) var loginItemRequested = false

    /// Catches scrobbles whose retry time has come and recovers after the
    /// network returns, without depending on reachability callbacks.
    private static let flushInterval: TimeInterval = 5 * 60

    var menuImage: String {
        automationDenied || setupFailure != nil ? "music.note.slash" : "music.note"
    }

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

        observer.onEvent = { [weak self] event in self?.ingest(event) }
        observer.onFailure = { [weak self] failure in self?.note(failure) }
        observer.onArtwork = { [weak self] image in
            guard let self else { return }
            artwork = image
            let cgImage = image?.cgImage(forProposedRect: nil, context: nil, hints: nil)
            tint = cgImage.flatMap(ArtworkTint.color)
            if let cgImage, let track = currentTrack {
                ArtworkCache.store(cgImage, for: track)
            }
        }
        listenBrainz.onConnected = { [weak self] in self?.sendNow() }
        observer.start()
        startNetworkMonitor()

        flushTimer = Timer.scheduledTimer(withTimeInterval: Self.flushInterval, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.flush() }
        }
        flush()
        refreshLoginItem()
    }

    // MARK: Last.fm account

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
                guard let url = URL(string: request.url) else {
                    accountNotice = String(localized: "Last.fm did not return an approval page.")
                    return
                }
                account = .awaitingApproval(url: url)
                NSWorkspace.shared.open(url)
                let lastfm = try await LastfmApproval.waitForSession(scrova, token: request.token)
                try KeychainStore.saveSessionKey(lastfm.sessionKey)
                UserDefaults.standard.set(lastfm.username, forKey: ScrovaSetup.usernameDefaultsKey)
                account = .signedIn(username: lastfm.username)
                flush()
            } catch is CancellationError {
                // cancelSignIn already reset the state.
            } catch {
                account = .signedOut
                accountNotice = ScrovaSetup.describe(error)
            }
        }
    }

    func reopenApprovalPage() {
        guard case .awaitingApproval(let url) = account else { return }
        NSWorkspace.shared.open(url)
    }

    func cancelSignIn() {
        approvalTask?.cancel()
        approvalTask = nil
        account = .signedOut
        accountNotice = nil
    }

    func signOut() {
        try? KeychainStore.deleteSessionKey()
        UserDefaults.standard.removeObject(forKey: ScrovaSetup.usernameDefaultsKey)
        scrova?.setSessionKey(sessionKey: nil)
        account = .signedOut
    }

    // MARK: Queue

    func flush() {
        flush(force: false)
    }

    /// The user asked for this explicitly. NWPathMonitor can lag a moment
    /// behind the interface, so a manual send tries even when it says offline.
    func sendNow() {
        flush(force: true)
    }

    private func flush(force: Bool) {
        guard let scrova, canSend, !isSending else { return }
        // The queue is durable, so waiting for the reconnect is cheaper than a
        // request that is certain to fail and would flash an error in the menu.
        guard isOnline || force else {
            refreshQueue()
            return
        }
        isSending = true
        Task {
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
                // The path monitor will flush again on reconnect.
                accountNotice = nil
            } catch {
                accountNotice = ScrovaSetup.describe(error)
            }
        }
    }

    /// Sends permanently failed scrobbles again, after the user asks.
    func retryFailed() {
        guard let scrova else { return }
        do {
            _ = try scrova.retryFailed()
            refreshQueue()
            sendNow()
        } catch {
            accountNotice = ScrovaSetup.describe(error)
        }
    }

    func dismissAccountNotice() {
        accountNotice = nil
    }

    // MARK: Login item

    func refreshLoginItem() {
        launchesAtLogin = LoginItem.isEnabled
        loginItemNotice = Self.notice(for: LoginItem.status)
    }

    func setLaunchesAtLogin(_ enabled: Bool) {
        loginItemRequested = true
        do {
            try LoginItem.setEnabled(enabled)
            loginItemNotice = nil
        } catch {
            // register() throws when approval is still required. That is the
            // settings handoff, not a broken toggle.
            if LoginItem.status != .requiresApproval {
                loginItemNotice = String(localized: "Login item could not be updated.")
            }
        }
        if LoginItem.status == .requiresApproval {
            LoginItem.openSystemSettingsIfApprovalRequired()
        }
        refreshLoginItem()
    }

    func openAutomationSettings() {
        // No public API opens the Automation pane. This is the conventional
        // System Settings deep link, not an Apple-documented URL.
        guard let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Automation") else {
            return
        }
        NSWorkspace.shared.open(url)
    }

    func quit() {
        NSApp.terminate(nil)
    }

    // MARK: Private

    /// Sending works with either service; plays still queue with neither.
    private var canSend: Bool {
        if case .signedIn = account { return true }
        return listenBrainz.isConnected
    }

    private func ingest(_ event: PlaybackEvent) {
        automationDenied = false
        readFailure = nil
        playbackState = event.state
        currentTrack = event.state == .stopped ? nil : event.track

        guard let scrova else { return }
        let outputs: [EngineOutput]
        do {
            outputs = try scrova.handlePlaybackEvent(event: event)
        } catch {
            readFailure = ScrovaSetup.describe(error)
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

    private func note(_ failure: MusicObserver.Failure) {
        switch failure {
        case .notPermitted:
            automationDenied = true
            readFailure = nil
        case .scriptError(let code, _):
            automationDenied = false
            readFailure = String(localized: "Music could not be read (Apple Event \(code)).")
        }
    }

    /// The five-minute timer catches retries eventually; this closes the gap
    /// when the Mac regains connectivity while Scrova is running.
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

    private static func notice(for status: SMAppService.Status) -> String? {
        switch status {
        case .requiresApproval:
            String(localized: "Confirm Scrova in System Settings → General → Login Items.")
        case .notFound:
            String(localized: "Launch at login works after Scrova is in the Applications folder.")
        case .enabled, .notRegistered:
            nil
        @unknown default:
            nil
        }
    }
}
