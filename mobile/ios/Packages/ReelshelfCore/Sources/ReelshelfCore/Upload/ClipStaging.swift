import Foundation
import UniformTypeIdentifiers

/// A clip copied into the App Group container, ready to be trimmed and queued.
public struct StagedClip: Identifiable, Equatable, Sendable {
    public let id: UUID
    /// Relative to the ``UploadJobStore``.
    public var stagedPath: String
    public var fileName: String
    public var info: ClipMediaInfo

    public init(id: UUID, stagedPath: String, fileName: String, info: ClipMediaInfo) {
        self.id = id
        self.stagedPath = stagedPath
        self.fileName = fileName
        self.info = info
    }

    /// The title a clip starts with: its file name without the extension.
    public var title: String {
        let stem = (fileName as NSString).deletingPathExtension
        return stem.isEmpty ? fileName : stem
    }
}

public enum ClipStager {
    /// Copies the movie an item provider holds into the store. The file is streamed to disk by the system and
    /// copied, never read into memory, which keeps the Share Extension within its memory limit. On the main actor,
    /// where the picker and the extension context hand providers over.
    @MainActor
    public static func stage(_ provider: NSItemProvider, store: UploadJobStore) async throws -> StagedClip {
        let id = UUID()
        let type = provider.registeredTypeIdentifiers
            .compactMap { UTType($0) }
            .first { $0.conforms(to: .movie) } ?? .movie
        let suggested = provider.suggestedName

        let (path, name): (String, String) = try await withCheckedThrowingContinuation { continuation in
            _ = provider.loadFileRepresentation(forTypeIdentifier: type.identifier) { url, error in
                guard let url else {
                    continuation.resume(throwing: error ?? CocoaError(.fileReadUnknown))
                    return
                }

                // The file is only there until this handler returns, so it is copied now.
                let name = suggested.map { $0 + "." + url.pathExtension } ?? url.lastPathComponent
                let path = store.newStagedPath(id: id, pathExtension: url.pathExtension)
                do {
                    try FileManager.default.copyItem(at: url, to: store.stagedURL(path))
                    continuation.resume(returning: (path, name))
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }

        let info = try await ClipMedia.info(of: store.stagedURL(path))
        return StagedClip(id: id, stagedPath: path, fileName: name, info: info)
    }

    /// Copies a file the app can already read (a document picker's) into the store.
    public static func stage(fileAt url: URL, store: UploadJobStore) async throws -> StagedClip {
        let id = UUID()
        let path = store.newStagedPath(id: id, pathExtension: url.pathExtension)
        try FileManager.default.copyItem(at: url, to: store.stagedURL(path))
        let info = try await ClipMedia.info(of: store.stagedURL(path))
        return StagedClip(id: id, stagedPath: path, fileName: url.lastPathComponent, info: info)
    }
}

/// One clip as the upload sheet left it: its book, title and cut.
public struct ClipPlan: Identifiable, Equatable, Sendable {
    public var clip: StagedClip
    public var bookID: UUID
    public var title: String
    /// Nil to upload the whole clip.
    public var trim: TrimRange?
    /// The longest the plan allowed when the sheet was confirmed, for the passthrough check.
    public var limitSeconds: Double?

    public var id: UUID { clip.id }

    public init(clip: StagedClip, bookID: UUID, title: String, trim: TrimRange?, limitSeconds: Double?) {
        self.clip = clip
        self.bookID = bookID
        self.title = title
        self.trim = trim
        self.limitSeconds = limitSeconds
    }
}

/// Turns confirmed plans into upload jobs: trimmed clips are cut without re-encoding, and one that comes out too long
/// is re-encoded by the app, or left for the app (``UploadStage/needsReencode``) when the Share Extension made it.
public enum UploadComposer {
    public static func jobs(
        for plans: [ClipPlan],
        store: UploadJobStore,
        canReencode: Bool,
        batchID: UUID = UUID()
    ) async -> [UploadJob] {
        var jobs: [UploadJob] = []
        for plan in plans {
            var job = UploadJob(
                batchID: batchID,
                title: plan.title,
                fileName: plan.clip.fileName,
                stagedFile: plan.clip.stagedPath,
                fileSize: plan.clip.info.fileSize,
                durationSeconds: plan.clip.info.duration,
                recordedAt: plan.clip.info.recordedAt,
                gameCategoryID: plan.bookID
            )

            if let trim = plan.trim {
                job = await cut(job, source: store.stagedURL(plan.clip.stagedPath), trim: trim, limit: plan.limitSeconds,
                                store: store, canReencode: canReencode)
            }
            jobs.append(job)
        }
        return jobs
    }

    static func cut(
        _ job: UploadJob,
        source: URL,
        trim: TrimRange,
        limit: Double?,
        store: UploadJobStore,
        canReencode: Bool
    ) async -> UploadJob {
        var job = job
        let path = store.newStagedPath(id: UUID(), pathExtension: source.pathExtension)
        let destination = store.stagedURL(path)
        do {
            let duration = try await ClipMedia.passthroughTrim(source, range: trim, to: destination)
            if let limit, PlanBudget.needsReencode(exportedDuration: duration, limitSeconds: limit) {
                try? FileManager.default.removeItem(at: destination)
                if canReencode {
                    let encodedPath = store.newStagedPath(id: UUID(), pathExtension: "mp4")
                    let encoded = try await ClipMedia.reencode(source, range: trim, to: store.stagedURL(encodedPath))
                    try? FileManager.default.removeItem(at: source)
                    return UploadMachine.reencoded(job, stagedFile: encodedPath, fileSize: size(of: store.stagedURL(encodedPath)), duration: encoded)
                }

                job.trim = trim
                job.stage = .needsReencode
                return job
            }

            try? FileManager.default.removeItem(at: source)
            job.stagedFile = path
            job.fileSize = size(of: destination)
            job.durationSeconds = duration
            return job
        } catch {
            job.detail = "Trimming failed: \(error.localizedDescription)"
            job.stage = .finished(.failed)
            return job
        }
    }

    static func size(of url: URL) -> Int64 {
        Int64((try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize).flatMap { $0 } ?? 0)
    }
}
