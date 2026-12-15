import ScrovaKit
import SwiftUI

struct SettingsView: View {
    @Bindable var model: AppModel

    var body: some View {
        TabView {
            GeneralSettingsView(model: model)
                .tabItem { Label("General", systemImage: "gearshape") }

            LastfmSettingsView(model: model)
                .tabItem { Label("Last.fm", systemImage: "person.crop.circle") }

            NavigationStack {
                AboutView()
            }
            .tabItem { Label("About", systemImage: "info.circle") }
        }
        .frame(width: 520, height: 520)
    }
}

private struct GeneralSettingsView: View {
    @Bindable var model: AppModel

    var body: some View {
        Form {
            Section {
                Toggle(
                    "Launch at login",
                    isOn: Binding(
                        get: { model.launchesAtLogin },
                        set: { model.setLaunchesAtLogin($0) }
                    )
                )
            } footer: {
                Text("Scrova stays in the menu bar and keeps scrobbling while it is running.")
            }

            if let notice = model.loginItemNotice,
               model.loginItemRequested || model.launchesAtLogin {
                Section {
                    Text(notice)
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
            }

            ScrobbleTimingSection(rules: $model.scrobbleRules)
        }
        .formStyle(.grouped)
        .onAppear { model.refreshLoginItem() }
    }
}

private struct LastfmSettingsView: View {
    @Bindable var model: AppModel
    @State private var confirmSignOut = false

    var body: some View {
        Form {
            Section("Last.fm") {
                switch model.account {
                case .signedOut:
                    Button("Sign in to Last.fm", action: model.signIn)
                        .disabled(!ScrovaSetup.hasLastfmCredentials)
                    if !ScrovaSetup.hasLastfmCredentials {
                        Text(ScrovaSetup.missingCredentialsNotice)
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                    }
                case .awaitingApproval:
                    HStack(spacing: 10) {
                        ProgressView()
                        Text("Approve Scrova on Last.fm")
                    }
                    Button("Open approval page again", action: model.reopenApprovalPage)
                    Button("Cancel", role: .cancel, action: model.cancelSignIn)
                case .signedIn(let username):
                    if let profile = LastfmLinks.profile(username: username) {
                        Link(destination: profile) {
                            Label(username, systemImage: "person.crop.circle")
                        }
                    } else {
                        Label(username, systemImage: "person.crop.circle")
                    }
                    Button("Sign out", role: .destructive) {
                        confirmSignOut = true
                    }
                }
            }

            ListenBrainzSection(connection: model.listenBrainz)

            sendingSection
        }
        .formStyle(.grouped)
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
                    HStack(spacing: 6) {
                        Image(systemName: "exclamationmark.circle.fill")
                            .foregroundStyle(.orange)
                            .accessibilityHidden(true)
                        Text("\(model.failedCount)")
                            .monospacedDigit()
                    }
                }
                Button("Retry failed", action: model.retryFailed)
                    .disabled(model.isSending)
                    .help("Sends the scrobbles Last.fm rejected again")
            }
            if let failure = model.setupFailure {
                sendingProblem(failure)
            } else if !model.isOnline {
                // The queue waits and sends on reconnect, so offline reads as
                // status rather than as the error a failed send would report.
                if model.pendingCount > 0 || model.accountNotice != nil {
                    Label {
                        Text("Offline — sending will resume when you reconnect.")
                            .foregroundStyle(.secondary)
                    } icon: {
                        Image(systemName: "wifi.slash")
                            .foregroundStyle(.secondary)
                    }
                    .font(.footnote)
                }
            } else if let notice = model.accountNotice {
                sendingProblem(notice)
            }
        } header: {
            Text("Sending")
        } footer: {
            // Only while there is something to explain, so a healthy queue
            // keeps the section to its two plain rows.
            if model.failedCount > 0 {
                Text("Last.fm rejected these, usually because of missing or unusual track details. Retry sends them once more.")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }
        }
    }

    /// A problem the user has to act on, set apart from the footnotes.
    private func sendingProblem(_ message: String) -> some View {
        Label {
            Text(message)
                .fixedSize(horizontal: false, vertical: true)
        } icon: {
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundStyle(.orange)
        }
        .font(.footnote)
    }
}
