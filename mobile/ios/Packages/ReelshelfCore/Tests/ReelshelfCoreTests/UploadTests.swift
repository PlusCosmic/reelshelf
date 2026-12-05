import CryptoKit
import Foundation
import Testing
@testable import ReelshelfCore

func temporaryFolder() -> URL {
    let url = FileManager.default.temporaryDirectory.appendingPathComponent("reelshelf-tests-\(UUID().uuidString)")
    try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
    return url
}

func sampleJob(size: Int64 = 20, staged: String = "Staged/clip.mov") -> UploadJob {
    UploadJob(
        batchID: UUID(), title: "Clutch", fileName: "Clutch.mov", stagedFile: staged, fileSize: size,
        durationSeconds: 42, recordedAt: Date(timeIntervalSince1970: 1_796_000_000),
        gameCategoryID: UUID()
    )
}

let now = Date(timeIntervalSince1970: 1_796_464_800)

@Suite struct FileChunkTests {
    @Test func md5StreamsTheFile() throws {
        let folder = temporaryFolder()
        let file = folder.appendingPathComponent("clip.bin")
        let bytes = Data((0..<1_000_000).map { UInt8($0 % 251) })
        try bytes.write(to: file)
        let expected = Insecure.MD5.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
        #expect(try StreamingMD5.hex(of: file, chunkSize: 4096) == expected)
    }

    @Test func partsCoverTheFile() {
        let ranges = PartPlan.ranges(fileSize: 25, partSize: 10, partCount: 3)
        #expect(ranges == [
            PartRange(number: 1, offset: 0, length: 10),
            PartRange(number: 2, offset: 10, length: 10),
            PartRange(number: 3, offset: 20, length: 5),
        ])
        #expect(PartPlan.ranges(fileSize: 25, partSize: 10, partCount: 2) == nil)
    }

    @Test func writesEachPartToItsOwnFile() throws {
        let folder = temporaryFolder()
        let source = folder.appendingPathComponent("clip.bin")
        let bytes = Data((0..<25).map { UInt8($0) })
        try bytes.write(to: source)
        let destination = folder.appendingPathComponent("chunks/3.part")
        try ChunkWriter.write(PartRange(number: 3, offset: 20, length: 5), of: source, to: destination, blockSize: 2)
        #expect(try Data(contentsOf: destination) == bytes.subdata(in: 20..<25))
    }

    @Test func clipDatePrefersMetadata() {
        let recorded = Date(timeIntervalSince1970: 1_700_000_000)
        let created = Date(timeIntervalSince1970: 1_700_000_100)
        #expect(ClipDate.resolve(metadata: recorded, fileCreated: created, fileModified: nil, now: now) == recorded)
        #expect(ClipDate.resolve(metadata: nil, fileCreated: created, fileModified: nil, now: now) == created)
        #expect(ClipDate.resolve(metadata: now.addingTimeInterval(86_400), fileCreated: nil, fileModified: created, now: now) == created)
        #expect(ClipDate.resolve(metadata: nil, fileCreated: nil, fileModified: nil, now: now) == now)
    }
}

@Suite struct UploadMachineTests {
    func prepared(_ job: UploadJob, parts: Int = 2) -> UploadJob {
        UploadMachine.prepared(
            UploadMachine.hashed(job, md5: "abc"),
            PreparedUpload(clipID: UUID(), uploadProtocol: "s3-multipart", uploadID: "up", partSize: 10, partCount: parts)
        )
    }

    @Test func walksTheHappyPath() {
        var job = sampleJob()
        #expect(UploadMachine.nextStep(job, now: now) == .hash)
        job = UploadMachine.hashed(job, md5: "abc")
        #expect(UploadMachine.nextStep(job, now: now) == .prepare)
        job = prepared(sampleJob())
        #expect(UploadMachine.nextStep(job, now: now) == .presign(parts: [1, 2]))
        job = UploadMachine.presigned(job, urls: [1: "https://s3/1", 2: "https://s3/2"], expiresAt: now.addingTimeInterval(3600))
        #expect(UploadMachine.nextStep(job, now: now) == .uploadParts([1, 2]))
        job = UploadMachine.partStarted(job, part: 1, now: now)
        job = UploadMachine.partStarted(job, part: 2, now: now)
        #expect(UploadMachine.nextStep(job, now: now) == .awaitParts)
        job = UploadMachine.partFinished(job, part: 1, status: 200, etag: "\"e1\"", now: now)
        job = UploadMachine.partFinished(job, part: 2, status: 200, etag: "\"e2\"", now: now)
        #expect(UploadMachine.nextStep(job, now: now) == .complete)
        job = UploadMachine.completed(job)
        #expect(job.stage == .finished(.uploaded))
        #expect(UploadMachine.nextStep(job, now: now) == .none)
    }

