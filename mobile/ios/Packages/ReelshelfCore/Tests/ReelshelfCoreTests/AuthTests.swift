import Foundation
import Testing
@testable import ReelshelfCore

@Suite struct AuthTests {
    /// RFC 7636 appendix B.
    @Test func challengeIsS256() {
        let pkce = PKCE(verifier: "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")
        #expect(pkce.challenge == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM")
    }

    /// The API accepts verifiers and challenges of 43 to 128 base64url characters.
    @Test func generatedSecretsAreTheRightShape() {
        let allowed = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_")
        let pkce = PKCE.generate()
        #expect(pkce.verifier.count == 43)
        #expect(pkce.challenge.count == 43)
        #expect(pkce.verifier.unicodeScalars.allSatisfy(allowed.contains))
        #expect(PKCE.generate() != pkce)
    }

    /// `AppSessionCodes.AppleNonceClaim`: lowercase hex SHA-256 of the raw nonce's UTF-8.
    @Test func appleNonceHashIsLowercaseHex() {
        let nonce = AppleNonce(raw: "abc")
        #expect(nonce.hashed == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
        let generated = AppleNonce.generate()
        #expect(generated.raw.count == 43)
        #expect(generated.hashed.count == 64)
        #expect(generated.hashed == generated.hashed.lowercased())
    }

    @Test func signInURLCarriesClientChallengeAndIntent() throws {
        let request = AppSignInRequest(provider: .twitch, intent: .link, pkce: PKCE(verifier: String(repeating: "a", count: 43)))
        let url = request.url(site: URL(string: "https://reelshelf.app")!)
        let components = try #require(URLComponents(url: url, resolvingAgainstBaseURL: false))
        #expect(components.path == "/auth/twitch/login")
        #expect(components.queryItems?.first { $0.name == "client" }?.value == "ios")
        #expect(components.queryItems?.first { $0.name == "intent" }?.value == "link")
        #expect(components.queryItems?.first { $0.name == "code_challenge" }?.value == request.pkce.challenge)
    }

    @Test func readsTheCallback() {
        #expect(AppSignInCallback(url: URL(string: "https://reelshelf.app/auth/app/callback?code=abc")!) == .code("abc"))
        #expect(AppSignInCallback(url: URL(string: "https://reelshelf.app/auth/app/callback?error=provider_failed")!) == .error("provider_failed"))
        #expect(AppSignInCallback(url: URL(string: "https://reelshelf.app/share/abc")!) == nil)
        #expect(AppSignInCallback(url: URL(string: "https://reelshelf.app/auth/app/callback")!) == nil)
    }

    @Test func mapsAPIErrors() {
        #expect(AppAuthFailure(code: "mobile_app_unavailable") == .mobileAppUnavailable)
        #expect(AppAuthFailure(code: "account_suspended") == .accountSuspended)
        #expect(AppAuthFailure(code: "something_new") == .other("something_new"))
    }

    @Test func returningLayoutPutsLastUsedFirst() {
        #expect(SignInLayout(lastUsed: nil) == .firstVisit([.discord, .twitch, .google, .apple]))
        #expect(SignInLayout(lastUsed: .google) == .returning(lastUsed: .google, others: [.discord, .twitch, .apple]))
    }

    @Test func tokenStoreRoundTrips() throws {
        let store = InMemoryTokenStore()
        try store.write("rsa_x")
        #expect(store.read() == "rsa_x")
        store.clear()
        #expect(store.read() == nil)
    }
}

@Suite struct PreferencesTests {
    @Test func recentBooksComeFirst() {
        let recent = RecentBooks.noting("b", in: ["a", "b", "c"])
        #expect(recent == ["b", "a", "c"])
        #expect(RecentBooks.ordered(["x", "a", "b", "y"], recent: recent) { $0 } == ["b", "a", "x", "y"])
    }

    @Test func defaultBookPrefersTheOneBeingViewed() {
        #expect(RecentBooks.defaultBook(current: "c", recent: ["a"], shelf: ["a", "c"]) == "c")
        #expect(RecentBooks.defaultBook(current: nil, recent: ["gone", "a"], shelf: ["c", "a"]) == "a")
        #expect(RecentBooks.defaultBook(current: nil, recent: [], shelf: ["c", "a"]) == "c")
        #expect(RecentBooks.defaultBook(current: nil, recent: [], shelf: []) == nil)
    }

    @Test func sharedPreferencesKeepTheirValues() throws {
        let defaults = try #require(UserDefaults(suiteName: "reelshelf.tests.\(UUID().uuidString)"))
        let preferences = SharedPreferences(defaults: defaults)
        #expect(preferences.lastProvider == nil)
        preferences.lastProvider = .apple
        preferences.notePicked(bookID: "a")
        preferences.notePicked(bookID: "b")
        preferences.playerVolume = 3
        #expect(preferences.lastProvider == .apple)
        #expect(preferences.recentBookIDs == ["b", "a"])
        #expect(preferences.playerVolume == 1)
        preferences.clearAccountState()
        #expect(preferences.recentBookIDs.isEmpty)
        #expect(preferences.lastProvider == .apple)
    }
}
