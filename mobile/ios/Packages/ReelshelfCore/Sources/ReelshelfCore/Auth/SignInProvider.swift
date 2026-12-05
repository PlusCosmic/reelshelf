import Foundation

/// The sign-in providers, in the order the sign-in screen lists them. All four are always offered.
public enum SignInProvider: String, CaseIterable, Codable, Sendable, Identifiable {
    case discord
    case twitch
    case google
    case apple

    public var id: String { rawValue }

    /// The provider's own name, as its brand guidelines spell it.
    public var displayName: String {
        switch self {
        case .discord: "Discord"
        case .twitch: "Twitch"
        case .google: "Google"
        case .apple: "Apple"
        }
    }

    /// Whether this provider signs in natively (Sign in with Apple) rather than in a browser.
    public var isNative: Bool { self == .apple }

    /// The provider the API names, or nil for one the app doesn't know.
    public init?(apiName: String) {
        self.init(rawValue: apiName.trimmingCharacters(in: .whitespaces).lowercased())
    }
}

/// How the sign-in screen lays out the providers.
public enum SignInLayout: Equatable, Sendable {
    /// First visit: every provider as a full-width button.
    case firstVisit([SignInProvider])
    /// Returning visitor: the last-used provider first, then the others as icon buttons.
    case returning(lastUsed: SignInProvider, others: [SignInProvider])

    public init(lastUsed: SignInProvider?) {
        if let lastUsed {
            self = .returning(lastUsed: lastUsed, others: SignInProvider.allCases.filter { $0 != lastUsed })
        } else {
            self = .firstVisit(SignInProvider.allCases)
        }
    }
}
