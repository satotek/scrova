import SwiftUI

struct HistoryView: View {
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
        .onAppear {
            model.history.invalidate()
            Task { await model.history.loadInitialIfNeeded() }
        }
    }
}
