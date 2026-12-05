@preconcurrency import AVFoundation
import Foundation

/// What a clip file says about itself.
public struct ClipMediaInfo: Equatable, Sendable {
    public var duration: Double
    public var recordedAt: Date
    public var fileSize: Int64

    public init(duration: Double, recordedAt: Date, fileSize: Int64) {
        self.duration = duration
        self.recordedAt = recordedAt
        self.fileSize = fileSize
    }
}

public enum ClipMedia {
    /// The clip's length, when it was recorded (``ClipDate``) and its size.
    public static func info(of url: URL, now: Date = Date()) async throws -> ClipMediaInfo {
        let asset = AVURLAsset(url: url)
        let duration = try await asset.load(.duration).seconds
        var metadataDate: Date?
        if let item = try? await asset.load(.creationDate) {
            metadataDate = try? await item.load(.dateValue)
        }

        let dates = ClipDate.fileDates(of: url)
        let size = (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize).flatMap { $0 } ?? 0
        return ClipMediaInfo(
            duration: duration.isFinite ? duration : 0,
            recordedAt: ClipDate.resolve(
                metadata: metadataDate,
                fileCreated: dates.created,
                fileModified: dates.modified,
                now: now
            ),
            fileSize: Int64(size)
        )
    }

    /// Cuts `range` out of a clip without re-encoding. Cuts land on keyframes, so the result can run a little long;
    /// ``PlanBudget/needsReencode(exportedDuration:limitSeconds:)`` says when it runs too long.
    public static func passthroughTrim(_ source: URL, range: TrimRange, to destination: URL) async throws -> Double {
        try await export(source, range: range, preset: AVAssetExportPresetPassthrough, to: destination)
    }

    /// Re-encodes `range` of a clip to H.264 at up to 1080p, for a cut passthrough couldn't make short enough. Heavy:
    /// the app does this, never the Share Extension.
    public static func reencode(_ source: URL, range: TrimRange, to destination: URL) async throws -> Double {
        try await export(source, range: range, preset: AVAssetExportPreset1920x1080, to: destination)
    }

    static func export(_ source: URL, range: TrimRange, preset: String, to destination: URL) async throws -> Double {
        let asset = AVURLAsset(url: source)
        guard let session = AVAssetExportSession(asset: asset, presetName: preset) else {
            throw ClipMediaError.exportUnavailable
        }

        try? FileManager.default.removeItem(at: destination)
        session.outputURL = destination
        session.outputFileType = destination.pathExtension.lowercased() == "mp4" ? .mp4 : .mov
        session.timeRange = CMTimeRange(
            start: CMTime(seconds: range.start, preferredTimescale: 600),
            end: CMTime(seconds: range.end, preferredTimescale: 600)
        )
        session.shouldOptimizeForNetworkUse = true

        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            session.exportAsynchronously {
                continuation.resume()
            }
        }

        guard session.status == .completed else {
            throw session.error ?? ClipMediaError.exportFailed
        }

        return try await AVURLAsset(url: destination).load(.duration).seconds
    }
}

public enum ClipMediaError: Error {
    case exportUnavailable
    case exportFailed
}

/// The app's half of the Share Extension handoff: clips whose passthrough cut ran over the plan's limit wait as
/// ``UploadStage/needsReencode``; the app re-encodes each (on launch and coming to the foreground) and queues it.
public enum ReencodeWorker {
    /// Re-encodes every waiting clip; true when any was queued.
    @discardableResult
    public static func run(store: UploadJobStore, engine: UploadEngine) async -> Bool {
        var queued = false
        for job in store.all() where job.stage == .needsReencode {
            let source = store.stagedURL(job.stagedFile)
            let range = job.trim ?? TrimRange(start: 0, end: job.durationSeconds)
            let path = store.newStagedPath(id: UUID(), pathExtension: "mp4")
            let destination = store.stagedURL(path)
            do {
                let duration = try await ClipMedia.reencode(source, range: range, to: destination)
                let size = (try? destination.resourceValues(forKeys: [.fileSizeKey]).fileSize).flatMap { $0 } ?? 0
                try? FileManager.default.removeItem(at: source)
                store.update(job.id) { job in
                    job = UploadMachine.reencoded(job, stagedFile: path, fileSize: Int64(size), duration: duration)
                }
                queued = true
            } catch {
                store.update(job.id) { job in
                    job.detail = "Re-encoding failed: \(error.localizedDescription)"
                    job.stage = .finished(.failed)
                }
            }
        }

        if queued {
            await engine.pump()
        }
        return queued
    }
}
