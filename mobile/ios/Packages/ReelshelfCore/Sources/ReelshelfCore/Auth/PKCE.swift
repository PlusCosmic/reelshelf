import CryptoKit
import Foundation
import Security

/// Random secrets for app sign-in, matching `api/AppSessions/AppSessionCodes.cs`.
public enum AuthSecrets {
    /// `count` cryptographically random bytes.
    public static func randomBytes(_ count: Int) -> Data {
        var bytes = [UInt8](repeating: 0, count: count)
        let status = SecRandomCopyBytes(kSecRandomDefault, count, &bytes)
        precondition(status == errSecSuccess, "SecRandomCopyBytes failed: \(status)")
        return Data(bytes)
    }

    /// Base64url without padding (RFC 4648 §5).
    public static func base64URL(_ data: Data) -> String {
        data.base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }

    /// Lowercase hex SHA-256 of the UTF-8 text.
    public static func sha256Hex(_ text: String) -> String {
        SHA256.hash(data: Data(text.utf8)).map { String(format: "%02x", $0) }.joined()
    }
}

/// RFC 7636 PKCE with S256, the only method the API accepts: the verifier stays on the phone, the challenge goes
/// in the sign-in URL, and the verifier redeems the one-time code the browser hands back.
public struct PKCE: Equatable, Sendable {
    /// 43 base64url characters from 32 random bytes.
    public let verifier: String
    /// BASE64URL(SHA-256(ASCII(verifier))) without padding.
    public let challenge: String

    public init(verifier: String) {
        self.verifier = verifier
        challenge = AuthSecrets.base64URL(Data(SHA256.hash(data: Data(verifier.utf8))))
    }

    public static func generate() -> PKCE {
        PKCE(verifier: AuthSecrets.base64URL(AuthSecrets.randomBytes(32)))
    }
}

/// Native Sign in with Apple's nonce: Apple's request carries the lowercase hex SHA-256 of a random nonce, and the
/// API is sent the nonce itself, so an ID token lifted from elsewhere can't be replayed (`AppleNonceClaim`).
public struct AppleNonce: Equatable, Sendable {
    /// Sent to `POST /api/app/sessions/apple` (and `/api/app/links/apple`).
    public let raw: String
    /// Set as `ASAuthorizationAppleIDRequest.nonce`.
    public let hashed: String

    public init(raw: String) {
        self.raw = raw
        hashed = AuthSecrets.sha256Hex(raw)
    }

    public static func generate() -> AppleNonce {
        AppleNonce(raw: AuthSecrets.base64URL(AuthSecrets.randomBytes(32)))
    }
}
