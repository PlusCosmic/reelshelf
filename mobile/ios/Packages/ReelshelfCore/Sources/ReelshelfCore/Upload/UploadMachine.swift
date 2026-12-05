import Foundation

/// What an upload does next.
public enum UploadStep: Equatable, Sendable {
    /// Finished.
    case none
    /// Waiting for the app to re-encode it.
    case awaitReencode
    /// Backing off until then.
    case wait(until: Date)
    case hash
    case prepare
    /// Ask for part URLs (none yet, or about to expire).
    case presign(parts: [Int])
    /// Hand these parts to the background session.
    case uploadParts([Int])
    /// Every missing part is with the background session.
    case awaitParts
    /// Ask storage which parts it has (`GET .../upload/parts`).
    case listParts
    case complete
}

/// The upload protocol as pure state changes, mirroring the Windows uploader's pipeline
/// (`desktop/core/src/uploads/pipeline.rs`): hash, prepare, send parts, complete, and what every refusal means.
public enum UploadMachine {
    /// The only protocol this version uploads with.
    public static let multipartProtocol = "s3-multipart"
    /// Tries before a clip fails.
    public static let maxAttempts = 5
    /// The title the API gives a refusal because the plan is full.
    public static let planLimitTitle = "Plan Limit Reached"
    /// Part URLs live an hour; ask again when one has less than this left.
    public static let partURLMargin: TimeInterval = 5 * 60
    /// A part with the background session longer than this is assumed lost.
    public static let inFlightTimeout: TimeInterval = 6 * 60 * 60
    /// Completion the API couldn't check yet (503) is tried again after this.
    public static let checkRetry: TimeInterval = 60

    /// 15 seconds doubling to 5 minutes.
    public static func backoff(attempts: Int) -> TimeInterval {
        let doublings = min(16, max(0, attempts - 1))
        return min(300, 15 * pow(2, Double(doublings)))
    }

    public static func nextStep(_ job: UploadJob, now: Date) -> UploadStep {
        switch job.stage {
        case .finished:
            return .none
        case .needsReencode:
            return .awaitReencode
        case .waiting, .uploading:
            break
        }

        if let next = job.nextAttemptAt, next > now {
            return .wait(until: next)
        }

        guard job.stage == .uploading, let partCount = job.partCount, job.uploadID != nil, job.clipID != nil else {
            return job.md5 == nil ? .hash : .prepare
        }

        if job.needsPartListing {
            return .listParts
        }

        let missing = (1...max(1, partCount)).filter { job.etags[$0] == nil }
        if missing.isEmpty {
            return .complete
        }

        let idle = missing.filter { part in
            guard let started = job.inFlight[part] else { return true }
            return now.timeIntervalSince(started) > inFlightTimeout
        }
        if idle.isEmpty {
            return .awaitParts
        }

        let needURLs = idle.filter { part in
            guard let presigned = job.partURLs[part] else { return true }
            return presigned.expiresAt.timeIntervalSince(now) <= partURLMargin
        }
        return needURLs.isEmpty ? .uploadParts(idle) : .presign(parts: needURLs)
    }

    public static func hashed(_ job: UploadJob, md5: String) -> UploadJob {
        var job = job
        job.md5 = md5
        return job
    }

    /// The clip is reserved. Anything but a multipart upload this version can do fails it (the caller gives the
    /// reservation back).
    public static func prepared(_ job: UploadJob, _ prepared: PreparedUpload) -> UploadJob {
        var job = job
        guard prepared.uploadProtocol == multipartProtocol,
              let uploadID = prepared.uploadID,
              let partSize = prepared.partSize,
              let partCount = prepared.partCount,
              PartPlan.ranges(fileSize: job.fileSize, partSize: partSize, partCount: partCount) != nil
        else {
            job.forgetUpload()
            job.detail = "The API asked for the \(prepared.uploadProtocol) upload protocol"
            job.stage = .finished(.failed)
            return job
        }

        job.forgetUpload()
        job.clipID = prepared.clipID
        job.uploadID = uploadID
        job.partSize = partSize
        job.partCount = partCount
        job.stage = .uploading
        job.attempts = 0
        job.nextAttemptAt = nil
        return job
    }

    public static func prepareRefused(_ job: UploadJob, _ refusal: APIRefusal, now: Date) -> UploadJob {
        var job = job
        job.detail = refusal.detail ?? refusal.title
        if refusal.stopsUploads {
            return job
        }

        switch refusal.status {
        case 409:
            job.stage = .finished(.duplicate)
        case 403 where refusal.title == planLimitTitle:
            job.stage = .finished(.libraryFull)
        case 404:
            job.stage = .finished(.needsBook)
        case 400 where isAboutLength(refusal.detail):
            job.stage = .finished(.tooLong)
        case 400 where isAboutPlanLimit(refusal.detail):
            job.stage = .finished(.libraryFull)
        default:
            return refusal.isTransient ? retryLater(job, now: now) : failed(job)
        }
        return job
    }

    public static func presigned(_ job: UploadJob, urls: [Int: String], expiresAt: Date) -> UploadJob {
        var job = job
        for (part, url) in urls {
            job.partURLs[part] = PresignedPart(url: url, expiresAt: expiresAt)
        }
        return job
    }

