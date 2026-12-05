import Foundation

/// Identifiers the app and its Share Extension share. Entitlements in `mobile/ios/App` and
/// `mobile/ios/ShareExtension` name the same values.
public enum AppGroup {
    public static let identifier = "group.app.reelshelf.ios"
    public static let mainBundleIdentifier = "app.reelshelf.ios"
    public static let shareExtensionBundleIdentifier = "app.reelshelf.ios.ShareExtension"

    /// The app's background upload session. The Share Extension runs its own (``shareUploadSessionIdentifier``),
    /// since two processes can't hold one background session at once; the app reconnects to either when iOS wakes
    /// it for their events.
    public static let uploadSessionIdentifier = "app.reelshelf.ios.uploads"
    public static let shareUploadSessionIdentifier = "app.reelshelf.ios.uploads.share"

    public static let uploadSessionIdentifiers: Set<String> = [uploadSessionIdentifier, shareUploadSessionIdentifier]

    /// The shared container, or a folder in Application Support when the entitlement is missing (unsigned
    /// simulator builds and tests).
    public static func containerURL(fileManager: FileManager = .default) -> URL {
        if let url = fileManager.containerURL(forSecurityApplicationGroupIdentifier: identifier) {
            return url
        }

        let fallback = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent(identifier, isDirectory: true)
        try? fileManager.createDirectory(at: fallback, withIntermediateDirectories: true)
        return fallback
    }

    /// Defaults both processes read: the last provider, recent books, the player's volume.
    public static func defaults() -> UserDefaults {
        UserDefaults(suiteName: identifier) ?? .standard
    }
}

/// Small settings kept on the phone and shared with the Share Extension.
public struct SharedPreferences: @unchecked Sendable {
    // UserDefaults is thread-safe; it just isn't marked Sendable.
    private let defaults: UserDefaults

    public init(defaults: UserDefaults = AppGroup.defaults()) {
        self.defaults = defaults
    }

    private enum Key {
        static let lastProvider = "signIn.lastProvider"
        static let recentBooks = "upload.recentBooks"
        static let appearance = "appearance.mode"
        static let colorScheme = "appearance.colorScheme"
        static let playerVolume = "player.volume"
        static let playerMuted = "player.muted"
    }

    /// The provider this phone last signed in with, for "Welcome back".
    public var lastProvider: SignInProvider? {
        get { defaults.string(forKey: Key.lastProvider).flatMap(SignInProvider.init(rawValue:)) }
        nonmutating set { defaults.set(newValue?.rawValue, forKey: Key.lastProvider) }
    }

    /// Books picked for uploads, most recent first.
    public var recentBookIDs: [String] {
        get { defaults.stringArray(forKey: Key.recentBooks) ?? [] }
        nonmutating set { defaults.set(Array(newValue.prefix(20)), forKey: Key.recentBooks) }
    }

    /// Moves a book to the front of ``recentBookIDs``.
    public func notePicked(bookID: String) {
        recentBookIDs = RecentBooks.noting(bookID, in: recentBookIDs)
    }

    public var appearance: ReelshelfAppearance {
        get { defaults.string(forKey: Key.appearance).flatMap(ReelshelfAppearance.init(rawValue:)) ?? .system }
        nonmutating set { defaults.set(newValue.rawValue, forKey: Key.appearance) }
    }

    /// The account's scheme as last seen, so the first frame after launch is already in it.
    public var colorScheme: ReelshelfColorScheme {
        get { ReelshelfColorScheme(apiValue: defaults.string(forKey: Key.colorScheme)) }
        nonmutating set { defaults.set(newValue.rawValue, forKey: Key.colorScheme) }
    }

    public var playerVolume: Float {
        get { defaults.object(forKey: Key.playerVolume) as? Float ?? 1 }
        nonmutating set { defaults.set(min(1, max(0, newValue)), forKey: Key.playerVolume) }
    }

    public var playerMuted: Bool {
        get { defaults.bool(forKey: Key.playerMuted) }
        nonmutating set { defaults.set(newValue, forKey: Key.playerMuted) }
    }

    /// Forgets everything tied to the account (on sign-out), keeping the last provider for "Welcome back".
    public func clearAccountState() {
        defaults.removeObject(forKey: Key.recentBooks)
        defaults.removeObject(forKey: Key.colorScheme)
    }
}

/// Orders books for the upload picker: most recently picked first, then the shelf's own order.
public enum RecentBooks {
    public static func noting(_ id: String, in recent: [String]) -> [String] {
        [id] + recent.filter { $0 != id }
    }

    /// `books` reordered so recently picked ones come first, most recent first.
    public static func ordered<Book>(_ books: [Book], recent: [String], id: (Book) -> String) -> [Book] {
        let rank = Dictionary(recent.enumerated().map { ($1, $0) }, uniquingKeysWith: { first, _ in first })
        return books.enumerated().sorted { lhs, rhs in
            let left = rank[id(lhs.element)] ?? Int.max
            let right = rank[id(rhs.element)] ?? Int.max
            return left != right ? left < right : lhs.offset < rhs.offset
        }.map(\.element)
    }

    /// The book an upload starts on: the one being viewed, else the last picked that's still on the shelf, else
    /// the first book.
    public static func defaultBook(current: String?, recent: [String], shelf: [String]) -> String? {
        if let current, shelf.contains(current) {
            return current
        }

        return recent.first(where: shelf.contains) ?? shelf.first
    }
}
