import ScrovaKit
import SwiftUI

/// The track's timeline with a mark where it will scrobble.
///
/// The mark is placed from the engine's listening time, not from a fixed
/// fraction of the track: seeks and pauses are not listening, so after a
/// forward seek the mark moves ahead with the playhead.
struct ScrobbleMeter: View {
    let progress: SessionProgress
    var tint: Color?

    #if os(iOS)
    // A phone is read at arm's length while the music plays; the menu bar
    // popover sits right under the pointer and can stay finer.
    private let barHeight: CGFloat = 6
    private let markSize = CGSize(width: 4, height: 16)
    #else
    private let barHeight: CGFloat = 4
    private let markSize = CGSize(width: 3, height: 12)
    #endif

    var body: some View {
        // Observers report every few seconds; extrapolating between readings
        // keeps the playhead moving at the speed of the music.
        TimelineView(.periodic(from: .now, by: 1)) { context in
            let reading = Reading(progress: progress, at: context.date)
            VStack(alignment: .leading, spacing: 8) {
                if let duration = progress.track.duration, duration > 0 {
                    timeline(reading, duration: duration)
                }
                labels(reading)
                    .font(.caption)
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
            }
            // One element: VoiceOver otherwise reads two bare clock times and
            // a status with nothing tying them together.
            .accessibilityElement(children: .ignore)
            .accessibilityLabel("Scrobble progress")
            .accessibilityValue(accessibilityValue(reading))
        }
    }

    private var accent: Color { tint ?? .accentColor }

    private func timeline(_ reading: Reading, duration: TimeInterval) -> some View {
        GeometryReader { geometry in
            let width = geometry.size.width
            let x = { (time: TimeInterval) in width * min(max(time / duration, 0), 1) }
            ZStack(alignment: .leading) {
                Capsule().fill(.quaternary)
                    .frame(height: barHeight)
                // The played part takes the accent only once it has counted, so
                // the moment of scrobbling is visible on the bar itself.
                Capsule()
                    .fill(progress.scrobbled ? AnyShapeStyle(accent) : AnyShapeStyle(.secondary))
                    .frame(width: x(reading.position ?? 0), height: barHeight)
                if !progress.scrobbled, let mark = reading.scrobblePosition, mark <= duration {
                    Capsule()
                        .fill(accent)
                        .frame(width: markSize.width, height: markSize.height)
                        .offset(x: x(mark) - markSize.width / 2)
                }
            }
            .frame(maxHeight: .infinity)
        }
        .frame(height: markSize.height)
    }

    private func labels(_ reading: Reading) -> some View {
        // At large text sizes the status no longer fits between the two times;
        // it moves above them instead of truncating.
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 0) {
                Text(Self.clock(reading.position ?? 0))
                Spacer(minLength: 12)
                status(reading)
                Spacer(minLength: 12)
                Text(progress.track.duration.map(Self.clock) ?? "")
            }
            VStack(alignment: .leading, spacing: 4) {
                status(reading)
                HStack {
                    Text(Self.clock(reading.position ?? 0))
                    Spacer()
                    Text(progress.track.duration.map(Self.clock) ?? "")
                }
            }
        }
    }

    @ViewBuilder
    private func status(_ reading: Reading) -> some View {
        if progress.scrobbled {
            HStack(spacing: 4) {
                Image(systemName: "checkmark.circle.fill")
                    .foregroundStyle(accent)
                // The artwork tint can be a light colour; the word stays in the
                // primary colour so it keeps its contrast.
                Text("Scrobbled")
                    .foregroundStyle(.primary)
            }
            .fontWeight(.semibold)
        } else if let remaining = reading.remaining {
            Text("Scrobbles in \(Text(Self.clock(remaining)).foregroundStyle(.primary).fontWeight(.semibold))")
        } else if isTooShort {
            Text("Too short to scrobble")
        } else {
            Text("Can’t scrobble without a title and artist")
        }
    }

    private var isTooShort: Bool {
        progress.track.duration.map { $0 <= 30 } ?? false
    }

    private func accessibilityValue(_ reading: Reading) -> String {
        var parts: [String] = []
        if let position = reading.position {
            if let duration = progress.track.duration, duration > 0 {
                parts.append(String(localized: "\(Self.spoken(position)) of \(Self.spoken(duration))"))
            } else {
                parts.append(Self.spoken(position))
            }
        }
        if progress.scrobbled {
            parts.append(String(localized: "Scrobbled"))
        } else if let remaining = reading.remaining {
            parts.append(String(localized: "scrobbles in \(Self.spoken(remaining))"))
        } else if isTooShort {
            parts.append(String(localized: "Too short to scrobble"))
        } else {
            parts.append(String(localized: "Can’t scrobble without a title and artist"))
        }
        return parts.joined(separator: ", ")
    }

    static func clock(_ interval: TimeInterval) -> String {
        let seconds = max(0, Int(interval.rounded(.down)))
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }

    /// "1 minute, 5 seconds" rather than "1:05", which VoiceOver reads as a time of day.
    private static func spoken(_ interval: TimeInterval) -> String {
        let seconds = max(0, Int(interval.rounded(.down)))
        return Duration.seconds(seconds).formatted(.units(allowed: [.minutes, .seconds], width: .wide))
    }
}

/// The engine's last reading carried forward to `date`.
private struct Reading {
    var position: TimeInterval?
    /// Listening time still needed; `nil` when the track will not scrobble.
    var remaining: TimeInterval?
    /// Where the playhead will be when it scrobbles, if playback continues.
    var scrobblePosition: TimeInterval?

    init(progress: SessionProgress, at date: Date) {
        let elapsed = progress.state == .playing ? max(0, date.timeIntervalSince(progress.observedAt)) : 0
        let duration = progress.track.duration ?? .infinity
        position = progress.position.map { min($0 + elapsed, duration) }
        if let threshold = progress.threshold, !progress.scrobbled {
            let remaining = max(0, threshold - progress.played - elapsed)
            self.remaining = remaining
            scrobblePosition = position.map { $0 + remaining }
        }
    }
}