    @Test func refusalsAtPreparationEndTheClip() {
        let job = UploadMachine.hashed(sampleJob(), md5: "abc")
        #expect(UploadMachine.prepareRefused(job, APIRefusal(status: 409), now: now).stage == .finished(.duplicate))
        #expect(UploadMachine.prepareRefused(job, APIRefusal(status: 403, title: "Plan Limit Reached"), now: now).stage == .finished(.libraryFull))
        #expect(UploadMachine.prepareRefused(job, APIRefusal(status: 404), now: now).stage == .finished(.needsBook))
        #expect(UploadMachine.prepareRefused(job, APIRefusal(status: 400, detail: "Your plan keeps clips up to 2 minutes."), now: now).stage == .finished(.tooLong))
        #expect(UploadMachine.prepareRefused(job, APIRefusal(status: 400, detail: "What?"), now: now).stage == .finished(.failed))
    }

    @Test func transientRefusalsBackOff() {
        var job = UploadMachine.hashed(sampleJob(), md5: "abc")
        job = UploadMachine.prepareRefused(job, APIRefusal(status: 503), now: now)
        #expect(job.stage == .waiting)
        #expect(UploadMachine.nextStep(job, now: now) == .wait(until: now.addingTimeInterval(15)))
        for _ in 0..<4 {
            job = UploadMachine.prepareRefused(job, APIRefusal(status: nil), now: now)
        }
        #expect(job.stage == .finished(.failed))
    }

    @Test func signedOutOrTooOldLeavesTheClipWaiting() {
        let job = UploadMachine.hashed(sampleJob(), md5: "abc")
        for status in [401, 426] {
            let refused = UploadMachine.prepareRefused(job, APIRefusal(status: status), now: now)
            #expect(refused.stage == .waiting)
            #expect(refused.attempts == 0)
        }
    }

    @Test func unknownProtocolFails() {
        let job = UploadMachine.prepared(
            UploadMachine.hashed(sampleJob(), md5: "abc"),
            PreparedUpload(clipID: UUID(), uploadProtocol: "tus", uploadID: nil, partSize: nil, partCount: nil)
        )
        #expect(job.stage == .finished(.failed))
        #expect(job.clipID == nil)
    }

    @Test func expiringURLsAreAskedForAgain() {
        var job = prepared(sampleJob())
        job = UploadMachine.presigned(job, urls: [1: "u1", 2: "u2"], expiresAt: now.addingTimeInterval(200))
        #expect(UploadMachine.nextStep(job, now: now) == .presign(parts: [1, 2]))
        job = UploadMachine.presigned(job, urls: [1: "u1b", 2: "u2b"], expiresAt: now.addingTimeInterval(3600))
        job = UploadMachine.partStarted(job, part: 1, now: now)
        // Storage refused an expired URL.
        job = UploadMachine.partFinished(job, part: 1, status: 403, etag: nil, now: now)
        #expect(UploadMachine.nextStep(job, now: now) == .presign(parts: [1]))
    }

    @Test func lostPartsAreSentAgain() {
        var job = prepared(sampleJob())
        job = UploadMachine.presigned(job, urls: [1: "u1", 2: "u2"], expiresAt: now.addingTimeInterval(30 * 3600))
        job = UploadMachine.partStarted(job, part: 1, now: now)
        job = UploadMachine.partStarted(job, part: 2, now: now)
        #expect(UploadMachine.nextStep(job, now: now.addingTimeInterval(7 * 3600)) == .uploadParts([1, 2]))
    }

    @Test func listedPartsReplaceRememberedOnes() {
        var job = prepared(sampleJob(), parts: 2)
        job.etags = [1: "old"]
        job = UploadMachine.completeRefused(job, APIRefusal(status: 400), now: now)
        #expect(UploadMachine.nextStep(job, now: now.addingTimeInterval(60)) == .listParts)
        job = UploadMachine.partsListed(job, etags: [1: "e1", 2: "e2", 9: "nope"])
        #expect(job.etags == [1: "e1", 2: "e2"])
        #expect(UploadMachine.nextStep(job, now: now.addingTimeInterval(60)) == .complete)
    }

