import ScrovaKit
import SwiftUI

/// Shared paged, day-grouped history. Both the iOS History tab and the macOS
/// history window use this view; only their surrounding navigation differs.
struct HistoryListView: View {
    @Bindable var pager: HistoryPager
    let pendingCount: UInt64
    let isSending: Bool
    let onSendNow: () -> Void
    // `var` with defaults so they stay optional in the memberwise init; a
    // caller without a retry action gets no failed banner.
    var failedCount: UInt64 = 0
    var onRetryFailed: (() -> Void)?

    @Environment(\.openURL) private var openURL
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize

    var body: some View {
        List {
            if showsFailedBanner || pendingCount > 0 {
                Section {
                    // Rejected plays first: they will not go out on their own.
                    if showsFailedBanner {
                        failedBanner
                    }
                    if pendingCount > 0 {
                        pendingBanner
                    }
                }
            }

            ForEach(sections) { section in
                Section {
                    ForEach(section.records, id: \.id) { record in
                        RecentScrobbleRow(record: record)
                            .contextMenu {
                                if case .submitted = record.status,
                                   let url = LastfmLinks.track(
                                       artist: record.track.artist,
                                       title: record.track.title
                                   ) {
                                    Button("Open on Last.fm") {
                                        openURL(url)
                                    }
                                }
                            }
                    }
                } header: {
                    Text(dayTitle(section.day))
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.primary)
                        .textCase(nil)
                        .accessibilityAddTraits(.isHeader)
                }
            }

            if pager.isLoading {
                HStack {
                    Spacer()
                    ProgressView()
                    Spacer()
                }
            } else if pager.hasNext {
                // Appearing at the bottom requests the next keyset page.
                Color.clear
                    .frame(height: 1)
                        .onAppear {
                        Task { await pager.loadNextPage() }
                    }
            }

            if let error = pager.error {
                Label {
                    Text(error)
                } icon: {
                    Image(systemName: "exclamationmark.triangle.fill")
                        .foregroundStyle(.orange)
                }
                .font(.footnote)
                .foregroundStyle(.secondary)
            }
        }
        #if os(iOS)
        .listStyle(.plain)
        #else
        .listStyle(.inset)
        #endif
        .refreshable { await pager.refresh() }
        .overlay {
            if pager.hasLoaded, pager.items.isEmpty, !pager.isLoading {
                emptyState
                    .allowsHitTesting(false)
            }
        }
        .task { await pager.loadInitialIfNeeded() }
    }

    private var showsFailedBanner: Bool {
        failedCount > 0 && onRetryFailed != nil
    }

    private var pendingBanner: some View {
        banner {
            Image(systemName: "arrow.up.circle.fill")
                .font(.title2)
                .foregroundStyle(.tint)
                .accessibilityHidden(true)
            Text("\(pendingCount) waiting to send")
                .font(.subheadline.weight(.medium))
                .monospacedDigit()
        } trailing: {
            if isSending {
                ProgressView()
                    .controlSize(.small)
            }
            bannerButton("Send now", action: onSendNow)
        }
    }

    @ViewBuilder
    private var failedBanner: some View {
        if let onRetryFailed {
            banner {
                Image(systemName: "exclamationmark.circle.fill")
                    .font(.title2)
                    .foregroundStyle(.orange)
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text("\(failedCount) not sent")
                        .font(.subheadline.weight(.medium))
                        .monospacedDigit()
                    Text("Last.fm rejected these.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                .accessibilityElement(children: .combine)
            } trailing: {
                bannerButton("Retry", action: onRetryFailed)
                    .accessibilityLabel("Retry failed scrobbles")
            }
        }
    }

    /// One banner row: status on the leading side, its action trailing. At
    /// accessibility text sizes the action drops below so neither truncates.
    private func banner<Leading: View, Trailing: View>(
        @ViewBuilder leading: () -> Leading,
        @ViewBuilder trailing: () -> Trailing
    ) -> some View {
        let stacked = dynamicTypeSize.isAccessibilitySize
        let layout = stacked
            ? AnyLayout(VStackLayout(alignment: .leading, spacing: 10))
            : AnyLayout(HStackLayout(spacing: 12))
        return layout {
            HStack(spacing: 12) {
                leading()
            }
            if !stacked {
                Spacer(minLength: 8)
            }
            HStack(spacing: 12) {
                trailing()
            }
        }
        .padding(.vertical, 2)
    }

    private func bannerButton(_ title: LocalizedStringKey, action: @escaping () -> Void) -> some View {
        Button(title, action: action)
            .buttonStyle(.bordered)
            #if os(macOS)
            .controlSize(.small)
            #endif
            .disabled(isSending)
    }

    private var emptyState: some View {
        ContentUnavailableView {
            Label("No history yet", systemImage: "clock")
        } description: {
            Text("Tracks appear here once you’ve listened to half of them, or four minutes.")
            if let error = pager.error {
                Text(error)
                    .font(.footnote)
            }
        }
    }

    private var sections: [DaySection] {
        let calendar = Calendar.current
        var sections: [DaySection] = []
        for record in pager.items {
            let day = calendar.startOfDay(for: record.startedAt)
            if sections.last?.day == day {
                sections[sections.count - 1].records.append(record)
            } else {
                sections.append(DaySection(day: day, records: [record]))
            }
        }
        return sections
    }

    private func dayTitle(_ day: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(day) { return String(localized: "Today") }
        if calendar.isDateInYesterday(day) { return String(localized: "Yesterday") }
        // The year only once it is no longer obvious.
        if calendar.isDate(day, equalTo: .now, toGranularity: .year) {
            return day.formatted(.dateTime.weekday(.wide).month(.abbreviated).day())
        }
        return day.formatted(.dateTime.weekday(.abbreviated).month(.abbreviated).day().year())
    }

    private struct DaySection: Identifiable {
        let day: Date
        var records: [ScrobbleRecord]
        var id: Date { day }
    }
}
