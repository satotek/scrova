import SwiftUI

struct HistoryWindowView: View {
    @Bindable var model: AppModel

    var body: some View {
        NavigationStack {
            HistoryListView(
                pager: model.history,
                pendingCount: model.pendingCount,
                isSending: model.isSending,
                onSendNow: model.sendNow,
                failedCount: model.failedCount,
                onRetryFailed: model.retryFailed
            )
            .navigationTitle("History")
        }
        .frame(minWidth: 520, minHeight: 600)
        .onAppear {
            model.history.invalidate()
            Task { await model.history.loadInitialIfNeeded() }
        }
    }
}
