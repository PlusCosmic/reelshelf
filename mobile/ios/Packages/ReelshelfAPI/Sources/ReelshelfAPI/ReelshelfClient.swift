import Foundation
import HTTPTypes
import OpenAPIRuntime
import OpenAPIURLSession

/// What the app needs from its surroundings to talk to the API: the session token, and what to do when the API
/// refuses this version (426) or the token (401).
public struct ReelshelfClientContext: Sendable {
    /// `ios/<CFBundleShortVersionString>`, sent as `X-Reelshelf-Client` on every request.
    public var clientHeader: String
    /// The `rsa_…` app session token, or nil when signed out.
    public var token: @Sendable () async -> String?
    /// The API answered 426: this version is older than the minimum it accepts.
    public var onUpgradeRequired: @Sendable (_ minimumVersion: String?) async -> Void
    /// The API refused the token (401) on an authenticated request.
    public var onUnauthorized: @Sendable () async -> Void

    public init(
        clientHeader: String,
        token: @escaping @Sendable () async -> String?,
        onUpgradeRequired: @escaping @Sendable (_ minimumVersion: String?) async -> Void = { _ in },
        onUnauthorized: @escaping @Sendable () async -> Void = {}
    ) {
        self.clientHeader = clientHeader
        self.token = token
        self.onUpgradeRequired = onUpgradeRequired
        self.onUnauthorized = onUnauthorized
    }
}

/// Thrown in place of a response when the API answered 426 Upgrade Required.
public struct UpgradeRequiredError: Error, Equatable, Sendable {
    public let minimumVersion: String?

    public init(minimumVersion: String?) {
        self.minimumVersion = minimumVersion
    }
}

public extension Error {
    /// The ``UpgradeRequiredError`` behind this error, unwrapping the generated client's `ClientError`.
    var upgradeRequired: UpgradeRequiredError? {
        if let error = self as? UpgradeRequiredError {
            return error
        }

        return (self as? ClientError)?.underlyingError as? UpgradeRequiredError
    }
}

public enum ReelshelfHeaders {
    public static let client = HTTPField.Name("X-Reelshelf-Client")!

    /// `ios/<version>`, the header value the API's client version gate reads.
    public static func clientValue(version: String) -> String {
        "ios/\(version)"
    }
}

/// Adds `X-Reelshelf-Client` and the app session's bearer token to every request, and turns a 426 into
/// ``UpgradeRequiredError`` so every screen can show the update prompt the same way.
public struct ReelshelfClientMiddleware: ClientMiddleware {
    /// Signing in never sends a stored token, and a refusal there is not that token's fault.
    static let signInOperations: Set<String> = ["CreateAppSession", "CreateAppleAppSession", "GetAuthProviders"]

    let context: ReelshelfClientContext

    public init(context: ReelshelfClientContext) {
        self.context = context
    }

    public func intercept(
        _ request: HTTPRequest,
        body: HTTPBody?,
        baseURL: URL,
        operationID: String,
        next: @Sendable (HTTPRequest, HTTPBody?, URL) async throws -> (HTTPResponse, HTTPBody?)
    ) async throws -> (HTTPResponse, HTTPBody?) {
        var request = request
        request.headerFields[ReelshelfHeaders.client] = context.clientHeader
        let signingIn = Self.signInOperations.contains(operationID)
        if !signingIn, let token = await context.token() {
            request.headerFields[.authorization] = "Bearer \(token)"
        }

        let (response, responseBody) = try await next(request, body, baseURL)
        if response.status.code == 426 {
            let minimum = await Self.minimumVersion(from: responseBody)
            await context.onUpgradeRequired(minimum)
            throw UpgradeRequiredError(minimumVersion: minimum)
        }

        if response.status.code == 401, !signingIn {
            await context.onUnauthorized()
        }

        return (response, responseBody)
    }

    /// `minimum_version` from the API's `{ error: "client_too_old", minimum_version }`.
    static func minimumVersion(from body: HTTPBody?) async -> String? {
        guard let body,
              let data = try? await Data(collecting: body, upTo: 16 * 1024),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
        else {
            return nil
        }

        return object["minimum_version"] as? String
    }
}

public extension Client {
    /// The generated client for `baseURL` (the site's origin; operation paths start with `/api`), with the app's
    /// middleware.
    static func reelshelf(
        baseURL: URL,
        context: ReelshelfClientContext,
        session: URLSession = .shared
    ) -> Client {
        Client(
            serverURL: baseURL,
            configuration: Configuration(dateTranscoder: APIDateTranscoder()),
            transport: URLSessionTransport(configuration: .init(session: session)),
            middlewares: [ReelshelfClientMiddleware(context: context)]
        )
    }
}

/// An undocumented answer's RFC 7807 problem (`title`, `detail`), as the API's exception handler writes it.
public struct APIProblem: Decodable, Equatable, Sendable {
    public var title: String?
    public var detail: String?
    public var status: Int?

    public init(title: String? = nil, detail: String? = nil, status: Int? = nil) {
        self.title = title
        self.detail = detail
        self.status = status
    }

    /// The problem in a response body, if it holds one.
    public static func decode(from body: HTTPBody?) async -> APIProblem? {
        guard let body, let data = try? await Data(collecting: body, upTo: 64 * 1024) else {
            return nil
        }

        return try? JSONDecoder().decode(APIProblem.self, from: data)
    }
}
