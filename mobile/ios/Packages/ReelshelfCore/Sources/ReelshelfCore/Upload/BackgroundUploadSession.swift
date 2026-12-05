import Foundation

/// A background `URLSession` that PUTs part files to their presigned URLs and keeps going while the app is
/// suspended or after it is terminated. iOS relaunches the app with the session's events; the app recreates the
/// session with the same identifier (``AppGroup/uploadSessionIdentifiers``) to receive them.
public final class BackgroundUploadSession: NSObject, PartTransfer, URLSessionDataDelegate, @unchecked Sendable {
    public typealias FinishHandler = @Sendable (PartKey, _ status: Int?, _ etag: String?) async -> Void
    public typealias EventsHandler = @Sendable () async -> Void

    public let identifier: String
    private let lock = NSLock()
    private var finishHandler: FinishHandler?
    private var eventsFinished: EventsHandler?
    private var eventsCompletionHandler: (@Sendable () -> Void)?
    private var _session: URLSession?
    /// Results are handed on one after another, so the events handler runs after the last of them.
    private var lastDelivery: Task<Void, Never>?

    public init(identifier: String) {
        self.identifier = identifier
        super.init()
    }

    /// Where finished parts are reported, and what runs once iOS has delivered every event of a background launch
    /// (before its completion handler is called). Set before the session is first used.
    public func setHandlers(onPartFinished: @escaping FinishHandler, onEventsFinished: @escaping EventsHandler) {
        lock.withLock {
            finishHandler = onPartFinished
            eventsFinished = onEventsFinished
        }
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
        lock.withLock {
            let previous = lastDelivery
            let handler = finishHandler
            lastDelivery = Task {
                await previous?.value
                await handler?(key, status, etag)
            }
        }
    }

    public func urlSessionDidFinishEvents(forBackgroundURLSession session: URLSession) {
        let (delivery, finished, completion) = lock.withLock {
            let completion = eventsCompletionHandler
            eventsCompletionHandler = nil
            return (lastDelivery, eventsFinished, completion)
        }
        Task {
            await delivery?.value
            await finished?()
            await MainActor.run { completion?() }
        }
    }
}