    @Test func completionRefusals() {
        let job = prepared(sampleJob())
        #expect(UploadMachine.completeRefused(job, APIRefusal(status: 422, detail: "This clip is 3 minutes long."), now: now).stage == .finished(.tooLong))
        #expect(UploadMachine.completeRefused(job, APIRefusal(status: 422, detail: "That would put you over your plan's 60 minutes."), now: now).stage == .finished(.libraryFull))
        let checking = UploadMachine.completeRefused(job, APIRefusal(status: 503), now: now)
        #expect(checking.nextAttemptAt == now.addingTimeInterval(60))
        #expect(checking.attempts == 0)
        let gone = UploadMachine.completeRefused(job, APIRefusal(status: 404), now: now)
        #expect(gone.stage == .waiting)
        #expect(gone.clipID == nil)
        #expect(gone.md5 == "abc")
    }

    @Test func reencodedClipStartsAfresh() {
        var job = sampleJob()
        job.stage = .needsReencode
        job.trim = TrimRange(start: 0, end: 120)
        #expect(UploadMachine.nextStep(job, now: now) == .awaitReencode)
        job = UploadMachine.reencoded(job, stagedFile: "Staged/new.mp4", fileSize: 99, duration: 120)
        #expect(job.stage == .waiting)
        #expect(job.trim == nil)
        #expect(UploadMachine.nextStep(job, now: now) == .hash)
    }

    @Test func summarisesABatch() {
        var a = sampleJob()
        a.stage = .finished(.uploaded)
        var b = sampleJob()
        b.stage = .finished(.uploaded)
        var c = sampleJob()
        c.stage = .finished(.duplicate)
        let summary = BatchSummary(jobs: [a, b, c])
        #expect(summary.count(.uploaded) == 2)
        #expect(summary.count(.duplicate) == 1)
        #expect(summary.total == 3)
    }
}

@Suite struct UploadJobStoreTests {
    @Test func savesUpdatesAndRemoves() throws {
        let store = UploadJobStore(root: temporaryFolder())
        var job = sampleJob()
        job.etags = [2: "\"e\""]
        job.partURLs = [1: PresignedPart(url: "u", expiresAt: now)]
        store.save(job)
        #expect(store.job(job.id) == job)
        let updated = store.update(job.id) { $0.attempts = 3 }
        #expect(updated?.attempts == 3)
        #expect(store.all().map(\.id) == [job.id])
        try Data("x".utf8).write(to: store.stagedURL(job.stagedFile))
        store.remove(job.id)
        #expect(store.all().isEmpty)
        #expect(!FileManager.default.fileExists(atPath: store.stagedURL(job.stagedFile).path))
    }
}

/// Answers the upload calls from a script.
actor FakeUploadAPI: UploadAPI {
    var prepareResult: Result<PreparedUpload, APIRefusal>
    var completeResults: [Result<Void, APIRefusal>] = []
    var listed: [Int: String] = [:]
    private(set) var calls: [String] = []

    init(prepare: Result<PreparedUpload, APIRefusal>) {
        prepareResult = prepare
    }

    func setComplete(_ results: [Result<Void, APIRefusal>]) { completeResults = results }

    func prepare(_ job: UploadJob) async -> Result<PreparedUpload, APIRefusal> {
        calls.append("prepare \(job.md5 ?? "-")")
        return prepareResult
    }

    func presign(clipID: UUID, uploadID: String, parts: [Int]) async -> Result<(urls: [Int: String], expiresAt: Date), APIRefusal> {
        calls.append("presign \(parts)")
        return .success((Dictionary(uniqueKeysWithValues: parts.map { ($0, "https://s3.example.com/\($0)") }), now.addingTimeInterval(3600)))
    }

    func listParts(clipID: UUID, uploadID: String) async -> Result<[Int: String], APIRefusal> {
        calls.append("list")
        return .success(listed)
    }

    func complete(clipID: UUID, uploadID: String, etags: [Int: String]) async -> Result<Void, APIRefusal> {
        calls.append("complete \(etags.keys.sorted())")
        return completeResults.isEmpty ? .success(()) : completeResults.removeFirst()
    }

    func deleteClip(clipID: UUID) async {
        calls.append("delete")
    }
}

