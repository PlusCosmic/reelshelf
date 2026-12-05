import Foundation

/// How one clip's upload ended.
public enum UploadOutcome: String, Codable, Sendable, CaseIterable {
    /// On the shelf.
    case uploaded
    /// The library already has this file (409).
    case duplicate
    /// Longer than the plan keeps.
    case tooLong
    /// No minutes left (403 "Plan Limit Reached").
    case libraryFull
    /// Its book was taken off the shelf (404).
    case needsBook
    /// Refused for good, or out of attempts.
    case failed
}

public enum UploadStage: Codable, Equatable, Sendable {
    /// The Share Extension's passthrough trim came out too long; the app re-encodes it before uploading.
    case needsReencode
    /// Ready to hash and prepare.
    case waiting
    /// Prepared; sending parts or completing.
    case uploading
    case finished(UploadOutcome)

    public var outcome: UploadOutcome? {
        if case let .finished(outcome) = self { outcome } else { nil }
    }
}

/// Seconds into the source clip to keep.
public struct TrimRange: Codable, Equatable, Sendable {
    public var start: Double
    public var end: Double

    public init(start: Double, end: Double) {
        self.start = start
        self.end = end
    }

    public var duration: Double { max(0, end - start) }
}

/// One clip on its way to the shelf, kept as a file in the App Group container so the app, its Share Extension and
/// a relaunch after termination all see the same state.
public struct UploadJob: Codable, Equatable, Sendable, Identifiable {
    public let id: UUID
    /// Clips added together; their outcomes are summed up in one notification.
    public var batchID: UUID
    public var createdAt: Date
    public var title: String
    public var fileName: String
    /// The staged file, relative to the container.
    public var stagedFile: String
    public var fileSize: Int64
    public var durationSeconds: Double
    public var recordedAt: Date
    public var gameCategoryID: UUID
    /// The cut to make when re-encoding (``UploadStage/needsReencode``).
    public var trim: TrimRange?
    public var stage: UploadStage
    public var md5: String?
    public var clipID: UUID?
    public var uploadID: String?
    public var partSize: Int64?
    public var partCount: Int?
    /// ETags of the parts storage has, by part number.
    public var etags: [Int: String]
    /// Presigned part URLs, by part number.
    public var partURLs: [Int: PresignedPart]
    /// Parts handed to a background session, with when.
    public var inFlight: [Int: Date]
    /// The parts need listing again before completing (a 400 on completion).
    public var needsPartListing: Bool
    public var attempts: Int
    public var nextAttemptAt: Date?
    /// The API's last refusal, for the log.
    public var detail: String?
    /// The batch notification counted this job.
    public var summarised: Bool

    public init(
        id: UUID = UUID(),
        batchID: UUID,
        createdAt: Date = Date(),
        title: String,
        fileName: String,
        stagedFile: String,
        fileSize: Int64,
        durationSeconds: Double,
        recordedAt: Date,
        gameCategoryID: UUID,
        trim: TrimRange? = nil,
        stage: UploadStage = .waiting
    ) {
        self.id = id
        self.batchID = batchID
        self.createdAt = createdAt
        self.title = title
        self.fileName = fileName
        self.stagedFile = stagedFile
        self.fileSize = fileSize
        self.durationSeconds = durationSeconds
        self.recordedAt = recordedAt
        self.gameCategoryID = gameCategoryID
        self.trim = trim
        self.stage = stage
        etags = [:]
        partURLs = [:]
        inFlight = [:]
        needsPartListing = false
        attempts = 0
        summarised = false
    }

    public var isFinished: Bool { stage.outcome != nil }

    /// Share of parts in storage, 0 to 1.
    public var progress: Double {
        guard let partCount, partCount > 0 else { return 0 }
        return Double(etags.count) / Double(partCount)
    }

    /// Forgets the prepared upload, so the clip is prepared afresh.
    mutating func forgetUpload() {
        clipID = nil
        uploadID = nil
        partSize = nil
        partCount = nil
        etags = [:]
        partURLs = [:]
        inFlight = [:]
        needsPartListing = false
    }
}

/// A part's presigned URL and when it stops working (an hour after it was asked for).
public struct PresignedPart: Codable, Equatable, Sendable {
    public var url: String
    public var expiresAt: Date

    public init(url: String, expiresAt: Date) {
        self.url = url
        self.expiresAt = expiresAt
    }
}

/// A clip the API reserved for an upload (`CreateVideo`).
public struct PreparedUpload: Equatable, Sendable {
    public var clipID: UUID
    public var uploadProtocol: String
    public var uploadID: String?
    public var partSize: Int64?
    public var partCount: Int?

    public init(clipID: UUID, uploadProtocol: String, uploadID: String?, partSize: Int64?, partCount: Int?) {
        self.clipID = clipID
        self.uploadProtocol = uploadProtocol
        self.uploadID = uploadID
        self.partSize = partSize
        self.partCount = partCount
    }
}

/// An API call that didn't succeed: its status (nil for no answer at all) and RFC 7807 problem, if any.
public struct APIRefusal: Error, Equatable, Sendable {
    public var status: Int?
    public var title: String?
    public var detail: String?

    public init(status: Int?, title: String? = nil, detail: String? = nil) {
        self.status = status
        self.title = title
        self.detail = detail
    }

    /// The app must stop uploading until something changes: signed out (401) or too old (426).
    public var stopsUploads: Bool { status == 401 || status == 426 }

    /// Worth trying again later: no answer, a rate limit, or a server error.
    public var isTransient: Bool {
        guard let status else { return true }
        return status == 408 || status == 429 || status >= 500
    }
}
