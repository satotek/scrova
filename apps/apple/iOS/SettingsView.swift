import MediaPlayer
import MusicKit
import ScrovaKit
import SwiftUI
import UIKit

struct SettingsView: View {
    @Bindable var model: AppModel
    @Environment(\.openURL) private var openURL
    @State private var confirmSignOut = false

    var body: some View {
        NavigationStack {
            List {
                lastfmSection
                ListenBrainzSection(connection: model.listenBrainz)
                sendingSection
                ScrobbleTimingSection(rules: $model.scrobbleRules)
                permissionsSection
                Section {
                    NavigationLink {
                        AboutView()
                    } label: {
                        Label("About Scrova", systemImage: "info.circle")
                    }
                }
            }
            .navigationTitle("Settings")
            .onAppear { model.refreshPermissions() }
            .confirmationDialog(
                "Sign out of Last.fm?",
                isPresented: $confirmSignOut,
                titleVisibility: .visible
            ) {
                Button("Sign out", role: .destructive, action: model.signOut)
                Button("Cancel", role: .cancel) {}
            } message: {
                Text("Scrobbles that are waiting to send stay on this device.")
            }
        }
    }

    // MARK: Last.fm

    private var lastfmSection: some View {
        Section {
            switch model.account {
            case .signedOut:
                Button(action: model.signIn) {
                    Label("Sign in to Last.fm", systemImage: "person.crop.circle.badge.plus")
                }
                .disabled(!ScrovaSetup.hasLastfmCredentials)
            case .awaitingApproval:
                HStack(spacing: 12) {
                    ProgressView()
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Approve Scrova on Last.fm")
                        Text("Scrova signs in once you allow access in the browser.")
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                    }
                }
                .accessibilityElement(children: .combine)
                Button("Open approval page again", action: model.reopenApprovalPage)
                Button("Cancel", role: .cancel, action: model.cancelSignIn)
            case .signedIn(let username):
                if let profile = LastfmLinks.profile(username: username) {
                    Link(destination: profile) {
                        accountRow(username, opensProfile: true)
                    }
                    .accessibilityHint("Opens your Last.fm profile")
                } else {
                    accountRow(username, opensProfile: false)
                }
                Button("Sign out", role: .destructive) {
                    confirmSignOut = true
                }
            }
        } header: {
            Text("Last.fm").textCase(nil)
        } footer: {
            if case .signedOut = model.account {
                if ScrovaSetup.hasLastfmCredentials {
                    Text("Scrova sends your plays to your Last.fm profile.")
                } else {
                    Text(ScrovaSetup.missingCredentialsNotice)
                }
            }
        }
    }

    private func accountRow(_ username: String, opensProfile: Bool) -> some View {
        HStack(spacing: 12) {
            Image(systemName: "person.crop.circle.fill")
                .font(.system(size: 36))
                .symbolRenderingMode(.hierarchical)
                .foregroundStyle(.tint)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(username)
                    .font(.headline)
                    .foregroundStyle(.primary)
                Text("Signed in to Last.fm")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 8)
            if opensProfile {
                Image(systemName: "arrow.up.right")
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(.tertiary)
                    .accessibilityHidden(true)
            }
        }
        .padding(.vertical, 4)
        .accessibilityElement(children: .combine)
    }

    // MARK: Sending

    private var sendingSection: some View {
        Section {
            LabeledContent("Waiting to send") {
                HStack(spacing: 8) {
                    if model.isSending {
                        ProgressView()
                            .controlSize(.small)
                    }
                    Text("\(model.pendingCount)")
                        .monospacedDigit()
                }
            }
            Button("Send now", action: model.sendNow)
                .disabled(model.isSending || model.pendingCount == 0)
            if model.failedCount > 0 {
                LabeledContent("Not sent") {
                    StatusValue(text: "\(model.failedCount)", state: .attention)
                        .monospacedDigit()
                }
                Button("Retry failed", action: model.retryFailed)
                    .disabled(model.isSending)
                    .accessibilityHint("Sends the scrobbles Last.fm rejected again")
            }
            if let failure = model.setupFailure {
                sendingProblem(failure)
            } else if !model.isOnline {
                // Being offline is expected on a phone and fixes itself, so it
                // reads as status, not as the error the failed flush reported.
                if model.pendingCount > 0 || model.accountNotice != nil {
                    Label {
                        Text("Offline — sending will resume when you reconnect.")
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    } icon: {
                        Image(systemName: "wifi.slash")
                            .foregroundStyle(.secondary)
                    }
                }
            } else if let notice = model.accountNotice {
                sendingProblem(notice)
            }
        } header: {
            Text("Sending").textCase(nil)
        } footer: {
            // Only while there is something to explain, so a healthy queue
            // keeps the section to its two plain rows.
            if model.failedCount > 0 {
                Text("Last.fm rejected these, usually because of missing or unusual track details. Retry sends them once more.")
            }
        }
    }

    /// A problem the user has to act on, so it reads as one rather than as
    /// small print under the button.
    private func sendingProblem(_ message: String) -> some View {
        Label {
            Text(message)
                .font(.footnote)
                .fixedSize(horizontal: false, vertical: true)
        } icon: {
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundStyle(.orange)
        }
    }

    // MARK: Permissions

    private var permissionsSection: some View {
        Section {
            LabeledContent("Media library") {
                StatusValue(text: mediaLibraryLabel, state: mediaLibraryState)
            }
            LabeledContent("Apple Music listening history") {
                StatusValue(text: musicAuthorizationLabel, state: musicAuthorizationState)
            }
            if model.musicAuthorizationStatus == .notDetermined {
                Button("Allow access") {
                    Task { await model.requestMusicAuthorization() }
                }
            }
            if let notice = model.listeningHistoryNotice {
                Text(notice)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }

            LabeledContent("Background App Refresh") {
                StatusValue(text: backgroundRefreshLabel, state: backgroundRefreshState)
            }
            Button("Open Settings", action: openAppSettings)
        } header: {
            Text("Permissions").textCase(nil)
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Text("Apple Music history lets Scrova find songs you streamed while it was closed.")
                Text("Background App Refresh lets Scrova recover and send plays while it is closed.")
            }
        }
    }

    private var mediaLibraryLabel: String {
        switch model.libraryAuthorizationStatus {
        case .authorized: String(localized: "Allowed")
        case .denied: String(localized: "Denied")
        case .restricted: String(localized: "Restricted")
        case .notDetermined: String(localized: "Not asked yet")
        @unknown default: String(localized: "Unknown")
        }
    }

    private var mediaLibraryState: StatusValue.State {
        switch model.libraryAuthorizationStatus {
        case .authorized: .good
        case .denied, .restricted: .attention
        case .notDetermined: .neutral
        @unknown default: .neutral
        }
    }

    private var musicAuthorizationLabel: String {
        switch model.musicAuthorizationStatus {
        case .authorized: String(localized: "Allowed")
        case .denied: String(localized: "Denied")
        case .restricted: String(localized: "Restricted")
        case .notDetermined: String(localized: "Not asked yet")
        @unknown default: String(localized: "Unknown")
        }
    }

    private var musicAuthorizationState: StatusValue.State {
        switch model.musicAuthorizationStatus {
        case .authorized: .good
        case .denied, .restricted: .attention
        case .notDetermined: .neutral
        @unknown default: .neutral
        }
    }

    private var backgroundRefreshLabel: String {
        switch model.backgroundRefreshStatus {
        case .available: String(localized: "On")
        case .denied: String(localized: "Off")
        case .restricted: String(localized: "Restricted")
        @unknown default: String(localized: "Unknown")
        }
    }

    private var backgroundRefreshState: StatusValue.State {
        switch model.backgroundRefreshStatus {
        case .available: .good
        case .denied, .restricted: .attention
        @unknown default: .neutral
        }
    }

    private func openAppSettings() {
        guard let url = URL(string: UIApplication.openSettingsURLString) else { return }
        openURL(url)
    }
}

/// A permission's state as a word with a symbol beside it, so a denied
/// permission stands out in the list without relying on colour alone.
private struct StatusValue: View {
    enum State { case good, attention, neutral }

    let text: String
    let state: State

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: symbol)
                .foregroundStyle(color)
                .accessibilityHidden(true)
            Text(text)
                .foregroundStyle(.secondary)
        }
    }

    private var symbol: String {
        switch state {
        case .good: "checkmark.circle.fill"
        case .attention: "exclamationmark.circle.fill"
        case .neutral: "circle.dashed"
        }
    }

    private var color: Color {
        switch state {
        case .good: .green
        case .attention: .orange
        case .neutral: .secondary
        }
    }
}
