import ScrovaKit
import SwiftUI

/// Shared About screen. Settings pushes it on iOS and wraps it in a
/// NavigationStack in the macOS Settings tab.
struct AboutView: View {
    @State private var coreVersionText = ""

    var body: some View {
        List {
            Section {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Scrova")
                        .font(.title2.weight(.semibold))
                    Text("Version \(version) (\(build))")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                    Text(coreVersionText.isEmpty ? "Core unavailable" : "Core \(coreVersionText)")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                .padding(.vertical, 4)

                Text("Scrova keeps your Last.fm profile up to date with the music you play.")
                    .font(.body)
                    .foregroundStyle(.secondary)
            }

            TipJarSection()

            Section {
                NavigationLink("Privacy policy") {
                    PrivacyPolicyView()
                }
                NavigationLink("Open-source licenses") {
                    LicensesView()
                }
            }

            // The Last.fm API terms ask for "powered by AudioScrobbler" credit
            // and a link back to Last.fm; the official badge files are no
            // longer published, so the credit is set as text.
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Powered by AudioScrobbler")
                        .font(.body.weight(.medium))
                    Text("Scrobbles are sent to Last.fm through the Last.fm API. Scrova is not affiliated with or endorsed by Last.fm.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
                .padding(.vertical, 2)
                Link("Visit Last.fm", destination: LastfmLinks.home)
            }
        }
        .navigationTitle("About Scrova")
        .task {
            coreVersionText = coreVersion()
        }
    }

    private var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "—"
    }

    private var build: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "—"
    }
}
