import Foundation
import ReelshelfAPI
import ReelshelfCore
import UserNotifications

/// The app's side of the upload queue: the engine, its two background sessions (the app's and the Share
/// Extension's), re-encoding clips the extension left for it, and telling the person how a batch went.
@MainActor @Observable
final class UploadCenter {
    private(set) var jobs: [UploadJob] = []

    @ObservationIgnored let store = UploadJobStore.shared()
    @ObservationIgnored private var engine: UploadEngine?
    @ObservationIgnored private let appSession = BackgroundUploadSession(identifier: AppGroup.uploadSessionIdentifier)
    @ObservationIgnored private var shareSession: BackgroundUploadSession?
    @ObservationIgnored private var wakeTask: Task<Void, Never>?
    @ObservationIgnored private var started = false

    /// Clips still on their way (not finished).
    var active: [UploadJob] { jobs.filter { !$0.isFinished } }

    /// Wires the engine up as the app starts, before any scene: iOS may launch the app in the background only to
    /// deliver upload events, and the batch notification must still go out then.
    func attach(client: Client) {
        let engine = UploadEngine(store: store, api: ClientUploadAPI(client: client), transfer: appSession)
        self.engine = engine
        configure(appSession)
        Task {
            await engine.setHandlers(
                onBatchFinished: { summary in await UploadCenter.notify(summary) },
                onChange: { [weak self] in await self?.reload() },
                onStop: { _ in }
            )
        }
    }

    /// Wires a background session's results into the engine.
    private func configure(_ session: BackgroundUploadSession) {
        guard let engine else { return }
        session.setHandlers(
            onPartFinished: { key, status, etag in
                await engine.partFinished(key, status: status, etag: etag)
            },
            onEventsFinished: {
                await engine.pump()
                await engine.whenIdle()
            }
        )
    }

    /// After sign-in or launch: listen for results, find parts lost while the app was gone, and carry on.
    func start() async {
        guard let engine, !started else { return }
        started = true
        _ = sharedSessionForEvents()
        await engine.reconcile()
        await ReencodeWorker.run(store: store, engine: engine)
        await afterPump()
    }

    func resumeOnForeground() async {
        guard let engine else { return }
        await ReencodeWorker.run(store: store, engine: engine)
        await engine.resume()
        await afterPump()
    }

    /// iOS woke the app for a background session; `completion` is called once its events are handled.
    func handleEvents(forSession identifier: String, completion: @escaping @Sendable () -> Void) {
        let session = identifier == AppGroup.shareUploadSessionIdentifier ? sharedSessionForEvents() : appSession
        session?.setEventsCompletionHandler(completion)
        if session == nil {
            completion()
        }
    }

    /// The Share Extension's session, recreated in the app so its finished parts reach the engine.
    private func sharedSessionForEvents() -> BackgroundUploadSession? {
        if let shareSession {
            return shareSession
        }

        let session = BackgroundUploadSession(identifier: AppGroup.shareUploadSessionIdentifier)
        configure(session)
        shareSession = session
        return session
    }

    /// Clips confirmed in the upload sheet: cut, queued and started.
    func enqueue(_ plans: [ClipPlan]) async {
        guard let engine, !plans.isEmpty else { return }
        await Self.requestNotificationPermission()
        let jobs = await UploadComposer.jobs(for: plans, store: store, canReencode: true)
        await engine.enqueue(jobs)
        await afterPump()
    }

    func retry(_ job: UploadJob) async {
        await engine?.retry(job.id)
        await afterPump()
    }

    func remove(_ job: UploadJob) async {
        await engine?.remove(job.id)
        reload()
    }

    /// Signing out drops the queue: its clips were going to the account that left.
    func signedOut() {
        for job in store.all() {
            store.remove(job.id)
        }
        reload()
    }

    func reload() {
        jobs = store.all()
    }

    /// Wakes the queue when its next backed-off clip is due, while the app is open.
    private func afterPump() async {
        reload()
        wakeTask?.cancel()
        guard let engine, let wake = await engine.nextWake() else { return }
        wakeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(1, wake.timeIntervalSinceNow)))
            guard !Task.isCancelled else { return }
            await engine.pump()
            await self?.afterPump()
        }
    }

    private static func requestNotificationPermission() async {
        _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
    }

    /// One notification per batch: what made it onto the shelf, and what didn't.
    nonisolated static func notify(_ summary: BatchSummary) async {
        let content = UNMutableNotificationContent()
        content.title = summary.count(.uploaded) > 0 ? L10n.notifyUploadedTitle : L10n.notifyNotUploadedTitle
        content.body = L10n.notifySummary(summary)
        content.sound = .default
        let request = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        try? await UNUserNotificationCenter.current().add(request)
    }
}
