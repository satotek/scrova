import Foundation
import ScrovaKit
import SwiftUI

/// The saved scrobble timing. Stored in UserDefaults and handed to Rust at
/// launch; Rust owns the rule itself and clamps anything out of range.
enum ScrobbleTiming {
    private static let percentKey = "scrobblePercent"
    private static let capKey = "scrobbleCapAtFourMinutes"

    static let percentChoices: [UInt8] = Array(stride(
        from: ScrobbleRules.minPercent, through: ScrobbleRules.maxPercent, by: 10
    ))

    static func load(_ defaults: UserDefaults = .standard) -> ScrobbleRules {
        let fallback = ScrobbleRules.lastfmDefault
        let percent = (defaults.object(forKey: percentKey) as? Int).map { UInt8(clamping: $0) }
        let cap = defaults.object(forKey: capKey) as? Bool
        return ScrobbleRules(
            percent: percent ?? fallback.percent,
            capAtFourMinutes: cap ?? fallback.capAtFourMinutes
        )
    }

    static func save(_ rules: ScrobbleRules, _ defaults: UserDefaults = .standard) {
        defaults.set(Int(rules.percent), forKey: percentKey)
        defaults.set(rules.capAtFourMinutes, forKey: capKey)
    }
}

extension ScrobbleRules {
    /// Mirrors `ScrobbleRules::MIN_PERCENT` / `MAX_PERCENT` in scrova-core;
    /// UniFFI does not export associated constants.
    static let minPercent: UInt8 = 50
    static let maxPercent: UInt8 = 90
    static let lastfmDefault = ScrobbleRules(percent: minPercent, capAtFourMinutes: true)
}

/// Settings section for when a track counts. Shared by the macOS and iOS
/// settings so both explain the rule the same way.
struct ScrobbleTimingSection: View {
    @Binding var rules: ScrobbleRules

    var body: some View {
        Section {
            Picker("Scrobble after", selection: $rules.percent) {
                ForEach(ScrobbleTiming.percentChoices, id: \.self) { percent in
                    Text(percent == ScrobbleRules.minPercent
                        ? String(localized: "\(Int(percent))% (Last.fm default)")
                        : String(localized: "\(Int(percent))% of the track"))
                        .tag(percent)
                }
            }
            Toggle("Or after 4 minutes", isOn: $rules.capAtFourMinutes)
        } header: {
            Text("Scrobble timing").textCase(nil)
        } footer: {
            Text("Tracks of 30 seconds or less are never scrobbled. Plays recovered from history are sent as they are, since how much of them you heard is unknown.")
        }
    }
}
