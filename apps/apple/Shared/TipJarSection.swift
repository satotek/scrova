import StoreKit
import SwiftUI

/// About-screen section for optional tips. It renders nothing until the App
/// Store returns products, so builds distributed outside the store stay clean.
struct TipJarSection: View {
    private var tipJar = TipJar.shared

    var body: some View {
        Group {
            if !tipJar.products.isEmpty {
                Section {
                    ForEach(tipJar.products) { product in
                        row(for: product)
                    }
                } header: {
                    Text("Support Scrova")
                } footer: {
                    footer
                }
            }
        }
        .task {
            await tipJar.loadProducts()
        }
    }

    private func row(for product: Product) -> some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(product.displayName)
                if !product.description.isEmpty {
                    Text(product.description)
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
            }
            Spacer()
            if tipJar.status == .purchasing(product.id) {
                ProgressView()
                    .controlSize(.small)
            } else {
                Button(product.displayPrice) {
                    Task { await tipJar.purchase(product) }
                }
                .buttonStyle(.bordered)
                .disabled(isPurchasing)
            }
        }
    }

    @ViewBuilder
    private var footer: some View {
        switch tipJar.status {
        case .thanked:
            Text("Thank you for supporting Scrova!")
        case .failed:
            Text("The purchase could not be completed.")
        case .idle, .purchasing:
            Text("Tips are optional and unlock nothing. Scrova stays fully free either way.")
        }
    }

    private var isPurchasing: Bool {
        if case .purchasing = tipJar.status { return true }
        return false
    }
}
