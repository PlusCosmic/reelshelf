import Foundation

/// What a browser sign-in started by the app is for (`AppAuthIntents`).
public enum AppAuthIntent: String, Sendable {
    case login
    case link
}

/// The browser half of app sign-in: the URL `ASWebAuthenticationSession` opens, and reading the
/// `/auth/app/callback` it ends on.
public struct AppSignInRequest: Sendable {
    public static let callbackHost = "reelshelf.app"
    public static let callbackPath = "/auth/app/callback"

    public let provider: SignInProvider
    public let intent: AppAuthIntent
    public let pkce: PKCE

    public init(provider: SignInProvider, intent: AppAuthIntent, pkce: PKCE = .generate()) {
        self.provider = provider
        self.intent = intent
        self.pkce = pkce
    }

    /// `{site}/auth/{provider}/login?client=ios&code_challenge=…&intent=…`.
    public func url(site: URL) -> URL {
        var components = URLComponents(
            url: site.appendingPathComponent("auth/\(provider.rawValue)/login"),
            resolvingAgainstBaseURL: false
        )!
        components.queryItems = [
            URLQueryItem(name: "client", value: "ios"),
            URLQueryItem(name: "code_challenge", value: pkce.challenge),
            URLQueryItem(name: "intent", value: intent.rawValue),
        ]
        return components.url!
    }
}

/// What the browser handed back on `/auth/app/callback`.
public enum AppSignInCallback: Equatable, Sendable {
    /// The one-time code to redeem with the PKCE verifier.
    case code(String)
    /// The API's error for a sign-in that didn't finish (`?error=…`).
    case error(String)

    /// The callback a URL carries, or nil when it isn't the callback (or carries neither a code nor an error).
    public init?(url: URL) {
        guard let components = URLComponents(url: url, resolvingAgainstBaseURL: false),
              components.path == AppSignInRequest.callbackPath
        else {
            return nil
        }

        let items = components.queryItems ?? []
        if let error = items.first(where: { $0.name == "error" })?.value, !error.isEmpty {
            self = .error(error)
        } else if let code = items.first(where: { $0.name == "code" })?.value, !code.isEmpty {
            self = .code(code)
        } else {
            return nil
        }
    }
}

/// Why app sign-in (or linking) didn't finish, by the API's `AppAuthError.error` or the callback's `error`.
public enum AppAuthFailure: Equatable, Sendable {
    case mobileAppUnavailable
    case accountSuspended
    case accountDeleted
    case invalidCode
    case invalidAppleToken
    case providerAlreadyLinked
    case linkedToAnotherAccount
    case cancelled
    /// Anything else: the network, the provider, or an error this version doesn't know.
    case other(String?)

    public init(code: String?) {
        switch code {
        case "mobile_app_unavailable": self = .mobileAppUnavailable
        case "account_suspended": self = .accountSuspended
        case "account_deleted": self = .accountDeleted
        case "invalid_code": self = .invalidCode
        case "invalid_apple_token": self = .invalidAppleToken
        case "provider_already_linked": self = .providerAlreadyLinked
        case "linked_to_another_account": self = .linkedToAnotherAccount
        default: self = .other(code)
        }
    }
}
