import Foundation

/// Upload jobs as one JSON file each in the App Group container, read and written through `NSFileCoordinator` so the
/// app and its Share Extension can both change them. Staged clips and part files live beside them.
public final class UploadJobStore: Sendable {
    public let root: URL

    /// `root` is the App Group container (or a temporary folder in tests).
    public init(root: URL) {
        self.root = root
        for folder in [jobsFolder, stagedFolder, chunksFolder] {
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        }
    }

    public static func shared() -> UploadJobStore {
        UploadJobStore(root: AppGroup.containerURL().appendingPathComponent("Uploads", isDirectory: true))
    }

    var jobsFolder: URL { root.appendingPathComponent("Jobs", isDirectory: true) }
    public var stagedFolder: URL { root.appendingPathComponent("Staged", isDirectory: true) }
    var chunksFolder: URL { root.appendingPathComponent("Chunks", isDirectory: true) }

    private func fileURL(_ id: UUID) -> URL {
        jobsFolder.appendingPathComponent("\(id.uuidString).json")
    }

    /// Where a job's staged clip is, from its ``UploadJob/stagedFile``.
    public func stagedURL(_ relativePath: String) -> URL {
        root.appendingPathComponent(relativePath)
    }

    /// A new path for a staged clip, relative to the store, keeping the file's extension.
    public func newStagedPath(id: UUID, pathExtension: String) -> String {
        let ext = pathExtension.isEmpty ? "mov" : pathExtension.lowercased()
        return "Staged/\(id.uuidString).\(ext)"
    }

    /// Where part `number` of a job is written for its background upload.
    public func chunkURL(job: UUID, part: Int) -> URL {
        chunksFolder.appendingPathComponent(job.uuidString, isDirectory: true).appendingPathComponent("\(part).part")
    }

    public func all() -> [UploadJob] {
        let files = (try? FileManager.default.contentsOfDirectory(
            at: jobsFolder,
            includingPropertiesForKeys: nil
        )) ?? []
        return files
            .filter { $0.pathExtension == "json" }
            .compactMap { read($0) }
            .sorted { $0.createdAt < $1.createdAt }
    }

    public func job(_ id: UUID) -> UploadJob? {
        read(fileURL(id))
    }

    public func save(_ job: UploadJob) {
        let url = fileURL(job.id)
        coordinate(writing: url) { url in
            Self.write(job, to: url)
        }
    }

    /// Reads, changes and writes a job in one coordinated step; the changed job, or nil when there is none.
    @discardableResult
    public func update(_ id: UUID, _ change: (inout UploadJob) -> Void) -> UploadJob? {
        var result: UploadJob?
        coordinate(writing: fileURL(id)) { url in
            guard var job = Self.decode(url) else { return }
            change(&job)
            Self.write(job, to: url)
            result = job
        }
        return result
    }

    /// Removes a job with its staged clip and part files.
    public func remove(_ id: UUID) {
        if let job = job(id) {
            try? FileManager.default.removeItem(at: stagedURL(job.stagedFile))
        }
        removeChunks(id)
        coordinate(writing: fileURL(id)) { url in
            try? FileManager.default.removeItem(at: url)
        }
    }

    /// Removes a job's part files once storage has every part.
    public func removeChunks(_ id: UUID) {
        try? FileManager.default.removeItem(at: chunksFolder.appendingPathComponent(id.uuidString, isDirectory: true))
    }

    private func read(_ url: URL) -> UploadJob? {
        var result: UploadJob?
        var error: NSError?
        NSFileCoordinator().coordinate(readingItemAt: url, options: [], error: &error) { url in
            result = Self.decode(url)
        }
        return result
    }

    private func coordinate(writing url: URL, _ body: (URL) -> Void) {
        var error: NSError?
        NSFileCoordinator().coordinate(writingItemAt: url, options: .forMerging, error: &error, byAccessor: body)
    }

    private static func makeEncoder() -> JSONEncoder {
        let encoder = JSONEncoder()
        // Dates keep Foundation's own encoding (seconds since 2001 as a double), so they read back exactly.
        encoder.dateEncodingStrategy = .deferredToDate
        encoder.outputFormatting = [.sortedKeys]
        return encoder
    }

    private static func decode(_ url: URL) -> UploadJob? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .deferredToDate
        return try? decoder.decode(UploadJob.self, from: data)
    }

    private static func write(_ job: UploadJob, to url: URL) {
        guard let data = try? makeEncoder().encode(job) else { return }
        try? data.write(to: url, options: .atomic)
    }
}
