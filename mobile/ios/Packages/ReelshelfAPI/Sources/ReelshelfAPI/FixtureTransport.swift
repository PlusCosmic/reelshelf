#if DEBUG
import Foundation
import HTTPTypes
import OpenAPIRuntime

/// Answers the generated client from the sample data in `mobile/fixtures` instead of the network, so a debug build
/// can show every signed-in screen with no account. Never compiled into a release build.
///
/// `api.json` lists routes (`method`, `path` with `*` for any one segment, optional `query` values that must match,
/// `status`, `body`); the first route that matches answers. `fixture-media://name` in a body becomes the file
/// `media/name` beside it.
public struct FixtureTransport: ClientTransport {
    public static let mediaPrefix = "fixture-media://"

    struct Route: Sendable {
        var method: String
        var segments: [String]
        var query: [String: String]
        var status: Int
        var body: Data?
    }

    public enum LoadError: Error {
        case malformed
    }

    let routes: [Route]

    /// Loads `api.json` from `directory` (a copy of `mobile/fixtures`).
    public init(directory: URL) throws {
        let media = directory.appendingPathComponent("media", isDirectory: true).absoluteString
        let text = try String(contentsOf: directory.appendingPathComponent("api.json"), encoding: .utf8)
            .replacingOccurrences(of: Self.mediaPrefix, with: media)
        guard let document = try JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any],
              let entries = document["routes"] as? [[String: Any]]
        else {
            throw LoadError.malformed
        }

        routes = try entries.map { entry in
            guard let method = entry["method"] as? String,
                  let path = entry["path"] as? String,
                  let status = entry["status"] as? Int
            else {
                throw LoadError.malformed
            }

            let body = try entry["body"].map { try JSONSerialization.data(withJSONObject: $0, options: .fragmentsAllowed) }
            return Route(
                method: method,
                segments: Self.segments(path),
                query: entry["query"] as? [String: String] ?? [:],
                status: status,
                body: body
            )
        }
    }

    public func send(
        _ request: HTTPRequest,
        body: HTTPBody?,
        baseURL: URL,
        operationID: String
    ) async throws -> (HTTPResponse, HTTPBody?) {
        let target = request.path ?? "/"
        guard let route = route(method: request.method.rawValue, target: target) else {
            var response = HTTPResponse(status: .notFound)
            response.headerFields[.contentType] = "application/problem+json"
            let problem = ["title": "No fixture", "detail": "\(request.method.rawValue) \(target)"]
            return (response, HTTPBody(try JSONSerialization.data(withJSONObject: problem)))
        }

        var response = HTTPResponse(status: .init(code: route.status))
        guard let data = route.body else {
            return (response, nil)
        }

        response.headerFields[.contentType] = "application/json"
        return (response, HTTPBody(data))
    }

    /// The first route for `method` and `target` (a path with its query string).
    func route(method: String, target: String) -> Route? {
        let components = URLComponents(string: target)
        let segments = Self.segments(components?.path ?? target)
        var query: [String: String] = [:]
        for item in components?.queryItems ?? [] {
            query[item.name] = item.value
        }

        return routes.first { route in
            route.method == method
                && route.segments.count == segments.count
                && zip(route.segments, segments).allSatisfy { $0 == "*" || $0.caseInsensitiveCompare($1) == .orderedSame }
                && route.query.allSatisfy { query[$0.key]?.caseInsensitiveCompare($0.value) == .orderedSame }
        }
    }

    private static func segments(_ path: String) -> [String] {
        path.split(separator: "/").map(String.init)
    }
}

public extension Client {
    /// The generated client answered from the sample data in `directory`, with the app's middleware.
    static func reelshelfFixtures(directory: URL, baseURL: URL, context: ReelshelfClientContext) throws -> Client {
        Client(
            serverURL: baseURL,
            configuration: Configuration(dateTranscoder: APIDateTranscoder()),
            transport: try FixtureTransport(directory: directory),
            middlewares: [ReelshelfClientMiddleware(context: context)]
        )
    }
}
#endif
