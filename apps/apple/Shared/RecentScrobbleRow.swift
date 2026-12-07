import ScrovaKit
import SwiftUI

/// One entry of the local scrobble log, shown in full: long titles wrap
/// instead of truncating, since the log is where users check what counted.
/// Delivery status only appears when it needs attention.
struct RecentScrobbleRow: View {
    let record: ScrobbleRecord
    var artworkSize: CGFloat = 44
    var titleFont: Font = .callout.weight(.medium)
    var detailFont: Font = .caption
    /// Set where the row has to fit a fixed space (Now playing); the album is
    /// dropped and text truncates there, while the history keeps full text.
    var lineLimit: Int? = nil

    @State private var artwork: CGImage?

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            cover
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(record.track.title)
                    .font(titleFont)
                    .lineLimit(lineLimit)
                    .fixedSize(horizontal: false, vertical: lineLimit == nil)
                if !record.track.artist.isEmpty {
                    Text(record.track.artist)
                        .font(detailFont)
                        .foregroundStyle(.secondary)
                        .lineLimit(lineLimit)
                        .fixedSize(horizontal: false, vertical: lineLimit == nil)
                }
                if lineLimit == nil, let album = record.track.album, !album.isEmpty {
                    Text(album)
                        .font(detailFont)
                        .foregroundStyle(.secondary)
                        .lineLimit(lineLimit)
                        .fixedSize(horizontal: false, vertical: lineLimit == nil)
                }
                meta
                    .font(detailFont)
                    .padding(.top, 3)
            }
            Spacer(minLength: 0)
        }
        .accessibilityElement(children: .combine)
        .task(id: record.track) {
            artwork = await ArtworkCache.imageAsync(for: record.track)
        }
    }

    private var meta: some View {
        // The chip drops to its own line before the time gets truncated.
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 8) {
                timestamp
                if let status { StatusChip(status: status) }
            }
            VStack(alignment: .leading, spacing: 4) {
                timestamp
                if let status { StatusChip(status: status) }
            }
        }
    }

    private var timestamp: some View {
        HStack(spacing: 6) {
            Text(record.startedAt, format: .relative(presentation: .numeric, unitsStyle: .abbreviated))
            if record.timestampAccuracy == .estimated {
                Text("Time estimated")
            }
        }
        .foregroundStyle(.secondary)
    }

    private var cover: some View {
        let shape = RoundedRectangle(cornerRadius: artworkSize * 0.16, style: .continuous)
        return ZStack {
            shape.fill(.quaternary)
            if let artwork {
                Image(decorative: artwork, scale: 1)
                    .resizable()
                    .aspectRatio(contentMode: .fill)
            } else {
                Image(systemName: "music.note")
                    .font(.system(size: artworkSize * 0.36, weight: .medium))
                    .foregroundStyle(.tertiary)
            }
        }
        .frame(width: artworkSize, height: artworkSize)
        .clipShape(shape)
    }

    private var status: Status? {
        switch record.status {
        case .pending, .sending: Status(text: String(localized: "Waiting to send"), symbol: "clock", color: .secondary)
        case .submitted: nil
        case .ignored: Status(text: String(localized: "Ignored by Last.fm"), symbol: "nosign", color: .orange)
        case .failed: Status(text: String(localized: "Not sent"), symbol: "exclamationmark.circle.fill", color: .red)
        }
    }

    fileprivate struct Status {
        let text: String
        let symbol: String
        let color: Color
    }
}

/// A delivery state that needs attention. The colour sits on the symbol and a
/// faint fill; the word stays in the primary colour, because system orange and
/// red text fall short of readable contrast at caption size.
private struct StatusChip: View {
    let status: RecentScrobbleRow.Status

    var body: some View {
        HStack(spacing: 3) {
            Image(systemName: status.symbol)
                .foregroundStyle(status.color)
                .imageScale(.small)
                .accessibilityHidden(true)
            Text(status.text)
                .foregroundStyle(.primary)
        }
        .fontWeight(.medium)
        .lineLimit(1)
        .padding(.horizontal, 6)
        .padding(.vertical, 2)
        .background(status.color.opacity(0.14), in: Capsule())
    }
}