/// Remembers the parts handed to it; the test finishes them.
final class FakeTransfer: PartTransfer, @unchecked Sendable {
    private let lock = NSLock()
    private var _sent: [(PartKey, URL, Data)] = []
    var sent: [(PartKey, URL, Data)] { lock.withLock { _sent } }

    func upload(file: URL, to url: URL, job: UUID, part: Int) {
        let data = (try? Data(contentsOf: file)) ?? Data()
        lock.withLock { _sent.append((PartKey(job: job, part: part), url, data)) }
    }

    func activeParts() async -> Set<PartKey> { [] }
}

actor Summaries {
    var all: [BatchSummary] = []
    func add(_ summary: BatchSummary) { all.append(summary) }
}

@Suite struct UploadEngineTests {
    func makeEngine(prepare: Result<PreparedUpload, APIRefusal>) throws -> (UploadEngine, FakeUploadAPI, FakeTransfer, UploadJob, Data) {
        let store = UploadJobStore(root: temporaryFolder())
        let bytes = Data((0..<25).map { UInt8($0) })
        let job = sampleJob(size: 25)
        try bytes.write(to: store.stagedURL(job.stagedFile))
        let api = FakeUploadAPI(prepare: prepare)
        let transfer = FakeTransfer()
        let engine = UploadEngine(store: store, api: api, transfer: transfer, now: { now })
        return (engine, api, transfer, job, bytes)
    }

    @Test func uploadsAClipInParts() async throws {
        let clipID = UUID()
        let (engine, api, transfer, job, bytes) = try makeEngine(prepare: .success(PreparedUpload(
            clipID: clipID, uploadProtocol: "s3-multipart", uploadID: "up", partSize: 10, partCount: 3
        )))
        let summaries = Summaries()
        await engine.setHandlers(onBatchFinished: { await summaries.add($0) }, onChange: nil, onStop: nil)

        await engine.enqueue([job])
        let md5 = Insecure.MD5.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
        #expect(await api.calls == ["prepare \(md5)", "presign [1, 2, 3]"])
        #expect(transfer.sent.map(\.0.part) == [1, 2, 3])
        #expect(transfer.sent.map(\.2) == [bytes[0..<10], bytes[10..<20], bytes[20..<25]].map { Data($0) })
        #expect(engine.store.job(job.id)?.inFlight.count == 3)

        for (index, sent) in transfer.sent.enumerated() {
            await engine.partFinished(sent.0, status: 200, etag: "\"e\(index + 1)\"")
        }

        #expect(await api.calls.last == "complete [1, 2, 3]")
        #expect(engine.store.job(job.id)?.stage == .finished(.uploaded))
        #expect(await summaries.all.map { $0.count(.uploaded) } == [1])
    }

    @Test func duplicatesFinishWithoutUploading() async throws {
        let (engine, api, transfer, job, _) = try makeEngine(prepare: .failure(APIRefusal(status: 409)))
        let summaries = Summaries()
        await engine.setHandlers(onBatchFinished: { await summaries.add($0) }, onChange: nil, onStop: nil)
        await engine.enqueue([job])
        #expect(transfer.sent.isEmpty)
        #expect(await api.calls.count == 1)
        #expect(await summaries.all.first?.count(.duplicate) == 1)
    }

    @Test func signedOutStopsTheQueue() async throws {
        let (engine, _, _, job, _) = try makeEngine(prepare: .failure(APIRefusal(status: 401)))
        actor Stops { var statuses: [Int?] = []; func add(_ s: Int?) { statuses.append(s) } }
        let stops = Stops()
        await engine.setHandlers(onBatchFinished: nil, onChange: nil, onStop: { await stops.add($0.status) })
        await engine.enqueue([job])
        #expect(await stops.statuses == [401])
        #expect(engine.store.job(job.id)?.stage == .waiting)
    }

    @Test func unsupportedProtocolGivesTheReservationBack() async throws {
        let (engine, api, _, job, _) = try makeEngine(prepare: .success(PreparedUpload(
            clipID: UUID(), uploadProtocol: "tus", uploadID: nil, partSize: nil, partCount: nil
        )))
        await engine.enqueue([job])
        #expect(await api.calls.last == "delete")
        #expect(engine.store.job(job.id)?.stage == .finished(.failed))
    }
}
