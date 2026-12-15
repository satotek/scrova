import Foundation
import ScrovaKit

/// ListenBrainz account state shared by the macOS and iOS app models.
///
/// ListenBrainz has no OAuth for submitting listens, so the user pastes the
/// personal token from their settings page. It is validated before it is
/// saved, which lets the UI name the account instead of trusting a paste.
@MainActor
@Observable
final class ListenBrainzConnection {
    enum ConnectError: Equatable {
        case invalidToken
        case unreachable
    }

    static let tokenPageURL = URL(string: "https://listenbrainz.org/settings/")!
    private static let usernameDefaultsKey = "listenBrainzUsername"

    private(set) var username: String?
    private(set) var isConnecting = false
    private(set) var connectError: ConnectError?

    @ObservationIgnored private let scrova: Scrova?
    /// Called after a successful connect so queued plays go out right away.
    @ObservationIgnored var onConnected: () -> Void = {}

    var isConnected: Bool { username != nil }

    init(scrova: Scrova?) {
        self.scrova = scrova
        guard let scrova,
              let token = try? KeychainStore.loadListenBrainzToken(),
              let username = UserDefaults.standard.string(forKey: Self.usernameDefaultsKey)
        else { return }
        scrova.setListenbrainzToken(token: token)
        self.username = username
    }

    func connect(token: String) async {
        guard let scrova, !isConnecting else { return }
        let token = token.trimmingCharacters(in: .whitespacesAndNewlines)
        isConnecting = true
        connectError = nil
        defer { isConnecting = false }
        do {
            let account = try await scrova.validateListenbrainzToken(token: token)
            try KeychainStore.saveListenBrainzToken(token)
            UserDefaults.standard.set(account.username, forKey: Self.usernameDefaultsKey)
            scrova.setListenbrainzToken(token: token)
            username = account.username
            onConnected()
        } catch ScrovaError.ListenBrainzTokenInvalid {
            connectError = .invalidToken
        } catch {
            connectError = .unreachable
        }
    }

    func disconnect() {
        try? KeychainStore.deleteListenBrainzToken()
        UserDefaults.standard.removeObject(forKey: Self.usernameDefaultsKey)
        scrova?.setListenbrainzToken(token: nil)
        username = nil
        connectError = nil
    }

    /// Rust has already dropped a token ListenBrainz rejected; forget the
    /// stored copy too so the next launch does not send it again.
    func tokenWasRejected() {
        disconnect()
    }
}
