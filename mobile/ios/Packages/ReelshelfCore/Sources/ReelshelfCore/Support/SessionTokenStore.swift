import Foundation
import Security

/// Where the `rsa_…` app session token is kept.
public protocol SessionTokenStore: Sendable {
    func read() -> String?
    func write(_ token: String) throws
    func clear()
}

/// The token in the keychain, in the access group the app and its Share Extension share
/// (`$(AppIdentifierPrefix)app.reelshelf.ios`), readable after the phone's first unlock so background uploads can
/// finish.
public struct KeychainTokenStore: SessionTokenStore {
    public static let service = "app.reelshelf.ios.session"
    let accessGroup: String?
    let account = "app-session"

    /// `accessGroup` is nil when the app has no team prefix (unsigned builds); the item is then the app's own.
    public init(accessGroup: String?) {
        self.accessGroup = accessGroup
    }

    /// The shared group from the `AppIdentifierPrefix` Info.plist key, which the build fills in.
    public static func shared(bundle: Bundle = .main) -> KeychainTokenStore {
        let prefix = (bundle.object(forInfoDictionaryKey: "AppIdentifierPrefix") as? String) ?? ""
        let usable = !prefix.isEmpty && !prefix.contains("$(")
        return KeychainTokenStore(accessGroup: usable ? "\(prefix)\(AppGroup.mainBundleIdentifier)" : nil)
    }

    private func query(group: String?) -> [String: Any] {
        var query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: Self.service,
            kSecAttrAccount as String: account,
        ]
        if let group {
            query[kSecAttrAccessGroup as String] = group
        }
        return query
    }

    public func read() -> String? {
        for group in groups {
            var item = query(group: group)
            item[kSecReturnData as String] = true
            item[kSecMatchLimit as String] = kSecMatchLimitOne
            var result: CFTypeRef?
            if SecItemCopyMatching(item as CFDictionary, &result) == errSecSuccess,
               let data = result as? Data,
               let token = String(data: data, encoding: .utf8) {
                return token
            }
        }
        return nil
    }

    public func write(_ token: String) throws {
        clear()
        var lastStatus = errSecSuccess
        for group in groups {
            var item = query(group: group)
            item[kSecValueData as String] = Data(token.utf8)
            item[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
            lastStatus = SecItemAdd(item as CFDictionary, nil)
            if lastStatus == errSecSuccess {
                return
            }
        }
        throw KeychainError(status: lastStatus)
    }

    public func clear() {
        for group in groups {
            SecItemDelete(query(group: group) as CFDictionary)
        }
    }

    /// The shared group first, then none, for builds whose entitlements can't name it (`errSecMissingEntitlement`).
    private var groups: [String?] {
        accessGroup == nil ? [nil] : [accessGroup, nil]
    }
}

public struct KeychainError: Error, Equatable {
    public let status: OSStatus
}

/// A token kept in memory, for tests and previews.
public final class InMemoryTokenStore: SessionTokenStore, @unchecked Sendable {
    private let lock = NSLock()
    private var token: String?

    public init(token: String? = nil) {
        self.token = token
    }

    public func read() -> String? { lock.withLock { token } }
    public func write(_ token: String) throws { lock.withLock { self.token = token } }
    public func clear() { lock.withLock { token = nil } }
}
