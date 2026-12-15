import Foundation
import StoreKit

/// Optional tips through consumable in-app purchases. A tip unlocks nothing,
/// so there is no entitlement to restore and nothing to verify on a server.
@MainActor
@Observable
final class TipJar {
    enum Status: Equatable {
        case idle
        case purchasing(Product.ID)
        case thanked
        case failed
    }

    static let shared = TipJar()

    /// Product IDs are unique across an App Store Connect account, and the
    /// macOS and iOS apps are separate records, so each app prefixes its own
    /// bundle identifier.
    static var productIDs: [Product.ID] {
        let prefix = Bundle.main.bundleIdentifier ?? "dev.satotek.scrova"
        return ["small", "medium", "large"].map { "\(prefix).tip.\($0)" }
    }

    private(set) var products: [Product] = []
    private(set) var status: Status = .idle
    private var updates: Task<Void, Never>?

    private init() {}

    /// Builds outside the App Store (GitHub releases, ad-hoc) get no products
    /// back, which hides the tip section instead of showing a broken one.
    func loadProducts() async {
        guard products.isEmpty else { return }
        do {
            products = try await Product.products(for: Self.productIDs)
                .sorted { $0.price < $1.price }
        } catch {
            products = []
        }
    }

    /// Transactions can arrive outside `purchase`, for example after Ask to
    /// Buy approval or an interrupted purchase. Unfinished ones are delivered
    /// again on every launch, so this runs from app start.
    func observeTransactions() {
        guard updates == nil else { return }
        updates = Task {
            for await result in Transaction.updates {
                await self.finish(result, thank: true)
            }
        }
    }

    func purchase(_ product: Product) async {
        status = .purchasing(product.id)
        do {
            switch try await product.purchase() {
            case .success(let result):
                await finish(result, thank: true)
            case .pending, .userCancelled:
                status = .idle
            @unknown default:
                status = .idle
            }
        } catch {
            status = .failed
        }
    }

    private func finish(_ result: VerificationResult<Transaction>, thank: Bool) async {
        guard case .verified(let transaction) = result else {
            status = .failed
            return
        }
        await transaction.finish()
        if thank { status = .thanked }
    }
}