    public static func presignRefused(_ job: UploadJob, _ refusal: APIRefusal, now: Date) -> UploadJob {
        if refusal.stopsUploads {
            return job
        }

        if refusal.status == 404 {
            return uploadGone(job)
        }

        return retryLater(job, now: now)
    }

    public static func partStarted(_ job: UploadJob, part: Int, now: Date) -> UploadJob {
        var job = job
        job.inFlight[part] = now
        return job
    }

    /// A background part upload ended: `status` is nil when it never got an answer.
    public static func partFinished(_ job: UploadJob, part: Int, status: Int?, etag: String?, now: Date) -> UploadJob {
        var job = job
        job.inFlight[part] = nil
        guard job.stage == .uploading else { return job }

        if let status, (200..<300).contains(status), let etag, !etag.isEmpty {
            job.etags[part] = etag
            return job
        }

        if status == 403 {
            // The part URL expired before the upload started; ask for a new one.
            job.partURLs[part] = nil
            job.attempts += 1
            return job.attempts >= maxAttempts ? failed(job) : job
        }

        job.detail = status.map { "Storage answered \($0) for part \(part)" } ?? "Part \(part) didn't finish"
        return retryLater(job, now: now)
    }

    /// What storage says it has replaces what the phone remembers.
    public static func partsListed(_ job: UploadJob, etags: [Int: String]) -> UploadJob {
        var job = job
        let partCount = job.partCount ?? 0
        job.etags = etags.filter { (1...max(1, partCount)).contains($0.key) && !$0.value.isEmpty }
        job.needsPartListing = false
        return job
    }

    public static func listRefused(_ job: UploadJob, _ refusal: APIRefusal, now: Date) -> UploadJob {
        if refusal.stopsUploads {
            return job
        }

        if refusal.status == 404 {
            return uploadGone(job)
        }

        return retryLater(job, now: now)
    }

    public static func completed(_ job: UploadJob) -> UploadJob {
        var job = job
        job.stage = .finished(.uploaded)
        job.partURLs = [:]
        job.inFlight = [:]
        job.detail = nil
        return job
    }

    public static func completeRefused(_ job: UploadJob, _ refusal: APIRefusal, now: Date) -> UploadJob {
        var job = job
        job.detail = refusal.detail ?? refusal.title
        if refusal.stopsUploads {
            return job
        }

        switch refusal.status {
        case 422:
            // The server's check refused the file, and the clip with it.
            job.forgetUpload()
            if isAboutLength(refusal.detail) {
                job.stage = .finished(.tooLong)
            } else if isAboutPlanLimit(refusal.detail) {
                job.stage = .finished(.libraryFull)
            } else {
                job.stage = .finished(.failed)
            }
            return job
        case 503:
            job.nextAttemptAt = now.addingTimeInterval(checkRetry)
            return job
        case 404:
            return uploadGone(job)
        case 400:
            job.needsPartListing = true
            return retryLater(job, now: now)
        default:
            return retryLater(job, now: now)
        }
    }

    /// The reserved clip or its upload is gone: prepare afresh.
    public static func uploadGone(_ job: UploadJob) -> UploadJob {
        var job = job
        job.forgetUpload()
        job.stage = .waiting
        return job
    }

    /// The re-encoded file replaces the staged one.
    public static func reencoded(_ job: UploadJob, stagedFile: String, fileSize: Int64, duration: Double) -> UploadJob {
        var job = job
        job.stagedFile = stagedFile
        job.fileSize = fileSize
        job.durationSeconds = duration
        job.trim = nil
        job.md5 = nil
        job.forgetUpload()
        job.stage = .waiting
        return job
    }

    static func retryLater(_ job: UploadJob, now: Date) -> UploadJob {
        var job = job
        job.attempts += 1
        if job.attempts >= maxAttempts {
            return failed(job)
        }

        job.nextAttemptAt = now.addingTimeInterval(backoff(attempts: job.attempts))
        return job
    }

    static func failed(_ job: UploadJob) -> UploadJob {
        var job = job
        job.stage = .finished(.failed)
        job.inFlight = [:]
        return job
    }

    /// The API's length refusal (`TierLimits.LengthProblem`).
    public static func isAboutLength(_ detail: String?) -> Bool {
        guard let detail = detail?.lowercased() else { return false }
        return detail.contains("your plan keeps clips up to") || detail.contains("clips can be up to")
            || detail.contains("this clip is")
    }

    /// The API's plan-limit refusal (`AccountPlan.LimitProblem`).
    public static func isAboutPlanLimit(_ detail: String?) -> Bool {
        guard let detail = detail?.lowercased() else { return false }
        return detail.contains("would put you over your plan's") || detail.contains("your plan keeps up to")
            || detail.contains("in the last 30 days")
    }
}

/// What a batch of clips came to, for the notification once every clip in it has finished.
public struct BatchSummary: Equatable, Sendable {
    public var counts: [UploadOutcome: Int]

    public init(jobs: [UploadJob]) {
        var counts: [UploadOutcome: Int] = [:]
        for job in jobs {
            if let outcome = job.stage.outcome {
                counts[outcome, default: 0] += 1
            }
        }
        self.counts = counts
    }

    public func count(_ outcome: UploadOutcome) -> Int { counts[outcome] ?? 0 }
    public var total: Int { counts.values.reduce(0, +) }
}
