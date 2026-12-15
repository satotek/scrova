import Foundation
import Security

/// Last.fm session key and ListenBrainz token storage. Neither goes into
/// logs or error text; Rust receives them at launch and does not persist them.
enum KeychainStore {
    static let service = "dev.satotek.scrova.lastfm"
    private static let account = "session"
    private static let listenBrainzService = "dev.satotek.scrova.listenbrainz"
    private static let listenBrainzAccount = "token"

    enum KeychainError: Error {
        case unexpectedStatus(OSStatus)
        case invalidData
    }

    static func saveSessionKey(_ sessionKey: String) throws {
        try save(sessionKey, query: baseQuery)
    }

    static func loadSessionKey() throws -> String? {
        try load(query: baseQuery)
    }

    static func deleteSessionKey() throws {
        try delete(query: baseQuery)
    }

    static func saveListenBrainzToken(_ token: String) throws {
        try save(token, query: listenBrainzQuery)
    }

    static func loadListenBrainzToken() throws -> String? {
        try load(query: listenBrainzQuery)
    }

    static func deleteListenBrainzToken() throws {
        try delete(query: listenBrainzQuery)
    }

    private static func save(_ value: String, query: [String: Any]) throws {
        let data = Data(value.utf8)
        let attributes: [String: Any] = [
            kSecValueData as String: data,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
        ]
        let status = SecItemUpdate(query as CFDictionary, attributes as CFDictionary)
        if status == errSecItemNotFound {
            var add = query
            add[kSecValueData as String] = data
            add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
            let addStatus = SecItemAdd(add as CFDictionary, nil)
            guard addStatus == errSecSuccess else {
                throw KeychainError.unexpectedStatus(addStatus)
            }
            return
        }
        guard status == errSecSuccess else {
            throw KeychainError.unexpectedStatus(status)
        }
    }

    private static func load(query base: [String: Any]) throws -> String? {
        var query = base
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        if status == errSecItemNotFound {
            return nil
        }
        guard status == errSecSuccess else {
            throw KeychainError.unexpectedStatus(status)
        }
        guard let data = item as? Data, let key = String(data: data, encoding: .utf8) else {
            throw KeychainError.invalidData
        }
        return key
    }

    private static func delete(query: [String: Any]) throws {
        let status = SecItemDelete(query as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw KeychainError.unexpectedStatus(status)
        }
    }

    private static var baseQuery: [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
    }

    private static var listenBrainzQuery: [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: listenBrainzService,
            kSecAttrAccount as String: listenBrainzAccount,
        ]
    }
}
