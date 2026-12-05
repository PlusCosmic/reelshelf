import Foundation

/// Sends a part file to its presigned URL. The app's is ``BackgroundUploadSession``.
public protocol PartTransfer: Sendable {
    func upload(file: URL, to url: URL, job: UUID, part: Int)
    /// The parts this session is still sending.
    func activeParts() async -> Set<PartKey>
}

public struct PartKey: Hashable, Sendable {
    public var job: UUID
    public var part: Int

    public init(job: UUID, part: Int) {
        self.job = job
        self.part = part
    }

    /// `"<job>:<part>"`, the background task's `taskDescription`.
    public var taskDescription: String { "\(job.uuidString):\(part)" }

    public init?(taskDescription: String?) {
        guard let pieces = taskDescription?.split(separator: ":"), pieces.count == 2,
              let job = UUID(uuidString: String(pieces[0])), let part = Int(pieces[1])
        else {
            return nil
        }

        self.init(job: job, part: part)
    }
}

/// Runs the upload queue: takes each job one step at a time through ``UploadMachine``, saving after every step so
/// a relaunch (or the other process) carries on from there. Parts go to a background session; their results come
/// back through ``partFinished(_:status:etag:)``.
public actor UploadEngine {
    public typealias BatchHandler = @Sendable (BatchSummary) async -> Void
    public typealias ChangeHandler = @Sendable () async -> Void
    public typealias StopHandler = @Sendable (APIRefusal) async -> Void

    public nonisolated let store: UploadJobStore
    let api: any UploadAPI
    let transfer: any PartTransfer
    let now: @Sendable () -> Date

    private var running = false
    private var again = false
    private var idleWaiters: [CheckedContinuation<Void, Never>] = []
    private var stopped: APIRefusal?
    private var onBatchFinished: BatchHandler?
    private var onChange: ChangeHandler?
    private var onStop: StopHandler?

    public init(
        store: UploadJobStore,
        api: any UploadAPI,
        transfer: any PartTransfer,
        now: @escaping @Sendable () -> Date = { Date() }
    ) {
        self.store = store
        self.api = api
        self.transfer = transfer
        self.now = now
    }

    public func setHandlers(onBatchFinished: BatchHandler?, onChange: ChangeHandler?, onStop: StopHandler?) {
        self.onBatchFinished = onBatchFinished
        self.onChange = onChange
        self.onStop = onStop
    }

    /// Adds clips to the queue and starts on them.
    public func enqueue(_ jobs: [UploadJob]) async {
        for job in jobs {
            store.save(job)
        }
        await onChange?()
        await pump()
    }

    /// Uploads may go on again (signed back in, or updated).
    public func resume() async {
        stopped = nil
        await pump()
    }

    /// After a launch: parts no session is sending any more are no longer in flight, and storage is asked which it
    /// has before more are sent.
    public func reconcile() async {
        let active = await transfer.activeParts()
        for job in store.all() where job.stage == .uploading && !job.inFlight.isEmpty {
            store.update(job.id) { job in
                let lost = job.inFlight.keys.filter { !active.contains(PartKey(job: job.id, part: $0)) }
                guard !lost.isEmpty else { return }
                for part in lost {
                    job.inFlight[part] = nil
                }
                job.needsPartListing = true
            }
        }
        await pump()
    }

    /// Steps every unfinished job until each is waiting on something.
    public func pump() async {
        if running {
            again = true
            return
        }

        running = true
        repeat {
            again = false
            for job in store.all() where !job.isFinished {
                guard stopped == nil else { break }
                await advance(job.id)
            }
            await summarise()
        } while again && stopped == nil
        running = false
        let waiters = idleWaiters
        idleWaiters = []
        for waiter in waiters {
            waiter.resume()
        }
    }

    /// Returns once the queue has done everything it can for now (for iOS's background session events handler).
    public func whenIdle() async {
        guard running else { return }
        await withCheckedContinuation { idleWaiters.append($0) }
    }

    /// When the earliest backed-off job is due, if any.
    public func nextWake() -> Date? {
        store.all().compactMap { job -> Date? in
            if case let .wait(until) = UploadMachine.nextStep(job, now: now()) { until } else { nil }
        }.min()
    }

    /// A background part upload ended.
    public func partFinished(_ key: PartKey, status: Int?, etag: String?) async {
        let updated = store.update(key.job) { job in
            job = UploadMachine.partFinished(job, part: key.part, status: status, etag: etag, now: now())
        }
        if updated?.etags[key.part] != nil {
            try? FileManager.default.removeItem(at: store.chunkURL(job: key.job, part: key.part))
        }
        await onChange?()
        await pump()
    }

    /// Starts again on a failed clip.
    public func retry(_ id: UUID) async {
        store.update(id) { job in
            job.forgetUpload()
            job.stage = .waiting
            job.attempts = 0
            job.nextAttemptAt = nil
            job.summarised = false
        }
        await pump()
    }

    /// Removes a finished (or abandoned) clip from the queue.
    public func remove(_ id: UUID) async {
        if let job = store.job(id), let clipID = job.clipID, !job.isFinished {
            await api.deleteClip(clipID: clipID)
        }
        store.remove(id)
        await onChange?()
    }

    private func advance(_ id: UUID) async {
        // A job takes a handful of steps at most; the cap stops a refusal loop from spinning.
        for _ in 0..<12 {
            guard stopped == nil, let job = store.job(id) else { return }
            switch UploadMachine.nextStep(job, now: now()) {
            case .none, .awaitReencode, .wait, .awaitParts:
                return
            case .hash:
                await hash(job)
            case .prepare:
                await prepare(job)
            case let .presign(parts):
                await presign(job, parts: parts)
            case let .uploadParts(parts):
                await send(job, parts: parts)
                return
            case .listParts:
                await listParts(job)
            case .complete:
                await complete(job)
            }
            await onChange?()
        }
    }

    private func hash(_ job: UploadJob) async {
        let file = store.stagedURL(job.stagedFile)
        let md5 = await Task.detached(priority: .utility) { try? StreamingMD5.hex(of: file) }.value
        guard let md5 else {
            store.update(job.id) { job in
                job.detail = "The staged clip couldn't be read"
                job.stage = .finished(.failed)
            }
            return
        }

        store.update(job.id) { job in job = UploadMachine.hashed(job, md5: md5) }
    }

    private func prepare(_ job: UploadJob) async {
        switch await api.prepare(job) {
        case let .success(prepared):
            let updated = store.update(job.id) { job in job = UploadMachine.prepared(job, prepared) }
            if updated?.stage == .finished(.failed) {
                // Only a newer app can upload with that protocol: give the reservation back.
                await api.deleteClip(clipID: prepared.clipID)
            }
        case let .failure(refusal):
            store.update(job.id) { job in job = UploadMachine.prepareRefused(job, refusal, now: now()) }
            await stopIfNeeded(refusal)
        }
    }

    private func presign(_ job: UploadJob, parts: [Int]) async {
        guard let clipID = job.clipID, let uploadID = job.uploadID else { return }
        switch await api.presign(clipID: clipID, uploadID: uploadID, parts: parts) {
        case let .success((urls, expiresAt)):
            store.update(job.id) { job in job = UploadMachine.presigned(job, urls: urls, expiresAt: expiresAt) }
        case let .failure(refusal):
            store.update(job.id) { job in job = UploadMachine.presignRefused(job, refusal, now: now()) }
            await stopIfNeeded(refusal)
        }
    }

    private func send(_ job: UploadJob, parts: [Int]) async {
        guard let partSize = job.partSize, let partCount = job.partCount,
              let ranges = PartPlan.ranges(fileSize: job.fileSize, partSize: partSize, partCount: partCount)
        else {
            store.update(job.id) { job in job = UploadMachine.uploadGone(job) }
            return
        }

        let source = store.stagedURL(job.stagedFile)
        for part in parts {
            guard let range = ranges.first(where: { $0.number == part }),
                  let presigned = job.partURLs[part], let url = URL(string: presigned.url)
            else {
                continue
            }

            let chunk = store.chunkURL(job: job.id, part: part)
            let written = await Task.detached(priority: .utility) {
                (try? ChunkWriter.write(range, of: source, to: chunk)) != nil
            }.value
            guard written else {
                store.update(job.id) { job in
                    job.detail = "The staged clip couldn't be read"
                    job.stage = .finished(.failed)
                }
                return
            }

            store.update(job.id) { job in job = UploadMachine.partStarted(job, part: part, now: now()) }
            transfer.upload(file: chunk, to: url, job: job.id, part: part)
        }
    }

    private func listParts(_ job: UploadJob) async {
        guard let clipID = job.clipID, let uploadID = job.uploadID else { return }
        switch await api.listParts(clipID: clipID, uploadID: uploadID) {
        case let .success(etags):
            store.update(job.id) { job in job = UploadMachine.partsListed(job, etags: etags) }
        case let .failure(refusal):
            store.update(job.id) { job in job = UploadMachine.listRefused(job, refusal, now: now()) }
            await stopIfNeeded(refusal)
        }
    }

    private func complete(_ job: UploadJob) async {
        guard let clipID = job.clipID, let uploadID = job.uploadID else { return }
        switch await api.complete(clipID: clipID, uploadID: uploadID, etags: job.etags) {
        case .success:
            store.update(job.id) { job in job = UploadMachine.completed(job) }
            store.removeChunks(job.id)
        case let .failure(refusal):
            store.update(job.id) { job in job = UploadMachine.completeRefused(job, refusal, now: now()) }
            await stopIfNeeded(refusal)
        }
    }

    private func stopIfNeeded(_ refusal: APIRefusal) async {
        guard refusal.stopsUploads else { return }
        stopped = refusal
        await onStop?(refusal)
    }

    /// Tells the app about each batch whose clips have all finished, once, and tidies files they no longer need.
    private func summarise() async {
        let jobs = store.all()
        for (_, batch) in Dictionary(grouping: jobs, by: \.batchID) {
            guard batch.allSatisfy(\.isFinished), batch.contains(where: { !$0.summarised }) else { continue }
            for job in batch {
                store.update(job.id) { $0.summarised = true }
                try? FileManager.default.removeItem(at: store.stagedURL(job.stagedFile))
                store.removeChunks(job.id)
            }
            await onBatchFinished?(BatchSummary(jobs: batch))
        }

        // Finished clips stay in the list for a day.
        let cutoff = now().addingTimeInterval(-24 * 60 * 60)
        for job in jobs where job.summarised && job.createdAt < cutoff {
            store.remove(job.id)
        }
    }
}
