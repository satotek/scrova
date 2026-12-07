import ScrovaKit
import SwiftUI

struct MenuContentView: View {
    @Bindable var model: AppModel

    /// The menu is a glance, not the history view.
    private static let recentLimit = 10
    private static let recentMaxHeight: CGFloat = 340

    @State private var recentHeight: CGFloat = 0

    @Environment(\.openWindow) private var openWindow

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if model.automationDenied {
                permissionNotice
                    .padding(16)
                Divider()
            }
            nowPlaying
                .padding(16)
            Divider()
            recent
                .padding(.horizontal, 16)
                .padding(.vertical, 12)
            Divider()
            footer
                .padding(.horizontal, 16)
                .padding(.vertical, 10)
        }
        .frame(width: 320, alignment: .leading)
        .onAppear { model.refreshLoginItem() }
    }

    // MARK: Now playing

    private var permissionNotice: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Scrova can’t see Music yet")
                .font(.headline)
            Text("Allow Scrova to control Music in System Settings so it can read what is playing.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Button("Open Automation Settings", action: model.openAutomationSettings)
        }
    }

    private var nowPlaying: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .center, spacing: 12) {
                artwork
                VStack(alignment: .leading, spacing: 2) {
                    if let track = model.currentTrack {
                        Text(track.title)
                            .font(.system(size: 15, weight: .semibold))
                            .lineLimit(2)
                            .fixedSize(horizontal: false, vertical: true)
                        if !track.artist.isEmpty {
                            Text(track.artist)
                                .font(.callout)
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                        if let album = track.album, !album.isEmpty {
                            Text(album)
                                .font(.caption)
                                .foregroundStyle(.tertiary)
                                .lineLimit(1)
                        }
                    } else {
                        Text("Nothing playing")
                            .font(.system(size: 15, weight: .semibold))
                            .foregroundStyle(.secondary)
                        Text("Play something in Music and it shows up here.")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
            if let progress = model.progress, model.currentTrack != nil {
                ScrobbleMeter(progress: progress, tint: model.tint)
            }
            if let readFailure = model.readFailure {
                Text(readFailure)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var artwork: some View {
        let isPaused = model.playbackState == .paused
        return ZStack {
            RoundedRectangle(cornerRadius: 8)
                .fill(.quaternary)
            if let image = model.artwork, model.currentTrack != nil {
                Image(nsImage: image)
                    .resizable()
                    .aspectRatio(contentMode: .fill)
            } else {
                Image(systemName: "music.note")
                    .font(.system(size: 22))
                    .foregroundStyle(.tertiary)
            }
        }
        .frame(width: 64, height: 64)
        .clipShape(RoundedRectangle(cornerRadius: 8))
        .overlay {
            // A dimmed cover reads as "paused" at a glance, without another label.
            if isPaused, model.currentTrack != nil {
                RoundedRectangle(cornerRadius: 8)
                    .fill(.black.opacity(0.45))
                Image(systemName: "pause.fill")
                    .font(.system(size: 18))
                    .foregroundStyle(.white)
            }
        }
        .accessibilityLabel(isPaused ? "Paused" : "")
    }

    // MARK: Recent

    private var recent: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .firstTextBaseline) {
                Text("Recent scrobbles")
                Spacer()
                queueStatus
            }
            .font(.caption)
            .foregroundStyle(.secondary)

            if model.failedCount > 0 {
                failedRow
            }

            if model.recentScrobbles.isEmpty {
                Text("Tracks appear here once you’ve listened to half of them, or four minutes.")
                    .font(.caption)
                    .foregroundStyle(.tertiary)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                // Wrapped titles make rows tall; the menu must not outgrow the
                // screen. A ScrollView has no height of its own inside the
                // self-sizing menu window, so it is sized from its content.
                ScrollView {
                    VStack(spacing: 6) {
                        ForEach(Array(model.recentScrobbles.prefix(Self.recentLimit).enumerated()), id: \.offset) { _, record in
                            RecentScrobbleRow(record: record)
                                .padding(10)
                                .background(.quinary, in: RoundedRectangle(cornerRadius: 10))
                        }
                    }
                    .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { recentHeight = $0 }
                }
                .scrollBounceBehavior(.basedOnSize)
                .frame(height: min(recentHeight, Self.recentMaxHeight))
            }

            Button("Show all history") {
                openWindow(id: "history")
            }
            .buttonStyle(.plain)
            .font(.caption)
        }
    }

    @ViewBuilder
    private var queueStatus: some View {
        if model.pendingCount > 0 {
            if model.isOnline {
                Text("\(model.pendingCount) waiting to send")
                    .monospacedDigit()
            } else {
                // Offline is status, not a fault: the queue is durable and sends
                // on reconnect, so it stays as quiet as the count it qualifies.
                Label("\(model.pendingCount) waiting · offline", systemImage: "wifi.slash")
                    .monospacedDigit()
                    .help("Offline — sending will resume when you reconnect.")
            }
        }
    }

    /// Rejected plays will not go out on their own, so unlike the waiting
    /// count they get a row of their own with the one action that helps.
    private var failedRow: some View {
        HStack(spacing: 8) {
            Image(systemName: "exclamationmark.circle.fill")
                .foregroundStyle(.orange)
                .accessibilityHidden(true)
            Text("\(model.failedCount) not sent")
                .monospacedDigit()
            Spacer(minLength: 8)
            Button("Retry", action: model.retryFailed)
                .controlSize(.small)
                .disabled(model.isSending)
                .accessibilityLabel("Retry failed scrobbles")
        }
        .font(.caption)
        .padding(.leading, 10)
        .padding(.trailing, 6)
        .padding(.vertical, 5)
        .background(.orange.opacity(0.12), in: RoundedRectangle(cornerRadius: 8))
        .help("Last.fm rejected these, usually because of missing or unusual track details.")
    }

    // MARK: Account and settings

    private var footer: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(notices, id: \.self) { notice in
                noticeText(notice)
            }
            if let accountNotice = model.accountNotice {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    noticeText(accountNotice)
                    Spacer(minLength: 4)
                    Button(action: model.dismissAccountNotice) {
                        Image(systemName: "xmark")
                            .font(.caption2.weight(.semibold))
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Dismiss")
                    .help("Dismiss")
                }
            }
            HStack(spacing: 8) {
                account
                Spacer(minLength: 8)
                settingsMenu
            }
        }
    }

    @ViewBuilder
    private var account: some View {
        // Account details and sign-out live in Settings; the menu only offers
        // the one action that makes sense before there is an account.
        if case .signedOut = model.account {
            Button("Sign in to Last.fm", action: model.signIn)
                .buttonStyle(.borderedProminent)
                .disabled(!ScrovaSetup.hasLastfmCredentials)
        }
    }

    private var settingsMenu: some View {
        Menu {
            SettingsLink {
                Text("Settings…")
            }
            .keyboardShortcut(",", modifiers: .command)
            Divider()
            Button("Quit Scrova", action: model.quit)
                .keyboardShortcut("q")
        } label: {
            Image(systemName: "ellipsis.circle")
                .font(.system(size: 15))
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .accessibilityLabel("Settings")
    }

    private func noticeText(_ notice: String) -> some View {
        Text(notice)
            .font(.caption)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    /// Notices the user cannot wave away; the account notice is shown apart
    /// from these with a dismiss button.
    private var notices: [String] {
        var notices: [String] = []
        if let setupFailure = model.setupFailure { notices.append(setupFailure) }
        if case .signedOut = model.account, !ScrovaSetup.hasLastfmCredentials {
            notices.append(ScrovaSetup.missingCredentialsNotice)
        }
        if let loginItemNotice = model.loginItemNotice, model.loginItemRequested || model.launchesAtLogin {
            notices.append(loginItemNotice)
        }
        return notices
    }
}
