import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// The library: a bookcase of games over the clip list. Pulling a book out narrows the clips to that game without
/// leaving the screen; putting it back shows the whole library again.
struct ShelfView: View {
    @Environment(AppModel.self) private var model
    @Environment(UploadCenter.self) private var uploads
    @Environment(\.palette) private var palette
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var selectedID: String?
    @State private var feed = ClipFeed()
    @State private var legends: [LegendCount] = []
    @State private var legend: String?
    /// What is typed in the search box; the list follows once typing settles.
    @State private var query = ""
    @State private var search: String?
    /// The bookcase has scrolled out of view, so the shelf bar stands in for it.
    @State private var pastShelf = false
    /// How far down the page the bookcase ends, kept from when it was last laid out.
    @State private var shelfBottom: CGFloat = .infinity
    /// Held for a moment to stop a scroll that is still coasting, so a jump to the shelf is not carried off.
    @State private var scrollHeld = false
    /// The shelf bar's search box is open; the bar stays while it is, however short the list gets.
    @State private var barSearching = false
    /// A game was chosen from the shelf bar: once its clips arrive, go back to the top of them.
    @State private var returnToClips = false
    @State private var addingGame = false
    @State private var loading = false
    @State private var loadFailed = false
    @State private var toast: Toast?

    private static let pollInterval: Duration = .seconds(5)
    private static let searchPause: Duration = .milliseconds(300)
    private static let shelfTop = "shelf-top"
    private static let clipsTop = "clips-top"
    private static let page = "shelf-page"

    /// The pulled-out book, if it is still on the shelf.
    private var selected: GameCategory? {
        selectedID.flatMap { id in model.books.first { $0.id == id } }
    }

    /// Only the Apex book filters by legend, the one game whose clips have them.
    private var showsLegends: Bool {
        guard let selected else { return false }
        return selected.slug == "apex-legends" || selected.name.caseInsensitiveCompare("Apex Legends") == .orderedSame
    }

    private var filter: ClipFeed.Filter {
        ClipFeed.Filter(bookID: selected?.id, legend: showsLegends ? legend : nil, search: search)
    }

    private var selectedIsEmpty: Bool {
        guard let selected, let totals = model.totals(for: selected.id) else { return false }
        return totals.clipCount == 0
    }

    private var showsShelfBar: Bool { (pastShelf || barSearching) && !model.books.isEmpty }

    var body: some View {
        ScrollViewReader { scroll in
            content
                .overlay(alignment: .bottom) {
                    if showsShelfBar {
                        ShelfBarView(
                            books: model.books,
                            totals: model.categoryTotals,
                            libraryTotals: model.libraryTotals,
                            selected: selected,
                            query: $query,
                            searching: $barSearching,
                            onChoose: { book in
                                guard book?.id != selected?.id else { return }
                                pull(book?.id)
                                returnToClips = true
                            },
                            onBackToShelf: {
                                Task {
                                    // A list still coasting ignores the jump, so stop it first.
                                    scrollHeld = true
                                    try? await Task.sleep(for: .milliseconds(20))
                                    scrollHeld = false
                                    withAnimation(reduceMotion ? nil : .easeOut(duration: 0.3)) {
                                        scroll.scrollTo(Self.shelfTop, anchor: .top)
                                    }
                                }
                            }
                        )
                        .padding(.horizontal, 10)
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                    }
                }
                .animation(reduceMotion ? nil : .easeOut(duration: 0.18), value: showsShelfBar)
                .onChange(of: feed.loading) { _, loading in
                    // Stay in the list: the new game's clips start where the old one's did.
                    guard returnToClips, !loading else { return }
                    returnToClips = false
                    scroll.scrollTo(Self.clipsTop, anchor: .top)
                }
        }
    }

