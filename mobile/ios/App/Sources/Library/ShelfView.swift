import ReelshelfAPI
import ReelshelfCore
import SwiftUI

private enum ShelfDestination: Hashable {
    case book(String)
    case allClips
    case clip(Clip)
}

/// The library shelf: cloth-bound books on a plank above your recent clips.
struct ShelfView: View {
    @Environment(AppModel.self) private var model
    @Environment(UploadCenter.self) private var uploads
    @Environment(\.palette) private var palette
    @State private var recentClips: [Clip] = []
    @State private var addingGame = false
    @State private var loading = false
    @State private var loadFailed = false
    @State private var toast: Toast?

    private static let recentLimit: Int32 = 10

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                header

                if !uploads.active.isEmpty {
                    NavigationLink {
                        UploadsView()
                    } label: {
                        UploadsBanner(count: uploads.active.count)
                    }
                    .buttonStyle(.plain)
                }

                if loadFailed && model.books.isEmpty {
                    InlineMessage(text: L10n.shelfLoadFailed)
                } else if model.books.isEmpty && !loading {
                    EmptyShelf { addingGame = true }
                } else {
                    VStack(alignment: .trailing, spacing: 6) {
                        BookcaseView(
                            books: model.books,
                            totals: model.categoryTotals,
                            destination: { ShelfDestination.book($0.id) },
                            onAddGame: { addingGame = true }
                        )
                        Text(L10n.shelfIGDB)
                            .font(.caption2)
                            .foregroundStyle(palette.fgSoft)
                    }

                    recentSection
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, floatingButtonClearance)
        }
        .background(palette.bg)
        .navigationTitle(L10n.tabShelf)
        .toolbar(.hidden, for: .navigationBar)
        .navigationDestination(for: ShelfDestination.self) { destination in
            switch destination {
            case let .book(id):
                if let book = model.books.first(where: { $0.id == id }) {
                    BookView(book: book)
                }
            case .allClips:
                BookView(book: nil)
            case let .clip(clip):
                ClipPlayerView(clip: clip) { change in apply(change) }
            }
        }
        .refreshable { await refresh(quietly: false) }
        .task {
            await refresh(quietly: !model.books.isEmpty)
        }
        .sheet(isPresented: $addingGame) {
            AddGameView(client: model.client) { book in
                model.added(book: book)
                Task { await model.refreshShelf() }
            }
        }
        .toast($toast)
        .addClipsButton(bookID: nil)
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(L10n.shelfTitle)
                .font(Typography.display)
                .foregroundStyle(palette.fg)
            if let totals = model.libraryTotals {
                Text(
                    L10n.shelfSummary(
                        games: model.books.count,
                        clips: Int(totals.clipCount),
                        duration: BookStyle.formatShelfDuration(totals.durationSeconds)
                    )
                )
                .font(.footnote)
                .foregroundStyle(palette.fgSoft)
            }
        }
    }

    private var recentSection: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text(L10n.shelfRecentClips.uppercased())
                    .font(.caption.weight(.bold))
                    .tracking(0.8)
                    .foregroundStyle(palette.fgSoft)
                Spacer()
                NavigationLink(value: ShelfDestination.allClips) {
                    HStack(spacing: 3) {
                        Text(L10n.shelfAllClips.uppercased())
                        Image(systemName: "chevron.right")
                            .font(.system(size: 10, weight: .bold))
                    }
                    .font(.caption.weight(.bold))
                    .tracking(0.6)
                    .foregroundStyle(palette.fgSoft)
                }
                .buttonStyle(.plain)
            }
            .padding(.top, 4)

            if recentClips.isEmpty && !loading {
                Text(L10n.shelfNoRecentClips)
                    .font(.subheadline)
                    .foregroundStyle(palette.fgSoft)
                    .padding(.vertical, 8)
            } else {
                LazyVStack(spacing: 10) {
                    ForEach(recentClips, id: \.clipId) { clip in
                        let ready = clip.video.status == .ready
                        if ready {
                            NavigationLink(value: ShelfDestination.clip(clip)) {
                                ClipCard(clip: clip, gameName: model.bookName(for: clip))
                            }
                            .buttonStyle(.plain)
                        } else {
                            ClipCard(clip: clip, gameName: model.bookName(for: clip))
                        }
                    }
                }
            }
        }
    }

    private func refresh(quietly: Bool = false) async {
        if !quietly { loading = true }
        defer { loading = false }
        let hadBooks = !model.books.isEmpty
        async let shelfTask: Void = model.refreshShelf()
        async let planTask: Void = model.refreshPlan()
        async let clipsTask = try? model.client.getClips(query: .init(page: 1, pageSize: Self.recentLimit)).ok.body.json
        _ = await (shelfTask, planTask)
        if let response = await clipsTask {
            recentClips = response.clips
        }
        loadFailed = model.books.isEmpty && !hadBooks
    }

    private func apply(_ change: ClipChange) {
        switch change {
        case let .renamed(clip):
            if let index = recentClips.firstIndex(where: { $0.clipId == clip.clipId }) {
                recentClips[index] = clip
            }
        case let .binned(clip):
            recentClips.removeAll { $0.clipId == clip.clipId }
            Task { await model.refreshShelf() }
            toast = Toast(message: L10n.toastBinned, actionTitle: L10n.toastUndo) {
                Task { await undoBin(clip) }
            }
        }
    }

    private func undoBin(_ clip: Clip) async {
        do {
            _ = try await model.client.restoreClips(body: .json(.init(clipIds: [clip.clipId]))).ok
            await refresh()
            toast = Toast(message: L10n.toastRestored)
        } catch {
            toast = Toast(message: L10n.toastUndoFailed)
        }
    }
}

private struct EmptyShelf: View {
    let onAddGame: () -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.shelfEmptyTitle).font(Typography.title)
            Text(L10n.shelfEmptyBody).foregroundStyle(palette.fgSoft)
            Button(L10n.addGame, action: onAddGame)
                .buttonStyle(FillButtonStyle())
                .padding(.top, 8)
        }
        .padding(.vertical, 24)
    }
}

struct UploadsBanner: View {
    let count: Int
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 12) {
            ProgressView()
            Text(L10n.uploadsBanner(count))
                .font(.subheadline.weight(.medium))
            Spacer()
            Image(systemName: "chevron.right").font(.caption).foregroundStyle(palette.fgSoft)
        }
        .padding(14)
        .background(palette.surface, in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.line))
    }
}
