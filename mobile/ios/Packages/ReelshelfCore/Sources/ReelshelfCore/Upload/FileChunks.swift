import CryptoKit
import Foundation

/// MD5 of a file read a few megabytes at a time, so a long clip never sits in memory (the Share Extension has about
/// 120 MB). Lowercase hex, as `CreateVideo`'s `md5Hash` expects.
public enum StreamingMD5 {
    public static func hex(of url: URL, chunkSize: Int = 4 * 1024 * 1024) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var md5 = Insecure.MD5()
        while true {
            let done: Bool = try autoreleasepool {
                guard let data = try handle.read(upToCount: chunkSize), !data.isEmpty else { return true }
                md5.update(data: data)
                return false
            }
            if done { break }
        }
        return md5.finalize().map { String(format: "%02x", $0) }.joined()
    }
}

/// One part of a multipart upload: its 1-based number and the bytes of the file it covers.
public struct PartRange: Equatable, Sendable {
    public var number: Int
    public var offset: Int64
    public var length: Int64
}

public enum PartPlan {
    /// The parts of a file of `fileSize` bytes cut into `partSize` pieces; nil when the API's `part_count` doesn't
    /// match (the file changed since it was prepared).
    public static func ranges(fileSize: Int64, partSize: Int64, partCount: Int) -> [PartRange]? {
        guard fileSize > 0, partSize > 0, partCount > 0 else { return nil }
        let expected = Int((fileSize + partSize - 1) / partSize)
        guard expected == partCount else { return nil }
        return (1...partCount).map { number in
            let offset = Int64(number - 1) * partSize
            return PartRange(number: number, offset: offset, length: min(partSize, fileSize - offset))
        }
    }
}

/// Writes one part of a file to a file of its own: background `URLSession` uploads only send files.
public enum ChunkWriter {
    public static func write(
        _ range: PartRange,
        of source: URL,
        to destination: URL,
        blockSize: Int = 1024 * 1024
    ) throws {
        let fileManager = FileManager.default
        try fileManager.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        if fileManager.fileExists(atPath: destination.path) {
            try fileManager.removeItem(at: destination)
        }

        fileManager.createFile(atPath: destination.path, contents: nil)
        let input = try FileHandle(forReadingFrom: source)
        defer { try? input.close() }
        let output = try FileHandle(forWritingTo: destination)
        defer { try? output.close() }

        try input.seek(toOffset: UInt64(range.offset))
        var remaining = range.length
        while remaining > 0 {
            let wrote: Int = try autoreleasepool {
                let count = Int(min(Int64(blockSize), remaining))
                guard let data = try input.read(upToCount: count), !data.isEmpty else { return 0 }
                try output.write(contentsOf: data)
                return data.count
            }
            guard wrote > 0 else { throw CocoaError(.fileReadCorruptFile) }
            remaining -= Int64(wrote)
        }
    }
}

/// When a clip was recorded: the video's own creation date, else the file's creation or modification date, else
/// now. Dates from the future (a phone with the wrong clock) are skipped.
public enum ClipDate {
    public static func resolve(metadata: Date?, fileCreated: Date?, fileModified: Date?, now: Date = Date()) -> Date {
        let latestPlausible = now.addingTimeInterval(60 * 60)
        return [metadata, fileCreated, fileModified]
            .compactMap { $0 }
            .first { $0 <= latestPlausible && $0.timeIntervalSince1970 > 0 } ?? now
    }

    /// The file system's creation and modification dates for a file.
    public static func fileDates(of url: URL) -> (created: Date?, modified: Date?) {
        let values = try? url.resourceValues(forKeys: [.creationDateKey, .contentModificationDateKey])
        return (values?.creationDate, values?.contentModificationDate)
    }
}
