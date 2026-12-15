import Foundation
import MediaPlayer
import ScrovaKit

/// Reads play counts from the media library so Rust can queue the plays that
/// happened while Scrova was not running. Only library songs carry play counts;
/// streams outside the library are covered by `RecentlyPlayed` instead.
enum LibraryHistory {
    /// Plays older than this cannot be scrobbled anyway (Last.fm rejects them),
    /// so after the baseline there is no point in sending those songs.
    private static let lookback: TimeInterval = 15 * 24 * 60 * 60

    /// The first scan sends every song to record the baseline; later scans only
    /// send songs played since then, which keeps large libraries cheap.
    static func items(baselineAt: Date?, now: Date = Date()) -> [ScrovaKit.LibraryItem] {
        let since = baselineAt.map { max($0, now.addingTimeInterval(-lookback)) }
        return allSongs().compactMap { item in
            if let since {
                guard let lastPlayed = item.lastPlayedDate, lastPlayed >= since else { return nil }
            }
            guard let track = NowPlayingObserver.track(from: item), track.sourceTrackId != nil else {
                return nil
            }
            return ScrovaKit.LibraryItem(track: track, playCount: UInt64(item.playCount), lastPlayedAt: item.lastPlayedDate)
        }
    }

    /// Songs query results leave out Apple Music tracks that are only in a
    /// playlist, even a downloaded one, so plays from those playlists would
    /// never be recovered. Playlist members carry the same play statistics;
    /// merge them in, once per persistent ID.
    private static func allSongs() -> [MPMediaItem] {
        var seen = Set<MPMediaEntityPersistentID>()
        var songs: [MPMediaItem] = []
        let playlistItems = (MPMediaQuery.playlists().collections ?? []).flatMap(\.items)
        for item in (MPMediaQuery.songs().items ?? []) + playlistItems
        where item.mediaType.contains(.music) && seen.insert(item.persistentID).inserted {
            songs.append(item)
        }
        return songs
    }
}
