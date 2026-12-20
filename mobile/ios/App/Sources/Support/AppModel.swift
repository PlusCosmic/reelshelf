import Foundation
import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// Where the app is: signed out, finishing sign-up, in the library, or too old to go on.
enum AppPhase: Equatable {
    case launching
    case signedOut
    case onboarding
    case signedIn
    case updateRequired(minimumVersion: String?)
}

/// The signed-in account and everything screens share: the API client, the user, the plan and the shelf.
@MainActor @Observable
final class AppModel {
    #if DEBUG
    static let shared = Fixtures.directory == nil ? AppModel() : AppModel(tokens: InMemoryTokenStore(token: Fixtures.token))
    #else
    static let shared = AppModel()
    #endif

    private(set) var phase: AppPhase = .launching
    private(set) var user: CurrentUser?
    private(set) var plan: AccountPlan?
    private(set) var books: [GameCategory] = []
    private(set) var libraryTotals: ClipLibraryTotals?
    private(set) var categoryTotals: [String: ClipCategoryTotals] = [:]
    var colorScheme: ReelshelfColorScheme
    var appearance: ReelshelfAppearance {
        didSet { preferences.appearance = appearance }
    }

    let tokens: any SessionTokenStore
    let preferences: SharedPreferences
    @ObservationIgnored let client: Client
    let uploads: UploadCenter

    init(tokens: any SessionTokenStore = KeychainTokenStore.shared(), preferences: SharedPreferences = SharedPreferences()) {
        self.tokens = tokens
        self.preferences = preferences
        colorScheme = preferences.colorScheme
        appearance = preferences.appearance
        uploads = UploadCenter()
        client = APIFactory.client(
            tokens: tokens,
            onUpgradeRequired: { minimum in
                await MainActor.run { AppModel.shared.phase = .updateRequired(minimumVersion: minimum) }
            },
            onUnauthorized: {
                await MainActor.run { AppModel.shared.sessionEnded() }
            }
        )
        uploads.attach(client: client)
    }

    /// First launch work: decide where to start and pick up any uploads.
    func start() async {
        guard phase == .launching else { return }
        guard tokens.read() != nil else {
            phase = .signedOut
            return
        }

        await loadUser()
        await uploads.start()
    }

    func cameToForeground() async {
        guard phase == .signedIn || phase == .onboarding else { return }
        await uploads.resumeOnForeground()
        await refreshPlan()
    }

    /// A new app session from sign-in.
    func signedIn(token: String, provider: SignInProvider) async throws {
        try tokens.write(token)
        preferences.lastProvider = provider
        await loadUser()
        await uploads.start()
    }

    func loadUser() async {
        do {
            let me = try await client.getMe().ok.body.json
            apply(user: me)
            await refreshShelf()
            await refreshPlan()
        } catch {
            if error.upgradeRequired != nil { return }
            // Offline: carry on with what the phone has; the screens say what didn't load.
            if phase == .launching { phase = .signedIn }
        }
    }

    func apply(user: CurrentUser) {
        self.user = user
        let scheme = ReelshelfColorScheme(apiValue: user.colorScheme)
        colorScheme = scheme
        preferences.colorScheme = scheme
        if case .updateRequired = phase { return }
        phase = user.needsUsername || user.needsOnboarding ? .onboarding : .signedIn
    }

    func refreshShelf() async {
        if let library = try? await client.getClipLibrary().ok.body.json {
            books = library.categories
            libraryTotals = library.totals
            categoryTotals = Dictionary(uniqueKeysWithValues: library.categoryTotals.map { ($0.gameCategoryId, $0) })
        }
    }

    func totals(for bookID: String) -> ClipCategoryTotals? {
        categoryTotals[bookID]
    }

    func bookName(for clip: Clip) -> String? {
        books.first { $0.id == clip.gameCategoryId || $0.slug == clip.categorySlug }?.name
    }

    func refreshPlan() async {
        if let plan = try? await client.getMyPlan().ok.body.json {
            self.plan = plan
        }
    }

    func added(book: GameCategory) {
        if !books.contains(where: { $0.id == book.id }) {
            books.append(book)
        }
    }

    /// Settings → Appearance: shown at once, then saved to the account.
    func setColorScheme(_ scheme: ReelshelfColorScheme) async -> Bool {
        let previous = colorScheme
        colorScheme = scheme
        preferences.colorScheme = scheme
        do {
            _ = try await client.setMyColorScheme(body: .json(.init(colorScheme: scheme.rawValue))).noContent
            return true
        } catch {
            colorScheme = previous
            preferences.colorScheme = previous
            return false
        }
    }

    /// Sign out: revokes this app session, then forgets it and everything cached for the account.
    func signOut() async {
        _ = try? await client.signOutCurrentAppSession()
        sessionEnded()
    }

    /// The account is gone (deleted, or the session revoked elsewhere): back to sign-in.
    func sessionEnded() {
        guard phase != .signedOut else { return }
        tokens.clear()
        preferences.clearAccountState()
        uploads.signedOut()
        user = nil
        plan = nil
        books = []
        libraryTotals = nil
        categoryTotals = [:]
        colorScheme = .default
        phase = .signedOut
    }
}
