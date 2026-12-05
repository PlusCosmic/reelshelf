import Foundation
import ReelshelfAPI
import ReelshelfCore
import UniformTypeIdentifiers
import UserNotifications

/// The Share Extension's flow: stage the shared movies (copied to the App Group container, never into memory), pick
/// a book and trims, then queue them on the extension's background session, which carries on after it closes.
@MainActor @Observable
final class ShareModel {
    enum Phase: Equatable {
        case loading
        case signedOut
        case noClips
        case ready
        case sending
        case done(handedOff: Bool)
        case failed
    }

    private(set) var phase: Phase = .loading
    var sheet: UploadSheetModel?

    @ObservationIgnored private weak var context: NSExtensionContext?
    @ObservationIgnored let tokens = KeychainTokenStore.shared()
    @ObservationIgnored let preferences = SharedPreferences()
    @ObservationIgnored let store = UploadJobStore.shared()
    @ObservationIgnored lazy var client: Client = APIFactory.client(tokens: tokens)
    @ObservationIgnored private let session = BackgroundUploadSession(identifier: AppGroup.shareUploadSessionIdentifier)
    @ObservationIgnored private var engine: UploadEngine?

    init(context: NSExtensionContext?) {
        self.context = context
    }

    func start() async {
        guard tokens.read() != nil else {
            phase = .signedOut
            return
        }

        let providers = (context?.inputItems as? [NSExtensionItem] ?? [])
            .flatMap { $0.attachments ?? [] }
            .filter { $0.hasItemConformingToTypeIdentifier(UTType.movie.identifier) }
        guard !providers.isEmpty else {
            phase = .noClips
            return
        }

        async let books = try? client.getUserGameCategories().ok.body.json
        async let plan = try? client.getMyPlan().ok.body.json
        var clips: [StagedClip] = []
        for provider in providers {
            if let clip = try? await ClipStager.stage(provider, store: store) {
                clips.append(clip)
            }
        }

        guard !clips.isEmpty else {
            phase = .failed
            return
        }

        let shelf = RecentBooks.ordered(await books ?? [], recent: preferences.recentBookIDs) { $0.id }
        let book = RecentBooks.defaultBook(current: nil, recent: preferences.recentBookIDs, shelf: shelf.map(\.id))
        sheet = UploadSheetModel(clips: clips, books: shelf, bookID: book, budget: await plan.map(PlanBudget.init(plan:)))
        phase = .ready
    }

    func added(book: GameCategory) {
        guard let sheet else { return }
        if !sheet.books.contains(where: { $0.id == book.id }) {
            sheet.books.insert(book, at: 0)
        }
        sheet.bookID = book.id
    }

    /// Cuts and queues the clips, handing any too-long passthrough cut to the app to re-encode.
    func send(_ plans: [ClipPlan]) async {
        guard let first = plans.first else { return }
        phase = .sending
        preferences.notePicked(bookID: first.bookID.uuidString.lowercased())
        removeStaged(except: Set(plans.map(\.clip.id)))

        let engine = UploadEngine(store: store, api: ClientUploadAPI(client: client), transfer: session)
        self.engine = engine
        session.setHandlers(
            onPartFinished: { key, status, etag in await engine.partFinished(key, status: status, etag: etag) },
            onEventsFinished: { await engine.whenIdle() }
        )

        _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
        let jobs = await UploadComposer.jobs(for: plans, store: store, canReencode: false)
        await engine.enqueue(jobs)

        let handedOff = jobs.contains { $0.stage == .needsReencode }
        if handedOff {
            await notifyReencode()
        }
        phase = .done(handedOff: handedOff)
    }

    func cancel() {
        if let sheet {
            removeStaged(except: [])
            _ = sheet
        }
        context?.cancelRequest(withError: CocoaError(.userCancelled))
    }

    func finish() {
        context?.completeRequest(returningItems: nil)
    }

    private func removeStaged(except kept: Set<UUID>) {
        for clip in sheet?.clips ?? [] where !kept.contains(clip.id) {
            try? FileManager.default.removeItem(at: store.stagedURL(clip.stagedPath))
        }
    }

    /// The app finishes the cut: tell the person to open it.
    private func notifyReencode() async {
        let content = UNMutableNotificationContent()
        content.title = L10n.notifyReencodeTitle
        content.body = L10n.notifyReencodeBody
        let request = UNNotificationRequest(identifier: "reencode-\(UUID().uuidString)", content: content, trigger: nil)
        try? await UNUserNotificationCenter.current().add(request)
    }
}
