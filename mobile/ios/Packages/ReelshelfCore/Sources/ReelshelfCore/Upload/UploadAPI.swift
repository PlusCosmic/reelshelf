import Foundation
import OpenAPIRuntime
import ReelshelfAPI

/// The API calls an upload makes.
public protocol UploadAPI: Sendable {
    func prepare(_ job: UploadJob) async -> Result<PreparedUpload, APIRefusal>
    func presign(clipID: UUID, uploadID: String, parts: [Int]) async -> Result<(urls: [Int: String], expiresAt: Date), APIRefusal>
    func listParts(clipID: UUID, uploadID: String) async -> Result<[Int: String], APIRefusal>
    func complete(clipID: UUID, uploadID: String, etags: [Int: String]) async -> Result<Void, APIRefusal>
    func deleteClip(clipID: UUID) async
}

/// ``UploadAPI`` through the generated client.
public struct ClientUploadAPI: UploadAPI {
    let client: any APIProtocol

    public init(client: any APIProtocol) {
        self.client = client
    }

    public func prepare(_ job: UploadJob) async -> Result<PreparedUpload, APIRefusal> {
        guard let md5 = job.md5 else { return .failure(APIRefusal(status: nil, detail: "Not hashed yet")) }
        do {
            let output = try await client.createVideo(
                path: .init(categoryId: job.gameCategoryID.uuidString.lowercased()),
                query: .init(
                    videoTitle: job.title,
                    fileSize: job.fileSize,
                    createdAt: job.recordedAt,
                    md5Hash: md5,
                    durationSeconds: job.durationSeconds
                )
            )
            switch output {
            case let .ok(ok):
                let created = try ok.body.json
                guard let clipID = UUID(uuidString: created.clipId) else {
                    return .failure(APIRefusal(status: 200, detail: "The API answered a clip id that isn't one"))
                }
                return .success(PreparedUpload(
                    clipID: clipID,
                    uploadProtocol: created.upload._protocol,
                    uploadID: created.upload.multipart?.uploadId,
                    partSize: created.upload.multipart?.partSize,
                    partCount: created.upload.multipart.map { Int($0.partCount) }
                ))
            case let .conflict(conflict):
                return .failure(APIRefusal(status: 409, detail: try? conflict.body.json))
            case let .badRequest(bad):
                return .failure(APIRefusal(status: 400, detail: try? bad.body.json))
            case let .undocumented(status, payload):
                return .failure(await Self.refusal(status, payload))
            }
        } catch {
            return .failure(Self.refusal(error))
        }
    }

    public func presign(
        clipID: UUID,
        uploadID: String,
        parts: [Int]
    ) async -> Result<(urls: [Int: String], expiresAt: Date), APIRefusal> {
        do {
            let output = try await client.presignUploadParts(
                path: .init(clipId: clipID.uuidString.lowercased()),
                body: .json(.init(uploadId: uploadID, partNumbers: parts.map(Int32.init)))
            )
            switch output {
            case let .ok(ok):
                let presigned = try ok.body.json
                var urls: [Int: String] = [:]
                for part in presigned.parts {
                    urls[Int(part.partNumber)] = part.url
                }
                return .success((urls, presigned.expiresAt))
            case let .undocumented(status, payload):
                return .failure(await Self.refusal(status, payload))
            }
        } catch {
            return .failure(Self.refusal(error))
        }
    }

    public func listParts(clipID: UUID, uploadID: String) async -> Result<[Int: String], APIRefusal> {
        do {
            let output = try await client.listUploadParts(
                path: .init(clipId: clipID.uuidString.lowercased()),
                query: .init(uploadId: uploadID)
            )
            switch output {
            case let .ok(ok):
                var etags: [Int: String] = [:]
                for part in try ok.body.json.parts {
                    etags[Int(part.partNumber)] = part.etag
                }
                return .success(etags)
            case let .undocumented(status, payload):
                return .failure(await Self.refusal(status, payload))
            }
        } catch {
            return .failure(Self.refusal(error))
        }
    }

    public func complete(clipID: UUID, uploadID: String, etags: [Int: String]) async -> Result<Void, APIRefusal> {
        do {
            let parts = etags.sorted { $0.key < $1.key }.map {
                Components.Schemas.CompletedUploadPart(partNumber: Int32($0.key), etag: $0.value)
            }
            let output = try await client.completeUpload(
                path: .init(clipId: clipID.uuidString.lowercased()),
                body: .json(.init(uploadId: uploadID, parts: parts))
            )
            switch output {
            case .ok:
                return .success(())
            case let .undocumented(status, payload):
                return .failure(await Self.refusal(status, payload))
            }
        } catch {
            return .failure(Self.refusal(error))
        }
    }

    public func deleteClip(clipID: UUID) async {
        _ = try? await client.deleteClip(path: .init(clipId: clipID.uuidString.lowercased()))
    }

    static func refusal(_ status: Int, _ payload: UndocumentedPayload) async -> APIRefusal {
        let problem = await APIProblem.decode(from: payload.body)
        return APIRefusal(status: status, title: problem?.title, detail: problem?.detail)
    }

    static func refusal(_ error: any Error) -> APIRefusal {
        if error.upgradeRequired != nil {
            return APIRefusal(status: 426)
        }

        return APIRefusal(status: nil, detail: String(describing: error))
    }
}
