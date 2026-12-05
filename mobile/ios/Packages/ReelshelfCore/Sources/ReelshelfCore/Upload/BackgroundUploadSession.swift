import Foundation

/// A background `URLSession` that PUTs part files to their presigned URLs and keeps going while the app is
/// suspended or after it is terminated. iOS relaunches the app with the session's events; the app recreates the
/// session with the same identifier (``AppGroup/uploadSessionIdentifiers``) to receive them.
public final class BackgroundUploadSession: NSObject, PartTransfer, URLSessionDataDelegate, @unchecked Sendable {
    public typealias FinishHandler = @Sendable (PartKey, _ status: Int?, _ etag: String?) -> Void

    public let identifier: String
    private let lock = NSLock()
    private var finishHandler: FinishHandler?
    private var eventsCompletionHandler: (@Sendable () -> Void)?
    private var _session: URLSession?

    public init(identifier: String) {
        self.identifier = identifier
        super.init()
    }

    /// Where finished parts are reported. Set before the session is first used.
    public func setFinishHandler(_ handler: @escaping FinishHandler) {
        lock.withLock { finishHandler = handler }
    }

    /// The handler iOS passed to `application(_:handleEventsForBackgroundURLSession:completionHandler:)`, called
    /// once every event has been delivered.
    public func setEventsCompletionHandler(_ handler: @escaping @Sendable () -> Void) {
        lock.withLock { eventsCompletionHandler = handler }
        _ = session
    }

    var session: URLSession {
        lock.withLock {
            if let session = _session {
                return session
            }

            let configuration = URLSessionConfiguration.background(withIdentifier: identifier)
            configuration.sharedContainerIdentifier = AppGroup.identifier
            configuration.sessionSendsLaunchEvents = true
            configuration.isDiscretionary = false
            configuration.allowsCellularAccess = true
            configuration.timeoutIntervalForResource = 24 * 60 * 60
            let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
            _session = session
            return session
        }
    }

    public func upload(file: URL, to url: URL, job: UUID, part: Int) {
        var request = URLRequest(url: url)
        request.httpMethod = "PUT"
        let task = session.uploadTask(with: request, fromFile: file)
        task.taskDescription = PartKey(job: job, part: part).taskDescription
        task.resume()
    }

    public func activeParts() async -> Set<PartKey> {
        let tasks = await session.allTasks
        return Set(tasks.filter { $0.state == .running || $0.state == .suspended }
            .compactMap { PartKey(taskDescription: $0.taskDescription) })
    }

    public func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
        guard let key = PartKey(taskDescription: task.taskDescription) else { return }
        let response = task.response as? HTTPURLResponse
        let status = error == nil ? response?.statusCode : nil
        let etag = response?.value(forHTTPHeaderField: "ETag")
        let handler = lock.withLock { finishHandler }
        handler?(key, status, etag)
    }

    public func urlSessionDidFinishEvents(forBackgroundURLSession session: URLSession) {
        let handler = lock.withLock {
            let handler = eventsCompletionHandler
            eventsCompletionHandler = nil
            return handler
        }
        DispatchQueue.main.async { handler?() }
    }
}