    private var content: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 14) {
                header
                    .id(Self.shelfTop)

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
                            selectedID: selected?.id,
                            onSelect: { pull($0.id) },
                            onPutBack: { pull(nil) },
                            onAddGame: { addingGame = true }
                        )
                        Text(L10n.shelfIGDB)
                            .font(.caption2)
                            .foregroundStyle(palette.fgSoft)
                    }
                    .onGeometryChange(for: CGFloat.self) { proxy in
                        proxy.frame(in: .named(Self.page)).maxY
                    } action: { bottom in
                        shelfBottom = bottom
                    }

                    if let selected {
                        GameBannerView(book: selected, totals: model.totals(for: selected.id)) { pull(nil) }
                            .transition(.opacity.combined(with: .offset(y: -6)))
                    }

                    if showsLegends, !legends.isEmpty {
                        LegendChips(
                            legends: legends,
                            totalCount: selected.flatMap { model.totals(for: $0.id) }.map { Int($0.clipCount) },
                            selection: $legend
                        )
                        .padding(.horizontal, -16)
                    }

                    if !selectedIsEmpty {
                        ClipSearchField(text: $query, gameName: selected?.name, boxed: true)
                            .id(Self.clipsTop)
                        clipList
                    }
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 12)
            .padding(.bottom, floatingButtonClearance + shelfBarClearance)
            .coordinateSpace(.named(Self.page))
            // Measured on the page itself: the bookcase is unloaded once it is far off screen, so it cannot say.
            .onGeometryChange(for: Bool.self) { [shelfBottom] proxy in
                proxy.frame(in: .scrollView).minY + shelfBottom < 0
            } action: { gone in
                pastShelf = gone
            }
        }
        .scrollDisabled(scrollHeld)
        .scrollDismissesKeyboard(.interactively)
        .background(palette.bg)
        .navigationTitle(L10n.tabShelf)
        .toolbar(.hidden, for: .navigationBar)
        .navigationDestination(for: Clip.self) { clip in
            ClipPlayerView(clip: clip) { change in apply(change) }
        }
        .refreshable { await refresh(quietly: false) }
        .task {
            await refresh(quietly: !model.books.isEmpty)
            #if DEBUG
            if selectedID == nil, let slug = Fixtures.bookSlug {
                selectedID = model.books.first { $0.slug == slug }?.id
            }
            #endif
        }
        .task(id: filter) {
            await feed.show(filter, client: model.client)
        }
        .task(id: query) {
            let typed = query.trimmingCharacters(in: .whitespacesAndNewlines)
            // Clearing the box answers at once; typing waits for a pause.
            if !typed.isEmpty { try? await Task.sleep(for: Self.searchPause) }
            guard !Task.isCancelled else { return }
            search = typed.isEmpty ? nil : typed
        }
        .task(id: showsLegends) {
            guard showsLegends, legends.isEmpty else { return }
            legends = (try? await model.client.getClipLegends().ok.body.json) ?? []
        }
        .task(id: feed.anyProcessing) {
            // While clips are getting ready, look again every few seconds.
            while feed.anyProcessing, !Task.isCancelled {
                try? await Task.sleep(for: Self.pollInterval)
                guard !Task.isCancelled else { return }
                await feed.reload(client: model.client, quietly: true)
            }
        }
        .sheet(isPresented: $addingGame) {
            AddGameView(client: model.client) { book in
                model.added(book: book)
                Task { await model.refreshShelf() }
            }
        }
        .toast($toast)
        .addClipsButton(bookID: selected?.id, lift: showsShelfBar ? shelfBarClearance : 0, hidden: barSearching)
    }

    private var header: some View {
        HStack(alignment: .top, spacing: 8) {
            headerTitle
            Spacer(minLength: 8)
            headerLink(L10n.tabBin, symbol: "trash") { BinView() }
            headerLink(L10n.tabSettings, symbol: "gearshape") { SettingsView() }
        }
    }

    private func headerLink(_ label: String, symbol: String, @ViewBuilder to destination: () -> some View) -> some View {
        NavigationLink(destination: destination) {
            Image(systemName: symbol)
                .font(.system(size: 18, weight: .medium))
                .foregroundStyle(palette.fg)
                .frame(width: 44, height: 44)
                .background(palette.surface, in: RoundedRectangle(cornerRadius: 12))
                .overlay(RoundedRectangle(cornerRadius: 12).stroke(palette.line, lineWidth: 1))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
    }

    private var headerTitle: some View {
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

    @ViewBuilder private var clipList: some View {
        if feed.loadFailed && feed.clips.isEmpty {
            InlineMessage(text: L10n.bookLoadFailed)
        } else if feed.clips.isEmpty {
            if feed.loading {
                ProgressView()
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 24)
            } else {
                Text(search != nil ? L10n.shelfNoMatch : selected == nil ? L10n.shelfNoRecentClips : L10n.bookEmpty)
                    .font(.subheadline)
                    .foregroundStyle(palette.fgSoft)
                    .padding(.vertical, 8)
            }
        }

        ForEach(GamingSession.group(feed.clips) { $0.createdAt }) { night in
            NightHeader(day: night.day, count: night.items.count)
                .padding(.top, 6)

            ForEach(night.items, id: \.clipId) { clip in
                // With every book on the shelf, each clip says which game it is from.
                let gameName = selected == nil ? model.bookName(for: clip) : nil
                Group {
                    if clip.video.status == .ready {
                        NavigationLink(value: clip) {
                            ClipCard(clip: clip, gameName: gameName)
                        }
                        .buttonStyle(.plain)
                    } else {
                        ClipCard(clip: clip, gameName: gameName)
                    }
                }
                .onAppear {
                    if clip.clipId == feed.clips.last?.clipId {
                        Task { await feed.loadMore(client: model.client) }
                    }
                }
            }
        }
    }

    /// Pulls a book out, or with `nil` puts the pulled-out one back.
    private func pull(_ id: String?) {
        legend = nil
        // Another game starts with a clean search.
        query = ""
        search = nil
        barSearching = false
        withAnimation(reduceMotion ? nil : .spring(duration: 0.32, bounce: 0)) {
            selectedID = id
        }
    }

    private func refresh(quietly: Bool = false) async {
        if !quietly { loading = true }
        defer { loading = false }
        let hadBooks = !model.books.isEmpty
        async let shelfTask: Void = model.refreshShelf()
        async let planTask: Void = model.refreshPlan()
        _ = await (shelfTask, planTask)
        if !quietly { await feed.reload(client: model.client, quietly: true) }
        loadFailed = model.books.isEmpty && !hadBooks
    }

    private func apply(_ change: ClipChange) {
        switch change {
        case let .renamed(clip):
            feed.replace(clip)
        case let .binned(clip):
            feed.remove(clip)
            Task { await model.refreshShelf() }
            toast = Toast(message: L10n.toastBinned, actionTitle: L10n.toastUndo) {
                Task { await undoBin(clip) }
            }
        }
    }

    private func undoBin(_ clip: Clip) async {
        do {
            _ = try await model.client.restoreClips(body: .json(.init(clipIds: [clip.clipId]))).ok
            await feed.reload(client: model.client, quietly: true)
            await model.refreshShelf()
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
