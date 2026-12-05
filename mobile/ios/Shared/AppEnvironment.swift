import Foundation
import ReelshelfAPI
import ReelshelfCore

/// Facts about this build both targets read from their Info.plist.
enum AppInfo {
    /// `CFBundleShortVersionString`.
    static var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"
    }

    /// `ios/<version>`, sent as `X-Reelshelf-Client`.
    static var clientHeader: String { ReelshelfHeaders.clientValue(version: version) }

    /// The site (and API) origin, `ReelshelfSiteURL` in Info.plist.
    static var siteURL: URL {
        (Bundle.main.object(forInfoDictionaryKey: "ReelshelfSiteURL") as? String).flatMap(URL.init(string:))
            ?? URL(string: "https://reelshelf.app")!
    }

    static let termsURL = URL(string: "https://reelshelf.app/terms")!
    static let privacyURL = URL(string: "https://reelshelf.app/privacy")!
    static let appStoreURL = URL(string: "itms-apps://apps.apple.com/app/reelshelf")!
}

enum APIFactory {
    /// The generated client with the app session from `tokens`.
    static func client(
        tokens: any SessionTokenStore,
        onUpgradeRequired: @escaping @Sendable (String?) async -> Void = { _ in },
        onUnauthorized: @escaping @Sendable () async -> Void = {}
    ) -> Client {
        Client.reelshelf(
            baseURL: AppInfo.siteURL,
            context: ReelshelfClientContext(
                clientHeader: AppInfo.clientHeader,
                token: { tokens.read() },
                onUpgradeRequired: onUpgradeRequired,
                onUnauthorized: onUnauthorized
            )
        )
    }
}

/// A failed call, said plainly: the copy shown is the caller's; this only tells a 426 from the rest.
enum CallFailure: Error {
    case upgradeRequired
    case refused(status: Int)
    case unreachable

    init(_ error: any Error) {
        self = error.upgradeRequired != nil ? .upgradeRequired : .unreachable
    }
}
