import Foundation
import HTTPTypes
import OpenAPIRuntime
import Testing
@testable import ReelshelfAPI

/// Answers every request with one canned response and remembers what was sent.
final class RecordingTransport: ClientTransport, @unchecked Sendable {
    private let lock = NSLock()
    private var _requests: [HTTPRequest] = []
    private var _bodies: [Data] = []
    let status: Int
    let json: String

    init(status: Int = 200, json: String = "{}") {
        self.status = status
        self.json = json
    }

    var requests: [HTTPRequest] { lock.withLock { _requests } }
    var bodies: [Data] { lock.withLock { _bodies } }

    func send(
        _ request: HTTPRequest,
        body: HTTPBody?,
        baseURL: URL,
        operationID: String
    ) async throws -> (HTTPResponse, HTTPBody?) {
        let data = if let body { try await Data(collecting: body, upTo: 1 << 20) } else { Data() }
        lock.withLock {
            _requests.append(request)
            _bodies.append(data)
        }
        var response = HTTPResponse(status: .init(code: status))
        response.headerFields[.contentType] = "application/json"
        return (response, HTTPBody(json))
    }
}

actor Flag {
    var minimumVersion: String??
    var unauthorized = false
    func upgrade(_ version: String?) { minimumVersion = .some(version) }
    func signOut() { unauthorized = true }
}

func makeClient(_ transport: RecordingTransport, token: String? = "rsa_token", flag: Flag = Flag()) -> Client {
    let context = ReelshelfClientContext(
        clientHeader: ReelshelfHeaders.clientValue(version: "1.2.0"),
        token: { token },
        onUpgradeRequired: { await flag.upgrade($0) },
        onUnauthorized: { await flag.signOut() }
    )
    return Client(
        serverURL: URL(string: "https://reelshelf.app")!,
        configuration: Configuration(dateTranscoder: APIDateTranscoder()),
        transport: transport,
        middlewares: [ReelshelfClientMiddleware(context: context)]
    )
}

private let userJSON = """
{"id":"0b5a3c55-58c7-4bd4-8f38-a8b0a2f1d001","username":"harry","global_name":null,"avatar":null,
 "email":"a@example.com","suggested_email":null,"needs_onboarding":false,"needs_username":false,
 "can_set_username":true,"is_admin":false,"color_scheme":"walnut"}
"""

@Suite struct ReelshelfClientTests {
    @Test func sendsClientHeaderAndBearerToken() async throws {
        let transport = RecordingTransport(json: userJSON)
        let user = try await makeClient(transport).getMe().ok.body.json
        #expect(user.colorScheme == "walnut")
        let request = try #require(transport.requests.first)
        #expect(request.headerFields[ReelshelfHeaders.client] == "ios/1.2.0")
        #expect(request.headerFields[.authorization] == "Bearer rsa_token")
        #expect(request.path == "/api/me")
    }

    @Test func signingInNeverSendsAStoredToken() async throws {
        let transport = RecordingTransport(json: """
        {"token":"rsa_new","session_id":"0b5a3c55-58c7-4bd4-8f38-a8b0a2f1d001","client":"ios",
         "device_name":"Phone","created_at":"2026-12-05T10:00:00.1234567+00:00"}
        """)
        let session = try await makeClient(transport).createAppSession(body: .json(.init(
            code: "code", codeVerifier: "verifier", deviceName: "Phone"
        ))).ok.body.json
        #expect(session.token == "rsa_new")
        #expect(transport.requests.first?.headerFields[.authorization] == nil)
        let sent = try JSONSerialization.jsonObject(with: transport.bodies[0]) as? [String: String]
        #expect(sent == ["code": "code", "code_verifier": "verifier", "device_name": "Phone"])
    }

    @Test func upgradeRequiredThrowsAndReportsTheMinimum() async throws {
        let flag = Flag()
        let transport = RecordingTransport(status: 426, json: #"{"error":"client_too_old","minimum_version":"1.4.0"}"#)
        let error = await #expect(throws: (any Error).self) {
            _ = try await makeClient(transport, flag: flag).getMe()
        }
        #expect(error?.upgradeRequired == UpgradeRequiredError(minimumVersion: "1.4.0"))
        #expect(await flag.minimumVersion == .some("1.4.0"))
    }

    @Test func unauthorizedSignsOut() async throws {
        let flag = Flag()
        let transport = RecordingTransport(status: 401, json: "{}")
        let output = try await makeClient(transport, flag: flag).getMe()
        guard case .undocumented(statusCode: 401, _) = output else {
            Issue.record("Expected a 401, got \(output)")
            return
        }
        #expect(await flag.unauthorized)
    }

    @Test func preparedUploadKeepsItsMultipartTarget() async throws {
        let transport = RecordingTransport(json: """
        {"clip_id":"0b5a3c55-58c7-4bd4-8f38-a8b0a2f1d001","video_id":"0b5a3c55-58c7-4bd4-8f38-a8b0a2f1d002",
         "upload":{"protocol":"s3-multipart","endpoint":"https://s3.example.com","headers":{},"metadata":{},
         "expires_at":"2026-12-05T11:00:00Z","multipart":{"upload_id":"up-1","part_size":8388608,"part_count":3}}}
        """)
        let created = try await makeClient(transport).createVideo(
            path: .init(categoryId: "0b5a3c55-58c7-4bd4-8f38-a8b0a2f1d003"),
            query: .init(videoTitle: "Clutch", fileSize: 20_000_000, md5Hash: "abc", durationSeconds: 42)
        ).ok.body.json
        #expect(created.upload._protocol == "s3-multipart")
        #expect(created.upload.multipart?.partCount == 3)
        let query = try #require(transport.requests.first?.path)
        #expect(query.contains("videoTitle=Clutch"))
        #expect(query.contains("durationSeconds=42"))
    }
}

@Suite struct APIDateTranscoderTests {
    @Test(arguments: [
        "2026-12-05T10:00:00Z",
        "2026-12-05T10:00:00.1Z",
        "2026-12-05T10:00:00.123Z",
        "2026-12-05T10:00:00.1234567Z",
        "2026-12-05T11:00:00.1234567+01:00",
    ])
    func readsDotNetDates(_ text: String) throws {
        let date = try APIDateTranscoder().decode(text)
        let reference = try APIDateTranscoder().decode("2026-12-05T10:00:00Z")
        #expect(abs(date.timeIntervalSince(reference)) < 1)
    }

    @Test func writesUtcMilliseconds() throws {
        let date = Date(timeIntervalSince1970: 1_796_464_800.5)
        #expect(try APIDateTranscoder().encode(date) == "2026-12-05T10:00:00.500Z")
    }

    @Test func refusesNonsense() {
        #expect(throws: DecodingError.self) { try APIDateTranscoder().decode("yesterday") }
    }
}
