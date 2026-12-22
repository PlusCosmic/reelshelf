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
        let context = ReelshelfClientContext(
            clientHeader: AppInfo.clientHeader,
            token: { tokens.read() },
            onUpgradeRequired: onUpgradeRequired,
            onUnauthorized: onUnauthorized
        )
        #if DEBUG
        if let directory = Fixtures.directory,
           let client = try? Client.reelshelfFixtures(directory: directory, baseURL: AppInfo.siteURL, context: context) {
            return client
        }
        #endif
        return Client.reelshelf(baseURL: AppInfo.siteURL, context: context)
    }
}

#if DEBUG
/// Debug builds launched with `-fixtures` start signed in and answer every API call from sample data: the copy of
/// `mobile/fixtures` in the app, or the directory named after the flag (`-fixtures /path/to/fixtures.local`, which
/// the simulator can read straight from the Mac).
enum Fixtures {
    static let launchArgument = "-fixtures"
    static let token = "fixture"

    static let directory: URL? = {
        let arguments = ProcessInfo.processInfo.arguments
        guard let flag = arguments.firstIndex(of: launchArgument) else { return nil }
        let next = arguments.index(after: flag)
        if next < arguments.endIndex, arguments[next].hasPrefix("/") {
            return URL(fileURLWithPath: arguments[next], isDirectory: true)
        }

        return Bundle.main.url(forResource: "fixtures", withExtension: nil)
    }()

    /// `-fixtureBook apex-legends` opens the shelf with that book pulled out, for a screenshot nobody has to tap for.
    static let bookSlug: String? = {
        let arguments = ProcessInfo.processInfo.arguments
        guard directory != nil, let flag = arguments.firstIndex(of: "-fixtureBook") else { return nil }
        let next = arguments.index(after: flag)
        return next < arguments.endIndex ? arguments[next] : nil
    }()
}
#endif

/// A failed call, said plainly: the copy shown is the caller's; this only tells a 426 from the rest.
enum CallFailure: Error {
    case upgradeRequired
    case refused(status: Int)
    case unreachable

    init(_ error: any Error) {
        self = error.upgradeRequired != nil ? .upgradeRequired : .unreachable
    }
}
