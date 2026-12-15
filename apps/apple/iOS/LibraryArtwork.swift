import CoreGraphics
import MediaPlayer
import ScrovaKit

/// Looks up a cover in the media library for scrobbles whose artwork was never
/// seen live: plays recovered from history, and tracks that played while
/// Scrova was suspended in the background. Songs outside the library (pure
/// streams) are not found here.
enum LibraryArtwork {
    static func image(for track: ScrovaKit.Track, pixelSize: Int) -> CGImage? {
        guard MPMediaLibrary.authorizationStatus() == .authorized,
              let artwork = item(for: track)?.artwork
        else { return nil }
        let side = CGFloat(pixelSize)
        return artwork.image(at: CGSize(width: side, height: side))?.cgImage
    }

    private static func item(for track: ScrovaKit.Track) -> MPMediaItem? {
        // sourceTrackId is the persistent ID in hex (see NowPlayingObserver.hexID).
        if let hex = track.sourceTrackId, let id = UInt64(hex, radix: 16),
           let item = first(matching: NSNumber(value: id), property: MPMediaItemPropertyPersistentID) {
            return item
        }
        // Recovered MusicKit plays carry a catalog ID instead, so fall back to
        // metadata. Titles repeat across albums; prefer the same album.
        let query = MPMediaQuery.songs()
        query.addFilterPredicate(MPMediaPropertyPredicate(value: track.title, forProperty: MPMediaItemPropertyTitle))
        let candidates = (query.items ?? []).filter { same($0.artist, track.artist) }
        return candidates.first { same($0.albumTitle, track.album) } ?? candidates.first
    }

    private static func first(matching value: Any, property: String) -> MPMediaItem? {
        let query = MPMediaQuery.songs()
        query.addFilterPredicate(MPMediaPropertyPredicate(value: value, forProperty: property))
        return query.items?.first
    }

    private static func same(_ lhs: String?, _ rhs: String?) -> Bool {
        guard let lhs, let rhs else { return false }
        return lhs.trimmingCharacters(in: .whitespacesAndNewlines)
            .caseInsensitiveCompare(rhs.trimmingCharacters(in: .whitespacesAndNewlines)) == .orderedSame
    }
}
