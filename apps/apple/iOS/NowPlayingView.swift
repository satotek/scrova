import ScrovaKit
import SwiftUI
import UIKit

struct NowPlayingView: View {
    @Bindable var model: AppModel
    let openSettings: () -> Void
    let openHistory: () -> Void

    @Environment(\.openURL) private var openURL
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// The failed count the user waved away; the card returns once it changes.
    @State private var dismissedFailedCount: UInt64 = 0

    var body: some View {
        NavigationStack {
            Group {
                if dynamicTypeSize.isAccessibilitySize {
                    accessibleLayout
                } else {
                    glanceLayout
                }
            }
            .navigationTitle("Now playing")
            .navigationBarTitleDisplayMode(.inline)
        }
    }

    /// A fixed layout: this is the screen people glance at while listening,
    /// so everything fits at once and the artwork gives way to the text
    /// instead of pushing it off screen.
    private var glanceLayout: some View {
        VStack(alignment: .leading, spacing: 16) {
            if model.libraryDenied {
                permissionCard
            } else {
                statusNotice
                if model.currentTrack != nil {
                    nowPlaying
                } else {
                    nothingPlaying
                }
            }
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
        .padding(.bottom, 16)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }

    /// At accessibility text sizes nothing fits on one screen, and a fixed
    /// layout would squeeze text into ellipses and push the top under the
    /// navigation bar. Everything takes its natural height and scrolls; the
    /// scroll view keeps the tab bar's inset, so the end is always reachable.
    private var accessibleLayout: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 20) {
                if model.libraryDenied {
                    permissionCard
                } else {
                    statusNotice
                    if model.currentTrack != nil {
                        accessibleNowPlaying
                    } else {
                        nothingPlaying
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .contentMargins(.horizontal, 20, for: .scrollContent)
        .contentMargins(.top, 8, for: .scrollContent)
        .contentMargins(.bottom, 24, for: .scrollContent)
        .scrollBounceBehavior(.basedOnSize)
    }

    // MARK: Last scrobbled

    @ViewBuilder
    private var latest: some View {
        if let record = model.recentScrobbles.first {
            lastScrobbled(record)
        }
    }

    private func lastScrobbled(_ record: ScrobbleRecord) -> some View {
        let shape = RoundedRectangle(cornerRadius: 14, style: .continuous)
        return Button(action: openHistory) {
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    Text("Last scrobbled")
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Spacer()
                    Image(systemName: "chevron.right")
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(.tertiary)
                        .accessibilityHidden(true)
                }
                RecentScrobbleRow(
                    record: record,
                    artworkSize: 40,
                    titleFont: .body.weight(.medium),
                    detailFont: .caption,
                    lineLimit: 1
                )
            }
            .padding(14)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Color(.secondarySystemBackground), in: shape)
            .contentShape(shape)
        }
        .buttonStyle(.plain)
        .accessibilityHint("Shows your history")
    }

    // MARK: Notices

    private var permissionCard: some View {
        VStack(spacing: 16) {
            Spacer(minLength: 0)
            Image(systemName: "hand.raised.fill")
                .font(.system(size: 28, weight: .semibold))
                .foregroundStyle(.orange)
                .frame(width: 64, height: 64)
                .background(.orange.opacity(0.14), in: Circle())
                .accessibilityHidden(true)
            VStack(spacing: 8) {
                Text("Scrova can’t see Music yet")
                    .font(.title3.weight(.semibold))
                Text("Allow access to Apple Music and your media library in Settings so Scrova can read what is playing.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            .multilineTextAlignment(.center)
            .accessibilityElement(children: .combine)
            Button("Open Settings", action: openAppSettings)
                .buttonStyle(.borderedProminent)
                .controlSize(.large)
                .padding(.top, 4)
            Spacer(minLength: 0)
        }
        .frame(maxWidth: 360)
        .frame(maxWidth: .infinity)
    }

    private enum Notice {
        case setupFailure(String)
        case signedOut(reason: String?)
        case problem(String)
        case notSent(UInt64)
    }

    /// At most one card, the most pressing first, so a bad moment never
    /// stacks notices on top of the artwork. Offline is left out on purpose:
    /// the queue waits and sends on reconnect, so it is not a problem to fix.
    private var notice: Notice? {
        if let failure = model.setupFailure {
            return .setupFailure(failure)
        }
        if case .signedOut = model.account {
            return .signedOut(reason: model.accountNotice)
        }
        // Offline, the notice is almost always the failed flush itself.
        if model.isOnline, let message = model.accountNotice {
            return .problem(message)
        }
        if model.failedCount > 0, model.failedCount != dismissedFailedCount {
            return .notSent(model.failedCount)
        }
        return nil
    }

    @ViewBuilder
    private var statusNotice: some View {
        switch notice {
        case .setupFailure(let message):
            NoticeCard(
                symbol: "exclamationmark.octagon.fill",
                color: .red,
                title: String(localized: "Scrova couldn’t start"),
                message: message
            )
        case .signedOut(let reason):
            NoticeCard(
                symbol: "person.crop.circle.badge.exclamationmark",
                color: .orange,
                title: String(localized: "Not signed in"),
                message: reason ?? String(localized: "Sign in to Last.fm in Settings to send scrobbles."),
                action: openSettings
            )
        case .problem(let message):
            NoticeCard(
                symbol: "exclamationmark.triangle.fill",
                color: .orange,
                title: nil,
                message: message,
                action: openSettings,
                onDismiss: model.dismissAccountNotice
            )
        case .notSent(let count):
            NoticeCard(
                symbol: "exclamationmark.arrow.triangle.2.circlepath",
                color: .orange,
                title: String(localized: "\(count) not sent to Last.fm"),
                message: String(localized: "Last.fm rejected them. You can retry in Settings."),
                action: openSettings,
                onDismiss: { dismissedFailedCount = count }
            )
        case nil:
            EmptyView()
        }
    }

    // MARK: Nothing playing

    private var nothingPlaying: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 0)
            VStack(spacing: 18) {
                MeterGlyph()
                    .frame(width: 56, height: 56)
                    .accessibilityHidden(true)
                VStack(spacing: 6) {
                    Text("Nothing playing")
                        .font(.title3.weight(.semibold))
                    Text("Play something in Music, then come back. Scrova follows along while it is open.")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                .multilineTextAlignment(.center)
                .accessibilityElement(children: .combine)
            }
            .frame(maxWidth: 340)
            // At accessibility sizes the card alone would fill the screen
            // under the empty state; History is a tab away.
            if !dynamicTypeSize.isAccessibilitySize {
                Spacer(minLength: 24)
                latest
            }
        }
        .frame(maxWidth: 640)
        .frame(maxWidth: .infinity)
    }

    // MARK: Now playing

    private var nowPlaying: some View {
        GeometryReader { proxy in
            // Side by side when the space is clearly wider than tall (iPad in
            // landscape): stacked, the square artwork would leave the text a
            // sliver at the bottom.
            if proxy.size.width > proxy.size.height * 1.2 {
                HStack(alignment: .center, spacing: 32) {
                    artwork
                    // The last scrobble follows the meter in the same column,
                    // rather than stretching across the bottom under both.
                    VStack(alignment: .leading, spacing: 20) {
                        trackText
                        meter
                        // An iPhone on its side has no height to spare; there
                        // the card would be cut off, and History is a tap away.
                        if proxy.size.height >= 320 {
                            latest
                                .padding(.top, 8)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                VStack(alignment: .leading, spacing: 20) {
                    artwork
                        .frame(maxWidth: .infinity)
                        .padding(.bottom, 4)
                    trackText
                        .layoutPriority(1)
                    meter
                        .layoutPriority(1)
                    // Lowest priority, so leftover height lands here rather
                    // than around the artwork, keeping it with its text.
                    Spacer(minLength: 0)
                        .layoutPriority(-1)
                    latest
                        .layoutPriority(1)
                }
                .frame(maxHeight: .infinity, alignment: .top)
                // A full-width square on an iPad in portrait would be larger
                // than the text it belongs to warrants.
                .frame(maxWidth: 640)
                .frame(maxWidth: .infinity)
            }
        }
    }

    /// Stacked in one scrolling column. The artwork is capped instead of
    /// spanning the width: at these sizes the words are what people read, and
    /// a full-width square would push them a screen away.
    private var accessibleNowPlaying: some View {
        VStack(alignment: .leading, spacing: 20) {
            artwork
                .frame(maxWidth: 240)
                .padding(.bottom, 4)
            trackText
            meter
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private var trackText: some View {
        if let track = model.currentTrack {
            // The glance layout caps lines so the artwork keeps its room; the
            // accessible layout scrolls, so the full names can wrap.
            let wraps = dynamicTypeSize.isAccessibilitySize
            VStack(alignment: .leading, spacing: 4) {
                Text(track.title)
                    .font(.title2.weight(.bold))
                    .lineLimit(wraps ? nil : 2)
                if !track.artist.isEmpty {
                    Text(track.artist)
                        .font(.title3)
                        .foregroundStyle(.secondary)
                        .lineLimit(wraps ? nil : 1)
                }
                if let album = track.album, !album.isEmpty {
                    Text(album)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(wraps ? nil : 1)
                }
            }
            .accessibilityElement(children: .combine)
        }
    }

    @ViewBuilder
    private var meter: some View {
        if let progress = model.progress, model.currentTrack != nil {
            ScrobbleMeter(progress: progress, tint: model.tint)
        }
    }

    private var artwork: some View {
        let isPaused = model.playbackState == .paused && model.currentTrack != nil
        let shape = RoundedRectangle(cornerRadius: 16, style: .continuous)
        return Color.clear
            .aspectRatio(1, contentMode: .fit)
            .background {
                ZStack {
                    Rectangle().fill(.quaternary)
                    if let image = model.artwork, model.currentTrack != nil {
                        Image(uiImage: image)
                            .resizable()
                            .aspectRatio(contentMode: .fill)
                    } else {
                        Image(systemName: "music.note")
                            .font(.system(size: 44, weight: .medium))
                            .foregroundStyle(.tertiary)
                    }
                }
            }
            .clipShape(shape)
            .overlay {
                if isPaused {
                    ZStack {
                        shape.fill(.black.opacity(0.35))
                        Image(systemName: "pause.fill")
                            .font(.system(size: 24, weight: .semibold))
                            .foregroundStyle(.white)
                            .frame(width: 60, height: 60)
                            .background(.ultraThinMaterial, in: Circle())
                            .environment(\.colorScheme, .dark)
                    }
                    .transition(.opacity)
                }
            }
            .shadow(color: .black.opacity(isPaused ? 0.08 : 0.18), radius: 16, y: 8)
            // Paused artwork settles back a little, the way a record player's
            // platter slows; the dimmed cover alone is enough with Reduce Motion.
            .scaleEffect(isPaused && !reduceMotion ? 0.94 : 1)
            .animation(reduceMotion ? nil : .spring(duration: 0.35), value: isPaused)
            // The cover itself only repeats the track text below it; the
            // paused state is the one thing it adds.
            .accessibilityElement()
            .accessibilityLabel("Paused")
            .accessibilityHidden(!isPaused)
    }

    private func openAppSettings() {
        guard let url = URL(string: UIApplication.openSettingsURLString) else { return }
        openURL(url)
    }
}

/// A compact problem card above the now-playing content. The body opens
/// Settings when there is something to do there; the close button is its own
/// target beside it, so the two never nest.
private struct NoticeCard: View {
    let symbol: String
    let color: Color
    let title: String?
    let message: String
    var action: (() -> Void)?
    var onDismiss: (() -> Void)?

    @Environment(\.dynamicTypeSize) private var dynamicTypeSize

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 14, style: .continuous)
        HStack(spacing: 0) {
            if let action {
                Button(action: action) {
                    content(opensSettings: true)
                }
                .buttonStyle(.plain)
                .accessibilityHint("Opens Settings")
            } else {
                content(opensSettings: false)
                    .accessibilityElement(children: .combine)
            }
            if let onDismiss {
                Button(action: onDismiss) {
                    Image(systemName: "xmark")
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(.secondary)
                        .frame(width: 44, height: 44)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Dismiss")
            }
        }
        .padding(.trailing, onDismiss == nil ? 0 : 2)
        .background(Color(.secondarySystemBackground), in: shape)
    }

    private func content(opensSettings: Bool) -> some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .font(.title3)
                .symbolRenderingMode(.hierarchical)
                .foregroundStyle(color)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                if let title {
                    Text(title)
                        .font(.subheadline.weight(.semibold))
                        .monospacedDigit()
                }
                // Capped so a long error cannot push the artwork away; the full
                // text is in Settings and VoiceOver reads it untruncated. At
                // accessibility sizes the screen scrolls, so nothing is pushed
                // away and three lines would hold only a few words.
                Text(message)
                    .font(title == nil ? .subheadline : .footnote)
                    .foregroundStyle(title == nil ? .primary : .secondary)
                    .lineLimit(dynamicTypeSize.isAccessibilitySize ? nil : 3)
            }
            Spacer(minLength: 0)
            if opensSettings {
                Image(systemName: "chevron.right")
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(.tertiary)
                    .accessibilityHidden(true)
            }
        }
        .padding(.leading, 14)
        .padding(.trailing, onDismiss == nil ? 14 : 4)
        .padding(.vertical, 10)
        .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
        .contentShape(Rectangle())
    }
}

/// The app's mark in miniature: a timeline ring, half listened, with the
/// point where a play counts. Stands in for artwork when nothing plays.
private struct MeterGlyph: View {
    var body: some View {
        GeometryReader { geometry in
            let side = min(geometry.size.width, geometry.size.height)
            let line = side * 0.13
            ZStack {
                Circle()
                    .stroke(.quaternary, lineWidth: line)
                Circle()
                    .trim(from: 0, to: 0.5)
                    .stroke(.secondary, style: StrokeStyle(lineWidth: line, lineCap: .round))
                    .rotationEffect(.degrees(-90))
                Capsule()
                    .fill(.primary)
                    .frame(width: line * 0.75, height: line * 2.2)
                    // The ring's centreline sits half a stroke inside the frame.
                    .offset(y: (side - line) / 2)
            }
            .padding(line / 2)
            .frame(width: side, height: side)
        }
    }
}
